using GalA11yForge.Core.Results;

namespace GalA11yForge.Core.Auto;

/// <summary>
/// 一键流水线编排器：只负责阶段调度、状态持久化、重试/恢复/回滚/事件，
/// 不实现任何引擎细节。每个阶段由 <see cref="IAutoStageHandler"/> 提供。
///
/// <para>关键纪律：</para>
/// <list type="bullet">
/// <item>状态每次变化都落盘，进程被杀后可 resume。</item>
/// <item>WaitingForHuman 不是失败：停下等人，可用 --resume 继续。</item>
/// <item>安装之后失败才触发外部回滚；安装阶段内部失败由部署器自行回滚。</item>
/// <item>未接线的阶段标记 Skipped，不允许静默当作成功。</item>
/// </list>
/// </summary>
public sealed class AutoPipelineRunner
{
    private readonly Dictionary<AutoStage, IAutoStageHandler> _handlers;
    private readonly IAutoRunStore _store;
    private readonly IAutoRollbackHandler? _rollback;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Action<AutoEvent>? _observer;
    private readonly Action<string>? _log;
    private long _sequence;

    public AutoPipelineRunner(
        IEnumerable<IAutoStageHandler> handlers,
        IAutoRunStore store,
        IAutoRollbackHandler? rollback = null,
        Func<DateTimeOffset>? clock = null,
        Action<AutoEvent>? observer = null,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _handlers = new Dictionary<AutoStage, IAutoStageHandler>();
        foreach (var handler in handlers)
        {
            if (!_handlers.TryAdd(handler.Stage, handler))
            {
                throw new ArgumentException($"阶段处理器重复：{handler.Stage}", nameof(handlers));
            }
        }

        _rollback = rollback;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _observer = observer;
        _log = log;
    }

    public async Task<AutoRunResult> RunAsync(
        AutoRunState state,
        AutoPipelineOptions options,
        Dictionary<string, object?>? bag = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(options);
        var now = _clock();
        _sequence = Math.Max(_sequence, state.EventSequence);

        if (options.Resume && state.Status is not (AutoRunStatus.NotStarted or AutoRunStatus.Running))
        {
            PrepareForResume(state, now);
        }
        else if (state.Status == AutoRunStatus.Running)
        {
            // 读到 Running 说明上次进程没有正常结束：按中断处理，等待 resume。
            Interrupt(state, now);
            PrepareForResume(state, now);
        }

        state.Status = AutoRunStatus.Running;
        state.UpdatedAt = now;
        state.CurrentStage ??= AutoStages.Ordered[0];
        Save(state);
        Emit(state.ResumeCount > 0 ? AutoEventKind.RunResumed : AutoEventKind.RunStarted, state, message: "开始一键流水线");

        var context = new AutoStageContext(
            options,
            state,
            bag ?? new Dictionary<string, object?>(),
            progress: message => Emit(AutoEventKind.Progress, state, message: message),
            log: (stage, message) =>
            {
                _log?.Invoke($"[{stage.DisplayName()}] {message}");
                Emit(AutoEventKind.Progress, state, stage, message);
            });

        try
        {
            foreach (var stage in AutoStages.Ordered)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return Finish(state, AutoRunStatus.Cancelled, "已取消。", cancelled: true);
                }

                var record = state.Stage(stage);
                if (record.Status is AutoStageStatus.Succeeded or AutoStageStatus.Skipped)
                {
                    // 断点续跑：已完成阶段不重复执行。
                    _log?.Invoke($"[{stage.DisplayName()}] 已完成（{record.Status}），跳过。");
                    continue;
                }

                if (options.DryRun && IsMutatingStage(stage))
                {
                    record.Status = AutoStageStatus.Skipped;
                    record.Summary = "dry-run：不写游戏目录、不生成/构建/安装。";
                    record.Data["reason"] = "dry-run";
                    record.FinishedAt = _clock();
                    state.CurrentStage = stage;
                    Save(state);
                    Emit(AutoEventKind.StageFinished, state, stage, record.Status.ToString(), record.Summary);
                    continue;
                }

                if (!_handlers.TryGetValue(stage, out var handler))
                {
                    record.Status = AutoStageStatus.Skipped;
                    record.Summary = "该阶段未接线（没有处理器）。";
                    record.Data["reason"] = "no-handler";
                    record.FinishedAt = _clock();
                    Save(state);
                    Emit(AutoEventKind.StageFinished, state, stage, record.Status.ToString(), record.Summary);
                    continue;
                }

                state.CurrentStage = stage;
                state.Status = AutoRunStatus.Running;
                record.Status = AutoStageStatus.Running;
                record.StartedAt = _clock();
                record.Error = null;
                record.Todos = new List<AutoTodo>();
                Save(state);
                Emit(AutoEventKind.StageStarted, state, stage, message: stage.DisplayName() + "：开始");

                var result = await ExecuteWithRetryAsync(handler, stage, record, context, options, cancellationToken)
                    .ConfigureAwait(false);

                record.FinishedAt = _clock();
                record.Status = result.Status;
                record.Summary = result.Summary;
                record.Error = result.Error;
                record.Todos = result.Todos;
                record.Artifacts = result.Artifacts;
                record.Data = result.Data;

                MergeTodos(state, result.Todos);
                if (result.Status == AutoStageStatus.Failed)
                {
                    state.Failure = result.Error;
                    state.Diagnosis = AutoDiagnosisEngine.Diagnose(stage, result.Error, state);
                    MergeTodos(state, state.Diagnosis.HumanTodos);
                }

                state.UpdatedAt = _clock();
                Save(state);
                Emit(AutoEventKind.StageFinished, state, stage, result.Status.ToString(), result.Summary);

                if (result.Status == AutoStageStatus.Failed)
                {
                    return await HandleFailureAsync(state, options, context, stage, result, cancellationToken)
                        .ConfigureAwait(false);
                }

                if (result.Status == AutoStageStatus.WaitingForHuman)
                {
                    return Finish(state, AutoRunStatus.NeedsHuman, result.Summary);
                }

                if (result.Status == AutoStageStatus.Cancelled)
                {
                    return Finish(state, AutoRunStatus.Cancelled, result.Summary, cancelled: true);
                }
            }

            var status = DetermineSuccessStatus(state, options);
            return Finish(state, status, status switch
            {
                AutoRunStatus.DryRunCompleted => "dry-run 完成：方案已产出，未写游戏目录。",
                AutoRunStatus.CompletedWithTodos => "一键流水线完成；自动检查通过，但仍有需要人工确认的验收项。",
                _ => "一键流水线完成。",
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Finish(state, AutoRunStatus.Cancelled, "已取消。", cancelled: true);
        }
    }

    private async Task<AutoStageResult> ExecuteWithRetryAsync(
        IAutoStageHandler handler,
        AutoStage stage,
        AutoStageState record,
        AutoStageContext context,
        AutoPipelineOptions options,
        CancellationToken cancellationToken)
    {
        var maxAttempts = Math.Max(1, options.MaxStageAttempts);
        AutoStageResult? last = null;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            record.Attempts = attempt;
            if (attempt > 1)
            {
                Save(context.State);
                Emit(AutoEventKind.StageRetry, context.State, stage, message: $"第 {attempt} 次尝试");
            }

            using var linked = CreateAttemptTokenSource(options, cancellationToken);
            try
            {
                last = await handler.ExecuteAsync(context, linked.Token).ConfigureAwait(false)
                    ?? AutoStageResult.Failed(ForgeError.Create(
                        ForgeErrorCodes.Internal,
                        "阶段没有返回结果。",
                        "这是工具缺陷，请提交日志。"));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return AutoStageResult.Cancelled("已取消。");
            }
            catch (OperationCanceledException)
            {
                last = AutoStageResult.Failed(
                    ForgeError.Create(
                        ForgeErrorCodes.Io,
                        $"阶段超时（{options.StageTimeout?.TotalSeconds:F0} 秒）。",
                        "检查是否有进程占用或磁盘卡顿，然后 --resume 重试。"),
                    retryable: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
            {
                last = AutoStageResult.Failed(
                    ForgeError.Create(
                        ForgeErrorCodes.Io,
                        $"瞬时 IO/进程问题：{ex.Message}",
                        "关闭占用后 --resume 重试。"),
                    retryable: true);
            }
            catch (Exception ex)
            {
                last = AutoStageResult.Failed(ForgeError.Create(
                    ForgeErrorCodes.Internal,
                    $"阶段抛出未预期异常：{ex.Message}",
                    "这是工具缺陷；保留事件日志与阶段产物用于定位。"));
            }

            if (last.Status != AutoStageStatus.Failed)
            {
                return last;
            }

            if (attempt >= maxAttempts)
            {
                return last;
            }

            if (!last.Retryable)
            {
                var diagnosis = AutoDiagnosisEngine.Diagnose(stage, last.Error, context.State);
                // 只有“重试/重新探测依赖”属于可自动执行的修复；回滚/重启游戏等动作不能靠循环重试冒充。
                var repairable = diagnosis.SafeRepairs.Any(repair =>
                    repair.Safe && repair.Kind is AutoRepairKind.RetryStage or AutoRepairKind.RefreshDependencies);
                if (!repairable)
                {
                    return last;
                }

                Emit(AutoEventKind.Progress, context.State, stage,
                    message: "按诊断尝试安全修复：" + string.Join("、", diagnosis.SafeRepairs.Select(r => r.Description)));
            }
        }

        return last ?? AutoStageResult.Failed(ForgeError.Create(
            ForgeErrorCodes.Internal,
            "阶段没有产生结果。",
            null));
    }

    private async Task<AutoRunResult> HandleFailureAsync(
        AutoRunState state,
        AutoPipelineOptions options,
        AutoStageContext context,
        AutoStage stage,
        AutoStageResult result,
        CancellationToken cancellationToken)
    {
        var installed = state.Stage(AutoStage.Install).Status == AutoStageStatus.Succeeded;
        // 只有“安装后的验证失败”才需要回滚；报告阶段写工作区失败不能把已成功的补丁卸掉。
        if (installed
            && options.RollbackOnFailure
            && stage == AutoStage.Verify
            && _rollback is not null)
        {
            Emit(AutoEventKind.RollbackStarted, state, stage, message: "安装后验证失败，尝试回滚。");
            try
            {
                var rolled = await _rollback.RollbackAsync(context, cancellationToken).ConfigureAwait(false);
                if (rolled.Status == AutoStageStatus.Succeeded)
                {
                    state.Status = AutoRunStatus.RolledBack;
                    state.Message = "失败后已按安装账本回滚：" + rolled.Summary;
                    // 回滚后安装已不存在：把 Install 阶段重置为 Pending，resume 时才会重装而不是直接验证。
                    var installRecord = state.Stage(AutoStage.Install);
                    installRecord.Status = AutoStageStatus.Pending;
                    installRecord.Summary = "已回滚（" + rolled.Summary + "）";
                    installRecord.Data["rolledBack"] = "true";
                    state.InstallTransactionId = null;
                    Emit(AutoEventKind.RollbackFinished, state, stage, "succeeded", rolled.Summary);
                    return Finish(state, AutoRunStatus.RolledBack, state.Message);
                }

                state.Message = "自动回滚未完成：" + rolled.Summary;
                state.Todos.Add(AutoTodo.Create(
                    "R-01",
                    "自动回滚未完成，需要人工按备份恢复",
                    rolled.Summary,
                    AutoTodoCategory.Install,
                    blocking: true,
                    suggestedCommand: "forge verify --rollback --force --game <游戏目录>"));
                Emit(AutoEventKind.RollbackFinished, state, stage, "failed", rolled.Summary);
            }
            catch (Exception ex)
            {
                state.Todos.Add(AutoTodo.Create(
                    "R-02",
                    "自动回滚抛出异常",
                    ex.Message,
                    AutoTodoCategory.Install,
                    blocking: true));
                Emit(AutoEventKind.RollbackFinished, state, stage, "failed", ex.Message);
            }
        }

        return Finish(
            state,
            AutoRunStatus.Failed,
            state.Diagnosis?.Summary ?? result.Summary);
    }

    /// <summary>把状态置为终态并落盘；返回带退出码的结果。</summary>
    private AutoRunResult Finish(AutoRunState state, AutoRunStatus status, string message, bool cancelled = false)
    {
        state.Status = status;
        state.Message = message;
        state.FinishedAt = _clock();
        state.UpdatedAt = state.FinishedAt.Value;
        state.CurrentStage = null;
        Save(state);
        Emit(AutoEventKind.RunFinished, state, null, status.ToString(), message);
        return new AutoRunResult
        {
            State = state,
            Message = message,
            ExitCode = cancelled && status == AutoRunStatus.Cancelled
                ? AutoExitCodes.Cancelled
                : AutoExitCodes.FromStatus(status, state.Failure),
        };
    }

    private static AutoRunStatus DetermineSuccessStatus(AutoRunState state, AutoPipelineOptions options)
    {
        if (options.DryRun)
        {
            return AutoRunStatus.DryRunCompleted;
        }

        var blocking = state.Todos.Any(t => t.Blocking);
        if (blocking)
        {
            return AutoRunStatus.NeedsHuman;
        }

        // 验证阶段的部分失败（非 P0）不是“失败”，但也不能宣称成功：停下让用户看报告。
        var verify = state.Stage(AutoStage.Verify);
        if (verify.Data.TryGetValue("overall", out var overall)
            && overall is "partial" or "fail")
        {
            return AutoRunStatus.NeedsHuman;
        }

        // 自动检查通过但没有运行期语音证据：仍需人工验收，不能当作完整可用。
        if (verify.Data.TryGetValue("runtimeEvidence", out var runtimeEvidence)
            && string.Equals(runtimeEvidence, "none", StringComparison.Ordinal))
        {
            return AutoRunStatus.CompletedWithTodos;
        }

        var humanAcceptance = state.Strategy?.Route == AutoStrategyRoute.AutomaticWithConfirmation;
        return humanAcceptance ? AutoRunStatus.CompletedWithTodos : AutoRunStatus.Completed;
    }

    private static void MergeTodos(AutoRunState state, IEnumerable<AutoTodo> todos)
    {
        foreach (var todo in todos)
        {
            var index = state.Todos.FindIndex(t => string.Equals(t.Id, todo.Id, StringComparison.Ordinal));
            if (index >= 0)
            {
                state.Todos[index] = todo;
            }
            else
            {
                state.Todos.Add(todo);
            }
        }
    }

    private static bool IsMutatingStage(AutoStage stage)
        => stage is AutoStage.Generate or AutoStage.Build
            or AutoStage.Backup or AutoStage.Install or AutoStage.Verify;

    private static CancellationTokenSource CreateAttemptTokenSource(AutoPipelineOptions options, CancellationToken outer)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(outer);
        if (options.StageTimeout is { } timeout && timeout > TimeSpan.Zero)
        {
            linked.CancelAfter(timeout);
        }

        return linked;
    }

    /// <summary>状态里发现 Running 阶段 = 上次进程异常退出。标记为中断并等待人工 resume。</summary>
    public static void Interrupt(AutoRunState state, DateTimeOffset now)
    {
        var running = state.Stages.FirstOrDefault(s => s.Status == AutoStageStatus.Running);
        if (running is not null)
        {
            running.Status = AutoStageStatus.Failed;
            running.Summary = "上次运行在阶段执行中被中断（进程退出/断电）。";
            running.Error = ForgeError.Create(
                "E_INTERRUPTED",
                $"阶段 {running.Stage.DisplayName()} 未正常结束。",
                "运行 forge auto --resume 从中断处继续；已写入的工作区产物会被复用。");
            running.FinishedAt = now;
            state.Todos.Add(AutoTodo.Create(
                "R-00",
                "上次运行被中断",
                $"中断发生在 {running.Stage.DisplayName()}；--resume 会从该阶段继续。",
                AutoTodoCategory.Interrupted,
                blocking: false));
        }

        state.Status = AutoRunStatus.NeedsHuman;
        state.Message = "上次运行被中断，可用 --resume 继续。";
        state.FinishedAt = now;
        state.UpdatedAt = now;
    }

    /// <summary>把非成功阶段重置为 Pending，保留 Succeeded/Skipped，供 --resume 从第一个未完成阶段继续。</summary>
    public static void PrepareForResume(AutoRunState state, DateTimeOffset now)
    {
        // 待办以“哪些阶段已经成功”为准重建：被重置阶段的旧待办（例如上一次的确认门）不能残留，
        // 否则续跑完成后还会因为陈旧阻断项被判 NeedsHuman。
        var interrupted = state.Todos.Where(t => t.Category == AutoTodoCategory.Interrupted).ToList();
        foreach (var record in state.Stages)
        {
            if (record.Status is AutoStageStatus.Succeeded or AutoStageStatus.Skipped)
            {
                continue;
            }

            record.Status = AutoStageStatus.Pending;
            record.Summary = null;
            record.Error = null;
            record.Todos = new List<AutoTodo>();
            record.Artifacts = new List<string>();
            record.Data = new Dictionary<string, string>(StringComparer.Ordinal);
            record.Attempts = 0;
            record.StartedAt = null;
            record.FinishedAt = null;
        }

        state.ResumeCount++;
        state.Status = AutoRunStatus.Running;
        state.FinishedAt = null;
        state.Failure = null;
        state.Diagnosis = null;
        state.Message = null;
        state.UpdatedAt = now;
        state.CurrentStage = null;

        // 只保留已完成阶段的待办 + 中断提示；失败/等待阶段会在续跑时重新产出待办。
        var kept = state.Stages
            .Where(s => s.Status is AutoStageStatus.Succeeded or AutoStageStatus.Skipped)
            .SelectMany(s => s.Todos)
            .Concat(interrupted)
            .GroupBy(t => t.Id, StringComparer.Ordinal)
            .Select(group => group.Last())
            .ToList();
        state.Todos = kept;
    }

    private void Save(AutoRunState state)
    {
        state.UpdatedAt = _clock();
        _store.Save(state);
    }

    private void Emit(AutoEventKind kind, AutoRunState state, AutoStage? stage = null, string? status = null, string? message = null)
    {
        var autoEvent = new AutoEvent
        {
            Sequence = ++_sequence,
            RunId = state.RunId,
            Timestamp = _clock(),
            Kind = kind,
            Stage = stage,
            Status = status,
            Message = message ?? string.Empty,
        };
        state.EventSequence = _sequence;

        try
        {
            _store.Append(autoEvent);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 事件日志失败不应让整条流水线崩溃；状态文件仍是权威。
            _log?.Invoke($"[警告] 事件日志写入失败：{ex.Message}");
        }

        try
        {
            _observer?.Invoke(autoEvent);
        }
        catch (Exception)
        {
            // 观察者（GUI/CLI 输出）异常不能打断流水线。
        }
    }
}

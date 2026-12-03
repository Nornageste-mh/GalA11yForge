using GalA11yForge.Core.Auto;
using GalA11yForge.Core.Results;

namespace GalA11yForge.Core.Tests.Auto;

/// <summary>
/// AutoPipelineRunner 状态机测试：成功、失败、重试、跳过、等待人工、取消、dry-run、
/// 断点续跑、中断恢复、安装后回滚。全部用假阶段处理器，不碰真实游戏。
/// </summary>
public sealed class AutoPipelineRunnerTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Run_AllStagesSucceed_CompletesWithExitZero()
    {
        var store = new MemoryStore();
        var handlers = AllHandlers();
        var runner = new AutoPipelineRunner(handlers.Values, store, clock: () => FixedNow);
        var state = NewState();
        var options = new AutoPipelineOptions { GamePath = state.GamePath, WorkspaceRoot = state.WorkspaceRoot };

        var result = await runner.RunAsync(state, options);

        Assert.Equal(AutoRunStatus.Completed, result.State.Status);
        Assert.Equal(0, result.ExitCode);
        Assert.All(AutoStages.Ordered, stage => Assert.Equal(AutoStageStatus.Succeeded, state.Stage(stage).Status));
        Assert.Equal(13, store.Events.Count(e => e.Kind == AutoEventKind.StageStarted));
        Assert.Equal(13, store.Events.Count(e => e.Kind == AutoEventKind.StageFinished));
        Assert.Contains(store.Events, e => e.Kind == AutoEventKind.RunStarted);
        Assert.Contains(store.Events, e => e.Kind == AutoEventKind.RunFinished);
    }

    [Fact]
    public async Task Run_FailedStage_StopsAndAddsDiagnosis()
    {
        var store = new MemoryStore();
        var handlers = AllHandlers();
        handlers[AutoStage.Analyze] = Handler(AutoStage.Analyze, AutoStageResult.Failed(
            ForgeError.Create(ForgeErrorCodes.ArtifactInvalid, "分析产物损坏。", "重新分析。")));
        var runner = new AutoPipelineRunner(handlers.Values, store, clock: () => FixedNow);
        var state = NewState();

        var result = await runner.RunAsync(state, Options(state));

        Assert.Equal(AutoRunStatus.Failed, result.State.Status);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(AutoStageStatus.Failed, state.Stage(AutoStage.Analyze).Status);
        Assert.Equal(AutoStageStatus.Pending, state.Stage(AutoStage.Plan).Status);
        Assert.NotNull(state.Failure);
        Assert.NotNull(state.Diagnosis);
        Assert.Equal(AutoStage.Analyze, state.Diagnosis!.Stage);
    }

    [Fact]
    public async Task Run_WaitingForHuman_StopsWithNeedsHuman()
    {
        var store = new MemoryStore();
        var handlers = AllHandlers();
        handlers[AutoStage.Capability] = Handler(AutoStage.Capability, AutoStageResult.WaitingForHuman(
            "需要人工确认",
            new[] { AutoTodo.Create("C-10", "缺少证据", blocking: true, category: AutoTodoCategory.Capability) }));
        var runner = new AutoPipelineRunner(handlers.Values, store, clock: () => FixedNow);
        var state = NewState();

        var result = await runner.RunAsync(state, Options(state));

        Assert.Equal(AutoRunStatus.NeedsHuman, result.State.Status);
        Assert.Equal(3, result.ExitCode);
        Assert.Contains(state.Todos, t => t.Id == "C-10" && t.Blocking);
        Assert.Equal(AutoStageStatus.Pending, state.Stage(AutoStage.Strategy).Status);
    }

    [Fact]
    public async Task Run_RetryableFailure_RetriesThenSucceeds()
    {
        var store = new MemoryStore();
        var handlers = AllHandlers();
        var attempts = 0;
        handlers[AutoStage.Build] = new FakeStage(AutoStage.Build, (_, _) =>
        {
            attempts++;
            return Task.FromResult(attempts < 3
                ? AutoStageResult.Failed(ForgeError.Create(ForgeErrorCodes.Io, "文件被占用。", null), retryable: true)
                : AutoStageResult.Succeeded("构建成功"));
        });
        var runner = new AutoPipelineRunner(handlers.Values, store, clock: () => FixedNow);
        var state = NewState();

        var result = await runner.RunAsync(state, Options(state, o => o.MaxStageAttempts = 3));

        Assert.Equal(AutoRunStatus.Completed, result.State.Status);
        Assert.Equal(3, state.Stage(AutoStage.Build).Attempts);
        Assert.Contains(store.Events, e => e.Kind == AutoEventKind.StageRetry);
    }

    [Fact]
    public async Task Run_NonRetryableFailure_DoesNotRetry()
    {
        var store = new MemoryStore();
        var calls = 0;
        var handlers = AllHandlers();
        handlers[AutoStage.Generate] = new FakeStage(AutoStage.Generate, (_, _) =>
        {
            calls++;
            return Task.FromResult(AutoStageResult.Failed(
                ForgeError.Create(ForgeErrorCodes.ArtifactInvalid, "生成失败。", null)));
        });
        var runner = new AutoPipelineRunner(handlers.Values, store, clock: () => FixedNow);
        var state = NewState();

        var result = await runner.RunAsync(state, Options(state, o => o.MaxStageAttempts = 3));

        Assert.Equal(AutoRunStatus.Failed, result.State.Status);
        Assert.Equal(1, calls);
        Assert.Equal(1, state.Stage(AutoStage.Generate).Attempts);
    }

    [Fact]
    public async Task Run_SkippedStage_Continues()
    {
        var store = new MemoryStore();
        var handlers = AllHandlers();
        handlers[AutoStage.Build] = Handler(AutoStage.Build, AutoStageResult.Skipped("JS 插件无需构建", "js-plugin-no-build"));
        var runner = new AutoPipelineRunner(handlers.Values, store, clock: () => FixedNow);
        var state = NewState();

        var result = await runner.RunAsync(state, Options(state));

        Assert.Equal(AutoRunStatus.Completed, result.State.Status);
        Assert.Equal(AutoStageStatus.Skipped, state.Stage(AutoStage.Build).Status);
        Assert.Equal(AutoStageStatus.Succeeded, state.Stage(AutoStage.Preflight).Status);
    }

    [Fact]
    public async Task Run_Cancelled_MarksCancelledAndExit130()
    {
        var store = new MemoryStore();
        var runner = new AutoPipelineRunner(AllHandlers().Values, store, clock: () => FixedNow);
        var state = NewState();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await runner.RunAsync(state, Options(state), cancellationToken: cts.Token);

        Assert.Equal(AutoRunStatus.Cancelled, result.State.Status);
        Assert.Equal(130, result.ExitCode);
        Assert.NotEqual(AutoStageStatus.Succeeded, state.Stage(AutoStage.Detect).Status);
    }

    [Fact]
    public async Task Run_DryRun_SkipsAllMutatingStages()
    {
        var store = new MemoryStore();
        var handlers = AllHandlers();
        var generateCalls = 0;
        var installCalls = 0;
        handlers[AutoStage.Generate] = new FakeStage(AutoStage.Generate, (_, _) =>
        {
            generateCalls++;
            return Task.FromResult(AutoStageResult.Succeeded("generated"));
        });
        handlers[AutoStage.Install] = new FakeStage(AutoStage.Install, (_, _) =>
        {
            installCalls++;
            return Task.FromResult(AutoStageResult.Succeeded("installed"));
        });
        var runner = new AutoPipelineRunner(handlers.Values, store, clock: () => FixedNow);
        var state = NewState();
        state.DryRun = true;

        var result = await runner.RunAsync(state, Options(state, o => o.DryRun = true));

        Assert.Equal(AutoRunStatus.DryRunCompleted, result.State.Status);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(0, generateCalls);
        Assert.Equal(0, installCalls);
        foreach (var stage in new[]
                 {
                     AutoStage.Generate, AutoStage.Build, AutoStage.Backup,
                     AutoStage.Install, AutoStage.Verify,
                 })
        {
            Assert.Equal(AutoStageStatus.Skipped, state.Stage(stage).Status);
        }

        // 安装前检查是只读的：dry-run 也要执行，才能提前发现“游戏在跑/旧覆盖层/空间不足”。
        Assert.Equal(AutoStageStatus.Succeeded, state.Stage(AutoStage.Preflight).Status);
        Assert.Equal(AutoStageStatus.Succeeded, state.Stage(AutoStage.Plan).Status);
        Assert.Equal(AutoStageStatus.Succeeded, state.Stage(AutoStage.Report).Status);
    }

    [Fact]
    public async Task Run_Resume_ContinuesFromFirstUnfinishedStage()
    {
        var store = new MemoryStore();
        var calls = new Dictionary<AutoStage, int>();
        var handlerSet = AllHandlers();
        void Wrap(AutoStage stage, Func<AutoStageContext, CancellationToken, Task<AutoStageResult>> behavior)
        {
            handlerSet[stage] = new FakeStage(stage, (ctx, ct) =>
            {
                calls[stage] = calls.GetValueOrDefault(stage) + 1;
                return behavior(ctx, ct);
            });
        }

        foreach (var stage in AutoStages.Ordered)
        {
            Wrap(stage, (_, _) => Task.FromResult(AutoStageResult.Succeeded(stage.DisplayName() + " ok")));
        }

        var failBuild = true;
        Wrap(AutoStage.Build, (_, _) => Task.FromResult(failBuild
            ? AutoStageResult.Failed(ForgeError.Create(ForgeErrorCodes.ArtifactInvalid, "构建失败。", null))
            : AutoStageResult.Succeeded("构建成功")));

        var runner = new AutoPipelineRunner(handlerSet.Values, store, clock: () => FixedNow);
        var state = NewState();
        var first = await runner.RunAsync(state, Options(state));
        Assert.Equal(AutoRunStatus.Failed, first.State.Status);
        Assert.Equal(1, calls[AutoStage.Build]);

        failBuild = false;
        var resumeOptions = Options(state, o => o.Resume = true);
        var second = await runner.RunAsync(state, resumeOptions);

        Assert.Equal(AutoRunStatus.Completed, second.State.Status);
        Assert.Equal(1, state.ResumeCount);
        Assert.Equal(1, calls[AutoStage.Detect]);
        Assert.Equal(1, calls[AutoStage.Analyze]);
        Assert.Equal(2, calls[AutoStage.Build]);
        Assert.Equal(1, calls[AutoStage.Install]);
    }

    [Fact]
    public void Interrupt_ThenPrepareForResume_ResetsInterruptedStage()
    {
        var state = NewState();
        state.Stage(AutoStage.Detect).Status = AutoStageStatus.Succeeded;
        state.Stage(AutoStage.Analyze).Status = AutoStageStatus.Running;
        state.Status = AutoRunStatus.Running;

        AutoPipelineRunner.Interrupt(state, FixedNow);

        Assert.Equal(AutoRunStatus.NeedsHuman, state.Status);
        Assert.Equal(AutoStageStatus.Failed, state.Stage(AutoStage.Analyze).Status);
        Assert.Contains(state.Todos, t => t.Category == AutoTodoCategory.Interrupted);

        AutoPipelineRunner.PrepareForResume(state, FixedNow);

        Assert.Equal(AutoStageStatus.Succeeded, state.Stage(AutoStage.Detect).Status);
        Assert.Equal(AutoStageStatus.Pending, state.Stage(AutoStage.Analyze).Status);
        Assert.Equal(1, state.ResumeCount);
        Assert.Equal(AutoRunStatus.Running, state.Status);
    }

    [Fact]
    public async Task Run_VerifyFailsAfterInstall_RollsBack()
    {
        var store = new MemoryStore();
        var rollbackCalls = 0;
        var handlers = AllHandlers();
        handlers[AutoStage.Verify] = Handler(AutoStage.Verify, AutoStageResult.Failed(
            ForgeError.Create(ForgeErrorCodes.ArtifactInvalid, "验证失败。", null)));
        var rollback = new FakeRollback(() =>
        {
            rollbackCalls++;
            return AutoStageResult.Succeeded("已回滚 3 个文件");
        });
        var runner = new AutoPipelineRunner(handlers.Values, store, rollback, () => FixedNow);
        var state = NewState();

        var result = await runner.RunAsync(state, Options(state));

        Assert.Equal(AutoRunStatus.RolledBack, result.State.Status);
        Assert.Equal(5, result.ExitCode);
        Assert.Equal(1, rollbackCalls);
        Assert.Contains(store.Events, e => e.Kind == AutoEventKind.RollbackFinished);
    }

    [Fact]
    public async Task Run_RollbackFails_RecordsBlockingTodo()
    {
        var store = new MemoryStore();
        var handlers = AllHandlers();
        handlers[AutoStage.Verify] = Handler(AutoStage.Verify, AutoStageResult.Failed(
            ForgeError.Create(ForgeErrorCodes.ArtifactInvalid, "验证失败。", null)));
        var rollback = new FakeRollback(() => AutoStageResult.Failed(
            ForgeError.Create(ForgeErrorCodes.Partial, "回滚不完整。", null)));
        var runner = new AutoPipelineRunner(handlers.Values, store, rollback, () => FixedNow);
        var state = NewState();

        var result = await runner.RunAsync(state, Options(state));

        Assert.Equal(AutoRunStatus.Failed, result.State.Status);
        Assert.Contains(state.Todos, t => t.Id == "R-01" && t.Blocking);
    }

    [Fact]
    public async Task Run_MissingHandler_SkipsWithReason()
    {
        var store = new MemoryStore();
        var handlers = AllHandlers();
        handlers.Remove(AutoStage.Verify);
        var runner = new AutoPipelineRunner(handlers.Values, store, clock: () => FixedNow);
        var state = NewState();

        var result = await runner.RunAsync(state, Options(state));

        Assert.Equal(AutoRunStatus.Completed, result.State.Status);
        Assert.Equal(AutoStageStatus.Skipped, state.Stage(AutoStage.Verify).Status);
        Assert.Equal("no-handler", state.Stage(AutoStage.Verify).Data["reason"]);
    }

    [Fact]
    public void FileStore_SaveLoadArchive_RoundTrips()
    {
        var directory = Path.Combine(Path.GetTempPath(), "forge-auto-tests", Guid.NewGuid().ToString("N"));
        var store = new FileAutoRunStore(directory);
        var state = NewState();
        state.Stage(AutoStage.Detect).Status = AutoStageStatus.Succeeded;
        state.Todos.Add(AutoTodo.Create("T-1", "测试待办"));

        store.Save(state);
        var loaded = store.Load();

        Assert.NotNull(loaded);
        Assert.Equal(state.RunId, loaded!.RunId);
        Assert.Equal(AutoStageStatus.Succeeded, loaded.Stage(AutoStage.Detect).Status);
        Assert.Contains(loaded.Todos, t => t.Id == "T-1");

        store.Archive(state);
        Assert.True(File.Exists(Path.Combine(directory, "runs", state.RunId, "state.json")));

        File.WriteAllText(store.StatePath, "{not-json");
        Assert.Null(store.Load());
        Assert.NotNull(store.LastLoadWarning);
    }

    [Fact]
    public async Task Run_ReportFails_DoesNotRollbackInstalledPatch()
    {
        var store = new MemoryStore();
        var rollbackCalls = 0;
        var handlers = AllHandlers();
        handlers[AutoStage.Report] = Handler(AutoStage.Report, AutoStageResult.Failed(
            ForgeError.Create(ForgeErrorCodes.Io, "报告目录只读。", null)));
        var runner = new AutoPipelineRunner(
            handlers.Values,
            store,
            new FakeRollback(() =>
            {
                rollbackCalls++;
                return AutoStageResult.Succeeded("rolled");
            }),
            () => FixedNow);
        var state = NewState();

        var result = await runner.RunAsync(state, Options(state));

        Assert.Equal(AutoRunStatus.Failed, result.State.Status);
        Assert.Equal(0, rollbackCalls);
        Assert.Equal(AutoStageStatus.Succeeded, state.Stage(AutoStage.Install).Status);
        Assert.Equal(AutoStageStatus.Failed, state.Stage(AutoStage.Report).Status);
    }

    [Fact]
    public async Task Run_ResumeAfterRollback_ResetsInstallStageSoItReinstalls()
    {
        var store = new MemoryStore();
        var handlers = AllHandlers();
        handlers[AutoStage.Verify] = Handler(AutoStage.Verify, AutoStageResult.Failed(
            ForgeError.Create(ForgeErrorCodes.ArtifactInvalid, "验证失败。", null)));
        var rollback = new FakeRollback(() => AutoStageResult.Succeeded("已回滚"));
        var runner = new AutoPipelineRunner(handlers.Values, store, rollback, () => FixedNow);
        var state = NewState();

        var result = await runner.RunAsync(state, Options(state));

        Assert.Equal(AutoRunStatus.RolledBack, result.State.Status);
        Assert.Equal(AutoStageStatus.Pending, state.Stage(AutoStage.Install).Status);
        Assert.Null(state.InstallTransactionId);
    }

    [Fact]
    public async Task Run_Resume_KeepsEventSequenceMonotonic()
    {
        var store = new MemoryStore();
        var handlers = AllHandlers();
        var failBuild = true;
        handlers[AutoStage.Build] = new FakeStage(AutoStage.Build, (_, _) => Task.FromResult(failBuild
            ? AutoStageResult.Failed(ForgeError.Create(ForgeErrorCodes.ArtifactInvalid, "构建失败。", null))
            : AutoStageResult.Succeeded("构建成功")));
        var runner = new AutoPipelineRunner(handlers.Values, store, clock: () => FixedNow);
        var state = NewState();
        await runner.RunAsync(state, Options(state));
        var firstMax = store.Events.Max(e => e.Sequence);

        failBuild = false;
        await runner.RunAsync(state, Options(state, o => o.Resume = true));

        var resumedEvents = store.Events.Where(e => e.Sequence > firstMax).ToList();
        Assert.NotEmpty(resumedEvents);
        Assert.Equal(resumedEvents.Max(e => e.Sequence), state.EventSequence);
        Assert.Equal(1, store.Events.Count(e => e.Kind == AutoEventKind.RunResumed));
    }

    [Fact]
    public void FileStore_RunLock_IsExclusivePerStore()
    {
        var directory = Path.Combine(Path.GetTempPath(), "forge-auto-lock", Guid.NewGuid().ToString("N"));
        using var first = new FileAutoRunStore(directory);
        using var second = new FileAutoRunStore(directory);

        Assert.True(first.TryAcquireRunLock().Ok);
        var blocked = second.TryAcquireRunLock();
        Assert.False(blocked.Ok);
        Assert.Equal("E_IO", blocked.Error!.Code);

        first.Dispose();
        Assert.True(second.TryAcquireRunLock().Ok);
    }

    private static AutoRunState NewState()
        => AutoRunState.Create(
            "run-test-1",
            @"D:\fixtures\fake-game",
            "fake-game",
            @"D:\workspace",
            dryRun: false,
            FixedNow,
            new AutoPipelineOptions { GamePath = @"D:\fixtures\fake-game", WorkspaceRoot = @"D:\workspace" });

    private static AutoPipelineOptions Options(AutoRunState state, Action<AutoPipelineOptions>? tweak = null)
    {
        var options = new AutoPipelineOptions
        {
            GamePath = state.GamePath,
            WorkspaceRoot = state.WorkspaceRoot,
            MaxStageAttempts = 2,
        };
        tweak?.Invoke(options);
        return options;
    }

    private static FakeStage Handler(AutoStage stage, AutoStageResult result)
        => new(stage, (_, _) => Task.FromResult(Clone(result)));

    private static Dictionary<AutoStage, FakeStage> AllHandlers()
        => AutoStages.Ordered.ToDictionary(
            stage => stage,
            stage => new FakeStage(stage, (_, _) => Task.FromResult(AutoStageResult.Succeeded(stage.DisplayName() + " 成功"))));

    private static AutoStageResult Clone(AutoStageResult result) => new()
    {
        Status = result.Status,
        Summary = result.Summary,
        Error = result.Error,
        Retryable = result.Retryable,
        Todos = new List<AutoTodo>(result.Todos),
        Artifacts = new List<string>(result.Artifacts),
        Data = new Dictionary<string, string>(result.Data),
    };

    private sealed class FakeStage : IAutoStageHandler
    {
        private readonly Func<AutoStageContext, CancellationToken, Task<AutoStageResult>> _run;

        public FakeStage(AutoStage stage, Func<AutoStageContext, CancellationToken, Task<AutoStageResult>> run)
        {
            Stage = stage;
            _run = run;
        }

        public AutoStage Stage { get; }

        public Task<AutoStageResult> ExecuteAsync(AutoStageContext context, CancellationToken cancellationToken)
            => _run(context, cancellationToken);
    }

    private sealed class FakeRollback : IAutoRollbackHandler
    {
        private readonly Func<AutoStageResult> _run;

        public FakeRollback(Func<AutoStageResult> run) => _run = run;

        public Task<AutoStageResult> RollbackAsync(AutoStageContext context, CancellationToken cancellationToken)
            => Task.FromResult(_run());
    }

    private sealed class MemoryStore : IAutoRunStore
    {
        public AutoRunState? Saved { get; private set; }

        public List<AutoEvent> Events { get; } = new();

        public string DirectoryPath => "memory";

        public string StatePath => "memory/state.json";

        public string EventsPath => "memory/events.jsonl";

        public AutoRunState? Load() => Saved;

        public void Save(AutoRunState state) => Saved = state;

        public void Append(AutoEvent autoEvent) => Events.Add(autoEvent);

        public void Archive(AutoRunState state)
        {
        }
    }
}

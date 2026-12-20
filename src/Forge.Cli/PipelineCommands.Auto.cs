using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using GalA11yForge.Analyzers.Ghidra;
using GalA11yForge.Build;
using GalA11yForge.Core;
using GalA11yForge.Core.Auto;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Tools;
using GalA11yForge.Core.Transactions;
using GalA11yForge.Core.Workspaces;
using GalA11yForge.Detection.RpgMaker;
using GalA11yForge.Detection.Tyrano;
using GalA11yForge.Verify;
using GalA11yForge.Verify.Models;
using GalA11yForge.Verify.Reporting;
using Microsoft.Win32;

namespace GalA11yForge.Cli;

/// <summary>
/// 一键流水线（forge auto）：进程内复用已有的检测/分析/规划/生成/构建/部署/验证实现，
/// 额外提供统一状态、阶段调度、能力评估、策略选择、依赖解析、安装事务、诊断、恢复与报告。
///
/// <para>它不是“把七条命令按顺序 spawn 一遍”：</para>
/// <list type="bullet">
/// <item>一次 Resolve、一次 Analyze、一次 Plan；后续阶段复用内存/落盘产物，不重复扫描。</item>
/// <item>策略与依赖在生成前决定；无法自动处理时停在 WaitingForHuman 并给出人工路径。</item>
/// <item>状态每阶段落盘，进程被杀后可 --resume；安装后失败会按账本回滚。</item>
/// </list>
/// </summary>
internal static partial class PipelineCommands
{
    public static async Task<int> RunAutoAsync(
        CliOptions options,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var humanOut = options.Json ? stderr : stdout;
        AutoRunState? state = null;
        var message = string.Empty;
        try
        {
            var exit = await RunAutoCoreAsync(options, humanOut, stderr, cancellationToken, s =>
            {
                state = s;
                message = s.Message ?? message;
            }).ConfigureAwait(false);
            if (!options.Json)
            {
                return exit;
            }

            var status = state?.Status ?? AutoRunStatus.Failed;
            var ok = status is AutoRunStatus.Completed or AutoRunStatus.DryRunCompleted or AutoRunStatus.CompletedWithTodos;
            var payload = new CliResponse
            {
                Ok = ok,
                Command = "auto",
                Code = ok
                    ? null
                    : status == AutoRunStatus.NeedsHuman
                        ? ForgeErrorCodes.DependencyMissing
                        : status == AutoRunStatus.RolledBack
                            ? ForgeErrorCodes.Partial
                            : state?.Failure?.Code,
                Message = message,
                Suggestion = state?.Failure?.Suggestion,
                Data = BuildAutoEnvelopeData(state),
            };
            await stdout.WriteLineAsync(JsonSerializer.Serialize(payload, ForgeJson.Compact)).ConfigureAwait(false);
            return exit;
        }
        catch (CliFailure failure)
        {
            return await WriteFailureAsync(failure.Error, "auto", stdout, stderr, options.Json).ConfigureAwait(false);
        }
    }

    /// <summary>安装/回滚入口的公共前置：如果上次安装被中断，先用 WAL 事务恢复，绝不叠加写入。</summary>
    private static bool TryRecoverOpenInstallTransactions(Resolved resolved, TextWriter stdout, TextWriter stderr)
    {
        var open = InstallTransaction.FindOpenForGame(resolved.Workspace, resolved.GameDirectory);
        if (open.Count == 0)
        {
            return true;
        }

        var recovered = InstallTransactionRecovery.RecoverForGame(resolved.Workspace, resolved.GameDirectory);
        if (!recovered.Ok || recovered.Value is null)
        {
            stderr.WriteLine($"[错误] 上次未完成安装事务恢复失败：{recovered.Error?.Message}");
            return false;
        }

        foreach (var report in recovered.Value)
        {
            stdout.WriteLine(
                $"[恢复] 检测到上次未完成安装事务 {report.TransactionId}：还原 {report.RestoredCount}、"
                + $"删除 {report.DeletedCount}、冲突 {report.ConflictCount}。");
        }

        return !recovered.Value.Any(report => report.ConflictCount > 0);
    }

    private static async Task<int> RunAutoCoreAsync(
        CliOptions options,
        TextWriter humanOut,
        TextWriter stderr,
        CancellationToken cancellationToken,
        Action<AutoRunState> onFinished)
    {
        if (string.IsNullOrWhiteSpace(options.GamePath))
        {
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                "auto 需要 --game <游戏目录>。",
                "例如：forge auto --game \"D:\\Games\\某游戏\"。"));
        }

        // Resolve 负责：目录存在性、工作区/游戏安全边界、profile、引擎检测、适配器查找。
        // auto 在没有适配器时也必须继续，让能力评估如实报告“不能自动处理”。
        var resolved = Resolve(options);
        var workspace = resolved.Workspace;
        var autoDirectory = Path.Combine(workspace.GameRoot(resolved.Slug), "auto");
        using var store = new FileAutoRunStore(autoDirectory);
        var runLock = store.TryAcquireRunLock();
        if (!runLock.Ok)
        {
            throw new CliFailure(runLock.Error!);
        }

        var now = DateTimeOffset.UtcNow;

        var pipelineOptions = BuildAutoOptions(options, resolved);
        AutoRunState state;
        if (options.Resume)
        {
            var loaded = store.Load();
            if (loaded is null)
            {
                throw new CliFailure(ForgeError.Create(
                    ForgeErrorCodes.ArgumentInvalid,
                    $"没有可恢复的一键运行：{store.StatePath}",
                    "先运行一次 forge auto --game <游戏目录>；或用新的运行而不是 --resume。"));
            }

            // 恢复必须仍是同一游戏、同一模式：跨游戏 resume 会拿旧账本回滚错游戏；
            // dry-run 与真实运行混用会把“跳过的写盘阶段”当成已完成。
            var sameGame = string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(loaded.GamePath)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(resolved.GameDirectory)),
                StringComparison.OrdinalIgnoreCase);
            if (!sameGame)
            {
                throw new CliFailure(ForgeError.Create(
                    ForgeErrorCodes.ArgumentInvalid,
                    $"续跑的游戏与上次不一致：上次 {loaded.GamePath}，本次 {resolved.GameDirectory}。",
                    "用与上次相同的 --game 续跑；或不用 --resume 开始新运行。"));
            }

            if (loaded.DryRun != options.DryRun)
            {
                throw new CliFailure(ForgeError.Create(
                    ForgeErrorCodes.ArgumentInvalid,
                    $"续跑模式与上次不一致：上次{(loaded.DryRun ? "是" : "不是")} dry-run，本次{(options.DryRun ? "是" : "不是")}。",
                    "用与上次相同的 --dry-run 设置续跑；或不用 --resume 开始新的完整运行。"));
            }

            state = loaded;
            if (state.Status == AutoRunStatus.Running)
            {
                AutoPipelineRunner.Interrupt(state, now);
                store.Save(state);
                await humanOut.WriteLineAsync(
                    "[恢复] 上次运行在阶段执行中被中断；将从该阶段继续（已写入的工作区产物会复用）。").ConfigureAwait(false);
            }

            await humanOut.WriteLineAsync(
                $"[恢复] run={state.RunId}，上次状态={AutoReportWriter.StatusText(state.Status)}；从第一个未完成阶段继续。").ConfigureAwait(false);
        }
        else
        {
            var previous = store.Load();
            if (previous is not null)
            {
                store.Archive(previous);
                RotateEvents(store, previous.RunId);
            }

            var runId = options.DryRun
                ? $"auto-dry-{now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}"
                : $"auto-{now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
            state = AutoRunState.Create(runId, resolved.GameDirectory, resolved.Slug, workspace.RootPath, options.DryRun, now, pipelineOptions);
            store.Save(state);
        }

        state.EventSequence = Math.Max(state.EventSequence, 0);
        pipelineOptions.Resume = options.Resume;
        var host = new AutoPipelineHost(resolved, options, pipelineOptions, store, state, humanOut, stderr);
        var stageOrder = AutoStages.Ordered;
        var runner = new AutoPipelineRunner(
            host.Handlers,
            store,
            host,
            observer: ev =>
            {
                if (ev.Stage is not { } stage)
                {
                    return;
                }

                if (ev.Kind is not (AutoEventKind.StageStarted or AutoEventKind.StageFinished))
                {
                    return;
                }

                var index = -1;
                for (var i = 0; i < stageOrder.Count; i++)
                {
                    if (stageOrder[i] == stage)
                    {
                        index = i + 1;
                        break;
                    }
                }

                if (index <= 0)
                {
                    return;
                }

                var phase = ev.Kind == AutoEventKind.StageStarted
                    ? "running"
                    : (ev.Status ?? "done").ToLowerInvariant();
                var text = (ev.Message ?? stage.DisplayName()).Replace('\r', ' ').Replace('\n', ' ').Trim();
                stderr.WriteLine($"[forge:stage {index}/{stageOrder.Count} {stage.ToString().ToLowerInvariant()} {phase}] {stage.DisplayName()}：{text}");
            },
            log: line =>
            {
                if (!options.Json)
                {
                    stderr.WriteLine("  " + line);
                }
            });
        var result = await runner.RunAsync(state, pipelineOptions, host.Bag, cancellationToken).ConfigureAwait(false);

        // 无论成功失败都尝试落一份报告：失败现场也要可追溯。
        try
        {
            await host.WriteReportAsync(cancellationToken).ConfigureAwait(false);
            store.Save(state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await stderr.WriteLineAsync($"[警告] 一键报告写入失败：{ex.Message}").ConfigureAwait(false);
        }

        onFinished(state);
        if (!options.Json)
        {
            await humanOut.WriteLineAsync(string.Empty).ConfigureAwait(false);
            await humanOut.WriteLineAsync(AutoReportWriter.StatusText(state.Status) + "：" + (result.Message ?? string.Empty)).ConfigureAwait(false);
            if (state.ReportMarkdownPath is not null)
            {
                await humanOut.WriteLineAsync($"  报告：{state.ReportMarkdownPath}").ConfigureAwait(false);
            }

            if (state.Todos.Count > 0)
            {
                var blocking = state.Todos.Count(t => t.Blocking);
                await humanOut.WriteLineAsync($"  人工待办：{state.Todos.Count} 条（阻断 {blocking} 条）。").ConfigureAwait(false);
                foreach (var todo in state.Todos.OrderByDescending(t => t.Blocking).ThenBy(t => t.Id, StringComparer.Ordinal).Take(8))
                {
                    await humanOut.WriteLineAsync($"    [{(todo.Blocking ? "阻断" : "提示")}] {todo.Id} {todo.Title}").ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(todo.SuggestedCommand))
                    {
                        await humanOut.WriteLineAsync($"           {todo.SuggestedCommand}").ConfigureAwait(false);
                    }
                }
            }

            if (state.Status is AutoRunStatus.NeedsHuman or AutoRunStatus.Failed or AutoRunStatus.Cancelled)
            {
                // 确认门仍是阻断项时，续跑必须显式带 --yes，否则会原地再停一次。
                var needsYes = state.Todos.Any(t => t.Blocking && t.Id == "PF-01");
                await humanOut.WriteLineAsync(
                    $"  继续：forge auto --game \"{state.GamePath}\" --resume{(needsYes ? " --yes" : string.Empty)}").ConfigureAwait(false);
            }
        }

        return result.ExitCode;
    }

    private static void RotateEvents(FileAutoRunStore store, string previousRunId)
    {
        try
        {
            if (!File.Exists(store.EventsPath))
            {
                return;
            }

            // runId 来自旧状态文件，必须消毒后再拼路径，避免恶意/损坏 runId 造成目录逃逸。
            var safeRunId = new string(previousRunId
                .Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '-')
                .ToArray()).Trim('-', '.');
            if (safeRunId.Length == 0)
            {
                safeRunId = "previous-run";
            }

            var directory = Path.Combine(store.DirectoryPath, "runs", safeRunId[..Math.Min(64, safeRunId.Length)]);
            Directory.CreateDirectory(directory);
            File.Move(store.EventsPath, Path.Combine(directory, "events.jsonl"), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 事件归档失败不影响新运行；新事件继续追加。
        }
    }

    private static AutoPipelineOptions BuildAutoOptions(CliOptions options, Resolved resolved)
        => new()
        {
            GamePath = resolved.GameDirectory,
            WorkspaceRoot = resolved.WorkspaceRoot,
            DryRun = options.DryRun,
            Force = options.Force,
            Yes = options.Yes,
            ConfirmBeforeInstall = options.Confirm,
            LaunchGame = options.Launch,
            RollbackOnFailure = !options.NoRollback,
            MaxStageAttempts = 2,
            AllowNetwork = options.Yes,
            SpeechLogPath = options.SpeechLogPath,
            SpeechRuntimePath = options.SpeechRuntimePath,
            BepInExPath = options.BepInExPath,
            Advanced = options.Advanced,
            OptionOverrides = new Dictionary<string, string>(options.OptionOverrides, StringComparer.OrdinalIgnoreCase),
        };

    private static Dictionary<string, object?> BuildAutoEnvelopeData(AutoRunState? state)
    {
        if (state is null)
        {
            return new Dictionary<string, object?>();
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["runId"] = state.RunId,
            ["status"] = state.Status,
            ["slug"] = state.GameSlug,
            ["dryRun"] = state.DryRun,
            ["resumeCount"] = state.ResumeCount,
            ["game"] = state.GamePath,
            ["workspace"] = state.WorkspaceRoot,
            ["stages"] = state.Stages.Select(s => new
            {
                stage = s.Stage,
                status = s.Status,
                attempts = s.Attempts,
                summary = s.Summary,
            }).ToList(),
            ["strategy"] = state.Strategy,
            ["capability"] = state.Capability,
            ["dependencies"] = state.Dependencies,
            ["todos"] = state.Todos,
            ["failure"] = state.Failure,
            ["diagnosis"] = state.Diagnosis,
            ["installTransactionId"] = state.InstallTransactionId,
            ["reportJsonPath"] = state.ReportJsonPath,
            ["reportMarkdownPath"] = state.ReportMarkdownPath,
        };
    }

    /// <summary>
    /// 一次运行内共享的强类型产物与阶段实现。阶段处理器只做“调用现有实现 + 状态/产物记录”，
    /// 不重复实现生成器/部署器/验证器。
    /// </summary>
    private sealed class AutoPipelineHost : IAutoRollbackHandler
    {
        private readonly Resolved _resolved;
        private readonly CliOptions _cli;
        private readonly CliOptions _inner; // Json=false、Command=Auto 的内部选项，防止子阶段输出 JSON 信封
        private readonly AutoPipelineOptions _options;
        private readonly FileAutoRunStore _store;
        private readonly AutoRunState _state;
        private readonly TextWriter _stdout;
        private readonly TextWriter _stderr;

        public AutoPipelineHost(
            Resolved resolved,
            CliOptions cli,
            AutoPipelineOptions options,
            FileAutoRunStore store,
            AutoRunState state,
            TextWriter stdout,
            TextWriter stderr)
        {
            _resolved = resolved;
            _cli = cli;
            _inner = CloneOptions(cli, json: false);
            _options = options;
            _store = store;
            _state = state;
            _stdout = stdout;
            _stderr = stderr;
            Handlers = new IAutoStageHandler[]
            {
                new DelegateStage(AutoStage.Detect, DetectAsync),
                new DelegateStage(AutoStage.Analyze, AnalyzeStageAsync),
                new DelegateStage(AutoStage.Capability, CapabilityAsync),
                new DelegateStage(AutoStage.Strategy, StrategyAsync),
                new DelegateStage(AutoStage.Dependencies, DependenciesAsync),
                new DelegateStage(AutoStage.Plan, PlanStageAsync),
                new DelegateStage(AutoStage.Generate, GenerateAsync),
                new DelegateStage(AutoStage.Build, BuildAsync),
                new DelegateStage(AutoStage.Preflight, PreflightAsync),
                new DelegateStage(AutoStage.Backup, BackupAsync),
                new DelegateStage(AutoStage.Install, InstallAsync),
                new DelegateStage(AutoStage.Verify, VerifyAsync),
                new DelegateStage(AutoStage.Report, ReportAsync),
            };
        }

        public IReadOnlyList<IAutoStageHandler> Handlers { get; }

        public Dictionary<string, object?> Bag { get; } = new(StringComparer.Ordinal);

        private AnalysisReport? Analysis { get => Get<AnalysisReport>("analysis"); set => Bag["analysis"] = value; }

        private PatchPlan? Plan { get => Get<PatchPlan>("plan"); set => Bag["plan"] = value; }

        private GenerationResult? Generation { get => Get<GenerationResult>("generation"); set => Bag["generation"] = value; }

        private BuildResult? Build { get => Get<BuildResult>("build"); set => Bag["build"] = value; }

        private DeployResult? Deployment { get => Get<DeployResult>("deploy"); set => Bag["deploy"] = value; }

        private CapabilityProfile? Capability { get => Get<CapabilityProfile>("capability"); set => Bag["capability"] = value; }

        private StrategySelection? Selection { get => Get<StrategySelection>("selection"); set => Bag["selection"] = value; }

        private DependencyResolutionReport? Dependencies { get => Get<DependencyResolutionReport>("dependencies"); set => Bag["dependencies"] = value; }

        private bool AlreadyInstalled { get; set; }

        private T? Get<T>(string key) where T : class
            => Bag.TryGetValue(key, out var value) ? value as T : null;

        // ---------- 阶段实现 ----------

        private Task<AutoStageResult> DetectAsync(AutoStageContext context, CancellationToken cancellationToken)
            => GuardAsync(async () =>
            {
                var detection = _resolved.Detection;
                WriteStage(_resolved, PipelineStage.Detect, "detect.json", detection, _options.DryRun);
                var path = Path.Combine(_resolved.Workspace.StageDirectory(_resolved.Slug, PipelineStage.Detect), "detect.json");
                var hasAdapter = HasUsableAdapter(_resolved.Adapter);
                var summary = detection.Family == "unknown"
                    ? $"未识别出已知引擎（置信度 {detection.Confidence:P0}）；后续只能走人工路径。"
                    : $"识别为 {detection.Family} {detection.Version ?? "（版本未识别）"}（{DescribeBitness(detection.Bitness)}，置信度 {detection.Confidence:P0}）";
                var results = AutoStageResult.Succeeded(summary, new[] { path });
                results.Data["engine"] = detection.Family;
                results.Data["engineVersion"] = detection.Version ?? string.Empty;
                results.Data["bitness"] = detection.Bitness.ToString(CultureInfo.InvariantCulture);
                results.Data["confidence"] = detection.Confidence.ToString("F3", CultureInfo.InvariantCulture);
                results.Data["adapter"] = hasAdapter ? _resolved.Adapter.Name : "none";
                if (!hasAdapter)
                {
                    results.Todos.Add(AutoTodo.Create(
                        "D-10",
                        "该引擎没有内置适配器",
                        "一键流水线不会猜测性注入；能力评估会给出人工处理路径。",
                        AutoTodoCategory.Capability,
                        blocking: false));
                }

                await Task.CompletedTask.ConfigureAwait(false);
                return results;
            });

        private Task<AutoStageResult> AnalyzeStageAsync(AutoStageContext context, CancellationToken cancellationToken)
            => GuardAsync(async () =>
            {
                if (_resolved.Adapter.Analyzer is null)
                {
                    Analysis = BuildAdapterlessAnalysis(_resolved);
                    WriteStage(_resolved, PipelineStage.Analyze, "analysis.json", Analysis, _options.DryRun);
                    return AutoStageResult.Skipped(
                        "引擎没有内置分析适配器：只记录“无法分析”，交给能力评估给人工路径。",
                        "no-analyzer");
                }

                var (analysis, ghidra) = await AnalyzeWithOptionalGhidraAsync(_resolved, _inner, cancellationToken).ConfigureAwait(false);
                Analysis = analysis;
                var artifact = Path.Combine(_resolved.Workspace.StageDirectory(_resolved.Slug, PipelineStage.Analyze), "analysis.json");
                var result = AutoStageResult.Succeeded(
                    $"分析完成：{analysis.Candidates.Count} 个文本候选（高 {analysis.Candidates.Count(c => c.Score >= 70)} 条），未验证 {analysis.Unverified.Count} 条。",
                    new[] { artifact });
                result.Data["candidates"] = analysis.Candidates.Count.ToString(CultureInfo.InvariantCulture);
                result.Data["highScore"] = analysis.Candidates.Count(c => c.Score >= 70).ToString(CultureInfo.InvariantCulture);
                result.Data["coverage"] = analysis.Coverage.Covered.Count.ToString(CultureInfo.InvariantCulture);
                result.Data["notCovered"] = analysis.Coverage.NotCovered.Count.ToString(CultureInfo.InvariantCulture);
                if (ghidra is { HardFailure: true })
                {
                    result.Todos.Add(AutoTodo.Create(
                        "A-01",
                        "Ghidra 高级分析未完成（适配器结果仍有效）",
                        ghidra.ErrorMessage,
                        AutoTodoCategory.Capability,
                        blocking: false));
                    result.Data["ghidra"] = "failed";
                }

                return result;
            });

        private Task<AutoStageResult> CapabilityAsync(AutoStageContext context, CancellationToken cancellationToken)
            => GuardAsync(async () =>
            {
                Analysis ??= TryReadStage<AnalysisReport>(_resolved, PipelineStage.Analyze, "analysis.json")
                    ?? BuildAdapterlessAnalysis(_resolved);
                var adapterFact = ToAdapterFact(_resolved.Adapter);
                var voice = ProbeVoiceBackends();
                var loaderProbe = LoaderCompatProbe.Probe(_resolved.GameDirectory);
                var loader = loaderProbe.Verdict switch
                {
                    LoaderCompatProbe.VerdictSupported => LoaderCompatibility.Supported,
                    LoaderCompatProbe.VerdictDegraded => LoaderCompatibility.Degraded,
                    LoaderCompatProbe.VerdictUnsupported => LoaderCompatibility.Unsupported,
                    _ => LoaderCompatibility.Unknown,
                };
                var ghidra = ProbeGhidraLocation();
                var profile = CapabilityAnalyzer.Analyze(new CapabilityInput
                {
                    Detection = _resolved.Detection,
                    Analysis = Analysis,
                    Adapter = adapterFact,
                    Voice = voice,
                    Loader = loader,
                    HasRootExecutable = FindGameExecutable(_resolved.GameDirectory) is not null,
                    GhidraAvailable = ghidra.Available,
                });
                Capability = profile;
                _state.Capability = profile;
                var path = WriteAutoArtifact("capability.json", profile);

                var summary =
                    $"文本捕获 {StrategySelector.LevelText(profile.TextCapture)}，选项 {StrategySelector.LevelText(profile.ChoiceCapture)}，"
                    + $"键盘 {StrategySelector.LevelText(profile.KeyboardControl)}，语音 {StrategySelector.LevelText(profile.VoiceOutput)}；"
                    + $"就绪度 {profile.ReadinessScore}/100（仅供排序）。";
                var result = AutoStageResult.Succeeded(summary, new[] { path });
                result.Todos.AddRange(profile.Todos);
                result.Data["textCapture"] = profile.TextCapture.ToString().ToLowerInvariant();
                result.Data["dialogueCandidates"] = profile.DialogueCandidateCount.ToString(CultureInfo.InvariantCulture);
                result.Data["readiness"] = profile.ReadinessScore.ToString(CultureInfo.InvariantCulture);
                result.Data["loader"] = loader.ToString().ToLowerInvariant();
                result.Data["ghidra"] = ghidra.Available ? "available" : "missing";
                await Task.CompletedTask.ConfigureAwait(false);
                return result;
            });

        private Task<AutoStageResult> StrategyAsync(AutoStageContext context, CancellationToken cancellationToken)
            => GuardAsync(async () =>
            {
                Capability ??= _state.Capability;
                if (Capability is null)
                {
                    return AutoStageResult.Failed(ForgeError.Create(
                        ForgeErrorCodes.Internal,
                        "策略选择前没有能力评估结果。",
                        "这是流水线缺陷，请提交日志。"));
                }

                var ghidra = ProbeGhidraLocation();
                var selection = StrategySelector.Select(new StrategySelectionInput
                {
                    Capability = Capability,
                    Adapter = ToAdapterFact(_resolved.Adapter),
                    GhidraAvailable = ghidra.Available,
                    HasRootExecutable = FindGameExecutable(_resolved.GameDirectory) is not null,
                });
                Selection = selection;
                _state.Strategy = selection.Selected;
                var path = WriteAutoArtifact("strategy.json", selection);
                if (selection.Selected is null)
                {
                    return AutoStageResult.Failed(ForgeError.Create(
                        ForgeErrorCodes.Internal,
                        "策略选择没有产出任何方案。",
                        "这是工具缺陷，请提交日志。"));
                }

                _state.Strategy = selection.Selected;
                var summary =
                    $"选择 {selection.Selected.Name}（{StrategySelector.RouteText(selection.Selected.Route)}；"
                    + $"总分 {selection.Selected.Total} = 兼容 {selection.Selected.Compatibility} / 可靠 {selection.Selected.Reliability} / 安全 {selection.Selected.Safety}）";
                switch (selection.Selected.Route)
                {
                    case AutoStrategyRoute.Unsupported:
                        return AutoStageResult.Failed(
                            ForgeError.Create(
                                ForgeErrorCodes.EngineUnsupported,
                                "该游戏当前无法自动处理：" + selection.Rationale,
                                "查看 auto 报告的能力评估与人工处理路径；不要绕过 DRM/反作弊。"),
                            todos: selection.Todos);
                    case AutoStrategyRoute.HumanRequired:
                        return AutoStageResult.WaitingForHuman(summary + "；需要人工处理后继续。", selection.Todos);
                    default:
                        var result = AutoStageResult.Succeeded(summary, new[] { path });
                        result.Todos.AddRange(selection.Todos);
                        result.Data["route"] = selection.Selected.Route.ToString().ToLowerInvariant();
                        result.Data["injection"] = CapabilityAnalyzer.InjectionWire(selection.Selected.Injection);
                        result.Data["total"] = selection.Selected.Total.ToString(CultureInfo.InvariantCulture);
                        await Task.CompletedTask.ConfigureAwait(false);
                        return result;
                }
            });

        private Task<AutoStageResult> DependenciesAsync(AutoStageContext context, CancellationToken cancellationToken)
            => GuardAsync(async () =>
            {
                // 断点续跑时 Bag 是空的：从 state 里回落上次的能力/策略结论，否则必报 E_INTERNAL 永久卡死。
                Capability ??= _state.Capability;
                if (_state.Strategy is null || Capability is null)
                {
                    return AutoStageResult.Failed(ForgeError.Create(
                        ForgeErrorCodes.Internal,
                        "依赖解析缺少策略或能力结果（state 里也没有可恢复的结论）。",
                        "这是流水线缺陷，请提交日志。"));
                }

                var requirements = DependencyResolver.RequirementsFor(_state.Strategy, Capability);
                var probes = ProbeDependencies();
                // 默认不允许自动联网、也不假设“可自动补齐”：缺失就必须由用户补，除非后续显式实现下载。
                var report = DependencyResolver.Resolve(requirements, probes, allowAutoInstall: false, allowNetwork: false);
                Dependencies = report;
                _state.Dependencies = report;
                var path = WriteAutoArtifact("dependencies.json", report);
                var present = report.Items.Count(i => i.Status == DependencyStatus.Present);
                var summary = $"依赖 {present}/{report.Items.Count} 就绪"
                    + (report.Ready ? "（必需依赖齐备）" : $"；缺失 {report.BlockingMissing.Count} 项必需依赖。");
                if (!report.Ready)
                {
                    var waiting = AutoStageResult.WaitingForHuman(summary, report.Todos);
                    waiting.Artifacts.Add(path);
                    waiting.Data["missing"] = string.Join(",", report.BlockingMissing);
                    return waiting;
                }

                var result = AutoStageResult.Succeeded(summary, new[] { path });
                result.Data["present"] = present.ToString(CultureInfo.InvariantCulture);
                result.Todos.AddRange(report.Todos);
                await Task.CompletedTask.ConfigureAwait(false);
                return result;
            });

        private Task<AutoStageResult> PlanStageAsync(AutoStageContext context, CancellationToken cancellationToken)
            => GuardAsync(async () =>
            {
                Analysis ??= TryReadStage<AnalysisReport>(_resolved, PipelineStage.Analyze, "analysis.json")
                    ?? throw new CliFailure(ForgeError.Create(
                        ForgeErrorCodes.ArtifactMissing,
                        "方案阶段找不到分析产物。",
                        "先完成 analyze；或删除工作区对应目录后重跑。"));
                var (plan, _) = await PlanAsync(_resolved, _inner, Analysis, _stdout, cancellationToken).ConfigureAwait(false);
                Plan = plan;
                await WarnIfNoTextHooksAsync(plan, _stderr).ConfigureAwait(false);
                await WarnIfNoDialogueEntryAsync(plan, _stderr).ConfigureAwait(false);

                if (PlanQualityInspector.HasNoDialogueEntryRisk(plan) && !_options.Force)
                {
                    return AutoStageResult.WaitingForHuman(
                        "方案里没有识别出正文入口（台词管线）：现在安装大概率读不到剧情，先不装。",
                        new[]
                        {
                            AutoTodo.Create(
                                "P-106",
                                "计划缺少正文入口",
                                "看 plan 的人工待办 R-106；确认要冒险安装时用 --force 重跑，并在装完后核对 BepInEx\\LogOutput.log 的 [Speech] 行。",
                                AutoTodoCategory.GameSpecific,
                                blocking: true,
                                suggestedCommand: $"forge auto --game \"{_resolved.GameDirectory}\" --force"),
                        });
                }

                var blocking = plan.ManualTodo.Where(t => t.Blocking).ToList();
                var result = AutoStageResult.Succeeded(
                    $"方案完成：route={RouteWire(plan.Route)}，{plan.PatchPoints.Count} 个补丁点，{plan.Artifacts.Count} 个生成物，人工待办 {plan.ManualTodo.Count} 条。",
                    new[]
                    {
                        Path.Combine(_resolved.Workspace.StageDirectory(_resolved.Slug, PipelineStage.Plan), "plan.json"),
                    });
                foreach (var todo in blocking)
                {
                    result.Todos.Add(AutoTodo.Create(
                        "P-" + todo.Id,
                        todo.Title,
                        todo.Detail,
                        AutoTodoCategory.GameSpecific,
                        blocking: false));
                }

                result.Data["patchPoints"] = plan.PatchPoints.Count.ToString(CultureInfo.InvariantCulture);
                result.Data["route"] = RouteWire(plan.Route);
                if (plan.PatchPoints.Count == 0)
                {
                    return AutoStageResult.WaitingForHuman(
                        "方案没有补丁点：自动安装没有意义。",
                        new[]
                        {
                            AutoTodo.Create(
                                "P-01",
                                "方案没有可挂载的补丁点",
                                "按 analyze 简报与人工待办补充证据或 tuning.json addHooks 后重试。",
                                AutoTodoCategory.Capability,
                                blocking: true),
                        });
                }

                return result;
            });

        private Task<AutoStageResult> GenerateAsync(AutoStageContext context, CancellationToken cancellationToken)
            => GuardAsync(async () =>
            {
                Plan ??= TryReadStage<PatchPlan>(_resolved, PipelineStage.Plan, "plan.json")
                    ?? throw new CliFailure(ForgeError.Create(
                        ForgeErrorCodes.ArtifactMissing,
                        "生成阶段找不到方案产物。",
                        "先完成 plan；或删除工作区对应目录后重跑。"));
                var generation = await PrepareGenerationAsync(_resolved, _inner, Plan, _stdout, cancellationToken).ConfigureAwait(false);
                Generation = generation;
                var result = AutoStageResult.Succeeded(
                    $"已生成补丁工程：{generation.ProjectDirectory}（{generation.Artifacts.Count} 个补丁文件）。",
                    new[] { generation.ProjectDirectory });
                result.Data["projectDirectory"] = generation.ProjectDirectory;
                result.Data["artifacts"] = generation.Artifacts.Count.ToString(CultureInfo.InvariantCulture);
                return result;
            });

        private Task<AutoStageResult> BuildAsync(AutoStageContext context, CancellationToken cancellationToken)
            => GuardAsync(async () =>
            {
                Generation ??= TryReadStage<GenerationResult>(_resolved, PipelineStage.Generate, "generation.json")
                    ?? throw new CliFailure(ForgeError.Create(
                        ForgeErrorCodes.ArtifactMissing,
                        "构建阶段找不到生成工程记录 generation.json。",
                        "重新运行 forge auto（不要 --resume），让生成阶段补上。"));
                if (IsRpgMaker(_resolved) || IsTyrano(_resolved) || IsHtmlScriptEngine(_resolved) || IsRenpy(_resolved))
                {
                    var skipped = IsRenpy(_resolved)
                        ? CreateRenpySkippedBuild(Generation)
                        : IsRpgMaker(_resolved)
                            ? CreateRpgMakerSkippedBuild(Generation)
                            : IsHtmlScriptEngine(_resolved)
                                ? CreateHtmlScriptSkippedBuild(_resolved, Generation)
                                : CreateTyranoSkippedBuild(Generation);
                    Build = skipped;
                    WriteStage(_resolved, PipelineStage.Build, "build.json", skipped, _options.DryRun);
                    var reason = IsRenpy(_resolved) ? "renpy-overlay-no-build" : "js-plugin-no-build";
                    var skippedResult = AutoStageResult.Skipped(
                        IsRenpy(_resolved) ? "Ren'Py 覆盖层不需要编译：生成物直接作为部署来源。" : "纯 JS 插件/注入：没有 dotnet 构建步骤。",
                        reason);
                    skippedResult.Data["skipped"] = reason;
                    return skippedResult;
                }

                if (IsUnityIl2Cpp(_resolved))
                {
                    var interop = Il2CppInteropProbe.RequireForBuild(_resolved.GameDirectory);
                    if (!interop.Ok || interop.Value is null)
                    {
                        return AutoStageResult.Failed(interop.Error!);
                    }

                    await _stdout.WriteLineAsync(
                        $"[准备] IL2CPP interop 就绪：{interop.Value.InteropAssemblyCount} 个 DLL。").ConfigureAwait(false);
                }

                var build = await BuildOnceAsync(_resolved, _inner, Generation, cancellationToken).ConfigureAwait(false);
                Build = build;
                WriteStage(_resolved, PipelineStage.Build, "build.json", build, _options.DryRun);
                var result = AutoStageResult.Succeeded(
                    $"构建完成：{build.OutputDirectory}（{build.Artifacts.Count} 个产物）。",
                    new[] { build.OutputDirectory });
                result.Data["artifacts"] = build.Artifacts.Count.ToString(CultureInfo.InvariantCulture);
                result.Data["buildLog"] = build.LogPath ?? string.Empty;
                return result;
            });

        private Task<AutoStageResult> PreflightAsync(AutoStageContext context, CancellationToken cancellationToken)
            => GuardAsync(async () =>
            {
                var todos = new List<AutoTodo>();
                // --confirm 必须跨续跑保持：否则“第一次停住→按提示 --resume”就会绕过确认直接安装。
                var confirmRequired = _options.ConfirmBeforeInstall
                    || (_state.Options.TryGetValue("confirmBeforeInstall", out var persistedConfirm)
                        && string.Equals(persistedConfirm, "true", StringComparison.OrdinalIgnoreCase));
                if (confirmRequired && !_options.Yes)
                {
                    return AutoStageResult.WaitingForHuman(
                        "安装前需要确认：已启用 --confirm。",
                        new[]
                        {
                            AutoTodo.Create(
                                "PF-01",
                                "确认安装到游戏目录",
                                $"即将写入：{_resolved.GameDirectory}。确认后加 --yes 继续。",
                                AutoTodoCategory.Install,
                                blocking: true,
                                suggestedCommand: $"forge auto --game \"{_resolved.GameDirectory}\" --resume --yes"),
                        });
                }

                // 上次安装如果中断，先用 WAL 事务日志恢复/回滚，再判断“是否已安装”，绝不叠加写入。
                var openTransactions = InstallTransaction.FindOpenForGame(_resolved.Workspace, _resolved.GameDirectory);
                if (openTransactions.Count > 0)
                {
                    var recovered = InstallTransactionRecovery.RecoverForGame(_resolved.Workspace, _resolved.GameDirectory);
                    if (!recovered.Ok || recovered.Value is null)
                    {
                        return AutoStageResult.WaitingForHuman(
                            "检测到上次未完成的安装事务，自动恢复失败；为避免损坏游戏，先停住。",
                            new[]
                            {
                                AutoTodo.Create(
                                    "PF-06",
                                    "恢复上次未完成安装",
                                    recovered.Error?.Message ?? "事务恢复失败。",
                                    AutoTodoCategory.Install,
                                    blocking: true,
                                    suggestedCommand: $"forge verify --rollback --game \"{_resolved.GameDirectory}\""),
                            });
                    }

                    foreach (var report in recovered.Value)
                    {
                        todos.Add(AutoTodo.Create(
                            "PF-07",
                            $"已恢复上次未完成安装事务 {report.TransactionId}",
                            $"还原 {report.RestoredCount} 个、删除 {report.DeletedCount} 个；"
                            + (report.ConflictCount == 0 ? "无冲突。" : $"冲突 {report.ConflictCount} 个，见恢复报告。"),
                            AutoTodoCategory.Install,
                            blocking: report.ConflictCount > 0,
                            suggestedAction: report.ReportPath));
                    }

                    if (recovered.Value.Any(report => report.ConflictCount > 0))
                    {
                        return AutoStageResult.WaitingForHuman(
                            "上次安装事务恢复存在文件冲突（可能被用户改过），需要人工确认。",
                            todos.Where(todo => todo.Blocking).ToList());
                    }

                    await _stdout.WriteLineAsync(
                        $"[恢复] 已用事务日志恢复上次未完成安装（{recovered.Value.Count} 个事务）。").ConfigureAwait(false);
                }

                var manifestPath = InstallManifestStore.DefaultPath(_resolved.Workspace, _resolved.Slug);
                AlreadyInstalled = ComputeAlreadyInstalled(manifestPath);

                var loader = LoaderCompatProbe.Probe(_resolved.GameDirectory);
                if (loader.Verdict == LoaderCompatProbe.VerdictUnsupported)
                {
                    return AutoStageResult.Failed(ForgeError.Create(
                        ForgeErrorCodes.EngineUnsupported,
                        "加载器兼容性预检不通过：该游戏运行库被裁剪，BepInEx 注入必崩。",
                        "自动流程不会绕过这个硬限制；需要人工方案。"));
                }

                // Ren'Py 覆盖层：第三方旧补丁必须先行卸载，否则两套覆盖层共用 game/a11y_platform 会混装崩溃。
                // 注意排除“本工具自己装的覆盖层”：账本存在时（即使文件不完整）不是旧补丁，
                // 交给 Install 阶段的 PF-08 半装流程处理，避免误让用户删掉自己的安装。
                if (IsRenpy(_resolved) && !_options.Force && !AlreadyInstalled && ExistingManifestPath() is null)
                {
                    var legacy = FindLegacyRenpyOverlay(_resolved.GameDirectory);
                    if (legacy is not null)
                    {
                        return AutoStageResult.WaitingForHuman(
                            $"检测到旧的 Ren'Py 覆盖层：{legacy}。两套覆盖层会混装冲突，安装前必须先卸载。",
                            new[]
                            {
                                AutoTodo.Create(
                                    "PF-05",
                                    "先卸载旧的无障碍覆盖层",
                                    $"删除或运行旧补丁的卸载脚本（目录：{legacy}），确认 game/ 下不再有 a11y_* 覆盖层后再继续。",
                                    AutoTodoCategory.GameSpecific,
                                    blocking: true,
                                    suggestedCommand: $"forge auto --game \"{_resolved.GameDirectory}\" --resume"),
                            });
                    }
                }

                if (IsGameProcessRunning(_resolved.GameDirectory))
                {
                    return AutoStageResult.WaitingForHuman(
                        "检测到游戏进程正在运行，安装前必须先退出游戏。",
                        new[]
                        {
                            AutoTodo.Create(
                                "PF-02",
                                "关闭游戏后继续",
                                "安装会替换/新增加载器文件，游戏运行中写入可能失败或被覆盖。",
                                AutoTodoCategory.Environment,
                                blocking: true,
                                suggestedCommand: $"forge auto --game \"{_resolved.GameDirectory}\" --resume"),
                        });
                }

                var free = TryGetFreeSpace(_resolved.GameDirectory);
                if (free is { } bytes && bytes < 200L * 1024 * 1024)
                {
                    return AutoStageResult.WaitingForHuman(
                        $"游戏所在磁盘剩余空间不足：{bytes / (1024 * 1024)} MB（至少建议 200 MB）。",
                        new[]
                        {
                            AutoTodo.Create(
                                "PF-03",
                                "磁盘空间不足",
                                "清理磁盘后 --resume；安装需要写加载器与备份。",
                                AutoTodoCategory.Environment,
                                blocking: true),
                        });
                }

                if (!_options.DryRun)
                {
                    if (!TryProbeWorkspaceWritable())
                    {
                        return AutoStageResult.WaitingForHuman(
                            "工作区不可写：无法保存安装事务日志与备份，安装前先停住。",
                            new[]
                            {
                                AutoTodo.Create(
                                    "PF-09",
                                    "修复工作区权限/磁盘",
                                    $"工作区：{_resolved.Workspace.RootPath}",
                                    AutoTodoCategory.Environment,
                                    blocking: true),
                            });
                    }

                    var workspaceFree = TryGetFreeSpace(_resolved.Workspace.RootPath);
                    if (workspaceFree is { } workspaceBytes && workspaceBytes < 100L * 1024 * 1024)
                    {
                        return AutoStageResult.WaitingForHuman(
                            $"工作区所在磁盘剩余空间不足：{workspaceBytes / (1024 * 1024)} MB（事务备份至少建议 100 MB）。",
                            new[]
                            {
                                AutoTodo.Create(
                                    "PF-10",
                                    "工作区磁盘空间不足",
                                    "清理工作区/备份后 --resume；事务 WAL 需要保存安装前字节。",
                                    AutoTodoCategory.Environment,
                                    blocking: true),
                            });
                    }
                }

                if (AlreadyInstalled && !_options.Force)
                {
                    todos.Add(AutoTodo.Create(
                        "PF-04",
                        "检测到补丁已安装：本次跳过重新安装，改为验证现有安装",
                        $"安装清单：{manifestPath}。要强制重装请加 --force。",
                        AutoTodoCategory.Install,
                        blocking: false));
                }

                if (!_options.DryRun)
                {
                    TryEnsureBackupRoot();
                }

                var result = AutoStageResult.Succeeded(AlreadyInstalled
                    ? "安装前检查通过；检测到已安装，本次不重复写入游戏目录。"
                    : "安装前检查通过：游戏未运行、空间充足、加载器兼容。");
                result.Todos.AddRange(todos);
                result.Data["alreadyInstalled"] = AlreadyInstalled ? "true" : "false";
                result.Data["freeSpaceMb"] = free is null ? "unknown" : (free.Value / (1024 * 1024)).ToString(CultureInfo.InvariantCulture);
                await Task.CompletedTask.ConfigureAwait(false);
                return result;
            });

        /// <summary>
        /// 严格判断“补丁是否完整安装”：账本存在、未回滚、每个文件在位且哈希一致。
        /// 不能用“任一文件存在”判已装——半装/旧版本会被跳过安装，随后验证失败得很隐蔽。
        /// </summary>
        private bool ComputeAlreadyInstalled(string workspaceManifestPath)
        {
            try
            {
                if (IsRpgMaker(_resolved))
                {
                    var manifest = TryLoadRpgMakerManifest(RpgMakerDeployer.DefaultManifestPath(_resolved.GameDirectory));
                    if (manifest is null || manifest.RolledBack || manifest.Files.Count == 0)
                    {
                        return false;
                    }

                    foreach (var file in manifest.Files)
                    {
                        if (!FileMatches(ResolveGamePath(_resolved.GameDirectory, file.RelativePath), file.Sha256After))
                        {
                            return false;
                        }
                    }

                    return true;
                }

                if (IsTyrano(_resolved))
                {
                    var manifest = TryLoadTyranoManifest(TyranoDeployer.DefaultManifestPath(_resolved.GameDirectory));
                    if (manifest is null || manifest.RolledBack)
                    {
                        return false;
                    }

                    if (!FileMatches(
                            ResolveGamePath(_resolved.GameDirectory, TyranoDeployer.IndexHtmlRelativePath),
                            manifest.IndexHtmlShaAfter))
                    {
                        return false;
                    }

                    foreach (var file in manifest.NewFiles)
                    {
                        if (!FileMatches(ResolveGamePath(_resolved.GameDirectory, file.RelativePath), file.Sha256))
                        {
                            return false;
                        }
                    }

                    return manifest.NewFiles.Count > 0;
                }

                if (IsHtmlScriptEngine(_resolved))
                {
                    var mPath = HtmlScriptDeployer.GetManifestPath(_resolved.GameDirectory);
                    if (!File.Exists(mPath))
                    {
                        return false;
                    }

                    var m = ForgeJson.Deserialize<HtmlScriptManifest>(File.ReadAllText(mPath));
                    if (m is null || m.RolledBack)
                    {
                        return false;
                    }

                    return FileMatches(ResolveGamePath(_resolved.GameDirectory, m.IndexHtmlRelativePath), m.IndexHtmlShaAfter)
                        && FileMatches(ResolveGamePath(_resolved.GameDirectory, m.PluginRelativePath), m.PluginSha256);
                }

                var loaded = InstallManifestStore.Load(_resolved.Workspace, workspaceManifestPath);
                if (!loaded.Ok || loaded.Value is null)
                {
                    return false;
                }

                var installManifest = loaded.Value;
                if (installManifest.RolledBack || installManifest.DryRun || installManifest.Files.Count == 0)
                {
                    return false;
                }

                foreach (var file in installManifest.Files)
                {
                    var target = ResolveGamePath(_resolved.GameDirectory, file.RelativePath);
                    if (file.Action == DeployFileAction.Remove)
                    {
                        if (File.Exists(target) || Directory.Exists(target))
                        {
                            return false;
                        }

                        continue;
                    }

                    if (!FileMatches(target, file.Sha256After))
                    {
                        return false;
                    }
                }

                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        private bool TryProbeWorkspaceWritable()
        {
            try
            {
                var directory = Path.Combine(_store.DirectoryPath, "artifacts");
                Directory.CreateDirectory(directory);
                var probe = Path.Combine(directory, ".write-probe-" + Guid.NewGuid().ToString("N")[..8]);
                using (File.Create(probe))
                {
                }

                File.Delete(probe);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static bool FileMatches(string path, string? sha256)
            => !string.IsNullOrWhiteSpace(sha256)
               && File.Exists(path)
               && string.Equals(FileHashes.Sha256File(path), sha256, StringComparison.OrdinalIgnoreCase);

        private Task<AutoStageResult> BackupAsync(AutoStageContext context, CancellationToken cancellationToken)
            => GuardAsync(async () =>
            {
                if (AlreadyInstalled)
                {
                    return AutoStageResult.Skipped("补丁已安装：本次不重复写入，无需新备份。", "already-installed");
                }

                var manifestPath = InstallManifestStore.DefaultPath(_resolved.Workspace, _resolved.Slug);
                var backupDirectory = Path.Combine(_store.DirectoryPath, "backups");
                Directory.CreateDirectory(backupDirectory);
                string? archivedManifest = null;
                if (File.Exists(manifestPath))
                {
                    archivedManifest = Path.Combine(
                        backupDirectory,
                        $"install-manifest-{DateTimeOffset.Now:yyyyMMdd-HHmmss}.json");
                    File.Copy(manifestPath, archivedManifest, overwrite: true);
                }

                var result = AutoStageResult.Succeeded(
                    "安装前状态已记录；实际文件备份由部署器在安装时逐文件写入 workspace/backup/<deploymentId>/。",
                    archivedManifest is null ? Array.Empty<string>() : new[] { archivedManifest });
                result.Data["previousManifest"] = archivedManifest ?? string.Empty;
                await Task.CompletedTask.ConfigureAwait(false);
                return result;
            });

        private Task<AutoStageResult> InstallAsync(AutoStageContext context, CancellationToken cancellationToken)
            => GuardAsync(async () =>
            {
                if (AlreadyInstalled && !_options.Force)
                {
                    Deployment = TryLoadDeployResult();
                    _state.InstallTransactionId = Deployment?.Manifest.DeploymentId;
                    return AutoStageResult.Skipped("补丁已安装：跳过重复写入，直接进入验证。", "already-installed");
                }

                // 账本在、但文件不完整/哈希不符：这是“半装”而不是“未装”。
                // 直接让部署器重装会被它拒绝（已有账本），必须说清楚让人决定 --force 还是先回滚。
                if (!AlreadyInstalled && !_options.Force && ExistingManifestPath() is { } existingManifest)
                {
                    return AutoStageResult.WaitingForHuman(
                        "检测到已有安装账本，但补丁文件不完整或哈希不一致（半装/被改动）。",
                        new[]
                        {
                            AutoTodo.Create(
                                "PF-08",
                                "处理不完整的安装",
                                $"安装账本：{existingManifest}。建议先回滚再重装；确认要覆盖现有安装时加 --force。",
                                AutoTodoCategory.Install,
                                blocking: true,
                                suggestedCommand: $"forge auto --game \"{_resolved.GameDirectory}\" --resume --force"),
                        });
                }

                Plan ??= TryReadStage<PatchPlan>(_resolved, PipelineStage.Plan, "plan.json")
                    ?? throw new CliFailure(ForgeError.Create(ForgeErrorCodes.ArtifactMissing, "安装阶段找不到方案。", "重新运行 forge auto。"));
                Generation ??= TryReadStage<GenerationResult>(_resolved, PipelineStage.Generate, "generation.json")
                    ?? throw new CliFailure(ForgeError.Create(ForgeErrorCodes.ArtifactMissing, "安装阶段找不到生成工程。", "重新运行 forge auto。"));

                if (IsRpgMaker(_resolved))
                {
                    var exit = await RunRpgMakerInstallAsync(_resolved, _inner, Plan, "auto", _stdout, _stderr, cancellationToken).ConfigureAwait(false);
                    if (exit != ExitCodes.Success)
                    {
                        return AutoStageResult.Failed(ForgeError.Create(
                            ForgeErrorCodes.ArtifactInvalid,
                            "RPG Maker 安装未成功（见上方输出与 05-deploy 产物）。",
                            "检查 .gala11y 账本与 plugins.js 后重试。"));
                    }

                    var manifestPath = RpgMakerManifestPath();
                    var manifest = TryLoadRpgMakerManifest(manifestPath);
                    _state.InstallTransactionId = manifest is null ? null : Path.GetFileName(manifestPath);
                    return AutoStageResult.Succeeded("RPG Maker JS 插件已安装（账本在游戏目录 .gala11y）。", new[] { manifestPath });
                }

                if (IsTyrano(_resolved))
                {
                    var exit = await RunTyranoInstallAsync(_resolved, _inner, Plan, "auto", _stdout, _stderr, cancellationToken).ConfigureAwait(false);
                    if (exit != ExitCodes.Success)
                    {
                        return AutoStageResult.Failed(ForgeError.Create(
                            ForgeErrorCodes.ArtifactInvalid,
                            "TyranoScript 安装未成功（见上方输出与 05-deploy 产物）。",
                            "检查 index.html 备份与 .gala11y 账本后重试。"));
                    }

                    return AutoStageResult.Succeeded("TyranoScript 注入已安装（index.html 已备份并改写）。");
                }

                if (IsHtmlScriptEngine(_resolved))
                {
                    var exit = await RunHtmlScriptInstallAsync(_resolved, _inner, Plan, "auto", _stdout, _stderr, cancellationToken).ConfigureAwait(false);
                    if (exit != ExitCodes.Success)
                    {
                        return AutoStageResult.Failed(ForgeError.Create(
                            ForgeErrorCodes.ArtifactInvalid,
                            $"{_resolved.Detection.Family} 安装未成功。",
                            "检查 index.html 备份与 .gala11y 账本后重试。"));
                    }

                    return AutoStageResult.Succeeded($"{_resolved.Detection.Family} 无障碍脚本已安装（index.html 已备份并改写）。");
                }

                Build ??= IsRenpy(_resolved)
                    ? CreateRenpySkippedBuild(Generation)
                    : TryReadStage<BuildResult>(_resolved, PipelineStage.Build, "build.json")
                        ?? throw new CliFailure(ForgeError.Create(ForgeErrorCodes.ArtifactMissing, "安装阶段找不到构建产物。", "重新运行 forge auto。"));
                var deployExit = await DeployAndReportAsync(
                    _resolved,
                    _inner,
                    "auto",
                    Generation,
                    Build,
                    reusedBuild: false,
                    _stdout,
                    _stderr,
                    cancellationToken).ConfigureAwait(false);
                if (deployExit != ExitCodes.Success)
                {
                    return AutoStageResult.Failed(ForgeError.Create(
                        ForgeErrorCodes.ArtifactInvalid,
                        "安装未成功（部署器已按自身规则回滚或部分回滚）。",
                        "查看 05-deploy 产物与工作区 backup/ 后重试。"));
                }
                var path = InstallManifestStore.DefaultPath(_resolved.Workspace, _resolved.Slug);
                Deployment = TryLoadDeployResult();
                _state.InstallTransactionId = Deployment?.Manifest.DeploymentId;
                var result = AutoStageResult.Succeeded(
                    Deployment is null
                        ? "安装完成（未能读取部署结果，详见 05-deploy/deploy.json）。"
                        : $"安装完成：{Deployment.Manifest.Files.Count} 个文件操作，事务 ID {Deployment.Manifest.DeploymentId}，备份在 {Deployment.BackupDirectory}。",
                    new[] { path });
                result.Data["deploymentId"] = Deployment?.Manifest.DeploymentId ?? string.Empty;
                result.Data["files"] = Deployment?.Manifest.Files.Count.ToString(CultureInfo.InvariantCulture) ?? "unknown";
                result.Data["backupDirectory"] = Deployment?.BackupDirectory ?? string.Empty;
                return result;
            });

        private Task<AutoStageResult> VerifyAsync(AutoStageContext context, CancellationToken cancellationToken)
            => GuardAsync(async () =>
            {
                var manifestPath = InstallManifestStore.DefaultPath(_resolved.Workspace, _resolved.Slug);
                if (IsRpgMaker(_resolved))
                {
                    var exit = await RunRpgMakerVerifyAsync(_resolved, _inner, "auto", _stdout, _stderr, cancellationToken).ConfigureAwait(false);
                    return await MapVerifyExitAsync(exit, cancellationToken).ConfigureAwait(false);
                }

                if (IsTyrano(_resolved))
                {
                    var exit = await RunTyranoVerifyAsync(_resolved, _inner, "auto", _stdout, _stderr, cancellationToken).ConfigureAwait(false);
                    return await MapVerifyExitAsync(exit, cancellationToken).ConfigureAwait(false);
                }

                if (IsHtmlScriptEngine(_resolved))
                {
                    var exit = await RunHtmlScriptVerifyAsync(_resolved, _inner, "auto", _stdout, _stderr, cancellationToken).ConfigureAwait(false);
                    return await MapVerifyExitAsync(exit, cancellationToken).ConfigureAwait(false);
                }

                if (!IsPatchInstalled(_resolved, manifestPath))
                {
                    return AutoStageResult.Failed(ForgeError.Create(
                        CliErrorCodes.NotInstalled,
                        "补丁尚未安装，无法验证（未安装不等于通过）。",
                        "先运行 forge auto（不要 --resume）完成安装。"));
                }

                var verifyReport = await RunAutoVerificationAsync(cancellationToken).ConfigureAwait(false);
                if (verifyReport is null)
                {
                    return AutoStageResult.Failed(ForgeError.Create(
                        ForgeErrorCodes.ArtifactInvalid,
                        "验证未产出报告。",
                        "查看 06-verify 目录与日志后重试。"));
                }

                var result = MapVerifyReport(verifyReport);
                return result;
            });

        private Task<AutoStageResult> ReportAsync(AutoStageContext context, CancellationToken cancellationToken)
            => GuardAsync(async () =>
            {
                var output = await WriteReportAsync(cancellationToken).ConfigureAwait(false);
                var result = AutoStageResult.Succeeded(
                    $"结果报告已写出：{output.MarkdownPath}",
                    new[] { output.JsonPath, output.MarkdownPath });
                result.Data["json"] = output.JsonPath;
                result.Data["markdown"] = output.MarkdownPath;
                return result;
            });

        // ---------- 验证 / 回滚 ----------

        private async Task<VerifyReport?> RunAutoVerificationAsync(CancellationToken cancellationToken)
        {
            var manifestPath = InstallManifestStore.DefaultPath(_resolved.Workspace, _resolved.Slug);
            var isRenpy = IsRenpy(_resolved);
            var verify = await new VerificationService().VerifyAsync(
                new VerifyOptions
                {
                    GameDirectory = _resolved.GameDirectory,
                    WorkspaceRoot = _resolved.WorkspaceRoot,
                    Slug = _resolved.Slug,
                    ManifestPath = manifestPath,
                    Mode = VerifyMode.Install,
                    InstallerKind = isRenpy ? VerifyInstallerKind.Overlay : VerifyInstallerKind.Auto,
                    ProbeEnvironment = true,
                    SpeechLogPath = _options.SpeechLogPath,
                    TreatMissingBepInExLogAsUnverified = true,
                },
                cancellationToken).ConfigureAwait(false);
            if (!verify.Ok || verify.Value is null)
            {
                await _stderr.WriteLineAsync($"[错误] 验证服务失败：{verify.Error?.Message}").ConfigureAwait(false);
                return null;
            }

            var report = verify.Value;
            if (_options.LaunchGame)
            {
                var improved = await TryLaunchAndReVerifyAsync(report, cancellationToken).ConfigureAwait(false);
                if (improved is not null)
                {
                    report = improved;
                }
            }

            var writer = new VerifyReportWriter(_resolved.GameDirectory);
            var write = await writer.WriteAsync(
                report,
                _resolved.Workspace.StageDirectory(_resolved.Slug, PipelineStage.Verify),
                cancellationToken).ConfigureAwait(false);
            if (write.Ok && write.Value is not null)
            {
                await _stdout.WriteLineAsync($"  验证报告：{write.Value.MarkdownPath}").ConfigureAwait(false);
            }

            return report;
        }

        private async Task<VerifyReport?> TryLaunchAndReVerifyAsync(VerifyReport first, CancellationToken cancellationToken)
        {
            var exe = FindGameExecutable(_resolved.GameDirectory);
            if (exe is null)
            {
                return null;
            }

            var speechLog = _options.SpeechLogPath ?? GuessSpeechLogPath();
            if (speechLog is null)
            {
                await _stderr.WriteLineAsync(
                    "[注意] --launch 没有可用的语音日志路径：无法自动确认是否朗读；保持离线验证结论。"
                    + "请用 --speech-log 指定日志，或人工听测。").ConfigureAwait(false);
                return null;
            }

            var before = File.Exists(speechLog) ? new FileInfo(speechLog).Length : 0;
            var observed = false;
            var exitedEarly = false;
            try
            {
                await _stdout.WriteLineAsync($"[运行期] 启动游戏等待语音证据（最多 45 秒）：{exe}").ConfigureAwait(false);
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    WorkingDirectory = _resolved.GameDirectory,
                    UseShellExecute = false,
                });
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(45);
                while (DateTime.UtcNow < deadline)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
                    if (File.Exists(speechLog) && new FileInfo(speechLog).Length > before)
                    {
                        observed = true;
                        break;
                    }

                    if (process is { HasExited: true })
                    {
                        exitedEarly = true;
                        break;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                await _stderr.WriteLineAsync($"[警告] 自动启动游戏失败：{ex.Message}；保持离线验证结论。").ConfigureAwait(false);
                return null;
            }

            if (!observed)
            {
                await _stderr.WriteLineAsync(exitedEarly
                    ? "  游戏启动后很快退出，未观察到语音日志增长；保持离线验证结论。"
                    : "  等待超时，未观察到语音日志增长（游戏可能停在标题/未进入剧情）；保持离线验证结论。").ConfigureAwait(false);
            }
            else
            {
                await _stdout.WriteLineAsync("  已观察到语音日志变化，重新执行离线验证。").ConfigureAwait(false);
            }

            var manifestPath = InstallManifestStore.DefaultPath(_resolved.Workspace, _resolved.Slug);
            var verify = await new VerificationService().VerifyAsync(
                new VerifyOptions
                {
                    GameDirectory = _resolved.GameDirectory,
                    WorkspaceRoot = _resolved.WorkspaceRoot,
                    Slug = _resolved.Slug,
                    ManifestPath = manifestPath,
                    Mode = VerifyMode.Install,
                    InstallerKind = IsRenpy(_resolved) ? VerifyInstallerKind.Overlay : VerifyInstallerKind.Auto,
                    ProbeEnvironment = true,
                    SpeechLogPath = speechLog,
                    TreatMissingBepInExLogAsUnverified = true,
                },
                cancellationToken).ConfigureAwait(false);
            return verify.Ok ? verify.Value : null;
        }

        private async Task<AutoStageResult> MapVerifyExitAsync(int exit, CancellationToken cancellationToken)
        {
            var report = TryReadStage<VerifyReport>(_resolved, PipelineStage.Verify, "verify.json");
            if (report is not null)
            {
                return MapVerifyReport(report);
            }

            await Task.CompletedTask.ConfigureAwait(false);
            return exit == ExitCodes.Success
                ? AutoStageResult.Succeeded("初检完成（详见 06-verify 报告）。")
                : AutoStageResult.WaitingForHuman(
                    "初检未全部通过，需要人工查看报告。",
                    new[]
                    {
                        AutoTodo.Create(
                            "V-00",
                            "查看 06-verify 报告与语音日志",
                            "自动初检未通过；可能是安装问题，也可能只是没启动游戏导致运行期证据缺失。",
                            AutoTodoCategory.Verification,
                            blocking: false,
                            suggestedCommand: $"forge verify --game \"{_resolved.GameDirectory}\""),
                    });
        }

        private AutoStageResult MapVerifyReport(VerifyReport report)
        {
            var speechChecks = report.Checks.Where(c => c.Id is not null && c.Id.StartsWith("s-", StringComparison.Ordinal)).ToList();
            var speechLines = report.Metrics.TryGetValue("speechLines", out var lines)
                ? lines
                : report.Metrics.TryGetValue("speechValidLines", out var valid) ? valid : 0;
            var runtimeEvidence = speechChecks.Any(c => c.Status == VerifyCheckStatus.Pass)
                ? "log-evidence"
                : "none";
            var data = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["overall"] = report.Overall,
                ["checks"] = report.Checks.Count.ToString(CultureInfo.InvariantCulture),
                ["failed"] = report.FailCount.ToString(CultureInfo.InvariantCulture),
                ["skipped"] = report.SkipCount.ToString(CultureInfo.InvariantCulture),
                ["p0Failed"] = report.P0FailCount.ToString(CultureInfo.InvariantCulture),
                ["runtimeEvidence"] = runtimeEvidence,
                ["speechLines"] = speechLines.ToString("F0", CultureInfo.InvariantCulture),
            };
            var result = new AutoStageResult
            {
                Data = data,
                Status = AutoStageStatus.Succeeded,
                Summary =
                    $"自动验证：overall={report.Overall}，{report.Checks.Count} 项检查，失败 {report.FailCount} 项，跳过 {report.SkipCount} 项；"
                    + $"运行期语音证据：{(runtimeEvidence == "none" ? "未观察到（未启动游戏或日志无新行）" : "有语音日志行")}。",
                Artifacts = new List<string>
                {
                    Path.Combine(_resolved.Workspace.StageDirectory(_resolved.Slug, PipelineStage.Verify), "verify.json"),
                },
            };

            result.Todos.Add(AutoTodo.Create(
                "V-01",
                "人工体验验收：启动游戏，听 3 句正文与 1 个选项",
                "自动检查只能证明插件加载、文件/账本完整与日志证据；不能证明玩家实际听到。请记录验收结果。",
                AutoTodoCategory.Verification,
                blocking: false,
                suggestedCommand: $"forge verify --game \"{_resolved.GameDirectory}\" --speech-log <日志>"));

            if (report.P0FailCount > 0)
            {
                result.Status = AutoStageStatus.Failed;
                result.Error = ForgeError.Create(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"安装后验证存在 {report.P0FailCount} 项 P0 失败（见 verify.json）。",
                    "自动流程会尝试回滚；也可人工检查后重试。");
            }

            return result;
        }

        /// <summary>安装后失败时按账本回滚（复用 verify --rollback 的实现路径）。</summary>
        public async Task<AutoStageResult> RollbackAsync(AutoStageContext context, CancellationToken cancellationToken)
        {
            // 每个部署器的账本位置不同：Unity/Ren'Py 在工作区，RPG Maker/Tyrano 在游戏目录 .gala11y/。
            var manifestPath = IsRpgMaker(_resolved)
                ? RpgMakerDeployer.DefaultManifestPath(_resolved.GameDirectory)
                : IsTyrano(_resolved)
                    ? TyranoDeployer.DefaultManifestPath(_resolved.GameDirectory)
                    : IsHtmlScriptEngine(_resolved)
                        ? HtmlScriptDeployer.GetManifestPath(_resolved.GameDirectory)
                        : InstallManifestStore.DefaultPath(_resolved.Workspace, _resolved.Slug);
            if (!File.Exists(manifestPath))
            {
                return AutoStageResult.Failed(ForgeError.Create(
                    ForgeErrorCodes.ArtifactMissing,
                    "找不到安装账本，无法自动回滚。",
                    "若安装曾被中断，运行 forge auto 时会先用事务日志恢复；或按 workspace/backup/ 手工恢复。"));
            }

            // 默认不用 Force：部署器会拒绝覆盖“安装后被用户改过”的文件；只有显式 --force 才强制。
            var rollbackOptions = new RollbackOptions { Force = _options.Force };
            var deploymentOptions = new DeploymentOptions
            {
                BepInExPackagePath = _cli.BepInExPath,
                SpeechRuntimeDirectory = _cli.SpeechRuntimePath,
            };
            if (IsUnityIl2Cpp(_resolved))
            {
                deploymentOptions.BepInExVersion = BepInEx6Package.Version;
                deploymentOptions.BepInExSha256 = BepInEx6Package.PinnedSha256;
            }

            if (IsHtmlScriptEngine(_resolved))
            {
                var spec = GetHtmlScriptSpec(_resolved);
                var htmlRolled = HtmlScriptDeployer.Rollback(spec, _resolved.GameDirectory);
                return htmlRolled.Ok
                    ? AutoStageResult.Succeeded($"{spec.Family} 已自动回滚。")
                    : AutoStageResult.Failed(htmlRolled.Error ?? ForgeError.Create(ForgeErrorCodes.Internal, $"{spec.Family} 自动回滚失败。"));
            }

            GalA11yForge.Core.Results.ForgeResult<RollbackReport> rolled;
            try
            {
                rolled = IsRpgMaker(_resolved)
                    ? new RpgMakerDeployer().RollbackFromFile(_resolved.Context, manifestPath, rollbackOptions)
                    : IsTyrano(_resolved)
                        ? TyranoDeployer.RollbackFromFile(_resolved.Context, manifestPath, rollbackOptions)
                        : IsRenpy(_resolved)
                            ? await new OverlayDeployer(_resolved.Workspace)
                                .RollbackFromFileAsync(_resolved.Context, manifestPath, rollbackOptions, cancellationToken)
                                .ConfigureAwait(false)
                            : IsUnityIl2Cpp(_resolved)
                                ? await new Il2CppPluginDeployer(_resolved.Workspace, deploymentOptions)
                                    .RollbackFromFileAsync(_resolved.Context, manifestPath, rollbackOptions, cancellationToken)
                                    .ConfigureAwait(false)
                                : await new PluginDeployer(_resolved.Workspace, deploymentOptions)
                                    .RollbackFromFileAsync(_resolved.Context, manifestPath, rollbackOptions, cancellationToken)
                                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return AutoStageResult.Failed(ForgeError.Create(
                    ForgeErrorCodes.Io,
                    $"回滚 IO 失败：{ex.Message}",
                    "按 workspace/backup/ 手工恢复。"));
            }

            if (!rolled.Ok || rolled.Value is null)
            {
                return AutoStageResult.Failed(rolled.Error ?? ForgeError.Create(
                    ForgeErrorCodes.RollbackConflict,
                    "回滚失败：可能存在安装后被用户修改的文件。",
                    "确认要覆盖这些改动时加 --force 重新运行；否则按备份人工核对。"));
            }

            var report = rolled.Value;
            WriteStage(_resolved, PipelineStage.Verify, "rollback.json", report, _options.DryRun);
            if (!report.Ok || report.HashMismatches.Count > 0 || report.Errors.Count > 0)
            {
                return AutoStageResult.Failed(ForgeError.Create(
                    ForgeErrorCodes.RollbackConflict,
                    $"回滚不完整：哈希不一致 {report.HashMismatches.Count}，错误 {report.Errors.Count}。",
                    "按 workspace/backup/ 与事务备份人工核对；不要启动游戏。"));
            }

            return AutoStageResult.Succeeded(
                $"已回滚：还原 {report.RestoredFiles.Count} / 删除 {report.DeletedFiles.Count}，哈希不一致 {report.HashMismatches.Count}。");
        }

        // ---------- 产物 / 探测 ----------

        public async Task<AutoReportOutput> WriteReportAsync(CancellationToken cancellationToken)
        {
            await Task.CompletedTask.ConfigureAwait(false);
            return AutoReportWriter.Write(_state);
        }

        private string WriteAutoArtifact<T>(string fileName, T value)
        {
            var directory = Path.Combine(_store.DirectoryPath, "artifacts");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, fileName);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, ForgeJson.Serialize(value));
            File.Move(tmp, path, overwrite: true);
            return path;
        }

        private Dictionary<string, DependencyProbeResult> ProbeDependencies()
        {
            var probes = new Dictionary<string, DependencyProbeResult>(StringComparer.OrdinalIgnoreCase);
            var exe = FindGameExecutable(_resolved.GameDirectory);
            probes["game-exe"] = new DependencyProbeResult
            {
                Id = "game-exe",
                Present = exe is not null,
                Path = exe,
                Detail = exe is null ? "根目录没有找到 .exe。" : "游戏可执行文件。",
            };

            var framework = FindFrameworkDirectory();
            probes["framework"] = new DependencyProbeResult
            {
                Id = "framework",
                Present = framework is not null,
                Path = framework,
                Source = framework is null ? null : "app/workspace 搜索",
                Detail = framework is null
                    ? "未找到 Framework/（需要随包 app/../Framework 或设置 GALA11Y_FRAMEWORK_DIR）。"
                    : "Framework 平台层。",
            };

            probes["bepinex5"] = ProbeBepInEx5();
            probes["bepinex6"] = ProbeBepInEx6();
            probes["dotnet"] = ProbeDotnet();
            probes["il2cpp-interop"] = ProbeInterop();
            probes["ghidra"] = ProbeGhidraTool();
            probes["speech-runtime"] = ProbeSpeechRuntime();
            return probes;
        }

        private DependencyProbeResult ProbeBepInEx5()
        {
            try
            {
                var package = ResolveBepInExPackage(_resolved, _inner);
                if (package.Ok && !string.IsNullOrWhiteSpace(package.Value))
                {
                    return new DependencyProbeResult
                    {
                        Id = "bepinex5",
                        Present = true,
                        Path = package.Value,
                        Source = "工作区缓存/程序目录/--bepinex",
                    };
                }

                return new DependencyProbeResult
                {
                    Id = "bepinex5",
                    Present = false,
                    Detail = package.Error?.Message ?? "未找到 BepInEx 5 离线包。",
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new DependencyProbeResult { Id = "bepinex5", Present = false, Detail = ex.Message };
            }
        }

        private DependencyProbeResult ProbeBepInEx6()
        {
            try
            {
                var package = ResolveBepInEx6Package(_resolved, _inner);
                return new DependencyProbeResult
                {
                    Id = "bepinex6",
                    Present = !string.IsNullOrWhiteSpace(package),
                    Path = package,
                    Source = "工作区缓存/程序目录/--bepinex",
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new DependencyProbeResult { Id = "bepinex6", Present = false, Detail = ex.Message };
            }
        }

        private DependencyProbeResult ProbeDotnet()
        {
            var explicitPath = _options.OptionOverrides.TryGetValue("dotnet.path", out var value) ? value : null;
            var path = !string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath)
                ? explicitPath
                : FindOnPath("dotnet") ?? (File.Exists(@"D:\dotnet\dotnet.exe") ? @"D:\dotnet\dotnet.exe" : null);
            return new DependencyProbeResult
            {
                Id = "dotnet",
                Present = path is not null,
                Path = path,
                Source = path is null ? null : "PATH/显式路径",
                Detail = path is null ? "PATH 里没有 dotnet。" : "dotnet SDK。",
            };
        }

        private DependencyProbeResult ProbeInterop()
        {
            if (!IsUnityIl2Cpp(_resolved))
            {
                return new DependencyProbeResult { Id = "il2cpp-interop", Present = false, Detail = "该引擎不需要 interop。" };
            }

            var state = Il2CppInteropProbe.RequireForBuild(_resolved.GameDirectory);
            return new DependencyProbeResult
            {
                Id = "il2cpp-interop",
                Present = state.Ok && state.Value?.ReadyForBuild == true,
                Path = state.Value?.InteropDirectory,
                Detail = state.Value?.Describe() ?? state.Error?.Message,
            };
        }

        private DependencyProbeResult ProbeGhidraTool()
        {
            try
            {
                var location = GhidraLocator.Locate();
                return new DependencyProbeResult
                {
                    Id = "ghidra",
                    Present = location.Available,
                    Path = location.HomeDirectory,
                    Version = location.Version,
                    Source = location.Source,
                    Detail = location.Available ? "Ghidra 可用。" : location.Error,
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new DependencyProbeResult { Id = "ghidra", Present = false, Detail = ex.Message };
            }
        }

        private DependencyProbeResult ProbeSpeechRuntime()
        {
            var backends = new List<string>();
            try
            {
                if (Process.GetProcessesByName("nvda").Length > 0)
                {
                    backends.Add("NVDA 进程");
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // 进程枚举失败不算阻塞：只记录。
            }

            var configuredSpeech = SpeechRuntimeCollector.ResolveConfiguredPath(_options.SpeechRuntimePath);
            if (!string.IsNullOrWhiteSpace(configuredSpeech))
            {
                if (File.Exists(configuredSpeech))
                {
                    backends.Add(Path.GetFileName(configuredSpeech) + " (已配置)");
                }
                else if (Directory.Exists(configuredSpeech))
                {
                    backends.Add("自备语音目录(" + Path.GetFileName(Path.TrimEndingDirectorySeparator(configuredSpeech)) + ")");
                }
            }

            foreach (var candidate in new[]
                     {
                         Path.Combine(AppContext.BaseDirectory, "Tolk.dll"),
                         Path.Combine(AppContext.BaseDirectory, "nvdaControllerClient64.dll"),
                         Path.Combine(AppContext.BaseDirectory, "nvdaControllerClient.dll"),
                         Path.Combine(_resolved.GameDirectory, "Tolk.dll"),
                         Path.Combine(_resolved.GameDirectory, "nvdaControllerClient64.dll"),
                         Path.Combine(_resolved.GameDirectory, "nvdaControllerClient.dll"),
                     })
            {
                if (File.Exists(candidate))
                {
                    backends.Add(Path.GetFileName(candidate));
                }
            }

            if (OperatingSystem.IsWindows())
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Speech\Voices\Tokens");
                    var count = key?.SubKeyCount ?? 0;
                    if (count > 0)
                    {
                        backends.Add($"SAPI5 {count} 个语音");
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
                {
                    // 注册表不可读：不阻塞。
                }
            }

            return new DependencyProbeResult
            {
                Id = "speech-runtime",
                Present = backends.Count > 0,
                Path = backends.Count > 0 ? string.Join(" / ", backends) : null,
                Detail = backends.Count > 0 ? "语音组件可用（只证明存在，不证明真的出声）。" : "未发现 NVDA/Tolk/SAPI。",
            };
        }

        private VoiceFacts ProbeVoiceBackends()
        {
            var facts = new VoiceFacts();
            var backends = new List<string>();
            try
            {
                if (Process.GetProcessesByName("nvda").Length > 0)
                {
                    backends.Add("NVDA 进程");
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }

            if (OperatingSystem.IsWindows())
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Speech\Voices\Tokens");
                    var count = key?.SubKeyCount ?? 0;
                    if (count > 0)
                    {
                        backends.Add($"SAPI5 x{count}");
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
                {
                }
            }

            facts.Backends = backends;
            facts.BackendAvailable = backends.Count > 0;
            facts.Notes.Add("语音后端探测只证明组件存在，不证明游戏里真的出声。");
            return facts;
        }

        private GhidraLocation ProbeGhidraLocation()
        {
            try
            {
                return GhidraLocator.Locate();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new GhidraLocation { Available = false, Error = ex.Message };
            }
        }

        private string RpgMakerManifestPath()
            => Path.Combine(_resolved.GameDirectory, ".gala11y", "install-manifest.json");

        /// <summary>
        /// 当前引擎“仍生效”的账本路径（不存在或已回滚则 null）。
        /// 已回滚的账本只说明上一次安装已撤销，不能当成“半装/被改动”阻止重装；
        /// 各部署器本身已支持在 rolledBack 账本上重新部署，这里只需别再把它当冲突。
        /// </summary>
        private string? ExistingManifestPath()
        {
            var path = IsRpgMaker(_resolved)
                ? RpgMakerDeployer.DefaultManifestPath(_resolved.GameDirectory)
                : IsTyrano(_resolved)
                    ? TyranoDeployer.DefaultManifestPath(_resolved.GameDirectory)
                    : IsHtmlScriptEngine(_resolved)
                        ? HtmlScriptDeployer.GetManifestPath(_resolved.GameDirectory)
                        : InstallManifestStore.DefaultPath(_resolved.Workspace, _resolved.Slug);
            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                if (IsRpgMaker(_resolved))
                {
                    var manifest = TryLoadRpgMakerManifest(path);
                    return manifest is { RolledBack: true } ? null : path;
                }

                if (IsTyrano(_resolved))
                {
                    var manifest = TryLoadTyranoManifest(path);
                    return manifest is { RolledBack: true } ? null : path;
                }

                if (IsHtmlScriptEngine(_resolved))
                {
                    var m = ForgeJson.Deserialize<HtmlScriptManifest>(File.ReadAllText(path));
                    return m is { RolledBack: true } ? null : path;
                }

                var loaded = InstallManifestStore.Load(_resolved.Workspace, path);
                if (loaded.Ok && loaded.Value is { } installManifest
                    && (installManifest.RolledBack
                        || installManifest.DryRun
                        || HasRecoveredTransactionForManifest(installManifest.DeploymentId)))
                {
                    return null;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 账本损坏时仍交给 PF-08 让人处理，不要静默当成“未安装”。
            }

            return path;
        }

        /// <summary>
        /// 部署器在 Commit 前写出账本、随后进程被杀，恢复会还原文件并把事务标成 Recovered；
        /// 此时账本仍描述“已安装”，必须视为过期，否则 PF-08 会把已恢复的安装误判成半装。
        /// 兼容 0.2.90 之前已经留下的 recovered 事务（当时恢复还没标账本 rolledBack）。
        /// </summary>
        private bool HasRecoveredTransactionForManifest(string deploymentId)
        {
            if (string.IsNullOrWhiteSpace(deploymentId))
            {
                return false;
            }

            string root;
            try
            {
                root = InstallTransactionPaths.TransactionsRoot(_resolved.Workspace.RootPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                return false;
            }

            if (!Directory.Exists(root))
            {
                return false;
            }

            var game = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_resolved.GameDirectory));
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                var document = Path.Combine(directory, InstallTransactionPaths.DocumentFileName);
                if (!File.Exists(document))
                {
                    continue;
                }

                try
                {
                    var txn = ForgeJson.Deserialize<InstallTransactionDocument>(File.ReadAllText(document));
                    if (txn is null
                        || txn.State is not (InstallTransactionState.Recovered or InstallTransactionState.RolledBack)
                        || !string.Equals(txn.DeploymentId, deploymentId, StringComparison.Ordinal)
                        || !string.Equals(
                            Path.TrimEndingDirectorySeparator(Path.GetFullPath(txn.GameDirectory)),
                            game,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    // 扫描失败不改变判定：交给现有 PF-08 保守处理。
                }
            }

            return false;
        }

        private string? GuessSpeechLogPath()
        {
            foreach (var candidate in new[]
                     {
                         Path.Combine(_resolved.GameDirectory, "BepInEx", "LogOutput.log"),
                         Path.Combine(_resolved.GameDirectory, "a11y_speech.log"),
                         Path.Combine(_resolved.GameDirectory, "game", "a11y_speech.log"),
                         Path.Combine(_resolved.GameDirectory, "gala11y-speech.log"),
                     })
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            // Unity 路线：BepInEx/LogOutput.log 在首次启动时才创建；--launch 需要“预期路径”才能等日志增长。
            if (_resolved.Detection.Family is "unity_mono" or "unity_il2cpp" or "unity")
            {
                return Path.Combine(_resolved.GameDirectory, "BepInEx", "LogOutput.log");
            }

            return null;
        }

        private void TryEnsureBackupRoot()
        {
            try
            {
                Directory.CreateDirectory(_resolved.Workspace.BackupRoot);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new CliFailure(ForgeError.Create(
                    ForgeErrorCodes.Io,
                    $"无法创建备份目录：{ex.Message}",
                    "检查工作区磁盘空间与权限。"));
            }
        }

        private DeployResult? TryLoadDeployResult()
            => TryReadStage<DeployResult>(_resolved, PipelineStage.Deploy, "deploy.json");
    }

    // ---------- 通用小工具 ----------

    private static bool HasUsableAdapter(BuiltInAdapter adapter)
        => adapter.Analyzer is not null
            || adapter.Planner is not null
            || adapter.Generator is not null
            || adapter.Deployer is not null
            || adapter.DeployerFactory is not null;

    private static AdapterFact? ToAdapterFact(BuiltInAdapter adapter)
    {
        if (!HasUsableAdapter(adapter))
        {
            return null;
        }

        return new AdapterFact
        {
            EngineId = adapter.EngineId,
            Name = adapter.Name,
            Version = adapter.Version,
            HasAnalyzer = adapter.Analyzer is not null,
            HasPlanner = adapter.Planner is not null,
            HasGenerator = adapter.Generator is not null,
            HasBuilder = adapter.Builder is not null || adapter.BuilderFactory is not null,
            HasDeployer = adapter.Deployer is not null || adapter.DeployerFactory is not null,
            HasVerifier = adapter.Verifier is not null,
            RequiresIl2CppInterop = adapter.RequiresIl2CppInterop,
            RequiresFramework = adapter.RequiresFramework,
            SkipsBuild = adapter.SkipsBuild,
            Evidence = adapter.Evidence,
            KnownLimitations = new List<string>(adapter.KnownLimitations),
        };
    }

    private static BuildResult CreateRenpySkippedBuild(GenerationResult generation) => new()
    {
        OutputDirectory = generation.ProjectDirectory,
        Metadata = generation.Metadata,
    };

    private static string? FindLegacyRenpyOverlay(string gameDirectory)
    {
        var gameRoot = Path.Combine(gameDirectory, "game");
        if (!Directory.Exists(gameRoot))
        {
            return null;
        }

        try
        {
            return Directory
                .EnumerateDirectories(gameRoot, "a11y_*", SearchOption.TopDirectoryOnly)
                .Select(path => "game/" + Path.GetFileName(path))
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? FindGameExecutable(string gameDirectory)
    {
        try
        {
            return Directory
                .EnumerateFiles(gameDirectory, "*.exe", SearchOption.TopDirectoryOnly)
                .Where(path => !Path.GetFileName(path).StartsWith("UnityCrashHandler", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => Path.GetFileName(path).Length)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsGameProcessRunning(string gameDirectory)
    {
        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory))
                       + Path.DirectorySeparatorChar;
            foreach (var process in Process.GetProcesses())
            {
                try
                {
                    var path = process.MainModule?.FileName;
                    if (path is not null && path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // 受保护/系统进程读不到路径：跳过。
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }

        return false;
    }

    private static long? TryGetFreeSpace(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return string.IsNullOrWhiteSpace(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string? FindFrameworkDirectory()
    {
        var candidates = new List<string>();
        var env = Environment.GetEnvironmentVariable("GALA11Y_FRAMEWORK_DIR");
        if (!string.IsNullOrWhiteSpace(env))
        {
            candidates.Add(env);
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && directory is not null; i++)
        {
            candidates.Add(Path.Combine(directory.FullName, "Framework"));
            candidates.Add(Path.Combine(directory.FullName, "..", "Framework"));
            directory = directory.Parent;
        }

        foreach (var candidate in candidates)
        {
            try
            {
                var full = Path.GetFullPath(candidate);
                if (Directory.Exists(Path.Combine(full, "platform")))
                {
                    return full;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }

        return null;
    }

    private static string? FindOnPath(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                foreach (var extension in new[] { ".exe", string.Empty })
                {
                    var candidate = Path.Combine(directory.Trim(), fileName + extension);
                    if (File.Exists(candidate))
                    {
                        return Path.GetFullPath(candidate);
                    }
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
            }
        }

        return null;
    }

    private static CliOptions CloneOptions(CliOptions options, bool json) => new()
    {
        Command = options.Command,
        GamePath = options.GamePath,
        OutputPath = options.OutputPath,
        WorkspacePath = options.WorkspacePath,
        Json = json,
        DryRun = options.DryRun,
        Verbose = options.Verbose,
        Advanced = options.Advanced,
        BepInExPath = options.BepInExPath,
        SpeechRuntimePath = options.SpeechRuntimePath,
        SpeechLogPath = options.SpeechLogPath,
        Rollback = options.Rollback,
        Force = options.Force,
        Reuse = options.Reuse,
        ReuseBuild = options.ReuseBuild,
        AllowMissingHook = options.AllowMissingHook,
        OptionOverrides = new Dictionary<string, string>(options.OptionOverrides, StringComparer.OrdinalIgnoreCase),
        Subcommand = options.Subcommand,
        ToolId = options.ToolId,
        ToolsManifestPath = options.ToolsManifestPath,
        ToolsCacheRoot = options.ToolsCacheRoot,
        ToolSourcePath = options.ToolSourcePath,
        Yes = options.Yes,
        Apply = options.Apply,
        ServePort = options.ServePort,
        ServeToken = options.ServeToken,
        ClarificationAnswers = new List<string>(options.ClarificationAnswers),
        Interactive = options.Interactive,
        Resume = options.Resume,
        Confirm = options.Confirm,
        Launch = options.Launch,
        NoRollback = options.NoRollback,
    };

    private sealed class DelegateStage : IAutoStageHandler
    {
        private readonly Func<AutoStageContext, CancellationToken, Task<AutoStageResult>> _run;

        public DelegateStage(AutoStage stage, Func<AutoStageContext, CancellationToken, Task<AutoStageResult>> run)
        {
            Stage = stage;
            _run = run;
        }

        public AutoStage Stage { get; }

        public Task<AutoStageResult> ExecuteAsync(AutoStageContext context, CancellationToken cancellationToken)
            => _run(context, cancellationToken);
    }

    /// <summary>把 CliFailure 转成阶段失败（保留稳定错误码），其余异常交给 Runner 兜底。</summary>
    private static async Task<AutoStageResult> GuardAsync(Func<Task<AutoStageResult>> body)
    {
        try
        {
            return await body().ConfigureAwait(false);
        }
        catch (CliFailure failure)
        {
            var retryable = string.Equals(failure.Error.Code, ForgeErrorCodes.Io, StringComparison.Ordinal);
            return AutoStageResult.Failed(failure.Error, retryable);
        }
    }
}

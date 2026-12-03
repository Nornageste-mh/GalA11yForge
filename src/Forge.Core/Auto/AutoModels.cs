using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;

namespace GalA11yForge.Core.Auto;

/// <summary>
/// 一键流水线的阶段。顺序由 <see cref="AutoStages.Ordered"/> 固定：
/// 识别 → 分析 → 能力评估 → 策略选择 → 依赖解析 → 方案 → 生成 → 构建 →
/// 安装前检查 → 备份 → 安装 → 运行期验证 → 报告。
///
/// <para>
/// 与旧的七步目录（00-detect..06-verify）是映射关系，不是替代：
/// 每个阶段仍把产物写进 games/&lt;slug&gt;/0X-*，一键流水线额外的状态与事件写在 games/&lt;slug&gt;/auto/。
/// </para>
/// </summary>
public enum AutoStage
{
    Detect = 0,
    Analyze = 1,
    Capability = 2,
    Strategy = 3,
    Dependencies = 4,
    Plan = 5,
    Generate = 6,
    Build = 7,
    Preflight = 8,
    Backup = 9,
    Install = 10,
    Verify = 11,
    Report = 12,
}

public static class AutoStages
{
    /// <summary>固定执行顺序。报告永远最后。</summary>
    public static readonly IReadOnlyList<AutoStage> Ordered = new[]
    {
        AutoStage.Detect,
        AutoStage.Analyze,
        AutoStage.Capability,
        AutoStage.Strategy,
        AutoStage.Dependencies,
        AutoStage.Plan,
        // 安装前检查前移到生成/构建之前：游戏是否在跑、空间、旧覆盖层冲突都应在耗时工作前发现。
        AutoStage.Preflight,
        AutoStage.Generate,
        AutoStage.Build,
        AutoStage.Backup,
        AutoStage.Install,
        AutoStage.Verify,
        AutoStage.Report,
    };

    /// <summary>安装开始后失败的阶段才需要外部回滚。</summary>
    public static bool IsAfterOrAtInstall(AutoStage stage) => stage >= AutoStage.Install;

    public static string WireName(this AutoStage stage) => stage.ToString().ToLowerInvariant();

    public static string DisplayName(this AutoStage stage) => stage switch
    {
        AutoStage.Detect => "识别引擎",
        AutoStage.Analyze => "分析游戏结构",
        AutoStage.Capability => "无障碍能力评估",
        AutoStage.Strategy => "选择适配策略",
        AutoStage.Dependencies => "解析依赖",
        AutoStage.Plan => "规划补丁点",
        AutoStage.Generate => "生成补丁工程",
        AutoStage.Build => "构建补丁",
        AutoStage.Preflight => "安装前检查",
        AutoStage.Backup => "安装前备份",
        AutoStage.Install => "安装补丁",
        AutoStage.Verify => "运行期验证",
        AutoStage.Report => "生成结果报告",
        _ => stage.ToString(),
    };
}

/// <summary>单阶段状态。WaitingForHuman 不是失败：流水线停住等人，可 resume。</summary>
public enum AutoStageStatus
{
    Pending = 0,
    Running = 1,
    Succeeded = 2,
    Failed = 3,
    Skipped = 4,
    WaitingForHuman = 5,
    Cancelled = 6,
}

/// <summary>整次一键流水线状态。</summary>
public enum AutoRunStatus
{
    NotStarted = 0,
    Running = 1,
    Completed = 2,

    /// <summary>自动检查通过，但仍有人工体验验收待办（例如“听 3 句台词”）。</summary>
    CompletedWithTodos = 3,

    /// <summary>缺少依赖/能力/人工确认，流水线停下等待人工，可用 --resume 继续。</summary>
    NeedsHuman = 4,

    /// <summary>技术失败且无法安全自动修复。</summary>
    Failed = 5,

    /// <summary>失败后已回滚补丁。</summary>
    RolledBack = 6,

    Cancelled = 7,

    /// <summary>--dry-run：只做到方案，不写游戏目录。</summary>
    DryRunCompleted = 8,
}

public enum AutoTodoCategory
{
    Dependency = 0,
    Environment = 1,
    Capability = 2,
    Strategy = 3,
    GameSpecific = 4,
    Verification = 5,
    Interrupted = 6,
    Manual = 7,
    Install = 8,
}

/// <summary>人工待办：必须说明缺什么证据/能力、用户可以做什么，禁止“假装成功”。</summary>
public sealed class AutoTodo
{
    public string Id { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string? Detail { get; set; }

    public AutoTodoCategory Category { get; set; } = AutoTodoCategory.Manual;

    /// <summary>阻断性待办：未处理前流水线不应继续安装/不应宣称成功。</summary>
    public bool Blocking { get; set; }

    /// <summary>证据或依据（文件路径、命令输出摘要、文档章节）。</summary>
    public List<string> Evidence { get; set; } = new();

    /// <summary>可直接复制执行的命令（不含游戏原文/版权内容）。</summary>
    public string? SuggestedCommand { get; set; }

    public string? SuggestedAction { get; set; }

    public static AutoTodo Create(
        string id,
        string title,
        string? detail = null,
        AutoTodoCategory category = AutoTodoCategory.Manual,
        bool blocking = false,
        string? suggestedCommand = null,
        string? suggestedAction = null,
        IEnumerable<string>? evidence = null)
        => new()
        {
            Id = id,
            Title = title,
            Detail = detail,
            Category = category,
            Blocking = blocking,
            SuggestedCommand = suggestedCommand,
            SuggestedAction = suggestedAction,
            Evidence = evidence?.ToList() ?? new List<string>(),
        };
}

/// <summary>阶段执行结果。Status 是唯一真相：不允许用“空数据 + ok”暗示成功。</summary>
public sealed class AutoStageResult
{
    public AutoStageStatus Status { get; set; } = AutoStageStatus.Failed;

    public string Summary { get; set; } = string.Empty;

    public ForgeError? Error { get; set; }

    public List<AutoTodo> Todos { get; set; } = new();

    /// <summary>本阶段产物路径（工作区内的绝对路径；供报告与续跑使用）。</summary>
    public List<string> Artifacts { get; set; } = new();

    /// <summary>机器可读摘要（只放路径/计数/布尔，不放游戏原文）。</summary>
    public Dictionary<string, string> Data { get; set; } = new(StringComparer.Ordinal);

    /// <summary>是否值得重试（仅瞬时 IO/进程问题；业务失败不应重试）。</summary>
    public bool Retryable { get; set; }

    public static AutoStageResult Succeeded(string summary, IEnumerable<string>? artifacts = null)
        => new() { Status = AutoStageStatus.Succeeded, Summary = summary, Artifacts = artifacts?.ToList() ?? new() };

    public static AutoStageResult Skipped(string summary, string? reason = null)
        => new()
        {
            Status = AutoStageStatus.Skipped,
            Summary = summary,
            Data = reason is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal) { ["reason"] = reason },
        };

    public static AutoStageResult WaitingForHuman(string summary, IEnumerable<AutoTodo> todos)
        => new()
        {
            Status = AutoStageStatus.WaitingForHuman,
            Summary = summary,
            Todos = todos.ToList(),
        };

    public static AutoStageResult Failed(ForgeError error, bool retryable = false, IEnumerable<AutoTodo>? todos = null)
        => new()
        {
            Status = AutoStageStatus.Failed,
            Summary = error.Message,
            Error = error,
            Retryable = retryable,
            Todos = todos?.ToList() ?? new(),
        };

    public static AutoStageResult Cancelled(string summary) => new() { Status = AutoStageStatus.Cancelled, Summary = summary };
}

/// <summary>阶段处理器。一个阶段一个实现，禁止把整条流水线写进一个函数。</summary>
public interface IAutoStageHandler
{
    AutoStage Stage { get; }

    Task<AutoStageResult> ExecuteAsync(AutoStageContext context, CancellationToken cancellationToken);
}

/// <summary>回滚处理器：失败发生在安装之后时由 Runner 调用（先备份后写盘由部署器负责）。</summary>
public interface IAutoRollbackHandler
{
    Task<AutoStageResult> RollbackAsync(AutoStageContext context, CancellationToken cancellationToken);
}

/// <summary>阶段上下文。Bag 用于进程内传递上一阶段的强类型产物（AnalysisReport/PatchPlan 等）。</summary>
public sealed class AutoStageContext
{
    public AutoStageContext(
        AutoPipelineOptions options,
        AutoRunState state,
        Dictionary<string, object?> bag,
        Action<string>? progress,
        Action<AutoStage, string>? log)
    {
        Options = options;
        State = state;
        Bag = bag;
        Progress = progress;
        Log = log;
    }

    public AutoPipelineOptions Options { get; }

    public AutoRunState State { get; }

    public Dictionary<string, object?> Bag { get; }

    /// <summary>实时进度（供 CLI/GUI 消费，不落盘）。</summary>
    public Action<string>? Progress { get; }

    /// <summary>结构化日志（Runner 落 events.jsonl）。</summary>
    public Action<AutoStage, string>? Log { get; }

    public string GameDirectory => Options.GamePath;

    public string WorkspaceRoot => Options.WorkspaceRoot;

    public string Slug => State.GameSlug;
}

/// <summary>一键流水线选项。默认值面向“用户只给游戏目录”。</summary>
public sealed class AutoPipelineOptions
{
    public string GamePath { get; set; } = string.Empty;

    public string WorkspaceRoot { get; set; } = string.Empty;

    /// <summary>从上次中断/失败处继续（读取 auto/state.json）。</summary>
    public bool Resume { get; set; }

    /// <summary>只做到方案：不生成、不构建、不写游戏目录。</summary>
    public bool DryRun { get; set; }

    /// <summary>允许覆盖/重装（透传给 deployer 的 AllowRedeploy）。</summary>
    public bool Force { get; set; }

    /// <summary>非交互模式下对“需要确认”的节点视为已同意（自动安装不需要交互确认）。</summary>
    public bool Yes { get; set; }

    /// <summary>安装前要求一次显式确认；未给 --yes 时流水线停在 WaitingForHuman。</summary>
    public bool ConfirmBeforeInstall { get; set; }

    /// <summary>验证阶段允许自动启动游戏并等待语音日志（试验性；默认关闭，避免误启动）。</summary>
    public bool LaunchGame { get; set; }

    /// <summary>失败后自动回滚已安装补丁（默认开启）。</summary>
    public bool RollbackOnFailure { get; set; } = true;

    /// <summary>每个阶段最多尝试次数（含首次）。</summary>
    public int MaxStageAttempts { get; set; } = 2;

    /// <summary>允许联网下载依赖（默认关闭；只有显式 --yes 且依赖可自动下载时才尝试）。</summary>
    public bool AllowNetwork { get; set; }

    public string? SpeechLogPath { get; set; }

    public string? SpeechRuntimePath { get; set; }

    public string? BepInExPath { get; set; }

    public bool Advanced { get; set; }

    public Dictionary<string, string> OptionOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>测试注入用：固定 runId（为空时 Runner 自动生成）。</summary>
    public string? RunId { get; set; }

    /// <summary>单阶段超时（为空不设超时；构建阶段由内部进程超时负责）。</summary>
    public TimeSpan? StageTimeout { get; set; }
}

/// <summary>阶段记录（落 state.json）。</summary>
public sealed class AutoStageState
{
    public AutoStage Stage { get; set; }

    public AutoStageStatus Status { get; set; } = AutoStageStatus.Pending;

    public int Attempts { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    public string? Summary { get; set; }

    public ForgeError? Error { get; set; }

    public List<AutoTodo> Todos { get; set; } = new();

    public List<string> Artifacts { get; set; } = new();

    public Dictionary<string, string> Data { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>整次运行状态（落 games/&lt;slug&gt;/auto/state.json；断点续跑的唯一依据）。</summary>
public sealed class AutoRunState
{
    public int SchemaVersion { get; set; } = 1;

    public string RunId { get; set; } = string.Empty;

    public string GamePath { get; set; } = string.Empty;

    public string GameSlug { get; set; } = string.Empty;

    public string WorkspaceRoot { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    public AutoRunStatus Status { get; set; } = AutoRunStatus.NotStarted;

    public AutoStage? CurrentStage { get; set; }

    public int ResumeCount { get; set; }

    public bool DryRun { get; set; }

    public List<AutoStageState> Stages { get; set; } = new();

    public List<AutoTodo> Todos { get; set; } = new();

    public CapabilityProfile? Capability { get; set; }

    public AutoStrategy? Strategy { get; set; }

    public DependencyResolutionReport? Dependencies { get; set; }

    public AutoDiagnosis? Diagnosis { get; set; }

    public string? InstallTransactionId { get; set; }

    public ForgeError? Failure { get; set; }

    public string? Message { get; set; }

    public string? ReportJsonPath { get; set; }

    public string? ReportMarkdownPath { get; set; }

    /// <summary>事件序号游标；续跑后从上次继续，保证 events.jsonl 的 sequence 单调。</summary>
    public long EventSequence { get; set; }

    /// <summary>本次运行实际生效的关键选项快照（不含敏感信息）。</summary>
    public Dictionary<string, string> Options { get; set; } = new(StringComparer.Ordinal);

    public AutoStageState Stage(AutoStage stage)
    {
        var record = Stages.FirstOrDefault(s => s.Stage == stage);
        if (record is null)
        {
            record = new AutoStageState { Stage = stage };
            Stages.Add(record);
        }

        return record;
    }

    public bool IsStageDone(AutoStage stage)
        => Stage(stage).Status is AutoStageStatus.Succeeded or AutoStageStatus.Skipped;

    public static AutoRunState Create(
        string runId,
        string gamePath,
        string slug,
        string workspaceRoot,
        bool dryRun,
        DateTimeOffset now,
        AutoPipelineOptions? options = null)
    {
        var state = new AutoRunState
        {
            RunId = runId,
            GamePath = gamePath,
            GameSlug = slug,
            WorkspaceRoot = workspaceRoot,
            CreatedAt = now,
            UpdatedAt = now,
            DryRun = dryRun,
            Status = AutoRunStatus.NotStarted,
            Stages = AutoStages.Ordered.Select(stage => new AutoStageState { Stage = stage }).ToList(),
        };

        if (options is not null)
        {
            state.Options["dryRun"] = options.DryRun ? "true" : "false";
            state.Options["force"] = options.Force ? "true" : "false";
            state.Options["advanced"] = options.Advanced ? "true" : "false";
            state.Options["allowNetwork"] = options.AllowNetwork ? "true" : "false";
            state.Options["launchGame"] = options.LaunchGame ? "true" : "false";
            state.Options["confirmBeforeInstall"] = options.ConfirmBeforeInstall ? "true" : "false";
        }

        return state;
    }
}

/// <summary>事件类型。写 auto/events.jsonl，GUI/MCP 可 tail 它做实时进度。</summary>
public enum AutoEventKind
{
    RunStarted = 0,
    RunResumed = 1,
    StageStarted = 2,
    StageRetry = 3,
    StageFinished = 4,
    TodoRaised = 5,
    RollbackStarted = 6,
    RollbackFinished = 7,
    RunFinished = 8,
    Progress = 9,
}

public sealed class AutoEvent
{
    public long Sequence { get; set; }

    public string RunId { get; set; } = string.Empty;

    public DateTimeOffset Timestamp { get; set; }

    public AutoEventKind Kind { get; set; }

    public AutoStage? Stage { get; set; }

    public string? Status { get; set; }

    public string Message { get; set; } = string.Empty;

    public Dictionary<string, string>? Data { get; set; }
}

public sealed class AutoRunResult
{
    public required AutoRunState State { get; init; }

    public int ExitCode { get; init; }

    public string Message { get; init; } = string.Empty;
}

/// <summary>运行状态的退出码映射：0 成功；3 需人工；4 不支持；5 部分成功/已回滚；130 取消；1 失败。</summary>
public static class AutoExitCodes
{
    public const int Success = 0;
    public const int InternalError = 1;
    public const int NeedsHuman = 3;
    public const int Unsupported = 4;
    public const int Partial = 5;
    public const int Cancelled = 130;

    public static int FromStatus(AutoRunStatus status, ForgeError? failure = null)
    {
        if (status == AutoRunStatus.Failed
            && string.Equals(failure?.Code, ForgeErrorCodes.EngineUnsupported, StringComparison.Ordinal))
        {
            return Unsupported;
        }

        return status switch
        {
            AutoRunStatus.Completed or AutoRunStatus.DryRunCompleted => Success,
            AutoRunStatus.CompletedWithTodos => Partial,
            AutoRunStatus.NeedsHuman => NeedsHuman,
            AutoRunStatus.Failed => InternalError,
            AutoRunStatus.RolledBack => Partial,
            AutoRunStatus.Cancelled => Cancelled,
            _ => InternalError,
        };
    }
}

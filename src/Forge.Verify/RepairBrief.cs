namespace GalA11yForge.Verify;

/// <summary>
/// <c>forge diagnose</c> 的输入：工作区 + 游戏标识，可选语音日志。
/// 所有字段只用于定位证据；简报里不会回写台词、CG 路径或用户名。
/// </summary>
public sealed class RepairBriefInput
{
    /// <summary>工作区根目录（<c>--workspace</c>）。</summary>
    public string WorkspaceRoot { get; set; } = string.Empty;

    /// <summary>游戏标识（workspace/games/&lt;slug&gt;）。</summary>
    public string Slug { get; set; } = string.Empty;

    /// <summary>游戏安装目录（<c>--game</c>）；用于生成可执行的重跑命令。</summary>
    public string? GamePath { get; set; }

    /// <summary>引擎标识（可选；缺省时从 00-detect/detect.json 读取）。</summary>
    public string? Engine { get; set; }

    /// <summary>本次运行产生的语音日志（<c>--speech-log</c>），可选。</summary>
    public string? SpeechLogPath { get; set; }

    /// <summary>
    /// 当前 forge 可执行文件路径（CLI 自动传入）。用于把 next/rerun/acceptance 命令写成
    /// 可直接复制执行的形式（<c>&amp; "C:\...\forge.exe" build ...</c>），避免“裸 forge”在没配 PATH 时命令找不到。
    /// 为 null 时退回 <c>forge</c>（便于测试与库调用）。
    /// </summary>
    public string? ForgeExecutablePath { get; set; }

    /// <summary>预留：更深入的分析（当前实现不读取）。</summary>
    public bool Advanced { get; set; }
}

/// <summary>
/// 修复简报里的一个问题。证据只允许计数、钩子名、阶段产物相对路径与正则，
/// 不允许台词原文、CG 路径、用户名或绝对路径。
/// </summary>
public sealed class RepairProblem
{
    /// <summary>稳定 id，例如 <c>hooks-not-mounted</c>。</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>严重级：P0 阻断 / P1 重要 / P2 提示。</summary>
    public string Severity { get; set; } = "P1";

    /// <summary>中文一句话标题。</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>证据：计数、相对路径、钩子名，绝不包含台词原文。</summary>
    public List<string> Evidence { get; set; } = new();

    /// <summary>根因候选，按可能性排序。</summary>
    public List<string> Causes { get; set; } = new();

    /// <summary>修复类型：tuning | code | reinstall | manual。</summary>
    public string FixKind { get; set; } = "manual";

    /// <summary>code 修复时的目标文件（相对生成工程/工作区）。</summary>
    public string? TargetFile { get; set; }

    /// <summary>code 修复时的定位锚点（类/方法/文件名+行号）。</summary>
    public string? Anchor { get; set; }

    /// <summary>tuning 修复时可直接粘贴进 tuning.json 的 JSON 片段。</summary>
    public string? TuningSnippet { get; set; }

    /// <summary>修完后重跑的命令（方言与 <c>forge</c> CLI 一致）。</summary>
    public List<string> RerunCommands { get; set; } = new();

    /// <summary>验收命令：最后一步应能通过这些命令确认修好。</summary>
    public List<string> AcceptanceCommands { get; set; } = new();
}

/// <summary>
/// AI 微调闭环的机器可读修复简报（同时生成 REPAIR.md 给人读）。
/// </summary>
public sealed class RepairBrief
{
    /// <summary>简报结构版本。</summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>生成时间（UTC，ISO-8601）。</summary>
    public string GeneratedAtUtc { get; set; } = string.Empty;

    /// <summary>游戏标识。</summary>
    public string GameSlug { get; set; } = string.Empty;

    /// <summary>引擎标识（未识别时为空）。</summary>
    public string? Engine { get; set; }

    /// <summary>当前卡住的阶段：detect/analyze/generate/build/deploy/verify。</summary>
    public string Stage { get; set; } = "unknown";

    /// <summary>中文一句话摘要。</summary>
    public string Summary { get; set; } = string.Empty;

    /// <summary>按流水线顺序发现的问题。</summary>
    public List<RepairProblem> Problems { get; set; } = new();

    /// <summary>建议的下一步命令（按执行顺序）。</summary>
    public List<string> NextCommands { get; set; } = new();

    /// <summary>
    /// 命令前缀（可复制执行的 forge 可执行文件，例如 <c>&amp; "C:\...\forge.exe"</c>）；
    /// 人读版用它把正文里的命令写成同一形式，避免“裸 forge”在没配 PATH 时找不到。
    /// </summary>
    public string CommandPrefix { get; set; } = "forge";

    /// <summary>本工具没有证据、无法判断的项（不假装成功）。</summary>
    public List<string> Unverified { get; set; } = new();
}

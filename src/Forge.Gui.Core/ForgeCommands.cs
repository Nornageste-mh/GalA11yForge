namespace GalA11yForge.Gui.Core;

/// <summary>
/// GUI 暴露的命令。与 CLI 一一对应：<see cref="ForgeCommandKind.Rollback"/> 复用 verify 并追加 --rollback。
/// </summary>
public enum ForgeCommandKind
{
    Detect = 0,
    Analyze = 1,
    Generate = 2,
    Build = 3,
    Install = 4,
    Verify = 5,
    Doctor = 6,
    Rollback = 7,
    Report = 8,

    /// <summary>0.2.87：沿用 03-generate 里被改过的工程直接构建（CLI `build --reuse`）。</summary>
    BuildReuse = 9,

    /// <summary>0.2.87：失败后生成修复简报（CLI `diagnose`）。</summary>
    Diagnose = 10,

    /// <summary>0.2.90：一键流水线（CLI `auto`），自动完成识别到报告的全部阶段。</summary>
    Auto = 11,

    /// <summary>0.2.90：从上次断点继续一键流水线（CLI `auto --resume`）。</summary>
    AutoResume = 12,
}

/// <summary>一条命令的可读描述与安全属性。WritesToGame 决定是否需要二次确认。</summary>
public sealed record ForgeCommandDescriptor(
    ForgeCommandKind Kind,
    string CliName,
    string Title,
    bool RequiresGame,
    bool WritesToGame,
    bool RequiresConfirmation,
    bool SupportsForce,
    string Description,
    string AccessibleDescription)
{
    /// <summary>命令 + 固定追加参数，用于构造命令行。</summary>
    public IReadOnlyList<string> FixedArguments => Kind switch
    {
        ForgeCommandKind.Rollback => new[] { "--rollback" },
        ForgeCommandKind.BuildReuse => new[] { "--reuse" },
        ForgeCommandKind.AutoResume => new[] { "--resume" },
        _ => Array.Empty<string>(),
    };
}

public static class ForgeCommands
{
    public static readonly ForgeCommandDescriptor Detect = new(
        ForgeCommandKind.Detect,
        "detect",
        "识别引擎",
        RequiresGame: true,
        WritesToGame: false,
        RequiresConfirmation: false,
        SupportsForce: false,
        Description: "只读扫描游戏目录，识别 Ren'Py / Unity 等引擎与版本。",
        AccessibleDescription: "识别引擎：只读扫描游戏目录，不会写入任何文件。Alt 加 D。");

    public static readonly ForgeCommandDescriptor Analyze = new(
        ForgeCommandKind.Analyze,
        "analyze",
        "分析文本",
        RequiresGame: true,
        WritesToGame: false,
        RequiresConfirmation: false,
        SupportsForce: false,
        Description: "分析文本管线，产出文本候选与覆盖声明；只读游戏目录，结果写工作区。",
        AccessibleDescription: "分析文本：只读游戏目录，结果写入工作区。Alt 加 A。");

    public static readonly ForgeCommandDescriptor Generate = new(
        ForgeCommandKind.Generate,
        "generate",
        "生成工程 Demo",
        RequiresGame: true,
        WritesToGame: false,
        RequiresConfirmation: false,
        SupportsForce: false,
        Description: "把分析结果生成补丁工程 Demo，写入工作区。",
        AccessibleDescription: "生成补丁工程 Demo：只写工作区。Alt 加 G。");

    public static readonly ForgeCommandDescriptor Build = new(
        ForgeCommandKind.Build,
        "build",
        "构建补丁",
        RequiresGame: true,
        WritesToGame: false,
        RequiresConfirmation: false,
        SupportsForce: false,
        Description: "生成工程 Demo 并 dotnet build，产物留在工作区。",
        AccessibleDescription: "构建补丁：只写工作区，需要本机 .NET SDK。Alt 加 B。");

    /// <summary>0.2.87：生成工程被改过之后，用这个入口直接构建，不再重新生成覆盖改动。</summary>
    public static readonly ForgeCommandDescriptor BuildReuse = new(
        ForgeCommandKind.BuildReuse,
        "build",
        "复用构建",
        RequiresGame: true,
        WritesToGame: false,
        RequiresConfirmation: false,
        SupportsForce: false,
        Description: "沿用 03-generate 里你改过的工程直接构建，不重新生成（CLI：build --reuse）。",
        AccessibleDescription:
            "复用构建：沿用你改过的生成工程直接构建，不重新生成、不覆盖改动；构建产物只写工作区。Alt 加 U。");

    public static readonly ForgeCommandDescriptor Install = new(
        ForgeCommandKind.Install,
        "install",
        "安装补丁",
        RequiresGame: true,
        WritesToGame: true,
        RequiresConfirmation: true,
        SupportsForce: true,
        Description: "把补丁部署进游戏目录；部署前逐文件备份，可回滚。",
        AccessibleDescription: "安装补丁：会写入游戏目录，执行前需要确认。Alt 加 I。");

    public static readonly ForgeCommandDescriptor Report = new(
        ForgeCommandKind.Report,
        "report",
        "分析报告",
        RequiresGame: true,
        WritesToGame: false,
        RequiresConfirmation: false,
        SupportsForce: false,
        Description: "把分析结果（包括未知引擎的 Ghidra 高级分析）导出成 Markdown/JSON 报告与人工待办清单；只写工作区。",
        AccessibleDescription: "分析报告：导出报告与人工待办清单，只写工作区，不改游戏目录。Alt 加 P。");

    public static readonly ForgeCommandDescriptor Verify = new(
        ForgeCommandKind.Verify,
        "verify",
        "安装后自检",
        RequiresGame: true,
        WritesToGame: false,
        RequiresConfirmation: false,
        SupportsForce: true,
        Description: "安装后的初检：检查部署清单、备份与插件文件是否就位。",
        AccessibleDescription: "安装后自检：检查部署结果，不修改游戏目录。Alt 加 Y。");

    /// <summary>0.2.87：失败后读工作区阶段产物（和可选的语音日志），产出修复简报。</summary>
    public static readonly ForgeCommandDescriptor Diagnose = new(
        ForgeCommandKind.Diagnose,
        "diagnose",
        "诊断/修复简报",
        RequiresGame: true,
        WritesToGame: false,
        RequiresConfirmation: false,
        SupportsForce: false,
        Description: "读取工作区阶段产物与可选的语音日志，生成修复简报（REPAIR.md）与下一步命令；只写工作区。",
        AccessibleDescription:
            "诊断/修复简报：执行失败后用它定位问题，产出修复简报和下一步命令；只写工作区，不改游戏目录。Alt 加 K。");

    public static readonly ForgeCommandDescriptor Doctor = new(
        ForgeCommandKind.Doctor,
        "doctor",
        "环境自检",
        RequiresGame: false,
        WritesToGame: false,
        RequiresConfirmation: false,
        SupportsForce: false,
        Description: "检查运行时、工作区可写性与适配器注册表；不需要游戏目录。",
        AccessibleDescription: "环境自检：检查 .NET 运行时、工作区与适配器，不需要游戏目录。Alt 加 V。");

    /// <summary>0.2.90：一键流水线。会写游戏目录（自动安装），所以必须二次确认。</summary>
    public static readonly ForgeCommandDescriptor Auto = new(
        ForgeCommandKind.Auto,
        "auto",
        "一键流水线",
        RequiresGame: true,
        WritesToGame: true,
        RequiresConfirmation: true,
        SupportsForce: true,
        Description: "一条命令完成：识别→分析→能力评估→策略→依赖→方案→生成→构建→安装前检查→备份→安装→验证→报告；自动决策，搞不定时停下给人工待办。",
        AccessibleDescription:
            "一键流水线：自动完成识别到结果报告的全部阶段；会写入游戏目录，执行前需要确认。失败时会自动回滚并给出报告。Alt 加 W。");

    /// <summary>0.2.90：从上次停住的地方继续（CLI `auto --resume`），不会重跑已完成阶段。</summary>
    public static readonly ForgeCommandDescriptor AutoResume = new(
        ForgeCommandKind.AutoResume,
        "auto",
        "续跑流水线",
        RequiresGame: true,
        WritesToGame: true,
        RequiresConfirmation: true,
        SupportsForce: true,
        Description: "从上次一键流水线的断点继续：已完成阶段跳过，只重跑未完成阶段；不会从头再来。",
        AccessibleDescription:
            "续跑流水线：从上次停住或失败的位置继续，已完成的阶段不会重跑；可能写入游戏目录，执行前需要确认。Alt 加 Z。");

    public static readonly ForgeCommandDescriptor Rollback = new(
        ForgeCommandKind.Rollback,
        "verify",
        "回滚补丁",
        RequiresGame: true,
        WritesToGame: true,
        RequiresConfirmation: true,
        SupportsForce: true,
        Description: "按安装清单从游戏目录移除补丁并还原备份。",
        AccessibleDescription: "回滚补丁：会改写游戏目录，执行前需要确认。Alt 加 R。");

    /// <summary>界面按钮顺序（与 Tab 顺序一致）：第一行识别→分析→生成→构建→复用构建→报告；第二行安装→自检→诊断→环境自检→回滚；第三行一键流水线→续跑流水线。</summary>
    public static IReadOnlyList<ForgeCommandDescriptor> AllOrdered { get; } = new[]
    {
        Detect,
        Analyze,
        Generate,
        Build,
        BuildReuse,
        Report,
        Install,
        Verify,
        Diagnose,
        Doctor,
        Rollback,
        Auto,
        AutoResume,
    };

    /// <summary>「一键」只跑不写游戏目录的四步，避免误装。</summary>
    public static IReadOnlyList<ForgeCommandKind> OneClickSequence { get; } = new[]
    {
        ForgeCommandKind.Detect,
        ForgeCommandKind.Analyze,
        ForgeCommandKind.Generate,
        ForgeCommandKind.Build,
    };

    /// <summary>
    /// Ren'Py 的一键序列：生成之后不需要构建（Ren'Py 走覆盖层部署），
    /// 继续构建只会得到「没有 dotnet 构建器」的错误；所以改成 生成 → 安装 → 自检。
    /// 安装仍会先弹确认框（默认「否」），不确认就不写游戏目录。
    /// </summary>
    public static IReadOnlyList<ForgeCommandKind> RenpyOneClickSequence { get; } = new[]
    {
        ForgeCommandKind.Detect,
        ForgeCommandKind.Analyze,
        ForgeCommandKind.Generate,
        ForgeCommandKind.Install,
        ForgeCommandKind.Verify,
    };

    /// <summary>
    /// Rpg Maker MV/MZ 的一键序列：和 Ren'Py 一样没有 dotnet 构建步骤（纯 JS 插件），
    /// 继续构建只会得到「没有 dotnet 构建器」的错误；所以改成 生成 → 安装 → 自检。
    /// 安装仍会先弹确认框（默认「否」），不确认就不写游戏目录。
    /// </summary>
    public static IReadOnlyList<ForgeCommandKind> RpgMakerOneClickSequence { get; } = new[]
    {
        ForgeCommandKind.Detect,
        ForgeCommandKind.Analyze,
        ForgeCommandKind.Generate,
        ForgeCommandKind.Install,
        ForgeCommandKind.Verify,
    };

    /// <summary>
    /// TyranoScript 的一键序列：纯 JS 注入（NW.js），同样没有 dotnet 构建步骤，
    /// 所以「构建」换成「安装」；安装仍会先弹确认框（默认「否」），不确认就不写游戏目录。
    /// </summary>
    public static IReadOnlyList<ForgeCommandKind> TyranoOneClickSequence { get; } = new[]
    {
        ForgeCommandKind.Detect,
        ForgeCommandKind.Analyze,
        ForgeCommandKind.Generate,
        ForgeCommandKind.Install,
        ForgeCommandKind.Verify,
    };

    /// <summary>引擎家族是否 Ren'Py（大小写不敏感；未知/null 返回 false）。</summary>
    public static bool IsRenpy(string? engineFamily)
        => string.Equals(engineFamily?.Trim(), "renpy", StringComparison.OrdinalIgnoreCase);

    /// <summary>引擎家族是否 RPG Maker MV/MZ（含 MV/MZ 结构冲突标记）。</summary>
    public static bool IsRpgMaker(string? engineFamily)
    {
        var value = engineFamily?.Trim();
        return string.Equals(value, "rpgmaker_mv", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "rpgmaker_mz", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "rpgmaker_mv_mz", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>引擎家族是否 TyranoScript（大小写不敏感；未知/null 返回 false）。</summary>
    public static bool IsTyrano(string? engineFamily)
        => string.Equals(engineFamily?.Trim(), "tyranoscript", StringComparison.OrdinalIgnoreCase);

    /// <summary>按引擎挑一键序列：Ren'Py / RPG Maker / TyranoScript 跳过 Build 步，其它引擎保持原四步。</summary>
    public static IReadOnlyList<ForgeCommandKind> OneClickSequenceFor(string? engineFamily)
        => IsRenpy(engineFamily) || IsRpgMaker(engineFamily) || IsTyrano(engineFamily)
            ? RenpyOneClickSequence
            : OneClickSequence;

    public static ForgeCommandDescriptor Of(ForgeCommandKind kind) => kind switch
    {
        ForgeCommandKind.Detect => Detect,
        ForgeCommandKind.Analyze => Analyze,
        ForgeCommandKind.Generate => Generate,
        ForgeCommandKind.Build => Build,
        ForgeCommandKind.Report => Report,
        ForgeCommandKind.Install => Install,
        ForgeCommandKind.Verify => Verify,
        ForgeCommandKind.Doctor => Doctor,
        ForgeCommandKind.Rollback => Rollback,
        ForgeCommandKind.BuildReuse => BuildReuse,
        ForgeCommandKind.Diagnose => Diagnose,
        ForgeCommandKind.Auto => Auto,
        ForgeCommandKind.AutoResume => AutoResume,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未知命令。"),
    };
}

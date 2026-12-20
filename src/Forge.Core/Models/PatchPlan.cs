namespace GalA11yForge.Core.Models;

/// <summary>路线分级：A 自动通过、B 自动+人工确认、C 半自动、D 不支持。</summary>
public enum PlanRoute
{
    Automatic = 0,
    AutomaticWithConfirmation = 1,
    SemiAutomatic = 2,
    Unsupported = 3,
}

/// <summary>补丁方案的目标信息。</summary>
public sealed class PlanTarget
{
    public string? GamePath { get; set; }

    /// <summary>引擎 id，与 EngineDetection.Family 一致。</summary>
    public string Engine { get; set; } = "unknown";

    public string? EngineVersion { get; set; }

    public int Bitness { get; set; }
}

/// <summary>
/// 补丁方案（02-decide/plan.json）。包含目标、补丁点、计划生成物、风险、人工待办；
/// 任何“机器搞不定”的部分必须进入 ManualTodo，而不是硬编码猜测。
/// </summary>
public sealed class PatchPlan
{
    public int SchemaVersion { get; set; } = 1;

    public string? GameSlug { get; set; }

    public PlanRoute Route { get; set; } = PlanRoute.Unsupported;

    public PlanTarget Target { get; set; } = new();

    /// <summary>规划置信度 0..1。</summary>
    public double Confidence { get; set; }

    public List<PatchPoint> PatchPoints { get; set; } = new();

    public List<GeneratedArtifact> Artifacts { get; set; } = new();

    public List<RiskItem> Risks { get; set; } = new();

    public List<ManualTodoItem> ManualTodo { get; set; } = new();

    /// <summary>
    /// 生成阶段生效设置（A2/A4）：maxHooks 与 allowMissingHook。plan.json 记录后，
    /// generate/build/install 从 plan 继承，不必每个子命令重复传参。
    /// </summary>
    public PlanGenerationSettings Generation { get; set; } = new();

    /// <summary>
    /// 不阻断生成、但用户必须看到的警告（A2：第 7 个 addHook 被 maxHooks 截断等）。
    /// plan.json 里可见，plan/generate/build/install 都会打印。
    /// </summary>
    public List<string> Warnings { get; set; } = new();

    /// <summary>
    /// 被截断/跳过的钩子（A2），带 target/reason：plan 阶段记 tuning addHooks 超限，
    /// 生成阶段追加解析失败/无可读文本形参等，generation.json 的 skipped_hooks_json 由此而来。
    /// </summary>
    public List<SkippedHook> SkippedHooks { get; set; } = new();

    /// <summary>
    /// 0.2.92：基于游戏占用键扫描分配的无障碍热键清单；已被游戏占用的键会自动跳过。
    /// 为 null 表示调用方未提供占用键扫描信息（生成器退回默认热键）。
    /// </summary>
    public List<Keyboard.AllocatedHotkey>? Hotkeys { get; set; }
}

namespace GalA11yForge.Core.Models;

/// <summary>
/// plan 记录下来的“生成阶段设置”：generate/build/install 从 plan.json 继承，不必每个子命令重复传参。
/// 目前只承载两项会改变生成结果、且过去只能靠 CLI 参数逐段透传的开关。
/// </summary>
public sealed class PlanGenerationSettings
{
    /// <summary>默认最多生成多少个朗读钩子（与 Il2CppPlanner 的默认上限一致）。</summary>
    public const int DefaultMaxHooks = 6;

    public const int MinMaxHooks = 1;

    public const int MaxMaxHooks = 32;

    /// <summary>
    /// 最多生成多少个朗读钩子（1..32）。默认 6；tuning.json 顶层 "maxHooks" 可覆盖。
    /// plan.json 记录生效值，generate/build/install 从 plan 继承，保证四阶段看到同一个上限。
    /// </summary>
    public int MaxHooks { get; set; } = DefaultMaxHooks;

    /// <summary>
    /// 生效的 allowMissingHook：CLI --allow-missing-hook 或 tuning.json 顶层 "allowMissingHook": true。
    /// plan.json 记录后，generate/build/install 重新规划时自动继承（A4：不再需要每段都传一次）。
    /// </summary>
    public bool AllowMissingHook { get; set; }

    /// <summary>
    /// 生成工程额外引用的程序集（B1）：来自 tuning.json 顶层 "extraReferences"。
    /// 只影响 IL2CPP 生成工程的 csproj；缺失的文件由生成器在构建期给 warning，不硬失败。
    /// plan.json 会记录它，generate/build/install 从 plan 继承。
    /// </summary>
    public List<string> ExtraReferences { get; set; } = new();

    /// <summary>把任意来源的 maxHooks 收敛到 1..32。</summary>
    public static int ClampMaxHooks(int value)
        => value < MinMaxHooks ? MinMaxHooks : value > MaxMaxHooks ? MaxMaxHooks : value;
}

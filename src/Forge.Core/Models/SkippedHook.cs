namespace GalA11yForge.Core.Models;

/// <summary>
/// 被截断/跳过的钩子（A2）：plan 阶段（tuning addHooks 超过 maxHooks）和生成阶段
/// （目标解析失败、没有可读文本形参、超过上限等）都要留下结构化记录，
/// 这样 plan.json 与 generation.json 的 skipped_hooks_json 都能说明“第 7 个钩子去哪了”，
/// 不再出现“报新增 1、DLL 哈希不变、没有任何 warning”的静默丢弃。
/// </summary>
public sealed class SkippedHook
{
    /// <summary>对应的补丁点 Id；生成阶段有些点没有 Id 时为 null。</summary>
    public string? PointId { get; set; }

    /// <summary>钩子目标（类型:方法 或 类型::方法），用于用户对照 tuning.json/analysis.json。</summary>
    public string Target { get; set; } = string.Empty;

    /// <summary>机器可读原因：max_hooks / not_interop / parse_failed / no_text_parameter / field_fallback_unavailable / duplicate。</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>中文说明（带修正建议），直接展示给用户。</summary>
    public string? Message { get; set; }

    /// <summary>补丁点置信度（0..1），便于解释截断时保留了谁。</summary>
    public double? Confidence { get; set; }
}

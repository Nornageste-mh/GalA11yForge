namespace GalA11yForge.Core.Models;

public enum PatchPointKind
{
    Hook = 0,
    Config = 1,
    Script = 2,
    Asset = 3,
    Injection = 4,
    Other = 5,
}

/// <summary>补丁点。Target 是具体钩子/配置键/脚本位置；CandidateId 可指向 TextCandidate.Id。</summary>
public sealed class PatchPoint
{
    public string Id { get; set; } = string.Empty;

    public PatchPointKind Kind { get; set; } = PatchPointKind.Other;

    public string Target { get; set; } = string.Empty;

    public string? CandidateId { get; set; }

    /// <summary>0..1 置信度。</summary>
    public double Confidence { get; set; }

    public string Description { get; set; } = string.Empty;

    /// <summary>tuning.json 指定的主朗读出口（生成器优先用它）。</summary>
    public bool IsPrimary { get; set; }

    /// <summary>
    /// 补丁点来源：规划器自动选中时为 null；tuning.json 的 addHooks 生成时为 "tuning"
    /// （A3：analyze 里存在但 plan 未选中的方法可以直接加，plan.json 里要能看出它不是自动选的）。
    /// </summary>
    public string? Source { get; set; }
}

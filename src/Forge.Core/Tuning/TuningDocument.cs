namespace GalA11yForge.Core.Tuning;

/// <summary>
/// games/&lt;slug&gt;/tuning.json（v1）：生成工程之后继续微调补丁方案的入口。
/// 只描述“改哪个钩子”，不得包含游戏台词、资源路径或用户隐私内容。
/// </summary>
public sealed class TuningDocument
{
    /// <summary>只支持 1。</summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>主朗读出口（生成器优先用它）。</summary>
    public TuningMainHook? MainHook { get; set; }

    /// <summary>要删除的补丁点 Id 或 TextCandidate.Id，大小写不敏感。</summary>
    public List<string> DropPoints { get; set; } = new();

    /// <summary>额外追加的钩子；Id 由应用器确定性生成（tuning_001、tuning_002…）。</summary>
    public List<TuningHook> AddHooks { get; set; } = new();
}

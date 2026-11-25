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

    /// <summary>
    /// 最多生成多少个朗读钩子（1..32）。null 表示沿用 plan 里的默认值（6）。
    /// 超出上限的钩子按「主出口 &gt; tuning 手工钩子 &gt; 置信度」排序截断，并在 plan/generation 里留 warning 与 skipped_hooks。
    /// </summary>
    public int? MaxHooks { get; set; }

    /// <summary>
    /// 等价于 CLI --allow-missing-hook，但持久化在 tuning.json 里：plan.json 会记录生效值，
    /// generate/build/install 从 plan 继承，不用每个子命令都再传一次参数（A4）。
    /// </summary>
    public bool? AllowMissingHook { get; set; }

    /// <summary>
    /// 生成工程额外引用的程序集（B1）：例如 "Unity.TextMeshPro.dll"、"UnityEngine.UI.dll"。
    /// 相对 interop 目录，也接受裸文件名或绝对路径；缺失时生成器只发构建期 warning。
    /// </summary>
    public List<string> ExtraReferences { get; set; } = new();
}

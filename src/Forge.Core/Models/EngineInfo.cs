namespace GalA11yForge.Core.Models;

/// <summary>
/// 引擎识别信息（分阶段词汇表里的 EngineInfo）：family 用引擎 id（如 rpgmaker_mv / rpgmaker_mz /
/// rpgmaker_mv_mz / unity_mono），version 读不到写 null 不编造，evidence 保留原始证据行。
/// 与 <see cref="EngineDetection"/> 同构，但字段更少、更适合直接对外序列化（设计文档 §3 的 schema）。
/// </summary>
public sealed class EngineInfo
{
    /// <summary>引擎 id；unknown 表示未识别。</summary>
    public string Family { get; set; } = "unknown";

    /// <summary>静态读到的引擎版本；读不到为 null（不编造）。</summary>
    public string? Version { get; set; }

    /// <summary>位数 32/64；0 表示未知（没有可解析的根目录 exe）。</summary>
    public int Bitness { get; set; }

    /// <summary>置信度 0..1，来自检测候选分。</summary>
    public double Confidence { get; set; }

    /// <summary>证据条目，写成 "file:相对路径"、"measured:…"、"unverified:…"、"scan:…"。</summary>
    public List<string> Evidence { get; set; } = new();

    /// <summary>从检测结论映射；只做字段搬运，不改写证据。</summary>
    public static EngineInfo FromDetection(EngineDetection detection)
    {
        ArgumentNullException.ThrowIfNull(detection);

        return new EngineInfo
        {
            Family = detection.Family,
            Version = detection.Version,
            Bitness = detection.Bitness,
            Confidence = detection.Confidence,
            Evidence = new List<string>(detection.Evidence),
        };
    }

    /// <summary>反向映射回 <see cref="EngineDetection"/>（schemaVersion 固定 1）。</summary>
    public EngineDetection ToDetection() => new()
    {
        SchemaVersion = 1,
        Family = Family,
        Version = Version,
        Bitness = Bitness,
        Confidence = Confidence,
        Evidence = new List<string>(Evidence),
    };
}

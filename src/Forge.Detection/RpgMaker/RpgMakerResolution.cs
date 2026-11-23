using GalA11yForge.Core.Models;
using GalA11yForge.Detection.Internal;

namespace GalA11yForge.Detection.RpgMaker;

/// <summary>
/// RPG Maker MV / MZ 的候选归并（检测后处理，设计文档 §3）：
///
/// 1) 只有 MV 或只有 MZ 命中 → 让专属规则做主结论，并把旧的合并规则 rm_mv_mz 标为 suppressed
///    （R17 仍保留，作为「只看到核心文件、看不到完整布局」时的兜底）；
/// 2) MV 与 MZ 的布局同时成立 → 两个候选都标 suppressed，主结论收敛为
///    <see cref="RpgMakerHookCatalog.ConflictEngine"/>（rpgmaker_mv_mz）、Confidence=0.5、Version=null：
///    报冲突而不是猜版本（任务卡与设计文档都要求不猜）；
/// 3) 都不命中 → 返回 null，交给原有 primary 逻辑。
/// </summary>
internal static class RpgMakerResolution
{
    private const string LegacyCombinedEngine = "rm_mv_mz";

    /// <summary>冲突结论的固定置信度（设计文档 §3）。</summary>
    private const double ConflictConfidence = 0.5;

    /// <summary>
    /// 就地归并候选并返回冲突结论；返回非 null 时调用方应把它当作主结论
    /// （此时没有候选能被安全地当成单一引擎）。
    /// </summary>
    public static EngineDetection? Apply(
        List<DetectionCandidate> ordered,
        GameDirectoryIndex index,
        int evaluatedRules,
        CancellationToken cancellationToken)
    {
        var mv = Find(ordered, RpgMakerHookCatalog.MvEngine);
        var mz = Find(ordered, RpgMakerHookCatalog.MzEngine);
        if (mv is null && mz is null)
        {
            return null;
        }

        var legacy = Find(ordered, LegacyCombinedEngine);

        if (mv is not null && mz is not null)
        {
            var reason =
                "rpgmaker_conflict:MV（www/js/…）与 MZ（js/…）的布局同时命中，无法判定版本，按冲突报 confidence=0.5";
            mv.SuppressedBy ??= reason;
            mz.SuppressedBy ??= reason;
            if (legacy is not null)
            {
                legacy.SuppressedBy ??= reason;
            }

            return BuildConflict(index, mv, mz, ordered, evaluatedRules, cancellationToken);
        }

        // 单命中：专属规则胜出，合并规则只作兜底。
        var winner = mv ?? mz!;
        if (legacy is not null)
        {
            legacy.SuppressedBy ??=
                $"specific:{winner.Engine}（MV/MZ 专属规则已命中，合并规则 {LegacyCombinedEngine} 仅作兜底）";
        }

        return null;
    }

    private static DetectionCandidate? Find(List<DetectionCandidate> ordered, string engineId) =>
        ordered.FirstOrDefault(candidate =>
            string.Equals(candidate.Engine, engineId, StringComparison.OrdinalIgnoreCase));

    private static EngineDetection BuildConflict(
        GameDirectoryIndex index,
        DetectionCandidate mv,
        DetectionCandidate mz,
        List<DetectionCandidate> ordered,
        int evaluatedRules,
        CancellationToken cancellationToken)
    {
        var evidence = new List<string>();
        var mvProbe = ArtifactProbe.Probe(index, mv.Engine, cancellationToken);
        var mzProbe = ArtifactProbe.Probe(index, mz.Engine, cancellationToken);

        foreach (var (candidate, probe) in new[] { (mv, mvProbe), (mz, mzProbe) })
        {
            evidence.Add($"candidate:{candidate.Engine}（rule={candidate.RuleId} score={candidate.Score}）");
            evidence.AddRange(candidate.Evidence);

            var versionLine = probe.Evidence.FirstOrDefault(line =>
                line.StartsWith("measured:version", StringComparison.Ordinal));
            if (versionLine is not null)
            {
                evidence.Add($"candidate:version {candidate.Engine} {versionLine}");
            }
        }

        // 位数只报一次（同一个游戏目录，重复两份反而像两个结论）。
        evidence.AddRange(mvProbe.Evidence.Where(line =>
            line.StartsWith("measured:bitness", StringComparison.Ordinal)
            || line.StartsWith("unverified:bitness", StringComparison.Ordinal)));

        evidence.Add(
            "conflict:rpgmaker_mv 与 rpgmaker_mz 的结构指纹同时成立（MV=www/js/…，MZ=js/…）；"
            + "按设计文档 §3 报冲突并 confidence=0.5，不猜版本、不猜目录结构，请人工确认后再安装");
        evidence.Add("unverified:version 判定冲突，未取任一版本（version=null，不编造）");

        foreach (var suppressed in ordered.Where(item => item.IsSuppressed))
        {
            evidence.Add(
                $"suppressed:{suppressed.Engine}（rule={suppressed.RuleId} score={suppressed.Score}）← {suppressed.SuppressedBy}");
        }

        evidence.Add(EngineDetector.ScanLine(index, evaluatedRules, ordered.Count));
        if (index.Truncated)
        {
            evidence.Add("warn:扫描达到本层上限，结果可能漏检");
        }

        return new EngineDetection
        {
            SchemaVersion = 1,
            Family = RpgMakerHookCatalog.ConflictEngine,
            Version = null,
            Bitness = mvProbe.Bitness != 0 ? mvProbe.Bitness : mzProbe.Bitness,
            Confidence = ConflictConfidence,
            Evidence = evidence,
        };
    }
}

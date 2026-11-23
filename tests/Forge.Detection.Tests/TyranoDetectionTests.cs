using GalA11yForge.Detection.Tyrano;

namespace GalA11yForge.Detection.Tests;

/// <summary>
/// TyranoScript（0.2.89 检测侧）的检测用例：
/// 三件套 0.92 / 双命中 0.70 / 仅 .ks 0.50 + Unverified；版本恒 null；与 RPG Maker、普通 HTML 不误判。
/// 全部夹具是合成目录（不读真实游戏资源）。
/// </summary>
public class TyranoDetectionTests
{
    private static readonly EngineDetector Detector = new();

    [Fact]
    public void Tyrano_ThreePieces_DetectedWithHighConfidenceAndEvidence()
    {
        using var game = GameFixtures.Tyrano(withNwPak: true);

        var result = Detector.Detect(game.Path);

        Assert.Equal("tyranoscript", result.Family);
        Assert.True(result.IsKnown);
        Assert.False(result.IsSuspected);
        Assert.Equal(0.92, result.Confidence, precision: 6);
        Assert.Equal("高", result.Verdict);
        Assert.Null(result.Primary.Version);
        Assert.Null(result.Info.Version);
        Assert.Equal("tyranoscript", result.Info.Family);

        Assert.Contains(result.Primary.Evidence, line => line.Contains("rule:R29", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line == "file:data/scenario/first.ks");
        Assert.Contains(result.Primary.Evidence, line => line == "file:tyrano/plugins/kag/kag.js");
        Assert.Contains(result.Primary.Evidence, line => line == "file:data/system/Config.tjs");
        Assert.Contains(result.Primary.Evidence, line => line.Contains("measured:text index.html 含 \"tyrano_base\"", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("measured:text package.json 含 \"app://\"", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("file:nw.pak", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("confidence:92/100", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("unverified:version", StringComparison.Ordinal));

        // 4 条档位规则都会命中，但只报 1 个未抑制候选（其余标 suppressed，不重复上报同一引擎）。
        var tyranoCandidates = result.Candidates
            .Where(candidate => candidate.Engine == "tyranoscript")
            .ToList();
        Assert.Equal(4, tyranoCandidates.Count);
        Assert.Single(tyranoCandidates.Where(candidate => !candidate.IsSuppressed));
        Assert.Equal(3, tyranoCandidates.Count(candidate => candidate.IsSuppressed));
        Assert.Contains(result.Primary.Evidence, line => line.StartsWith("suppressed:tyranoscript", StringComparison.Ordinal));
    }

    [Fact]
    public void Tyrano_TwoPieces_ConfidenceSeventyAndUnverified()
    {
        // 只有 .ks + kag.js（没有 Config.tjs/KeyConfig.js）→ R30 双命中 0.70。
        using var game = GameFixtures.Tyrano(withConfig: false);

        var result = Detector.Detect(game.Path);

        Assert.Equal("tyranoscript", result.Family);
        Assert.Equal(0.70, result.Confidence, precision: 6);
        Assert.Null(result.Primary.Version);
        Assert.Contains(result.Primary.Evidence, line => line.Contains("rule:R30", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("双命中", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("unverified:tyrano", StringComparison.Ordinal));

        var tyranoCandidates = result.Candidates.Where(candidate => candidate.Engine == "tyranoscript").ToList();
        Assert.Equal(2, tyranoCandidates.Count);
        Assert.Single(tyranoCandidates.Where(candidate => !candidate.IsSuppressed));
    }

    [Fact]
    public void Tyrano_OnlyScripts_DegradesToHalfConfidenceAndUnverified()
    {
        using var game = GameFixtures.Tyrano(
            withKag: false,
            withConfig: false,
            withPackageJson: false,
            entryPage: null);

        var result = Detector.Detect(game.Path);

        Assert.Equal("tyranoscript", result.Family);
        Assert.True(result.IsKnown);
        Assert.False(result.IsSuspected); // 0.5 不低于疑似阈值，但仍要人工确认
        Assert.Equal(0.5, result.Confidence, precision: 6);
        Assert.Null(result.Primary.Version);
        Assert.Contains(result.Primary.Evidence, line => line.Contains("rule:R32", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("仅有 .ks 场景脚本", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("unverified:tyrano", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("miss:index.html", StringComparison.Ordinal));
        Assert.Single(result.Candidates);
    }

    [Fact]
    public void Tyrano_KeyConfigVariant_CountsAsConfigEvidence()
    {
        using var game = GameFixtures.Tyrano(configPath: "data/system/KeyConfig.js");

        var result = Detector.Detect(game.Path);

        Assert.Equal("tyranoscript", result.Family);
        Assert.Equal(0.92, result.Confidence, precision: 6);
        Assert.Contains(result.Primary.Evidence, line => line == "file:data/system/KeyConfig.js");
    }

    [Fact]
    public void Tyrano_WithoutEntryPage_StillDetectedButReportsManualTodo()
    {
        using var game = GameFixtures.Tyrano(entryPage: null);

        var result = Detector.Detect(game.Path);

        Assert.Equal("tyranoscript", result.Family);
        Assert.Equal(0.92, result.Confidence, precision: 6);
        Assert.Contains(result.Primary.Evidence, line => line.Contains("miss:index.html", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("人工待办", StringComparison.Ordinal));
    }

    [Fact]
    public void Tyrano_EntryPageWithoutMarker_ReportsMissEvidence()
    {
        using var game = GameFixtures.Tyrano(entryPage: "<html><body><canvas id=\"game\"></canvas></body></html>");

        var result = Detector.Detect(game.Path);

        Assert.Equal("tyranoscript", result.Family);
        Assert.Equal(0.92, result.Confidence, precision: 6);
        Assert.Contains(result.Primary.Evidence, line => line.Contains("miss:text index.html", StringComparison.Ordinal));
    }

    [Fact]
    public void RpgMakerMv_IsNotMisdetectedAsTyrano()
    {
        // MV 的 plugins.js/rpg_core.js 与 Tyrano 的 .ks/kag.js 互斥：不得互相抢结论。
        using var game = GameFixtures.RpgMakerMv();

        var result = Detector.Detect(game.Path);

        Assert.Equal("rpgmaker_mv", result.Family);
        Assert.DoesNotContain(result.Candidates, candidate => candidate.Engine == "tyranoscript");
        Assert.DoesNotContain(result.Primary.Evidence, line => line.Contains("tyranoscript", StringComparison.Ordinal));
    }

    [Fact]
    public void PlainHtmlGame_IsNotMisdetectedAsTyrano()
    {
        using var game = GameFixtures.PlainHtmlGame();

        var result = Detector.Detect(game.Path);

        Assert.NotEqual("tyranoscript", result.Family);
        Assert.DoesNotContain(result.Candidates, candidate => candidate.Engine == "tyranoscript");
    }

    [Fact]
    public void KirikiriZ_IsNotMisdetectedAsTyrano()
    {
        // 只有打好的 .xp3 + exe、没有松散 .ks 的 KiriKiri Z 作品，不得被 Tyrano 规则抢走。
        using var game = GameFixtures.KirikiriZ();

        var result = Detector.Detect(game.Path);

        Assert.NotEqual("tyranoscript", result.Family);
        Assert.DoesNotContain(result.Candidates, candidate => candidate.Engine == "tyranoscript");
    }

    [Fact]
    public void TyranoHookCatalog_IsExposedForDetectedFamilyOnly()
    {
        // 检测结论 → 钩子目录：只有 tyranoscript 才产出 6 条 ts-* 补丁点。
        using var game = GameFixtures.Tyrano();

        var result = Detector.Detect(game.Path);
        var points = TyranoHookCatalog.ToPatchPoints(result.Family);

        Assert.Equal(6, points.Count);
        Assert.Contains(points, point => point.Id == "ts-msg-start" && point.IsPrimary);
        Assert.Empty(TyranoHookCatalog.ToPatchPoints("rpgmaker_mv"));
    }
}

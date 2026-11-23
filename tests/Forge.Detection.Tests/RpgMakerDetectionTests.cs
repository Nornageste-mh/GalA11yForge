namespace GalA11yForge.Detection.Tests;

/// <summary>
/// RPG Maker MV / MZ 的检测用例（0.2.88 P0，检测侧）：
/// 两个 family 各自可识别、缺文件不冒充、MV/MZ 同时命中报冲突、普通 HTML 不误判、版本回退与诚实空值。
/// </summary>
public class RpgMakerDetectionTests
{
    private static readonly EngineDetector Detector = new();

    [Fact]
    public void RpgMakerMv_Detected_WithVersionBitnessAndSpecificRule()
    {
        using var game = GameFixtures.RpgMakerMv();

        var result = Detector.Detect(game.Path);

        Assert.Equal("rpgmaker_mv", result.Family);
        Assert.True(result.IsKnown);
        Assert.False(result.IsSuspected);
        Assert.Equal(0.92, result.Confidence, precision: 6);
        Assert.Equal("高", result.Verdict);
        Assert.Equal("1.6.2", result.Primary.Version);
        Assert.Equal(64, result.Primary.Bitness);

        // 主结论必须来自专属规则 R27，而不是旧的合并规则 R17。
        Assert.Contains(result.Primary.Evidence, line => line.Contains("rule:R27", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("measured:version 1.6.2", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("rpg_core.js 头部注释", StringComparison.Ordinal));

        // 合并规则 rm_mv_mz 仍会命中（R17），但必须被专属规则压制。
        var legacy = Assert.Single(result.Candidates.Where(candidate => candidate.Engine == "rm_mv_mz"));
        Assert.True(legacy.IsSuppressed);
        Assert.Contains("specific:rpgmaker_mv", legacy.SuppressedBy);
        Assert.Contains(result.Primary.Evidence, line => line.StartsWith("suppressed:rm_mv_mz", StringComparison.Ordinal));

        // EngineInfo 视图与主结论一致（供 CLI/GUI 直接序列化）。
        Assert.Equal("rpgmaker_mv", result.Info.Family);
        Assert.Equal("1.6.2", result.Info.Version);
        Assert.NotEmpty(result.Info.Evidence);
    }

    [Fact]
    public void RpgMakerMz_Detected_WithVersionAndSpecificRule()
    {
        using var game = GameFixtures.RpgMakerMz();

        var result = Detector.Detect(game.Path);

        Assert.Equal("rpgmaker_mz", result.Family);
        Assert.Equal(0.92, result.Confidence, precision: 6);
        Assert.Equal("1.7.0", result.Primary.Version);
        Assert.Equal(64, result.Primary.Bitness);
        Assert.Contains(result.Primary.Evidence, line => line.Contains("rule:R28", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("rmmz_core.js 头部注释", StringComparison.Ordinal));

        var legacy = Assert.Single(result.Candidates.Where(candidate => candidate.Engine == "rm_mv_mz"));
        Assert.True(legacy.IsSuppressed);
    }

    [Fact]
    public void RpgMakerMv_VersionFallsBackToPackageJson()
    {
        using var game = GameFixtures.RpgMakerMv(coreHeader: null);
        game.WriteText("www/package.json", "{ \"name\": \"test-game\", \"version\": \"1.5.0\" }\n");

        var result = Detector.Detect(game.Path);

        Assert.Equal("rpgmaker_mv", result.Family);
        Assert.Equal("1.5.0", result.Primary.Version);
        Assert.Contains(result.Primary.Evidence, line => line.Contains("www/package.json", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("package.json version", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Primary.Evidence, line => line.Contains("unverified:version", StringComparison.Ordinal));
    }

    [Fact]
    public void RpgMakerMv_WithoutVersionSource_ReportsNullAndUnverified()
    {
        using var game = GameFixtures.RpgMakerMv(coreHeader: null);

        var result = Detector.Detect(game.Path);

        Assert.Equal("rpgmaker_mv", result.Family);
        Assert.Null(result.Primary.Version);
        Assert.Contains(result.Primary.Evidence, line => line.Contains("unverified:version", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("不编造", StringComparison.Ordinal));
    }

    [Fact]
    public void RpgMaker_WithoutSystemJson_DoesNotClaimSpecificFamily()
    {
        // 缺 www/data/System.json：专属规则 R27 不成（all 三条件），只剩 R17 兜底。
        using var game = GameFixtures.RpgMakerMv();
        File.Delete(game.Resolve("www/data/System.json"));

        var result = Detector.Detect(game.Path);

        Assert.Equal("rm_mv_mz", result.Family);
        Assert.DoesNotContain(result.Candidates, candidate => candidate.Engine == "rpgmaker_mv");
        Assert.Null(result.Primary.Version);
        Assert.Contains(result.Primary.Evidence, line => line.Contains("unverified:version", StringComparison.Ordinal));
    }

    [Fact]
    public void RpgMaker_OnlyPluginsJs_IsNotDetected()
    {
        using var game = new TempGameDirectory("rpgmaker-incomplete");
        game.WriteText("js/plugins.js", "{ \"$plugins\": [] }\n");

        var result = Detector.Detect(game.Path);

        Assert.Equal("unknown", result.Family);
        Assert.DoesNotContain(result.Candidates, candidate => candidate.Engine.StartsWith("rpgmaker", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Candidates, candidate => candidate.Engine == "rm_mv_mz");
    }

    [Fact]
    public void RpgMakerMvAndMz_Conflict_ReportsFiftyPercentAndSuppressesBoth()
    {
        // 同一目录里 MV（www/…）与 MZ（js/…）两套布局同时成立：只报冲突，不猜版本。
        using var game = GameFixtures.RpgMakerMv();
        game.WriteText("js/plugins.js", "{ \"$plugins\": [] }\n");
        game.WriteText("js/rmmz_core.js", "// rmmz_core.js - ver1.7.0\n");
        game.WriteText("data/System.json", "{\"gameTitle\":\"MZ 布局\"}\n");

        var result = Detector.Detect(game.Path);

        Assert.Equal("rpgmaker_mv_mz", result.Family);
        Assert.Equal(0.5, result.Confidence, precision: 6);
        Assert.Null(result.Primary.Version);
        Assert.Contains(result.Primary.Evidence, line => line.Contains("conflict:", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("confidence=0.5", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("unverified:version", StringComparison.Ordinal));

        var rpgMakerCandidates = result.Candidates
            .Where(candidate => candidate.Engine is "rpgmaker_mv" or "rpgmaker_mz")
            .ToList();
        Assert.Equal(2, rpgMakerCandidates.Count);
        Assert.All(rpgMakerCandidates, candidate => Assert.True(candidate.IsSuppressed));
        Assert.All(rpgMakerCandidates, candidate => Assert.Contains("rpgmaker_conflict", candidate.SuppressedBy!));

        // 冲突结论下没有「可用」候选能冒充单一引擎。
        Assert.Null(result.BestCandidate);

        // 冲突时不产出钩子补丁点（先人工确认版本）。
        Assert.Empty(RpgMaker.RpgMakerHookCatalog.ToPatchPoints(result.Family));
    }

    [Fact]
    public void PlainHtmlGame_IsNotMisdetectedAsRpgMaker()
    {
        using var game = GameFixtures.PlainHtmlGame();

        var result = Detector.Detect(game.Path);

        Assert.NotEqual("rpgmaker_mv", result.Family);
        Assert.NotEqual("rpgmaker_mz", result.Family);
        Assert.NotEqual("rpgmaker_mv_mz", result.Family);
        Assert.DoesNotContain(result.Candidates, candidate => candidate.Engine.StartsWith("rpgmaker", StringComparison.Ordinal));
    }
}

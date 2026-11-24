using System.Text;

namespace GalA11yForge.Detection.Tests;

/// <summary>
/// round13 检测补强（engine-matrix task-64 的 P0 签名）：NOA/EntisGLS、Nitroplus NPK/Mware、
/// Electron 打包的 Tyrano、unpacked Electron 布局，以及 Ren'Py vc_version、Tyrano Config.tjs 版本探针。
/// 全部夹具是合成目录（不读真实游戏资源、不启动任何进程）。
/// </summary>
public class EngineReconP0Tests
{
    private static readonly EngineDetector Detector = new();

    [Fact]
    public void NoaEntisGls_DetectedByMagic()
    {
        using var game = new TempGameDirectory("noa");
        var bytes = new byte[64];
        Encoding.ASCII.GetBytes("Entis").CopyTo(bytes, 0);
        bytes[5] = 0x1A;
        game.WriteBytes("data/game.noa", bytes);

        var result = Detector.Detect(game.Path);

        Assert.Equal("noa_entisgls", result.Family);
        Assert.Equal(0.93, result.Confidence, precision: 6);
        Assert.Equal("NOA / EntisGLS（Sakura2VM 系，Silky's/WillPlus 归档）", result.BestCandidate!.EngineName);
        Assert.Contains(result.Primary.Evidence, line => line.Contains("rule:R33", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("file:data/game.noa", StringComparison.Ordinal));
    }

    [Fact]
    public void NitroplusNpk_DetectedByMagic()
    {
        using var game = new TempGameDirectory("npk");
        var bytes = new byte[64];
        bytes[0] = 0x4E; // N
        bytes[1] = 0x50; // P
        bytes[2] = 0x4B; // K
        bytes[3] = 0x33; // 3
        bytes[4] = 0x01;
        game.WriteBytes("data/pack.npk", bytes);

        var result = Detector.Detect(game.Path);

        Assert.Equal("nitroplus_npk", result.Family);
        Assert.Equal(0.92, result.Confidence, precision: 6);
        Assert.Contains(result.Primary.Evidence, line => line.Contains("rule:R34", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("file:data/pack.npk", StringComparison.Ordinal));
    }

    [Fact]
    public void Tyrano_PackagedUnderResourcesApp_DetectedWithoutRootLayout()
    {
        using var game = new TempGameDirectory("tyrano-packaged");
        game.WriteText("resources/app/tyrano/plugins/kag/kag.js", "/* packaged Tyrano fixture */\n");
        game.WriteText("resources/app/data/scenario/first.ks", "*start\n[ntext]\nhello\n[endtext]\n");
        game.WriteText("resources/app/data/system/Config.tjs", "; packaged fixture\n");

        var result = Detector.Detect(game.Path);

        Assert.Equal("tyranoscript", result.Family);
        Assert.Equal(0.92, result.Confidence, precision: 6);
        Assert.Contains(result.Primary.Evidence, line => line.Contains("rule:R35", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line == "file:resources/app/tyrano/plugins/kag/kag.js");
        Assert.Contains(result.Primary.Evidence, line => line == "file:resources/app/data/scenario/first.ks");
        Assert.Contains(result.Primary.Evidence, line => line == "file:resources/app/data/system/Config.tjs");
    }

    [Fact]
    public void Electron_UnpackedResourcesApp_DetectedWithoutAsar()
    {
        using var game = new TempGameDirectory("electron-unpacked");
        game.WriteText("resources/app/package.json", "{ \"name\": \"fixture\", \"main\": \"index.js\" }\n");
        game.WriteBytes("resources/app/index.js", Encoding.UTF8.GetBytes("console.log('fixture');"));
        game.WriteBytes("chrome_100_percent.pak", new byte[64]);

        var result = Detector.Detect(game.Path);

        Assert.Equal("electron_generic", result.Family);
        Assert.Equal(0.78, result.Confidence, precision: 6);
        Assert.Contains(result.Primary.Evidence, line => line.Contains("rule:R36", StringComparison.Ordinal));
    }

    [Fact]
    public void Tyrano_PackagedAndElectron_TyranoWinsByDisambiguation()
    {
        using var game = new TempGameDirectory("tyrano-packed-electron");
        game.WriteText("resources/app/package.json", "{ \"name\": \"fixture\", \"main\": \"index.js\" }\n");
        game.WriteText("chrome_100_percent.pak", "pak");
        game.WriteText("resources/app/tyrano/plugins/kag/kag.js", "/* packed */\n");
        game.WriteText("resources/app/data/scenario/first.ks", "*start\n[p]\n");
        game.WriteText("resources/app/data/system/Config.tjs", "; packed\n");

        var result = Detector.Detect(game.Path);

        Assert.Equal("tyranoscript", result.Family);
        var electron = Assert.Single(result.Candidates.Where(candidate => candidate.Engine == "electron_generic"));
        Assert.True(electron.IsSuppressed);
        Assert.Contains(result.Primary.Evidence, line => line.Contains("suppressed:electron_generic", StringComparison.Ordinal));
    }

    [Fact]
    public void Renpy_VcVersionFile_IsPreferredOverLegacyTuple()
    {
        using var game = new TempGameDirectory("renpy-vc");
        game.WriteText("renpy/__init__.py", "version_tuple = (6, 99, 12, 4, vc_version)\n");
        game.WriteText("renpy/vc_version.py", "version = '8.6.0.26032101'\n");
        game.WriteBytes("game/scripts.rpa", new byte[64]);

        var result = Detector.Detect(game.Path);

        Assert.Equal("renpy", result.Family);
        Assert.Equal("8.6.0.26032101", result.Primary.Version);
        Assert.Contains(result.Primary.Evidence,
            line => line.Contains("measured:version 8.6.0.26032101", StringComparison.Ordinal)
                    && line.Contains("vc_version.py", StringComparison.Ordinal));
    }

    [Fact]
    public void Tyrano_ConfigVersion_IsReportedAndKagPluginVersionIsOnlyHint()
    {
        using var game = new TempGameDirectory("tyrano-version");
        game.WriteText("data/scenario/first.ks", "*start\n[p]\n");
        game.WriteText("data/system/Config.tjs", "; TyranoScript fixture\n;version=5.00\n");
        game.WriteText("tyrano/plugins/kag/kag.js", "tyrano.plugin.kag={version:500,dummy:1};\n");
        game.WriteText("index.html", "<html><body>tyrano_base</body></html>");

        var result = Detector.Detect(game.Path);

        Assert.Equal("tyranoscript", result.Family);
        Assert.Equal("5.00", result.Primary.Version);
        Assert.Contains(result.Primary.Evidence, line => line.Contains("measured:version 5.00", StringComparison.Ordinal));
        Assert.Contains(result.Primary.Evidence, line => line.Contains("version_hint kag.js plugin version=500", StringComparison.Ordinal));
    }

    [Fact]
    public void Tyrano_NoVersionSources_ReportsNullAndUpdatedUnverifiedText()
    {
        using var game = new TempGameDirectory("tyrano-noversion");
        game.WriteText("data/scenario/first.ks", "*start\n[p]\n");
        game.WriteText("tyrano/plugins/kag/kag.js", "/* no version */\n");
        game.WriteText("data/system/Config.tjs", "; TyranoScript fixture（无版本）\n");
        game.WriteText("index.html", "<html><body>tyrano_base</body></html>");

        var result = Detector.Detect(game.Path);

        Assert.Equal("tyranoscript", result.Family);
        Assert.Null(result.Primary.Version);
        Assert.Contains(result.Primary.Evidence,
            line => line.Contains("unverified:version 未从 data/system/Config.tjs", StringComparison.Ordinal));
    }
}

using System.Text;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Results;

namespace GalA11yForge.Build.Tests;

/// <summary>TyranoDeployer 安装/回滚/账本单测（合成夹具，不依赖真实游戏）。</summary>
public sealed class TyranoDeployerTests
{
    private const string DefaultIndexHtml =
        "<!DOCTYPE html>\n<html>\n<head><title>Tyrano Test</title></head>\n<body>\nhello\n</body>\n</html>\n";

    private static void CreateGame(TempArea area, string? indexHtml = null)
    {
        area.GameFile("index.html", indexHtml ?? DefaultIndexHtml);
        area.GameFile("data/scenario/first.ks", "*test\n@wait\n");
        area.GameFile("data/system/Config.tjs", "// config\n");
        area.GameFile("data/others/keep.txt", "keep");
        area.GameFile("audio/bgm.ogg", "audio-bytes");
        area.GameFile("data/bgimage/title.png", "image-bytes");
    }

    private static string CreatePlugin(TempArea area, string content = "/* GalA11y_Tyrano v1 */\n", string directory = "plugin-source")
    {
        var pluginDirectory = Path.Combine(area.Root, directory);
        Directory.CreateDirectory(pluginDirectory);
        var path = Path.Combine(pluginDirectory, "GalA11y_Tyrano.js");
        File.WriteAllText(path, content, new UTF8Encoding(false, true));
        return path;
    }

    private static Dictionary<string, string> Snapshot(string root)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(root))
        {
            return result;
        }

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            result[relative] = FileHashes.Sha256File(file);
        }

        return result;
    }

    private static void AssertTreeEquals(Dictionary<string, string> expected, string root)
    {
        var actual = Snapshot(root);
        Assert.Equal(expected.Count, actual.Count);
        foreach (var pair in expected)
        {
            Assert.True(actual.TryGetValue(pair.Key, out var hash), $"缺少文件：{pair.Key}");
            Assert.Equal(pair.Value, hash);
        }
    }

    private static TyranoManifest ReadManifest(TempArea area)
    {
        var path = Path.Combine(area.GameDirectory, ".gala11y", "install-manifest.json");
        var manifest = ForgeJson.Deserialize<TyranoManifest>(File.ReadAllText(path, new UTF8Encoding(false, true)));
        Assert.NotNull(manifest);
        return manifest!;
    }

    [Fact]
    public void Deploy_InjectsScriptBeforeBodyClose_BacksUpIndexAndWritesManifest()
    {
        using var area = new TempArea();
        CreateGame(area);
        var plugin = CreatePlugin(area);
        var context = area.CreateContext();

        var result = TyranoDeployer.Deploy(context, plugin);

        Assert.True(result.Ok, result.Error?.ToString());
        Assert.True(new GameInstallProbe().CheckInstall(area.GameDirectory, "tyranoscript", null, "game")
            is { Complete: true, FileCount: 2 });
        var content = area.GameText("index.html");
        Assert.Contains(TyranoDeployer.InjectedLine, content, StringComparison.Ordinal);
        Assert.True(
            content.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase) >
            content.LastIndexOf(TyranoDeployer.InjectedLine, StringComparison.OrdinalIgnoreCase));

        Assert.True(area.GameExists("index.html.gala11y.bak"));
        Assert.Equal(DefaultIndexHtml, area.GameText("index.html.gala11y.bak"));
        Assert.True(area.GameExists(TyranoDeployer.PluginRelativePath));
        Assert.Equal(
            FileHashes.Sha256File(plugin),
            FileHashes.Sha256File(Path.Combine(area.GameDirectory, TyranoDeployer.PluginRelativePath)));

        var manifest = ReadManifest(area);
        Assert.Equal(TyranoDeployer.ManifestKind, manifest.Kind);
        Assert.Equal("tyranoscript", manifest.Family);
        Assert.Equal(TyranoDeployer.InjectedLine, manifest.InjectedLine);
        Assert.Equal(context.WorkspaceRoot, manifest.WorkspacePath);
        Assert.Equal(
            FileHashes.Sha256File(Path.Combine(area.GameDirectory, "index.html.gala11y.bak")),
            manifest.IndexHtmlShaBefore);
        Assert.Equal(
            FileHashes.Sha256File(Path.Combine(area.GameDirectory, "index.html")),
            manifest.IndexHtmlShaAfter);
        Assert.Single(manifest.NewFiles);
        Assert.Equal(TyranoDeployer.PluginRelativePath, manifest.NewFiles[0].RelativePath);

        // 其他文件不动。
        Assert.Equal("keep", area.GameText("data/others/keep.txt"));
        Assert.Equal("*test\n@wait\n", area.GameText("data/scenario/first.ks"));
    }

    [Fact]
    public void Rollback_RestoresExactFileTree_AndSecondRollbackIsAlreadyClean()
    {
        using var area = new TempArea();
        CreateGame(area);
        var plugin = CreatePlugin(area);
        var context = area.CreateContext();
        var initial = Snapshot(area.GameDirectory);

        Assert.True(TyranoDeployer.Deploy(context, plugin).Ok);
        var rollback = TyranoDeployer.Rollback(context);

        Assert.True(rollback.Ok, rollback.Error?.ToString());
        Assert.False(rollback.Value!.AlreadyClean);
        Assert.Contains("index.html", rollback.Value.RestoredFiles);
        Assert.Contains(TyranoDeployer.PluginRelativePath, rollback.Value.DeletedFiles);
        AssertTreeEquals(initial, area.GameDirectory);

        var second = TyranoDeployer.Rollback(context);
        Assert.True(second.Ok, second.Error?.ToString());
        Assert.True(second.Value!.AlreadyClean);
        AssertTreeEquals(initial, area.GameDirectory);
    }

    [Fact]
    public void Deploy_SecondTimeWithSamePlugin_IsIdempotent()
    {
        using var area = new TempArea();
        CreateGame(area);
        var plugin = CreatePlugin(area);
        var context = area.CreateContext();
        Assert.True(TyranoDeployer.Deploy(context, plugin).Ok);
        var tree = Snapshot(area.GameDirectory);

        var again = TyranoDeployer.Deploy(context, plugin);

        Assert.True(again.Ok, again.Error?.ToString());
        Assert.True(again.Value!.AlreadyInstalled);
        AssertTreeEquals(tree, area.GameDirectory);
    }

    [Fact]
    public void Deploy_ExternalInjectionWithoutLedger_RequiresForce_ForceTakesOverAndRollbackRestores()
    {
        using var area = new TempArea();
        var original = "<html><body><script src=\"./data/others/gala11y/GalA11y_Tyrano.js\"></script></body></html>\n";
        CreateGame(area, original);
        var plugin = CreatePlugin(area);
        var context = area.CreateContext();

        var rejected = TyranoDeployer.Deploy(context, plugin);
        Assert.False(rejected.Ok);
        Assert.Equal(ForgeErrorCodes.ArtifactInvalid, rejected.Error!.Code);
        Assert.False(area.GameExists("index.html.gala11y.bak"));
        Assert.False(area.GameExists(TyranoDeployer.PluginRelativePath));
        Assert.False(Directory.Exists(Path.Combine(area.GameDirectory, ".gala11y")));

        var forced = TyranoDeployer.Deploy(context, plugin, new TyranoDeployOptions { Force = true });
        Assert.True(forced.Ok, forced.Error?.ToString());
        Assert.NotEmpty(FindFiles(area.GameDirectory, "index.html", ".gala11y.bak"));

        var rollback = TyranoDeployer.Rollback(context);
        Assert.True(rollback.Ok, rollback.Error?.ToString());
        Assert.Equal(original, area.GameText("index.html"));
    }

    [Fact]
    public void Deploy_ExistingLedgerWithoutForce_RequiresForce_AndForceKeepsInitialBaseline()
    {
        using var area = new TempArea();
        CreateGame(area);
        var pluginV1 = CreatePlugin(area, "/* v1 */\n", "plugin-v1");
        var pluginV2 = CreatePlugin(area, "/* v2 */\n", "plugin-v2");
        var context = area.CreateContext();

        Assert.True(TyranoDeployer.Deploy(context, pluginV1).Ok);
        var rejected = TyranoDeployer.Deploy(context, pluginV2);
        Assert.False(rejected.Ok);
        Assert.Equal(ForgeErrorCodes.ArtifactInvalid, rejected.Error!.Code);

        var forced = TyranoDeployer.Deploy(context, pluginV2, new TyranoDeployOptions { Force = true });
        Assert.True(forced.Ok, forced.Error?.ToString());
        Assert.Contains(forced.Value!.Warnings, warning => warning.Contains("归档旧账本", StringComparison.Ordinal));

        var manifestDirectory = Path.Combine(area.GameDirectory, ".gala11y");
        Assert.True(
            Directory.GetFiles(manifestDirectory, "install-manifest*.json").Length >= 2,
            "旧账本应被归档保留。");

        var rollback = TyranoDeployer.Rollback(context);
        Assert.True(rollback.Ok, rollback.Error?.ToString());
        Assert.Equal(DefaultIndexHtml, area.GameText("index.html"));
        Assert.False(area.GameExists(TyranoDeployer.PluginRelativePath));
    }

    [Fact]
    public void Deploy_NoBodyCloseTag_FailsWithoutAnyWrite()
    {
        using var area = new TempArea();
        CreateGame(area, "<html><body>hello</html>\n");
        var plugin = CreatePlugin(area);
        var context = area.CreateContext();
        var initial = Snapshot(area.GameDirectory);

        var result = TyranoDeployer.Deploy(context, plugin);

        Assert.False(result.Ok);
        Assert.Equal(ForgeErrorCodes.ArtifactInvalid, result.Error!.Code);
        AssertTreeEquals(initial, area.GameDirectory);
    }

    [Fact]
    public void Deploy_ModifiedIndexAfterInstall_RollbackRequiresForce()
    {
        using var area = new TempArea();
        CreateGame(area);
        var plugin = CreatePlugin(area);
        var context = area.CreateContext();
        Assert.True(TyranoDeployer.Deploy(context, plugin).Ok);
        var modified = area.GameText("index.html") + "<!-- user edit -->\n";
        area.GameFile("index.html", modified);

        var rejected = TyranoDeployer.Rollback(context);
        Assert.False(rejected.Ok);
        Assert.Equal(ForgeErrorCodes.ArtifactInvalid, rejected.Error!.Code);
        Assert.Equal(modified, area.GameText("index.html"));

        var forced = TyranoDeployer.Rollback(context, new RollbackOptions { Force = true });
        Assert.True(forced.Ok, forced.Error?.ToString());
        Assert.Equal(DefaultIndexHtml, area.GameText("index.html"));
        Assert.False(area.GameExists(TyranoDeployer.PluginRelativePath));
    }

    [Fact]
    public void Rollback_NoManifest_ReturnsAlreadyClean_AndWritesNothing()
    {
        using var area = new TempArea();
        CreateGame(area);
        var context = area.CreateContext();
        var initial = Snapshot(area.GameDirectory);

        var result = TyranoDeployer.Rollback(context);

        Assert.True(result.Ok, result.Error?.ToString());
        Assert.True(result.Value!.AlreadyClean);
        AssertTreeEquals(initial, area.GameDirectory);
    }

    [Fact]
    public void Rollback_CorruptManifest_ReportsArtifactInvalid()
    {
        using var area = new TempArea();
        CreateGame(area);
        var plugin = CreatePlugin(area);
        var context = area.CreateContext();
        Assert.True(TyranoDeployer.Deploy(context, plugin).Ok);
        area.GameFile(".gala11y/install-manifest.json", "{ not-valid-json");
        var indexBefore = area.GameText("index.html");

        var result = TyranoDeployer.Rollback(context);

        Assert.False(result.Ok);
        Assert.Equal(ForgeErrorCodes.ArtifactInvalid, result.Error!.Code);
        Assert.Equal(indexBefore, area.GameText("index.html"));
    }

    [Fact]
    public void Deploy_DryRun_WritesNothing()
    {
        using var area = new TempArea();
        CreateGame(area);
        var plugin = CreatePlugin(area);
        var context = area.CreateContext(dryRun: true);
        var initial = Snapshot(area.GameDirectory);

        var result = TyranoDeployer.Deploy(context, plugin);

        Assert.True(result.Ok, result.Error?.ToString());
        Assert.True(result.Value!.DryRun);
        AssertTreeEquals(initial, area.GameDirectory);
    }

    [Fact]
    public void Deploy_ExistingConflictingBackup_RequiresForce_AndForceArchivesIt()
    {
        using var area = new TempArea();
        CreateGame(area);
        area.GameFile("index.html.gala11y.bak", "other-backup");
        var plugin = CreatePlugin(area);
        var context = area.CreateContext();

        var rejected = TyranoDeployer.Deploy(context, plugin);
        Assert.False(rejected.Ok);
        Assert.Equal(ForgeErrorCodes.ArtifactInvalid, rejected.Error!.Code);
        Assert.Equal("other-backup", area.GameText("index.html.gala11y.bak"));

        var forced = TyranoDeployer.Deploy(context, plugin, new TyranoDeployOptions { Force = true });
        Assert.True(forced.Ok, forced.Error?.ToString());
        Assert.Contains(forced.Value!.Warnings, warning => warning.Contains("归档旧备份", StringComparison.Ordinal));
        var archived = FindFiles(area.GameDirectory, "index.html.gala11y.", ".bak");
        Assert.Contains(archived, path => File.ReadAllText(path) == "other-backup");

        var rollback = TyranoDeployer.Rollback(context);
        Assert.True(rollback.Ok, rollback.Error?.ToString());
        Assert.Equal(DefaultIndexHtml, area.GameText("index.html"));
    }

    [Fact]
    public void Rollback_LedgerFromOtherWorkspace_ReportsWorkspaceMismatchWithBothPaths()
    {
        using var area = new TempArea();
        CreateGame(area);
        var plugin = CreatePlugin(area);
        var deployContext = area.CreateContext();
        Assert.True(TyranoDeployer.Deploy(deployContext, plugin).Ok);
        var otherWorkspace = Path.Combine(area.Root, "other-workspace");
        var otherContext = GameContext.Create(area.GameDirectory, otherWorkspace, "sample-game");

        var result = TyranoDeployer.Rollback(otherContext);

        Assert.False(result.Ok);
        Assert.Equal(ForgeErrorCodes.PathUnsafe, result.Error!.Code);
        Assert.Contains(area.WorkspaceRoot, result.Error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(otherWorkspace, result.Error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("账本属于工作区", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Deploy_PluginTargetConflictWithoutForce_DoesNotLeaveHalfInstall()
    {
        using var area = new TempArea();
        CreateGame(area);
        area.GameFile(TyranoDeployer.PluginRelativePath, "/* someone else's plugin */\n");
        var plugin = CreatePlugin(area);
        var context = area.CreateContext();
        var initial = Snapshot(area.GameDirectory);

        var rejected = TyranoDeployer.Deploy(context, plugin);

        Assert.False(rejected.Ok);
        Assert.Equal(ForgeErrorCodes.ArtifactInvalid, rejected.Error!.Code);
        AssertTreeEquals(initial, area.GameDirectory);

        var forced = TyranoDeployer.Deploy(context, plugin, new TyranoDeployOptions { Force = true });
        Assert.True(forced.Ok, forced.Error?.ToString());
        var archived = FindFiles(Path.Combine(area.GameDirectory, "data/others/gala11y"), "GalA11y_Tyrano.", ".bak.js");
        Assert.Contains(archived, path => File.ReadAllText(path).Contains("someone else", StringComparison.Ordinal));
    }

    private static List<string> FindFiles(string root, string prefix, string suffix)
    {
        if (!Directory.Exists(root))
        {
            return new List<string>();
        }

        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(path =>
                Path.GetFileName(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileName(path).EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }
}

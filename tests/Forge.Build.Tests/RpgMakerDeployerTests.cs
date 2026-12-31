using System.Text;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;

namespace GalA11yForge.Build.Tests;

public sealed class RpgMakerDeployerTests
{
    private const string Tag = "GalA11y_RPGMaker";

    private static string OriginalPlugins() =>
        "var $plugins =\r\n[\r\n{\"name\":\"OtherPlugin\",\"status\":true,\"description\":\"other\"}\r\n];\r\n";

    private static string EmptyPlugins() => "var $plugins = [];\r\n";

    private static string CreatePluginSource(TempArea area, string content = "// GalA11y RPG Maker plugin v1\nvar GalA11y = {};\n")
    {
        var directory = Path.Combine(area.Root, "plugin-src");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, Tag + ".js");
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    private static string PluginTarget(string gameDirectory, bool mv, string fileName = Tag + ".js")
        => Path.Combine(gameDirectory, mv ? "www" : string.Empty, "js", "plugins", fileName);

    private static string PluginsBackup(string gameDirectory, bool mv)
        => Path.Combine(gameDirectory, mv ? "www" : string.Empty, "js", "plugins.js.gala11y.bak");

    private static string ManifestPath(string gameDirectory)
        => Path.Combine(gameDirectory, ".gala11y", "install-manifest.json");

    [Fact]
    public void Deploy_Mv_CopiesPluginRegistrationAndBackup_AndIsIdempotent()
    {
        using var area = new TempArea();
        var pluginsPath = area.GameFile("www/js/plugins.js", OriginalPlugins());
        area.GameFile("www/js/plugins/OtherPlugin.js", "// other plugin");
        area.GameFile("www/data/Map001.json", "{\"data\":[]}");
        var originalBytes = File.ReadAllBytes(pluginsPath);
        var source = CreatePluginSource(area);
        var deployer = new RpgMakerDeployer();

        var result = deployer.Deploy(area.CreateContext(), "rpgmaker_mv", source);

        Assert.True(result.Ok, result.Error?.ToString());
        var outcome = result.Value!;
        Assert.False(outcome.AlreadyInstalled);
        Assert.True(new GameInstallProbe().CheckInstall(area.GameDirectory, "rpgmaker_mv", null, "game")
            is { Complete: true, FileCount: 2 });
        Assert.Equal(ManifestPath(area.GameDirectory), outcome.ManifestPath);
        Assert.True(File.Exists(outcome.ManifestPath));
        Assert.True(File.Exists(PluginTarget(area.GameDirectory, mv: true)));
        Assert.Equal("// GalA11y RPG Maker plugin v1\nvar GalA11y = {};\n",
            File.ReadAllText(PluginTarget(area.GameDirectory, mv: true)));
        Assert.True(File.Exists(PluginsBackup(area.GameDirectory, mv: true)));
        Assert.Equal(originalBytes, File.ReadAllBytes(PluginsBackup(area.GameDirectory, mv: true)));
        Assert.Equal("{\"data\":[]}", area.GameText("www/data/Map001.json"));
        Assert.Equal("// other plugin", area.GameText("www/js/plugins/OtherPlugin.js"));

        var pluginsText = File.ReadAllText(pluginsPath);
        Assert.Contains("GalA11y_RPGMaker", pluginsText);
        Assert.Contains("OtherPlugin", pluginsText);

        Assert.Equal(2, outcome.Manifest.Files.Count);
        var pluginsEntry = outcome.Manifest.Files.Single(f => f.RelativePath == "www/js/plugins.js");
        Assert.True(pluginsEntry.ExistedBefore);
        Assert.True(pluginsEntry.Sha256Before is not null);
        Assert.True(pluginsEntry.Sha256After is not null);
        var pluginEntry = outcome.Manifest.Files.Single(f => f.RelativePath == "www/js/plugins/GalA11y_RPGMaker.js");
        Assert.False(pluginEntry.ExistedBefore);
        Assert.Equal(DeployFileAction.Add, pluginEntry.Action);

        var second = deployer.Deploy(area.CreateContext(), "rpgmaker_mv", source);
        Assert.True(second.Ok, second.Error?.ToString());
        Assert.True(second.Value!.AlreadyInstalled);
    }

    [Fact]
    public void Deploy_Mz_UsesJsRootAndIdempotentReinstall()
    {
        using var area = new TempArea();
        var pluginsPath = area.GameFile("js/plugins.js", EmptyPlugins());
        area.GameFile("js/plugins/OtherPlugin.js", "// other");
        var originalBytes = File.ReadAllBytes(pluginsPath);
        var source = CreatePluginSource(area);
        var deployer = new RpgMakerDeployer();

        var result = deployer.Deploy(area.CreateContext(), "MZ", source);

        Assert.True(result.Ok, result.Error?.ToString());
        var outcome = result.Value!;
        Assert.Equal("rpgmaker_mz", outcome.Manifest.Family);
        Assert.True(File.Exists(PluginTarget(area.GameDirectory, mv: false)));
        Assert.True(File.Exists(PluginsBackup(area.GameDirectory, mv: false)));
        Assert.Contains("GalA11y_RPGMaker", File.ReadAllText(pluginsPath));
        Assert.Equal(DeployFileAction.Add,
            outcome.Manifest.Files.Single(f => f.RelativePath == "js/plugins/GalA11y_RPGMaker.js").Action);

        var again = deployer.Deploy(area.CreateContext(), "rpgmaker-mz", source);
        Assert.True(again.Ok, again.Error?.ToString());
        Assert.True(again.Value!.AlreadyInstalled);

        var rollback = deployer.Rollback(area.CreateContext());
        Assert.True(rollback.Ok, rollback.Error?.ToString());
        Assert.Equal(originalBytes, File.ReadAllBytes(pluginsPath));
        Assert.False(File.Exists(PluginTarget(area.GameDirectory, mv: false)));
        Assert.False(File.Exists(PluginsBackup(area.GameDirectory, mv: false)));
    }

    [Fact]
    public void Deploy_PreservesUtf8Bom_AndRollbackRestoresExactBytes()
    {
        using var area = new TempArea();
        var pluginsRelative = "www/js/plugins.js";
        var full = Path.Combine(area.GameDirectory, "www", "js", "plugins.js");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var body = Encoding.UTF8.GetBytes(OriginalPlugins());
        var originalBytes = new byte[body.Length + 3];
        originalBytes[0] = 0xEF;
        originalBytes[1] = 0xBB;
        originalBytes[2] = 0xBF;
        body.CopyTo(originalBytes, 3);
        File.WriteAllBytes(full, originalBytes);
        area.GameFile("www/js/plugins/OtherPlugin.js", "// other");
        var source = CreatePluginSource(area);
        var deployer = new RpgMakerDeployer();

        var result = deployer.Deploy(area.CreateContext(), "rpgmaker_mv", source);
        Assert.True(result.Ok, result.Error?.ToString());
        var afterInstall = File.ReadAllBytes(full);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, afterInstall.Take(3).ToArray());
        Assert.Contains(pluginsRelative, result.Value!.Manifest.Files.Select(f => f.RelativePath));

        var rollback = deployer.Rollback(area.CreateContext());
        Assert.True(rollback.Ok, rollback.Error?.ToString());
        Assert.Equal(originalBytes, File.ReadAllBytes(full));
    }

    [Fact]
    public void Rollback_Mv_RestoresPluginsJsDeletesPluginAndCleansBackup()
    {
        using var area = new TempArea();
        var pluginsPath = area.GameFile("www/js/plugins.js", OriginalPlugins());
        area.GameFile("www/js/plugins/OtherPlugin.js", "// other");
        var originalBytes = File.ReadAllBytes(pluginsPath);
        var source = CreatePluginSource(area);
        var deployer = new RpgMakerDeployer();

        Assert.True(deployer.Deploy(area.CreateContext(), "rpgmaker_mv", source).Ok);

        var result = deployer.Rollback(area.CreateContext());

        Assert.True(result.Ok, result.Error?.ToString());
        var report = result.Value!;
        Assert.False(report.AlreadyClean);
        Assert.Equal(originalBytes, File.ReadAllBytes(pluginsPath));
        Assert.False(File.Exists(PluginTarget(area.GameDirectory, mv: true)));
        Assert.False(File.Exists(ManifestPath(area.GameDirectory)));
        Assert.False(Directory.Exists(Path.Combine(area.GameDirectory, ".gala11y")));
        Assert.False(File.Exists(PluginsBackup(area.GameDirectory, mv: true)));
        Assert.Contains("www/js/plugins.js", report.RestoredFiles);
        Assert.Contains("www/js/plugins/GalA11y_RPGMaker.js", report.DeletedFiles);

        var again = deployer.Rollback(area.CreateContext());
        Assert.True(again.Ok, again.Error?.ToString());
        Assert.True(again.Value!.AlreadyClean);
        Assert.Equal(originalBytes, File.ReadAllBytes(pluginsPath));
    }

    [Fact]
    public void Deploy_MissingPluginsJs_ReturnsArtifactMissingAndWritesNothing()
    {
        using var area = new TempArea();
        area.GameFile("js/plugins/OtherPlugin.js", "// other");
        var source = CreatePluginSource(area);
        var deployer = new RpgMakerDeployer();

        var result = deployer.Deploy(area.CreateContext(), "rpgmaker_mz", source);

        Assert.False(result.Ok);
        Assert.Equal(ForgeErrorCodes.ArtifactMissing, result.Error!.Code);
        Assert.False(File.Exists(PluginTarget(area.GameDirectory, mv: false)));
        Assert.False(File.Exists(ManifestPath(area.GameDirectory)));
    }

    [Fact]
    public void Deploy_InvalidPluginsJson_ReturnsArtifactInvalidAndLeavesFileUntouched()
    {
        using var area = new TempArea();
        var original = "var $plugins = [ {oops} ];\r\n";
        var pluginsPath = area.GameFile("js/plugins.js", original);
        area.GameFile("js/plugins/OtherPlugin.js", "// other");
        var source = CreatePluginSource(area);
        var deployer = new RpgMakerDeployer();

        var result = deployer.Deploy(area.CreateContext(), "rpgmaker_mz", source);

        Assert.False(result.Ok);
        Assert.Equal(ForgeErrorCodes.ArtifactInvalid, result.Error!.Code);
        Assert.Equal(original, File.ReadAllText(pluginsPath));
        Assert.False(File.Exists(PluginTarget(area.GameDirectory, mv: false)));
        Assert.False(File.Exists(ManifestPath(area.GameDirectory)));
    }

    [Fact]
    public void Deploy_BackupConflict_RequiresForce_AndArchivesForeignBackup()
    {
        using var area = new TempArea();
        var pluginsPath = area.GameFile("www/js/plugins.js", OriginalPlugins());
        area.GameFile("www/js/plugins/OtherPlugin.js", "// other");
        var originalBytes = File.ReadAllBytes(pluginsPath);
        var foreign = area.GameFile("www/js/plugins.js.gala11y.bak", "foreign-backup");
        var source = CreatePluginSource(area);
        var deployer = new RpgMakerDeployer();

        var rejected = deployer.Deploy(area.CreateContext(), "rpgmaker_mv", source);
        Assert.False(rejected.Ok);
        Assert.Equal(ForgeErrorCodes.ArtifactInvalid, rejected.Error!.Code);
        Assert.Equal("foreign-backup", File.ReadAllText(foreign));

        var forced = deployer.Deploy(area.CreateContext(), "rpgmaker_mv", source,
            new RpgMakerDeployOptions { Force = true });
        Assert.True(forced.Ok, forced.Error?.ToString());
        Assert.Equal(originalBytes, File.ReadAllBytes(PluginsBackup(area.GameDirectory, mv: true)));
        Assert.Contains(forced.Value!.Warnings, w => w.Contains("归档"));

        var archived = Directory.GetFiles(
                Path.Combine(area.GameDirectory, "www", "js"),
                "plugins.js.gala11y.*.bak")
            .Where(p => !p.EndsWith("plugins.js.gala11y.bak", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Single(archived);
        Assert.Equal("foreign-backup", File.ReadAllText(archived[0]));

        var rollback = deployer.Rollback(area.CreateContext());
        Assert.True(rollback.Ok, rollback.Error?.ToString());
        Assert.Equal(originalBytes, File.ReadAllBytes(pluginsPath));
        Assert.False(File.Exists(PluginsBackup(area.GameDirectory, mv: true)));
    }

    [Fact]
    public void Deploy_ForceReinstall_KeepsInitialBaseline_AndRollbackRemovesPlugin()
    {
        using var area = new TempArea();
        var pluginsPath = area.GameFile("js/plugins.js", OriginalPlugins());
        area.GameFile("js/plugins/OtherPlugin.js", "// other");
        var originalBytes = File.ReadAllBytes(pluginsPath);
        var source = CreatePluginSource(area, "// plugin v1\n");
        var deployer = new RpgMakerDeployer();

        Assert.True(deployer.Deploy(area.CreateContext(), "rpgmaker_mz", source).Ok);
        CreatePluginSource(area, "// plugin v2\n");

        var rejected = deployer.Deploy(area.CreateContext(), "rpgmaker_mz", source);
        Assert.False(rejected.Ok);
        Assert.Equal(ForgeErrorCodes.ArtifactInvalid, rejected.Error!.Code);

        var forced = deployer.Deploy(area.CreateContext(), "rpgmaker_mz", source,
            new RpgMakerDeployOptions { Force = true });
        Assert.True(forced.Ok, forced.Error?.ToString());
        Assert.Equal("// plugin v2\n", File.ReadAllText(PluginTarget(area.GameDirectory, mv: false)));
        var forcedPluginEntry = forced.Value!.Manifest.Files
            .Single(f => f.RelativePath == "js/plugins/GalA11y_RPGMaker.js");
        Assert.False(forcedPluginEntry.ExistedBefore);

        var rollback = deployer.Rollback(area.CreateContext());
        Assert.True(rollback.Ok, rollback.Error?.ToString());
        Assert.Equal(originalBytes, File.ReadAllBytes(pluginsPath));
        Assert.False(File.Exists(PluginTarget(area.GameDirectory, mv: false)));
        Assert.False(File.Exists(PluginsBackup(area.GameDirectory, mv: false)));
    }

    [Fact]
    public void Deploy_PreexistingPluginFile_IsBackedUpAndRestoredOnRollback()
    {
        using var area = new TempArea();
        var pluginsPath = area.GameFile("js/plugins.js", EmptyPlugins());
        var originalBytes = File.ReadAllBytes(pluginsPath);
        var target = PluginTarget(area.GameDirectory, mv: false);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "old-plugin", new UTF8Encoding(false));
        var source = CreatePluginSource(area);
        var deployer = new RpgMakerDeployer();

        var result = deployer.Deploy(area.CreateContext(), "rpgmaker_mz", source);
        Assert.True(result.Ok, result.Error?.ToString());
        var entry = result.Value!.Manifest.Files
            .Single(f => f.RelativePath == "js/plugins/GalA11y_RPGMaker.js");
        Assert.True(entry.ExistedBefore);
        Assert.Equal(DeployFileAction.Replace, entry.Action);

        var rollback = deployer.Rollback(area.CreateContext());
        Assert.True(rollback.Ok, rollback.Error?.ToString());
        Assert.Equal("old-plugin", File.ReadAllText(target));
        Assert.Equal(originalBytes, File.ReadAllBytes(pluginsPath));
    }

    [Fact]
    public void Deploy_RegisteredButMissingManifest_ReturnsArtifactInvalid()
    {
        using var area = new TempArea();
        area.GameFile("js/plugins.js",
            "var $plugins = [{\"name\":\"GalA11y_RPGMaker\",\"status\":true,\"description\":\"x\"}];\r\n");
        area.GameFile("js/plugins/OtherPlugin.js", "// other");
        var source = CreatePluginSource(area);
        var deployer = new RpgMakerDeployer();

        var result = deployer.Deploy(area.CreateContext(), "rpgmaker_mz", source);

        Assert.False(result.Ok);
        Assert.Equal(ForgeErrorCodes.ArtifactInvalid, result.Error!.Code);
        Assert.False(File.Exists(PluginTarget(area.GameDirectory, mv: false)));
        Assert.False(File.Exists(ManifestPath(area.GameDirectory)));
    }

    [Fact]
    public void Deploy_InvalidFamily_ReturnsArgumentInvalid()
    {
        using var area = new TempArea();
        area.GameFile("www/js/plugins.js", EmptyPlugins());
        var source = CreatePluginSource(area);
        var deployer = new RpgMakerDeployer();

        var result = deployer.Deploy(area.CreateContext(), "renpy", source);

        Assert.False(result.Ok);
        Assert.Equal(ForgeErrorCodes.ArgumentInvalid, result.Error!.Code);
    }
}

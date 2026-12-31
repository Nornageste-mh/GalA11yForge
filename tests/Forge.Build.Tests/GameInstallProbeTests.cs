using GalA11yForge.Core.Serialization;

namespace GalA11yForge.Build.Tests;

public sealed class GameInstallProbeTests
{
    [Theory]
    [InlineData("rpgmaker_mv", "{bad json")]
    [InlineData("rpgmaker_mz", "{\"files\": [null]}")]
    [InlineData("tyranoscript", "{\"newFiles\": null}")]
    [InlineData("gamecreator", "null")]
    [InlineData("webgal", "{}")]
    public void CorruptManifest_IsNotMistakenForFreshGame(string family, string json)
    {
        using var area = new TempArea();
        var path = area.GameFile(".gala11y/install-manifest.json", json);
        var result = new GameInstallProbe().CheckInstall(area.GameDirectory, family, null, "game");
        Assert.True(result is { Complete: false });
        Assert.Equal(json, File.ReadAllText(path));
    }

    [Fact]
    public void HtmlManifest_VerifiesIndexAndPlugin_AndRespectsRollback()
    {
        using var area = new TempArea();
        var spec = HtmlScriptDeploySpec.WebGal;
        var index = area.GameFile("index.html", "index");
        var plugin = area.GameFile(spec.PluginRelativePath, "plugin");
        var manifest = new HtmlScriptManifest
        {
            Kind = spec.ManifestKind, GamePath = area.GameDirectory, Family = spec.Family,
            PluginRelativePath = spec.PluginRelativePath, PluginSha256 = FileHashes.Sha256File(plugin),
            IndexHtmlShaAfter = FileHashes.Sha256File(index), DeploymentId = "demo",
        };
        var path = area.GameFile(".gala11y/install-manifest.json", ForgeJson.Serialize(manifest));
        var probe = new GameInstallProbe();
        Assert.True(probe.CheckInstall(area.GameDirectory, spec.Family, null, "game")
            is { Complete: true, FileCount: 2, DeploymentId: "demo" });
        File.AppendAllText(index, "changed");
        Assert.True(probe.CheckInstall(area.GameDirectory, spec.Family, null, "game") is { Complete: false });
        manifest.RolledBack = true;
        File.WriteAllText(path, ForgeJson.Serialize(manifest));
        Assert.Null(probe.CheckInstall(area.GameDirectory, spec.Family, null, "game"));
    }
}

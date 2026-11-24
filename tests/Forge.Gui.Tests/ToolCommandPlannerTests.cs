using GalA11yForge.Gui.Core;

namespace Forge.Gui.Tests;

/// <summary>0.2.90：工具页按钮 → forge 命令行的纯逻辑拼装。</summary>
public sealed class ToolCommandPlannerTests
{
    private static ToolEntry Tool(string id, ToolKind kind, ToolReadiness readiness = ToolReadiness.Ready) => new()
    {
        Id = id,
        DisplayName = id,
        Kind = kind,
        KindRaw = kind.ToString(),
        Readiness = readiness,
        StatusRaw = readiness.ToString(),
        StatusText = ToolVocabulary.StatusTextOf(readiness),
    };

    [Fact]
    public void List_UsesJsonOutput()
    {
        var command = ToolCommandPlanner.List();

        Assert.Equal("forge", ToolCommandPlanner.ForgeFileName);
        Assert.Equal(new[] { "tools", "list", "--json" }, command.Arguments);
        Assert.Equal("forge tools list --json", command.Describe);
    }

    [Fact]
    public void Install_AddsYesForBundledAndDownloadableTools()
    {
        var bundled = ToolCommandPlanner.Install(Tool("bepinex5", ToolKind.Bundled));
        Assert.NotNull(bundled);
        Assert.Equal(new[] { "tools", "install", "bepinex5", "--yes" }, bundled!.Arguments);
        Assert.Equal("forge tools install bepinex5 --yes", bundled.Describe);

        var download = ToolCommandPlanner.Install(Tool("ghidra", ToolKind.AutoDownload, ToolReadiness.NeedsDownload));
        Assert.NotNull(download);
        Assert.Equal(new[] { "tools", "install", "ghidra", "--yes" }, download!.Arguments);
    }

    [Fact]
    public void Install_RefusesDiscoverOnlyAndMissingSelection()
    {
        Assert.Null(ToolCommandPlanner.Install(Tool("jdk", ToolKind.DiscoverOnly)));
        Assert.Null(ToolCommandPlanner.Install((ToolEntry?)null));
        Assert.Throws<ArgumentException>(() => ToolCommandPlanner.Install("  "));
    }

    [Fact]
    public void Prune_PreviewAndApplyStaySeparate()
    {
        var preview = ToolCommandPlanner.Prune();
        Assert.Equal(new[] { "tools", "prune", "--json" }, preview.Arguments);
        Assert.DoesNotContain("--apply", preview.Arguments);

        var apply = ToolCommandPlanner.PruneApply();
        Assert.Equal(new[] { "tools", "prune", "--json", "--apply" }, apply.Arguments);
    }

    [Fact]
    public void Selfcheck_SelectedToolAndWholeManifest()
    {
        var selected = ToolCommandPlanner.Selfcheck(Tool("bepinex5", ToolKind.Bundled));
        Assert.NotNull(selected);
        Assert.Equal(new[] { "tools", "selfcheck", "bepinex5", "--json" }, selected!.Arguments);

        Assert.Null(ToolCommandPlanner.Selfcheck((ToolEntry?)null));
        Assert.Throws<ArgumentException>(() => ToolCommandPlanner.Selfcheck(" "));

        var all = ToolCommandPlanner.SelfcheckAll();
        Assert.Equal(new[] { "tools", "selfcheck", "--json" }, all.Arguments);
    }
}

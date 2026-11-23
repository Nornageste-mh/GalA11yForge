using GalA11yForge.Core.Models;
using GalA11yForge.Detection.RpgMaker;

namespace GalA11yForge.Detection.Tests;

/// <summary>
/// §5 钩子目录的静态契约：9 条、id 稳定、MV/MZ 的 target 变体正确、冲突结论不产出补丁点。
/// 目录只描述「挂在哪」，不生成 JS、不联网。
/// </summary>
public class RpgMakerHookCatalogTests
{
    private static readonly string[] ExpectedIds =
    {
        "rm-msg-start",
        "rm-msg-text",
        "rm-choice",
        "rm-selectable",
        "rm-namebox",
        "rm-mapname",
        "rm-save",
        "rm-battle",
        "rm-scroll",
    };

    [Fact]
    public void Catalog_HasNineHooks_WithSinglePrimaryMsgStart()
    {
        Assert.Equal(9, RpgMakerHookCatalog.All.Count);
        Assert.Equal(ExpectedIds, RpgMakerHookCatalog.All.Select(hook => hook.Id).ToArray());

        var primary = Assert.Single(RpgMakerHookCatalog.All.Where(hook => hook.IsPrimary));
        Assert.Equal("rm-msg-start", primary.Id);
        Assert.Equal("Window_Message.startMessage", primary.MvTarget);
        Assert.Equal("Window_Message.startMessage", primary.MzTarget);
    }

    [Fact]
    public void ToPatchPoints_Mv_UsesMvTargetsAndHookKind()
    {
        var points = RpgMakerHookCatalog.ToPatchPoints(RpgMakerHookCatalog.MvEngine);

        Assert.Equal(9, points.Count);
        Assert.All(points, point => Assert.Equal(PatchPointKind.Hook, point.Kind));
        Assert.All(points, point => Assert.Equal(0.8, point.Confidence, precision: 6));
        Assert.All(points, point => Assert.False(string.IsNullOrWhiteSpace(point.Description)));
        Assert.Equal(ExpectedIds, points.Select(point => point.Id).ToArray());
        Assert.Equal(ExpectedIds.Length, points.Select(point => point.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(ExpectedIds.Length, points.Select(point => point.Target).Distinct(StringComparer.Ordinal).Count());

        var nameBox = Assert.Single(points.Where(point => point.Id == "rm-namebox"));
        Assert.Equal("Window_Message.drawNameBox", nameBox.Target);

        var primary = Assert.Single(points.Where(point => point.IsPrimary));
        Assert.Equal("rm-msg-start", primary.Id);
        Assert.Equal("Window_Message.startMessage", primary.Target);
    }

    [Fact]
    public void ToPatchPoints_Mz_UsesMzTargets()
    {
        var points = RpgMakerHookCatalog.ToPatchPoints("rpgmaker_mz");

        Assert.Equal(9, points.Count);
        var nameBox = Assert.Single(points.Where(point => point.Id == "rm-namebox"));
        Assert.Equal("Window_NameBox.setName", nameBox.Target);
        var msgText = Assert.Single(points.Where(point => point.Id == "rm-msg-text"));
        Assert.Equal("Window_Message.convertEscapeCharacters", msgText.Target);
    }

    [Fact]
    public void ForFamily_ConflictOrUnknown_ReturnsEmpty()
    {
        Assert.Empty(RpgMakerHookCatalog.ForFamily(RpgMakerHookCatalog.ConflictEngine));
        Assert.Empty(RpgMakerHookCatalog.ForFamily("unknown"));
        Assert.Empty(RpgMakerHookCatalog.ForFamily(null));
        Assert.Empty(RpgMakerHookCatalog.ForFamily("unity_mono"));

        Assert.Empty(RpgMakerHookCatalog.ToPatchPoints("rpgmaker_mv_mz"));
        Assert.Empty(RpgMakerHookCatalog.ToPatchPoints(""));
    }

    [Fact]
    public void Definitions_HaveBothTargetVariantsAndDescriptions()
    {
        Assert.All(RpgMakerHookCatalog.All, hook =>
        {
            Assert.False(string.IsNullOrWhiteSpace(hook.Id));
            Assert.False(string.IsNullOrWhiteSpace(hook.MvTarget));
            Assert.False(string.IsNullOrWhiteSpace(hook.MzTarget));
            Assert.False(string.IsNullOrWhiteSpace(hook.Description));
        });

        var mvOnly = RpgMakerHookCatalog.All.Where(hook => hook.MvTarget != hook.MzTarget).ToList();
        // 目前只有 rm-msg-text 与 rm-namebox 在 MV/MZ 上用不同函数名；新差异要显式加用例说明。
        Assert.Equal(new[] { "rm-msg-text", "rm-namebox" }, mvOnly.Select(hook => hook.Id).ToArray());
    }
}

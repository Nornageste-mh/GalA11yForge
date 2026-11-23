using GalA11yForge.Core.Models;
using GalA11yForge.Detection.Tyrano;

namespace GalA11yForge.Detection.Tests;

/// <summary>
/// TyranoScript 钩子目录的静态契约（设计文档 §3）：固定 6 条 ts-*、ts-msg-start 主点、
/// target 是 DOM/JS 锚点而不是 Cecil 签名；未知 family 不产出补丁点。
/// </summary>
public class TyranoHookCatalogTests
{
    private static readonly string[] ExpectedIds =
    {
        "ts-msg-start",
        "ts-msg-text",
        "ts-namebox",
        "ts-choice",
        "ts-backlog",
        "ts-scroll",
    };

    [Fact]
    public void Catalog_HasSixHooks_WithSinglePrimaryMsgStart()
    {
        Assert.Equal(6, TyranoHookCatalog.All.Count);
        Assert.Equal(ExpectedIds, TyranoHookCatalog.All.Select(hook => hook.Id).ToArray());

        var primary = Assert.Single(TyranoHookCatalog.All.Where(hook => hook.IsPrimary));
        Assert.Equal("ts-msg-start", primary.Id);
    }

    [Fact]
    public void ToPatchPoints_Tyrano_UsesHookKindAndConfidence()
    {
        var points = TyranoHookCatalog.ToPatchPoints(TyranoHookCatalog.EngineId);

        Assert.Equal(6, points.Count);
        Assert.All(points, point => Assert.Equal(PatchPointKind.Hook, point.Kind));
        Assert.All(points, point => Assert.Equal(0.8, point.Confidence, precision: 6));
        Assert.All(points, point => Assert.False(string.IsNullOrWhiteSpace(point.Target)));
        Assert.All(points, point => Assert.False(string.IsNullOrWhiteSpace(point.Description)));
        Assert.Equal(ExpectedIds, points.Select(point => point.Id).ToArray());
        Assert.Equal(6, points.Select(point => point.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(6, points.Select(point => point.Target).Distinct(StringComparer.Ordinal).Count());

        var primary = Assert.Single(points.Where(point => point.IsPrimary));
        Assert.Equal("ts-msg-start", primary.Id);
        Assert.Contains("TYRANO.kag.ftag.master_tag.message", primary.Target, StringComparison.Ordinal);
    }

    [Fact]
    public void Definitions_TargetsMatchDesignAnchors()
    {
        var byId = TyranoHookCatalog.All.ToDictionary(hook => hook.Id, hook => hook.Target, StringComparer.Ordinal);

        Assert.Equal("#root_layer_system .message_inner p", byId["ts-msg-text"]);
        Assert.Equal(".chara_name_area", byId["ts-namebox"]);
        Assert.Equal("div.glink_button", byId["ts-choice"]);
        Assert.Equal("b.backlog_chara_name + span.backlog_text", byId["ts-backlog"]);
        Assert.Equal("#root_layer_system", byId["ts-scroll"]);
    }

    [Fact]
    public void ForFamily_UnknownOrOtherEngines_ReturnsEmpty()
    {
        Assert.Empty(TyranoHookCatalog.ForFamily(null));
        Assert.Empty(TyranoHookCatalog.ForFamily(string.Empty));
        Assert.Empty(TyranoHookCatalog.ForFamily("unknown"));
        Assert.Empty(TyranoHookCatalog.ForFamily("rpgmaker_mv"));
        Assert.Empty(TyranoHookCatalog.ForFamily("tyranoscript_z"));

        Assert.Empty(TyranoHookCatalog.ToPatchPoints(null));
        Assert.Empty(TyranoHookCatalog.ToPatchPoints("rpgmaker_mz"));
    }

    [Fact]
    public void ForFamily_IsCaseInsensitiveForTyrano()
    {
        Assert.Equal(6, TyranoHookCatalog.ForFamily("TyranoScript").Count);
        Assert.Equal(6, TyranoHookCatalog.ToPatchPoints("TYRANOSCRIPT").Count);
    }
}

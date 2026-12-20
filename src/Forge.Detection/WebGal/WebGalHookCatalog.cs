using System.Collections.ObjectModel;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Detection.WebGal;

public sealed class WebGalHookDefinition
{
    public string Id { get; init; } = string.Empty;

    public string Target { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public bool IsPrimary { get; init; }
}

/// <summary>
/// WebGAL（React + Electron / 浏览器）静态钩子目录。
/// </summary>
public static class WebGalHookCatalog
{
    public const string EngineId = "webgal";
    public const double DefaultConfidence = 0.82;

    private static readonly ReadOnlyCollection<WebGalHookDefinition> Definitions =
        new(new List<WebGalHookDefinition>
        {
            new()
            {
                Id = "wg-textbox",
                Target = "[class*='TextBox_textElement'], [class*='TextBox_text']",
                Description = "正文对话框：MutationObserver 监听 WebGAL 逐字动画文本，防抖稳定后整句播报",
                IsPrimary = true,
            },
            new()
            {
                Id = "wg-namebox",
                Target = "[class*='TextBox_showName']",
                Description = "说话人名：拼接说话人与正文为「说话人：台词」",
            },
            new()
            {
                Id = "wg-choose",
                Target = "[class*='Choose_chooseBox'] [class*='Choose_chooseItem']",
                Description = "分支选项：选项出现时播报总数与全部选项文本，悬停或聚焦时播报当前项",
            },
            new()
            {
                Id = "wg-title",
                Target = "[class*='Title_titleButton'], button, [role='button']",
                Description = "标题与菜单控件：提供键盘焦点循环与回车确认",
            },
            new()
            {
                Id = "wg-backlog",
                Target = "[class*='Backlog_backlog_item']",
                Description = "重读与历史回顾：按重读热键（自动避开游戏占用键）复述上一句",
            },
            new()
            {
                Id = "wg-screen-read",
                Target = "#root visible text snapshot",
                Description = "整屏朗读：按整屏朗读热键按顺序朗读当前画面可见文本与控件数",
            },
        });

    public static IReadOnlyList<WebGalHookDefinition> All => Definitions;

    public static IReadOnlyList<PatchPoint> ToPatchPoints(string? family)
    {
        if (!string.Equals(family, EngineId, StringComparison.OrdinalIgnoreCase))
        {
            return Array.Empty<PatchPoint>();
        }

        return Definitions.Select(h => new PatchPoint
        {
            Id = h.Id,
            Kind = PatchPointKind.Hook,
            Target = h.Target,
            Confidence = DefaultConfidence,
            Description = h.Description,
            IsPrimary = h.IsPrimary,
        }).ToList();
    }
}

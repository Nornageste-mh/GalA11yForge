using System.Collections.ObjectModel;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Detection.GameCreator;

public sealed class GameCreatorHookDefinition
{
    public string Id { get; init; } = string.Empty;

    public string Target { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public bool IsPrimary { get; init; }
}

/// <summary>
/// GameCreator（LayaAir / HTML5 / NW.js）静态钩子目录。
/// </summary>
public static class GameCreatorHookCatalog
{
    public const string EngineId = "gamecreator";
    public const double DefaultConfidence = 0.8;

    private static readonly ReadOnlyCollection<GameCreatorHookDefinition> Definitions =
        new(new List<GameCreatorHookDefinition>
        {
            new()
            {
                Id = "gc-dialog-show",
                Target = "GameDialog.showDialog / GUI_Dialogue",
                Description = "正文对话主入口：拦截 GameDialog 对话显示与说话人名称，经打字机防抖后朗读",
                IsPrimary = true,
            },
            new()
            {
                Id = "gc-dialog-choice",
                Target = "GameDialog.showOption / UIList",
                Description = "选项列表：捕获分支选项文本并按序号播报，支持键盘上下选择与回车确认",
            },
            new()
            {
                Id = "gc-ui-text",
                Target = "Laya.UIString / Laya.Label.prototype.text / Laya.Text.prototype.text",
                Description = "Laya 文本层兜底：监听界面与气泡文本变化，支持打字机稳定与增量只读新增段",
            },
            new()
            {
                Id = "gc-ui-focus",
                Target = "GameUI / UIButton / DOM focus",
                Description = "控件导航与焦点：扫描可见按钮/菜单项，提供键盘焦点切换与悬停提示朗读",
            },
            new()
            {
                Id = "gc-backlog",
                Target = "aria-live + repeat buffer",
                Description = "重读与历史缓冲：按重读热键（自动避开游戏占用键）复述上一句台词",
            },
            new()
            {
                Id = "gc-screen-read",
                Target = "stage/DOM visible text snapshot",
                Description = "整屏朗读：按整屏朗读热键按顺序朗读当前画面所有可见文本",
            },
        });

    public static IReadOnlyList<GameCreatorHookDefinition> All => Definitions;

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

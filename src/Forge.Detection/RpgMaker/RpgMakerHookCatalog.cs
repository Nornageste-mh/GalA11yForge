using System.Collections.ObjectModel;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Detection.RpgMaker;

/// <summary>
/// 一条 RPG Maker 钩子定义：同一语义在 MV / MZ 里的 JS 函数名可能不同，
/// 这里同时记两个变体，由 <see cref="RpgMakerHookCatalog.ResolveTarget"/> 按 family 选。
/// </summary>
public sealed class RpgMakerHookDefinition
{
    /// <summary>稳定 id（如 rm-msg-start），planner 与生成器据此对应。</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>MV 侧目标函数（原型方法路径，如 Window_Message.startMessage）。</summary>
    public string MvTarget { get; init; } = string.Empty;

    /// <summary>MZ 侧目标函数。</summary>
    public string MzTarget { get; init; } = string.Empty;

    /// <summary>中文说明（给读屏用户/人工待办看的）。</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>是否为「对话开始」主朗读点（tuning 时优先选它）。</summary>
    public bool IsPrimary { get; init; }

    /// <summary>按 family 取对应目标；未知 family 返回空串，不猜。</summary>
    public string ResolveTarget(string? family) =>
        string.Equals(family, RpgMakerHookCatalog.MvEngine, StringComparison.OrdinalIgnoreCase) ? MvTarget
        : string.Equals(family, RpgMakerHookCatalog.MzEngine, StringComparison.OrdinalIgnoreCase) ? MzTarget
        : string.Empty;
}

/// <summary>
/// RPG Maker MV / MZ 的静态钩子目录（设计文档 docs/iteration/22-rpgmaker-adapter-design.md §5）。
///
/// 只描述「补丁点应该挂在哪」，不生成任何 JS、不联网、不读写游戏目录；
/// plan 阶段用 <see cref="ToPatchPoints"/> 直接拿 <see cref="PatchPoint"/> 列表。
/// 冲突结论（rpgmaker_mv_mz）不产出钩子：MV/MZ 结构同时成立时先人工确认版本。
/// </summary>
public static class RpgMakerHookCatalog
{
    /// <summary>MV 的引擎 id（与指纹库 engines[].id 一致）。</summary>
    public const string MvEngine = "rpgmaker_mv";

    /// <summary>MZ 的引擎 id。</summary>
    public const string MzEngine = "rpgmaker_mz";

    /// <summary>MV/MZ 结构同时命中时的冲突 family（EngineAliasMap 里 rm_mv_mz 的契约 id）。</summary>
    public const string ConflictEngine = "rpgmaker_mv_mz";

    public static bool TryNormalizeFamily(string? family, out string normalized, out bool isMz)
    {
        normalized = string.Empty;
        isMz = false;
        var value = family?.Trim();
        if (string.Equals(value, MvEngine, StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "mv", StringComparison.OrdinalIgnoreCase))
        {
            normalized = MvEngine;
            return true;
        }

        if (string.Equals(value, MzEngine, StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "mz", StringComparison.OrdinalIgnoreCase))
        {
            normalized = MzEngine;
            isMz = true;
            return true;
        }

        return false;
    }

    /// <summary>钩子补丁点的默认置信度（设计文档 §4 约定 0.8）。</summary>
    public const double DefaultConfidence = 0.8;

    private static readonly ReadOnlyCollection<RpgMakerHookDefinition> Definitions =
        new(new List<RpgMakerHookDefinition>
        {
            new()
            {
                Id = "rm-msg-start",
                MvTarget = "Window_Message.startMessage",
                MzTarget = "Window_Message.startMessage",
                Description = "对话开始：主朗读点（拿到本次要显示的整段台词后整段播报）",
                IsPrimary = true,
            },
            new()
            {
                Id = "rm-msg-text",
                MvTarget = "Window_Message.processNormalCharacter",
                MzTarget = "Window_Message.convertEscapeCharacters",
                Description = "逐字/逐段出字：主朗读点不可用时的回退（按字符累积成句再播）",
            },
            new()
            {
                Id = "rm-choice",
                MvTarget = "Window_ChoiceList.start + Window_Selectable.select",
                MzTarget = "Window_ChoiceList.start + Window_Selectable.select",
                Description = "选项列表：进入选项时播报全部选项，光标移动时播报当前项",
            },
            new()
            {
                Id = "rm-selectable",
                MvTarget = "Window_Selectable.select",
                MzTarget = "Window_Selectable.select",
                Description = "通用光标：菜单/物品/存档等所有可选择窗口的当前项播报",
            },
            new()
            {
                Id = "rm-namebox",
                MvTarget = "Window_Message.drawNameBox",
                MzTarget = "Window_NameBox.setName",
                Description = "说话人名：先播报「谁在说」再播报台词",
            },
            new()
            {
                Id = "rm-mapname",
                MvTarget = "Window_MapName.open",
                MzTarget = "Window_MapName.open",
                Description = "地图名：进入新地图时播报地图标题",
            },
            new()
            {
                Id = "rm-save",
                MvTarget = "Window_SavefileList.select",
                MzTarget = "Window_SavefileList.select",
                Description = "存档槽：播报槽位序号与存档摘要（注意 MV/MZ 存档 API 不同）",
            },
            new()
            {
                Id = "rm-battle",
                MvTarget = "Window_BattleLog.addText + Window_BattleLog.display*",
                MzTarget = "Window_BattleLog.addText + Window_BattleLog.display*",
                Description = "战斗日志：战斗中的行动/伤害提示播报",
            },
            new()
            {
                Id = "rm-scroll",
                MvTarget = "Window_ScrollText.startMessage",
                MzTarget = "Window_ScrollText.startMessage",
                Description = "滚动字幕：开场/过场滚动文本播报",
            },
        });

    /// <summary>全部 9 条钩子定义（顺序即建议挂载顺序）。</summary>
    public static IReadOnlyList<RpgMakerHookDefinition> All => Definitions;

    /// <summary>
    /// 取指定 family 可用的钩子；只认 rpgmaker_mv / rpgmaker_mz。
    /// 冲突结论 rpgmaker_mv_mz 与未知 family 返回空（不猜版本，先人工确认）。
    /// </summary>
    public static IReadOnlyList<RpgMakerHookDefinition> ForFamily(string? family)
    {
        if (!string.Equals(family, MvEngine, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(family, MzEngine, StringComparison.OrdinalIgnoreCase))
        {
            return Array.Empty<RpgMakerHookDefinition>();
        }

        return Definitions;
    }

    /// <summary>把钩子目录转换成 <see cref="PatchPoint"/>（Kind=Hook、Confidence=0.8、主朗读点 IsPrimary）。</summary>
    public static IReadOnlyList<PatchPoint> ToPatchPoints(string? family)
    {
        var hooks = ForFamily(family);
        if (hooks.Count == 0)
        {
            return Array.Empty<PatchPoint>();
        }

        var points = new List<PatchPoint>(hooks.Count);
        foreach (var hook in hooks)
        {
            points.Add(new PatchPoint
            {
                Id = hook.Id,
                Kind = PatchPointKind.Hook,
                Target = hook.ResolveTarget(family),
                Confidence = DefaultConfidence,
                Description = hook.Description,
                IsPrimary = hook.IsPrimary,
            });
        }

        return points;
    }
}

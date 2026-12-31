using System.Collections.ObjectModel;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Detection.Tyrano;

/// <summary>
/// 一条 TyranoScript 钩子定义：锚点是 DOM 选择器或 JS 调用路径（不是 Cecil 签名）。
/// 与 RPG Maker 不同，Tyrano 只有一套命名（没有 MV/MZ 双变体），所以只需一个 Target。
/// </summary>
public sealed class TyranoHookDefinition
{
    /// <summary>稳定 id（如 ts-msg-start），planner 与生成器据此对应。</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>JS / DOM 层锚点（如 TYRANO.kag.ftag.master_tag.message、div.glink_button）。</summary>
    public string Target { get; init; } = string.Empty;

    /// <summary>中文说明（给读屏用户/人工待办看的）。</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>是否为「正文开始」主朗读点（plan 阶段优先选它）。</summary>
    public bool IsPrimary { get; init; }
}

/// <summary>
/// TyranoScript 的静态钩子目录（设计文档 docs/iteration/27-tyrano-adapter-design.md §3）。
///
/// 只描述「补丁点应该挂在哪」，不生成任何 JS、不联网、不读写游戏目录；
/// plan 阶段用 <see cref="ToPatchPoints"/> 直接拿 <see cref="PatchPoint"/> 列表。
/// 未识别 / 非 tyranoscript 的 family 返回空（不猜）。
/// </summary>
public static class TyranoHookCatalog
{
    /// <summary>TyranoScript 的引擎 id（与指纹库 engines[].id、EngineAliasMap 契约 id 一致）。</summary>
    public const string EngineId = "tyranoscript";

    public static bool TryNormalizeFamily(string? family, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(family))
        {
            return false;
        }

        var value = family.Trim();
        if (string.Equals(value, EngineId, StringComparison.OrdinalIgnoreCase))
        {
            normalized = EngineId;
            return true;
        }

        return false;
    }

    /// <summary>钩子补丁点的默认置信度（检测侧契约：与 RPG Maker 目录保持同一口径 0.8）。</summary>
    public const double DefaultConfidence = 0.8;

    private static readonly ReadOnlyCollection<TyranoHookDefinition> Definitions =
        new(new List<TyranoHookDefinition>
        {
            new()
            {
                Id = "ts-msg-start",
                Target = "TYRANO.kag.ftag.master_tag.message + Window_Message",
                Description = "正文开始：主朗读点（message 标签显示整段台词时整段播报）",
                IsPrimary = true,
            },
            new()
            {
                Id = "ts-msg-text",
                Target = "#root_layer_system .message_inner p",
                Description = "正文逐字：MutationObserver 监听 .message_inner p 的文本变化，按句聚合后播报",
            },
            new()
            {
                Id = "ts-namebox",
                Target = ".chara_name_area",
                Description = "说话人名：先播报 .chara_name_area，再播报台词",
            },
            new()
            {
                Id = "ts-choice",
                Target = "div.glink_button",
                Description = "选项列表：进入选项时播报全部 div.glink_button 文本，光标移动时播报当前项",
            },
            new()
            {
                Id = "ts-backlog",
                Target = "b.backlog_chara_name + span.backlog_text",
                Description = "历史回顾/兜底：从 .backlog_text 读最近一行（默认 Ctrl+Alt+R 重读）",
            },
            new()
            {
                Id = "ts-scroll",
                Target = "#root_layer_system",
                Description = "滚动字幕/旁白：#root_layer_system 滚动文字变化时播报",
            },
        });

    /// <summary>全部 6 条钩子定义（顺序即建议挂载顺序）。</summary>
    public static IReadOnlyList<TyranoHookDefinition> All => Definitions;

    /// <summary>取指定 family 可用的钩子；只认 tyranoscript，其余（含 null）返回空。</summary>
    public static IReadOnlyList<TyranoHookDefinition> ForFamily(string? family) =>
        string.Equals(family, EngineId, StringComparison.OrdinalIgnoreCase)
            ? Definitions
            : Array.Empty<TyranoHookDefinition>();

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
                Target = hook.Target,
                Confidence = DefaultConfidence,
                Description = hook.Description,
                IsPrimary = hook.IsPrimary,
            });
        }

        return points;
    }
}

using System.Text.Json;

namespace GalA11yForge.Gui.Core;

/// <summary>
/// 「诊断/修复简报」与失败播报的文字规则（0.2.87）。
///
/// 为什么单独放这里：盲人用户看不到文件管理器，也不知道出错后该按什么；
/// 所以每条命令执行完必须有一句话能说清「成了没有 / 简报在哪 / 下一步按什么」。
/// 播报是纯文本，放在 GUI 里就没法单测，所以集中在这里由测试钉住措辞。
/// </summary>
public static class DiagnoseFlow
{
    /// <summary>失败时统一给的下一步（Alt+K = 诊断/修复简报）。</summary>
    public const string DiagnoseHint = "按 Alt+K 可以生成修复简报。";

    /// <summary>信封 data 里可能装简报路径的字段名（大小写不敏感，按顺序取第一个非空值）。</summary>
    private static readonly string[] BriefPathKeys =
    {
        "repairMarkdownPath",
        "repairBriefMarkdownPath",
        "repairMarkdown",
        "repairBriefPath",
        "repairBrief",
        "reportPath",
        "path",
    };

    /// <summary>是否是诊断命令自身（诊断失败时不要再建议「按 Alt+K 诊断」）。</summary>
    public static bool IsDiagnose(ForgeCommandKind kind) => kind == ForgeCommandKind.Diagnose;

    /// <summary>
    /// 从 JSON 信封的 data 里找修复简报路径；找不到返回 null（宁可说「路径见结果区」，也不猜错地点）。
    /// CLI 只给 slug 时，按工作区约定推 reports/&lt;slug&gt;/REPAIR.md（必须有工作区才能推）。
    /// </summary>
    public static string? TryGetRepairBriefPath(ForgeEnvelope? envelope, string? workspacePath = null)
    {
        var data = envelope?.Data;
        if (data is not { ValueKind: JsonValueKind.Object } root)
        {
            return null;
        }

        foreach (var key in BriefPathKeys)
        {
            var value = ReadStringProperty(root, key);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        var slug = ReadStringProperty(root, "gameSlug") ?? ReadStringProperty(root, "slug");
        if (!string.IsNullOrWhiteSpace(slug) && !string.IsNullOrWhiteSpace(workspacePath))
        {
            return Path.Combine(workspacePath.Trim(), "reports", slug.Trim(), "REPAIR.md");
        }

        return null;
    }

    /// <summary>
    /// 一条命令执行完后念给用户的话。成功=一行结论；失败=结论 + 错误码 + 「按 Alt+K 诊断」；
    /// 诊断自身=「已生成修复简报：&lt;路径&gt;」。
    /// </summary>
    public static string Announcement(ForgeCommandKind kind, ForgeRunOutcome outcome, string? workspacePath = null)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        if (IsDiagnose(kind))
        {
            return DiagnoseAnnouncement(outcome, workspacePath);
        }

        // 一键流水线有独立的一句话结论（阶段/待办/报告/续跑），不再套用通用错误播报。
        if (AutoFlow.IsAutoOutcome(outcome))
        {
            return AutoFlow.Announcement(outcome, workspacePath);
        }

        var headline = ForgeResultTextBuilder.BuildHeadline(outcome);
        if (outcome.IsGood)
        {
            return headline;
        }

        if (outcome.Status == ForgeRunStatus.Canceled)
        {
            return headline + "。可以重新执行；想先看问题在哪，就" + DiagnoseHint;
        }

        return $"{headline}。错误码 {DescribeCode(outcome)}。按 Tab 到结果区听详细信息；{DiagnoseHint}";
    }

    /// <summary>错误码的人话；没有错误码时明确说「未知」，不假装有。</summary>
    public static string DescribeCode(ForgeRunOutcome outcome)
        => string.IsNullOrWhiteSpace(outcome.Code) ? "未知（命令没有给出代码）" : outcome.Code!;

    private static string DiagnoseAnnouncement(ForgeRunOutcome outcome, string? workspacePath)
    {
        if (outcome.Status == ForgeRunStatus.Canceled)
        {
            return "诊断已取消。";
        }

        var path = TryGetRepairBriefPath(outcome.Envelope, workspacePath);
        var location = path ?? "（路径见结果区）";

        if (outcome.Status == ForgeRunStatus.PartialSuccess)
        {
            return path is null
                ? "已生成修复简报，但里面有阻断问题；详情在结果区。"
                : $"已生成修复简报：{location}。里面有阻断问题，按 Tab 到结果区听详情。";
        }

        if (outcome.IsGood)
        {
            return path is null ? "诊断完成：已生成修复简报，路径见结果区。" : $"已生成修复简报：{location}";
        }

        return $"诊断失败：错误码 {DescribeCode(outcome)}。可以再按 Alt+K 重试；详情在结果区。";
    }

    private static string? ReadStringProperty(JsonElement root, string name)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Number => property.Value.GetRawText(),
                _ => null,
            };
        }

        return null;
    }
}

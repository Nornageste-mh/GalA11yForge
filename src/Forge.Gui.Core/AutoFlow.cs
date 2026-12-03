using System.Text.Json;

namespace GalA11yForge.Gui.Core;

/// <summary>
/// 「一键流水线」（CLI `forge auto --json`）的呈现规则：
/// 1) 结果区把 13 个阶段、策略、人工待办排成人话；
/// 2) 执行完只念一句话：成没成、停在哪、报告在哪、下一步按什么。
///
/// 这里不重新实现任何业务判断：阶段状态、策略、待办全部来自 CLI 的 JSON 信封。
/// </summary>
public static class AutoFlow
{
    /// <summary>命令行里是否是 auto（含续跑，两者 CliName 都是 auto）。</summary>
    public static bool IsAuto(string? commandLine)
        => !string.IsNullOrWhiteSpace(commandLine)
           && commandLine
               .Split(' ', StringSplitOptions.RemoveEmptyEntries)
               .Any(token => string.Equals(token, "auto", StringComparison.OrdinalIgnoreCase));

    public static bool IsAuto(ForgeRunOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return IsAuto(outcome.CommandLine);
    }

    /// <summary>按命令结果判断是否 auto（避免与 string 重载在 null 上产生歧义）。</summary>
    public static bool IsAutoOutcome(ForgeRunOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return IsAuto(outcome.CommandLine);
    }

    /// <summary>是否是「续跑一键流水线」（命令行带 --resume）。</summary>
    public static bool IsResume(string? commandLine)
        => IsAuto(commandLine)
           && commandLine!.Split(' ', StringSplitOptions.RemoveEmptyEntries)
               .Any(token => string.Equals(token, "--resume", StringComparison.OrdinalIgnoreCase));

    /// <summary>把 data 排成结果区文本行；结构不认识时返回空列表，交给通用 narrator。</summary>
    public static IReadOnlyList<string> Narrate(JsonElement data)
    {
        var lines = new List<string>();
        if (data.ValueKind != JsonValueKind.Object)
        {
            return lines;
        }

        var status = ReadString(data, "status");
        lines.Add("结论：" + StatusText(status));
        if (ReadBool(data, "dryRun") == true)
        {
            lines.Add("模式：演练（dry-run，不写游戏目录）");
        }

        var runId = ReadString(data, "runId");
        var resumeCount = ReadInt(data, "resumeCount");
        if (!string.IsNullOrWhiteSpace(runId))
        {
            lines.Add($"运行编号：{runId}" + (resumeCount is > 0 ? $"（已续跑 {resumeCount} 次）" : string.Empty));
        }

        AppendStrategy(lines, data);
        AppendStages(lines, data);
        AppendDependencies(lines, data);
        AppendTodos(lines, data);

        var report = ReadString(data, "reportMarkdownPath");
        if (!string.IsNullOrWhiteSpace(report))
        {
            lines.Add("报告：" + report);
        }

        var transaction = ReadString(data, "installTransactionId");
        if (!string.IsNullOrWhiteSpace(transaction))
        {
            lines.Add("安装事务：" + transaction);
        }

        if (status is "needs_human" or "failed" or "rolled_back" or "cancelled")
        {
            lines.Add("继续：处理好上面的待办后按 Alt+Z 续跑（不会重跑已完成阶段）。");
        }

        return lines;
    }

    /// <summary>
    /// 执行完念的一句话。优先使用 CLI 的 data；没有 data（旧版 CLI/解析失败）时退回通用错误播报。
    /// </summary>
    public static string Announcement(ForgeRunOutcome outcome, string? workspacePath = null)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        var data = outcome.Envelope is { HasData: true } ? outcome.Envelope.Data : default;
        var status = data.ValueKind == JsonValueKind.Object ? ReadString(data, "status") : null;

        if (status is null)
        {
            if (IsResume(outcome.CommandLine))
            {
                return "续跑失败：没有可恢复的一键流水线状态（或状态文件损坏）。"
                       + "先按 Alt+W 跑一次一键流水线，再按 Alt+Z 续跑；详情在结果区。";
            }

            var headline = ForgeResultTextBuilder.BuildHeadline(outcome);
            return outcome.IsGood
                ? headline
                : $"{headline}。按 Tab 到结果区听详细信息；{DiagnoseFlow.DiagnoseHint}";
        }

        var report = ResolveReportPath(data, workspacePath);
        var reportTail = string.IsNullOrWhiteSpace(report) ? "报告路径见结果区。" : $"报告：{report}。";
        var blocking = CountTodos(data, blockingOnly: true);
        var total = CountTodos(data, blockingOnly: false);

        switch (status)
        {
            case "completed":
                return $"一键流水线完成：自动检查通过。{reportTail}";
            case "completed_with_todos":
                return total > 0
                    ? $"一键流水线完成（自动检查通过），但有 {total} 条人工验收待办，必须人耳确认后才能说“能读”。{reportTail}"
                    : $"一键流水线完成，但仍有未验证项；{reportTail}";
            case "dry_run_completed":
                return $"一键流水线演练完成：方案已产出，未写游戏目录。{reportTail}";
            case "needs_human":
                return $"一键流水线停住：需要人工处理（阻断 {blocking} 条，共 {total} 条待办）。"
                       + $"第一条：{FirstTodoTitle(data) ?? "见结果区"}。{reportTail}处理好后按 Alt+Z 续跑。";
            case "rolled_back":
                return $"一键流水线失败，已按安装账本回滚游戏目录。{reportTail}按 Alt+K 可生成修复简报；按 Alt+Z 可续跑。";
            case "cancelled":
                return "一键流水线已取消；游戏目录可能已被部分改动，状态未知。按 Alt+Y 自检，必要时按 Alt+R 回滚。";
            case "failed":
                var code = ReadString(data, "code") ?? ReadString(data, "errorCode");
                return "一键流水线失败" + (string.IsNullOrWhiteSpace(code) ? "。" : $"（错误码 {code}）。")
                       + $"{reportTail}按 Alt+K 可生成修复简报；按 Alt+Z 可续跑。";
            default:
                return ForgeResultTextBuilder.BuildHeadline(outcome);
        }
    }

    public static string StatusText(string? status) => status switch
    {
        "completed" => "完成（自动检查通过）",
        "completed_with_todos" => "完成（仍有待人工验收项）",
        "dry_run_completed" => "演练完成（未写游戏目录）",
        "needs_human" => "需要人工处理（已停在安全位置）",
        "rolled_back" => "失败并已回滚",
        "cancelled" => "已取消",
        "failed" => "失败",
        "running" => "运行中",
        _ => "状态未知",
    };

    public static string StageStatusText(string? status) => status switch
    {
        "succeeded" => "成功",
        "failed" => "失败",
        "skipped" => "跳过",
        "waiting_for_human" => "等待人工",
        "cancelled" => "取消",
        "running" => "执行中",
        _ => "未执行",
    };

    public static string StageTitle(string? stage) => stage switch
    {
        "detect" => "识别引擎",
        "analyze" => "分析游戏结构",
        "capability" => "无障碍能力评估",
        "strategy" => "选择适配策略",
        "dependencies" => "解析依赖",
        "plan" => "规划补丁点",
        "generate" => "生成补丁工程",
        "build" => "构建补丁",
        "preflight" => "安装前检查",
        "backup" => "安装前备份",
        "install" => "安装补丁",
        "verify" => "运行期验证",
        "report" => "生成结果报告",
        _ => stage ?? "阶段",
    };

    private static void AppendStrategy(List<string> lines, JsonElement data)
    {
        if (!data.TryGetProperty("strategy", out var strategy) || strategy.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var name = ReadString(strategy, "name");
        var route = ReadString(strategy, "route");
        var total = ReadInt(strategy, "total");
        var reason = ReadString(strategy, "rationale");
        var text = $"策略：{name ?? "未选择"}";
        if (!string.IsNullOrWhiteSpace(route))
        {
            text += $"（{RouteText(route)}";
            text += total is not null ? $"，总分 {total}" : string.Empty;
            text += "）";
        }

        lines.Add(text);
        if (!string.IsNullOrWhiteSpace(reason) && !string.Equals(reason, name, StringComparison.Ordinal))
        {
            lines.Add("  理由：" + reason);
        }

        var risks = ReadStringArray(strategy, "risks");
        foreach (var risk in risks.Take(3))
        {
            lines.Add("  风险：" + risk);
        }
    }

    private static void AppendStages(List<string> lines, JsonElement data)
    {
        if (!data.TryGetProperty("stages", out var stages) || stages.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var items = stages.EnumerateArray().ToList();
        var succeeded = items.Count(item => ReadString(item, "status") == "succeeded");
        var skipped = items.Count(item => ReadString(item, "status") == "skipped");
        var failed = items.Count(item => ReadString(item, "status") == "failed");
        var waiting = items.Count(item => ReadString(item, "status") == "waiting_for_human");
        lines.Add($"阶段：共 {items.Count} 个（成功 {succeeded}、跳过 {skipped}、等待人工 {waiting}、失败 {failed}）");
        foreach (var item in items)
        {
            var title = StageTitle(ReadString(item, "stage"));
            var status = StageStatusText(ReadString(item, "status"));
            var attempts = ReadInt(item, "attempts");
            var summary = ReadString(item, "summary");
            var suffix = attempts is > 1 ? $"（尝试 {attempts} 次）" : string.Empty;
            var line = $"  {title}：{status}{suffix}";
            if (!string.IsNullOrWhiteSpace(summary))
            {
                line += " — " + summary;
            }

            lines.Add(line);
        }
    }

    private static void AppendDependencies(List<string> lines, JsonElement data)
    {
        if (!data.TryGetProperty("dependencies", out var dependencies) || dependencies.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var ready = ReadBool(dependencies, "ready");
        if (ready is null)
        {
            return;
        }

        lines.Add(ready.Value ? "依赖：必需依赖已就绪。" : "依赖：存在缺失的必需依赖（见人工待办）。");
        if (dependencies.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                if (ReadBool(item, "required") != true)
                {
                    continue;
                }

                var name = ReadString(item, "displayName") ?? ReadString(item, "id") ?? "依赖";
                var status = ReadString(item, "status");
                lines.Add($"  {name}：{DependencyStatusText(status)}");
            }
        }
    }

    private static void AppendTodos(List<string> lines, JsonElement data)
    {
        if (!data.TryGetProperty("todos", out var todos) || todos.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var items = todos.EnumerateArray().ToList();
        if (items.Count == 0)
        {
            lines.Add("人工待办：无。");
            return;
        }

        var blocking = items.Count(item => ReadBool(item, "blocking") == true);
        lines.Add($"人工待办：{items.Count} 条（阻断 {blocking} 条）");
        foreach (var item in items
                     .OrderByDescending(item => ReadBool(item, "blocking") == true)
                     .ThenBy(item => ReadString(item, "id"), StringComparer.Ordinal)
                     .Take(12))
        {
            var mark = ReadBool(item, "blocking") == true ? "[阻断] " : string.Empty;
            var id = ReadString(item, "id");
            var title = ReadString(item, "title") ?? "(未命名待办)";
            lines.Add($"  {mark}{id} {title}".Trim());
            var command = ReadString(item, "suggestedCommand");
            if (!string.IsNullOrWhiteSpace(command))
            {
                lines.Add("    " + command);
            }
        }

        if (items.Count > 12)
        {
            lines.Add($"  ……还有 {items.Count - 12} 条未显示，见报告。");
        }
    }

    private static string? ResolveReportPath(JsonElement data, string? workspacePath)
    {
        var path = ReadString(data, "reportMarkdownPath");
        if (!string.IsNullOrWhiteSpace(path))
        {
            return path;
        }

        var slug = ReadString(data, "slug") ?? ReadString(data, "gameSlug");
        return !string.IsNullOrWhiteSpace(slug) && !string.IsNullOrWhiteSpace(workspacePath)
            ? Path.Combine(workspacePath.Trim(), "reports", slug.Trim(), "auto-report.md")
            : null;
    }

    private static int CountTodos(JsonElement data, bool blockingOnly)
    {
        if (!data.TryGetProperty("todos", out var todos) || todos.ValueKind != JsonValueKind.Array)
        {
            return 0;
        }

        return todos.EnumerateArray().Count(item => !blockingOnly || ReadBool(item, "blocking") == true);
    }

    private static string? FirstTodoTitle(JsonElement data)
    {
        if (!data.TryGetProperty("todos", out var todos) || todos.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in todos.EnumerateArray())
        {
            if (ReadBool(item, "blocking") == true)
            {
                return ReadString(item, "title");
            }
        }

        return todos.EnumerateArray().Select(item => ReadString(item, "title")).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
    }

    private static string RouteText(string route) => route switch
    {
        "automatic" => "全自动",
        "automatic_with_confirmation" => "自动+人工验收",
        "human_required" => "需人工",
        "unsupported" => "不支持",
        _ => route,
    };

    private static string DependencyStatusText(string? status) => status switch
    {
        "present" => "已就绪",
        "auto_installable" => "可自动补齐",
        "manual_required" => "需人工提供",
        "missing" => "缺失",
        _ => "未知",
    };

    private static string? ReadString(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var property in element.EnumerateObject())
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

    private static bool? ReadBool(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return property.Value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            };
        }

        return null;
    }

    private static int? ReadInt(JsonElement element, string name)
    {
        var raw = ReadString(element, name);
        return int.TryParse(raw, out var value) ? value : null;
    }

    private static List<string> ReadStringArray(JsonElement element, string name)
    {
        var list = new List<string>();
        if (element.ValueKind != JsonValueKind.Object)
        {
            return list;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                || property.Value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var item in property.Value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } text)
                {
                    list.Add(text);
                }
            }
        }

        return list;
    }
}

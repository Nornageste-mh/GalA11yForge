using System.Globalization;
using System.Text;
using System.Text.Json;

namespace GalA11yForge.Gui.Core;

/// <summary>
/// 工具页的「人话」：把 CLI 的 JSON / 错误码翻译成状态行里的一句话，
/// 以及命令缺失（旧 CLI 没有 selfcheck）时的优雅降级提示。
/// </summary>
public static class ToolFeedback
{
    /// <summary>自检命令缺失时的降级提示（0.2.90 才带 tools selfcheck）。</summary>
    public const string SelfcheckUnavailableHint =
        "自检需要 0.2.90 及以上的组件（forge tools selfcheck）；当前 forge.exe 还没有这个子命令，先更新组件后再试。";

    /// <summary>AI 服务命令缺失时的降级提示（0.2.90 才带 forge serve）。</summary>
    public const string ServeUnavailableHint =
        "AI 服务需要 0.2.90 及以上的组件（forge serve）；当前 forge.exe 还没有 serve 命令，更新组件后即可在本机启动 MCP。";

    /// <summary>旧 CLI 对未知命令/子命令的固定错误码。</summary>
    public const string ArgumentInvalidCode = "E_ARG_INVALID";

    /// <summary>只探测类工具不允许 forge 安装时的错误码。</summary>
    public const string DiscoverOnlyCode = "E_TOOL_DISCOVER_ONLY";

    /// <summary>通用安装失败错误码。</summary>
    public const string InstallFailedCode = "E_TOOL_INSTALL";

    /// <summary>命令是否因为「旧 CLI 不认识这个子命令」而失败（用于显示降级提示而不是报错详情）。</summary>
    public static bool IsUnknownToolSubcommand(ForgeRunOutcome? outcome, string subcommand)
    {
        if (outcome is null || outcome.IsGood)
        {
            return false;
        }

        var code = outcome.Code;
        if (string.IsNullOrWhiteSpace(code))
        {
            code = outcome.Envelope?.Code;
        }

        var text = string.Join(
            ' ',
            new[] { outcome.Message, outcome.Suggestion, outcome.Stdout, outcome.Stderr }
                .Where(part => !string.IsNullOrWhiteSpace(part)));

        var mentionsSubcommand = !string.IsNullOrWhiteSpace(subcommand)
            && text.Contains(subcommand, StringComparison.OrdinalIgnoreCase);

        if (string.Equals(code, ArgumentInvalidCode, StringComparison.OrdinalIgnoreCase) && mentionsSubcommand)
        {
            return true;
        }

        // 没有 --json 或 JSON 里没给 code 时，CLI 的 stderr 是「错误 [E_ARG_INVALID]：未知命令：serve。」
        return text.Contains("未知命令", StringComparison.Ordinal)
            || text.Contains("未知参数", StringComparison.Ordinal)
            || text.Contains("未知的 tools 子命令", StringComparison.Ordinal);
    }

    /// <summary>自检失败时给用户的话：命令缺失 → 降级提示；其它 → 原始消息 + 建议。</summary>
    public static string DescribeSelfcheckFailure(ForgeRunOutcome? outcome)
    {
        if (outcome is null)
        {
            return SelfcheckUnavailableHint;
        }

        if (IsUnknownToolSubcommand(outcome, "selfcheck"))
        {
            return SelfcheckUnavailableHint;
        }

        return DescribeFailure(outcome, "自检失败");
    }

    /// <summary>工具页统一的一句话失败说明（错误码 + 消息 + 建议）。</summary>
    public static string DescribeFailure(ForgeRunOutcome? outcome, string fallbackTitle)
    {
        if (outcome is null)
        {
            return fallbackTitle + "：没有拿到命令结果。";
        }

        if (outcome.Status == ForgeRunStatus.LaunchFailed)
        {
            return $"{fallbackTitle}：没能启动 forge.exe。{outcome.LaunchError}".TrimEnd()
                + " 请检查「forge 可执行文件」路径。";
        }

        if (outcome.Status == ForgeRunStatus.Canceled)
        {
            return fallbackTitle + "：已取消。";
        }

        var code = outcome.Code;
        var message = outcome.Message;
        var suggestion = outcome.Suggestion;

        if (string.Equals(code, DiscoverOnlyCode, StringComparison.OrdinalIgnoreCase))
        {
            return "这个工具只能探测系统里已装的版本，forge 不能下载安装它；请手动安装后点「刷新」。"
                + AppendDetail(message, suggestion);
        }

        var builder = new StringBuilder(fallbackTitle);
        if (!string.IsNullOrWhiteSpace(code))
        {
            builder.Append("（").Append(code).Append("）");
        }

        if (!string.IsNullOrWhiteSpace(message))
        {
            builder.Append("：").Append(message!.Trim());
        }

        if (!string.IsNullOrWhiteSpace(suggestion))
        {
            builder.Append(" 建议：").Append(suggestion!.Trim());
        }

        if (string.Equals(code, InstallFailedCode, StringComparison.OrdinalIgnoreCase))
        {
            builder.Append(" 可以检查网络/磁盘空间，或换用离线安装包后再试。");
        }

        return builder.ToString();
    }

    /// <summary>
    /// 安装/下载命令成功后的一句话摘要，例如
    /// 「已校验：BepInEx 5（bepinex5）已就绪，版本 5.4.23.5。随包工具不进缓存、不复制作。」
    /// </summary>
    public static string BuildInstallSummary(string? stdout)
    {
        if (!TryReadRoot(stdout, out var root))
        {
            return "安装/下载命令已完成，但没有解析到工具详情；请看下方原始输出。";
        }

        var builder = new StringBuilder();
        if (TryFind(root, "tool", out var tool) && tool.ValueKind == JsonValueKind.Object)
        {
            var displayName = ReadString(tool, "displayName");
            var id = ReadString(tool, "id");
            var statusText = ReadString(tool, "statusText");
            var version = ReadString(tool, "version");
            var message = ReadString(tool, "message");
            var changed = ReadBool(tool, "changed");

            builder.Append(changed ? "已更新：" : "已校验：");
            builder.Append(!string.IsNullOrWhiteSpace(displayName) ? displayName!.Trim() : "工具");
            if (!string.IsNullOrWhiteSpace(id))
            {
                builder.Append("（").Append(id).Append('）');
            }

            if (!string.IsNullOrWhiteSpace(statusText))
            {
                builder.Append(statusText!.Trim());
            }

            if (!string.IsNullOrWhiteSpace(version))
            {
                builder.Append("，版本 ").Append(version!.Trim());
            }

            builder.Append('。');

            if (!string.IsNullOrWhiteSpace(message))
            {
                builder.Append(EnsureSentence(message!.Trim()));
            }
        }
        else
        {
            builder.Append("安装/下载命令已完成，但没有解析到工具详情。");
        }

        AppendMessages(root, builder);
        return builder.ToString();
    }

    /// <summary>
    /// 自检完成后的一句话摘要（新 CLI 的 selfcheck JSON：data.errors / data.warnings / data.total）。
    /// 解析不了时返回 <c>null</c>，调用方可以退回原始消息。
    /// </summary>
    public static string? BuildSelfcheckSummary(string? stdout)
    {
        if (!TryReadRoot(stdout, out var root) || !TryFind(root, "data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var total = ReadCount(data, "total");
        var errors = ReadCount(data, "errors");
        var warnings = ReadCount(data, "warnings");
        var toolId = ReadString(data, "toolId");

        var builder = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(toolId))
        {
            builder.Append("「").Append(toolId!.Trim()).Append("」");
        }

        if (errors > 0)
        {
            builder.Append("自检发现 ").Append(errors).Append(" 个错误");
            if (warnings > 0)
            {
                builder.Append("、").Append(warnings).Append(" 条警告");
            }

            builder.Append("；按输出里的建议处理后重跑自检。");
        }
        else
        {
            builder.Append("自检通过");
            if (total > 0)
            {
                builder.Append("（共 ").Append(total).Append(" 项检查");
                if (warnings > 0)
                {
                    builder.Append("，").Append(warnings).Append(" 条警告");
                }

                builder.Append("）");
            }
            else if (warnings > 0)
            {
                builder.Append("（").Append(warnings).Append(" 条警告）");
            }

            builder.Append('。');
        }

        return builder.ToString();
    }

    /// <summary>清理缓存命令成功后的摘要；preview（未 --apply）与真正清理的措辞不同。</summary>
    public static string BuildPruneSummary(string? stdout, bool applied)
    {
        if (!TryReadRoot(stdout, out var root))
        {
            return "缓存清理命令已完成，但没有解析到结果；请看下方原始输出。";
        }

        var builder = new StringBuilder();
        if (applied && TryFind(root, "result", out var result) && result.ValueKind == JsonValueKind.Object)
        {
            var deletedEntries = ReadInt32(result, "deletedEntries");
            var deletedBytes = ReadInt64(result, "deletedBytes");
            var deletedTempDirectories = ReadInt32(result, "deletedTempDirectories");
            var deletedTempBytes = ReadInt64(result, "deletedTempBytes");

            builder.Append("已清理缓存：删除 ").Append(deletedEntries).Append(" 个过期包");
            if (deletedTempDirectories > 0)
            {
                builder.Append("、").Append(deletedTempDirectories).Append(" 个临时目录");
            }

            var freed = deletedBytes + deletedTempBytes;
            builder.Append("，释放 ").Append(ToolSizeFormatter.Format(freed)).Append('。');

            var failures = ReadInt32(result, "failures");
            if (failures > 0)
            {
                builder.Append("有 ").Append(failures).Append(" 项删除失败，详见原始输出。");
            }
        }
        else
        {
            var deleteCount = ReadInt32(root, "deleteCount");
            var deletableBytes = ReadInt64(root, "deletableBytes");
            var tempBytes = ReadInt64(root, "tempBytes");
            // 真实 CLI 的 tempDirectories 是数组（预览时只报告、不删除），旧字段也可能是数字。
            var tempDirectories = ReadCount(root, "tempDirectories");

            builder.Append("缓存检查完成：可清理 ").Append(deleteCount).Append(" 个过期包");
            if (tempDirectories > 0)
            {
                builder.Append("、").Append(tempDirectories).Append(" 个临时目录");
            }

            var total = deletableBytes + tempBytes;
            builder.Append("，共 ").Append(ToolSizeFormatter.Format(total)).Append('。');
            if (total > 0)
            {
                builder.Append("可以点「清理缓存…」删除它们。");
            }
        }

        AppendMessages(root, builder);
        return builder.ToString();
    }

    /// <summary>确认对话框里说清楚将要发生什么（工具名 + 版本 + 是否需要联网）。</summary>
    public static string DescribeInstallConfirmation(ToolEntry tool)
    {
        if (tool is null)
        {
            throw new ArgumentNullException(nameof(tool));
        }

        var builder = new StringBuilder();
        builder.Append("将安装/下载「").Append(tool.Title).Append('」');
        if (!string.IsNullOrWhiteSpace(tool.Version))
        {
            builder.Append("，版本 ").Append(tool.Version!.Trim());
        }

        builder.Append('。');
        builder.Append(tool.Kind switch
        {
            ToolKind.Bundled => "这是随包工具，只做本地校验，不会联网下载。",
            ToolKind.AutoDownload => "这是可下载工具，可能会联网获取并写入工具缓存。",
            _ => "这个工具不能由 forge 下载，只能探测本机是否已安装。",
        });

        if (!string.IsNullOrWhiteSpace(tool.DisplaySize) && tool.SizeBytes > 0)
        {
            builder.Append("预计占用 ").Append(tool.DisplaySize).Append('。');
        }

        builder.Append("继续吗？");
        return builder.ToString();
    }

    /// <summary>清理缓存确认对话框的正文：先说明会删什么、释放多少，再问是否继续。</summary>
    public static string DescribePruneConfirmation(long deletableBytes, int deleteCount, int tempDirectories)
    {
        var builder = new StringBuilder("将清理工具缓存：删除 ")
            .Append(Math.Max(0, deleteCount)).Append(" 个过期包");
        if (tempDirectories > 0)
        {
            builder.Append("、").Append(tempDirectories).Append(" 个临时目录");
        }

        builder.Append("，预计释放 ").Append(ToolSizeFormatter.Format(Math.Max(0, deletableBytes))).Append('。');
        builder.Append("随包工具和已下载的可用工具不受影响。继续吗？");
        return builder.ToString();
    }

    private static string AppendDetail(string? message, string? suggestion)
    {
        if (string.IsNullOrWhiteSpace(message) && string.IsNullOrWhiteSpace(suggestion))
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(message))
        {
            builder.Append(' ').Append(message!.Trim());
        }

        if (!string.IsNullOrWhiteSpace(suggestion))
        {
            builder.Append(" 建议：").Append(suggestion!.Trim());
        }

        return builder.ToString();
    }

    private static string EnsureSentence(string text)
        => text.EndsWith('。') || text.EndsWith('.') || text.EndsWith('！') || text.EndsWith('!')
            ? text
            : text + "。";

    private static void AppendMessages(JsonElement root, StringBuilder builder)
    {
        if (!TryFind(root, "messages", out var messages) || messages.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var parts = new List<string>();
        foreach (var item in messages.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var text = item.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    parts.Add(text!.Trim());
                }
            }
        }

        if (parts.Count > 0)
        {
            builder.Append("说明：").Append(string.Join("；", parts)).Append('。');
        }
    }

    private static bool TryReadRoot(string? stdout, out JsonElement root)
    {
        root = default;
        var parsed = ForgeEnvelopeParser.Parse(stdout);
        if (!parsed.Succeeded || string.IsNullOrWhiteSpace(parsed.JsonLine))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(parsed.JsonLine!, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            root = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryFind(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static string? ReadString(JsonElement element, string name)
    {
        if (!TryFind(element, name, out var value))
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static bool ReadBool(JsonElement element, string name)
    {
        if (!TryFind(element, name, out var value))
        {
            return false;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String when bool.TryParse(value.GetString(), out var flag) => flag,
            _ => false,
        };
    }

    private static int ReadInt32(JsonElement element, string name)
    {
        if (!TryFind(element, name, out var value))
        {
            return 0;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => number,
            _ => 0,
        };
    }

    /// <summary>数量字段：既可能是数字，也可能是一个数组（如 <c>tempDirectories</c>）。</summary>
    private static int ReadCount(JsonElement element, string name)
    {
        if (!TryFind(element, name, out var value))
        {
            return 0;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Array => value.GetArrayLength(),
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => number,
            _ => 0,
        };
    }

    private static long ReadInt64(JsonElement element, string name)
    {
        if (!TryFind(element, name, out var value))
        {
            return 0;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var number) => number,
            JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => number,
            _ => 0,
        };
    }
}

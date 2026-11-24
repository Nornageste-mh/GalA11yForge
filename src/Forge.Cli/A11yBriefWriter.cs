using System.Globalization;
using System.Text;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Serialization;

namespace GalA11yForge.Cli;

/// <summary>
/// 把 analysis.json 扩成“给 AI 与人工协作看的简报”：
/// 不仅报结论，还把其它可能正文、控件、控件绑定、导航候选和置信度都摊开，
/// 让下一次微调不需要重新逆向。只读 analysis，不改任何游戏文件。
/// </summary>
public static class A11yBriefWriter
{
    public const string MarkdownFileName = "a11y-brief.md";
    public const string JsonFileName = "a11y-brief.json";

    public static (string MarkdownPath, string JsonPath) Write(AnalysisReport analysis, string stageDirectory)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        ArgumentException.ThrowIfNullOrWhiteSpace(stageDirectory);
        Directory.CreateDirectory(stageDirectory);

        var markdownPath = Path.Combine(stageDirectory, MarkdownFileName);
        var jsonPath = Path.Combine(stageDirectory, JsonFileName);
        File.WriteAllText(markdownPath, BuildMarkdown(analysis), new UTF8Encoding(false));
        File.WriteAllText(jsonPath, BuildJson(analysis), new UTF8Encoding(false));
        return (markdownPath, jsonPath);
    }

    public static string BuildJson(AnalysisReport analysis)
    {
        var document = new
        {
            schemaVersion = 1,
            generatedFrom = "01-analyze/analysis.json",
            engine = new
            {
                family = analysis.Detection.Family,
                version = analysis.Detection.Version,
                bitness = analysis.Detection.Bitness,
                confidence = analysis.Detection.Confidence,
            },
            summary = new
            {
                textCandidates = analysis.Candidates.Count,
                high = analysis.Candidates.Count(c => c.Score >= 70),
                medium = analysis.Candidates.Count(c => c.Score is >= 50 and < 70),
                low = analysis.Candidates.Count(c => c.Score < 50),
                controls = analysis.ControlSurface.Controls.Count,
                include = analysis.ControlSurface.Navigation.Count(n => n.Suggest == "include"),
                review = analysis.ControlSurface.Navigation.Count(n => n.Suggest == "review"),
                record = analysis.ControlSurface.Navigation.Count(n => n.Suggest == "record"),
                bindings = analysis.ControlSurface.Bindings.Count,
                keyboardBindings = analysis.Keyboard.Bindings.Count,
                occupiedKeys = analysis.Keyboard.OccupiedKeys.Count,
                keyboardUnscannable = analysis.Keyboard.Unscannable.Count,
            },
            textCandidates = analysis.Candidates.Select(candidate => new
            {
                candidate.Id,
                kind = candidate.Kind.ToString().ToLowerInvariant(),
                candidate.Source,
                candidate.Score,
                confidence = ParseConfidence(candidate),
                tier = ParseTier(candidate),
                callers = ParseCallers(candidate),
                signature = ParseSignature(candidate),
                note = ExplainCandidate(candidate),
            }),
            controlSurface = analysis.ControlSurface,
            keyboard = analysis.Keyboard,
            nextSteps = BuildNextSteps(analysis),
        };

        return ForgeJson.Serialize(document);
    }

    public static string BuildMarkdown(AnalysisReport analysis)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        var builder = new StringBuilder();
        var detection = analysis.Detection;
        var high = analysis.Candidates.Count(c => c.Score >= 70);
        var medium = analysis.Candidates.Count(c => c.Score is >= 50 and < 70);
        var low = analysis.Candidates.Count(c => c.Score < 50);
        var surface = analysis.ControlSurface;
        var include = surface.Navigation.Count(n => n.Suggest == "include");
        var review = surface.Navigation.Count(n => n.Suggest == "review");

        builder.AppendLine("# AI / 人工协作简报（a11y-brief）");
        builder.AppendLine();
        builder.AppendLine("> 目的：让 AI 和人工用最少轮次完成微调。下面所有“可能”都带置信度与证据；");
        builder.AppendLine("> 这是静态推断，不是“已经能朗读/能导航”的验收证据。");
        builder.AppendLine($"> 引擎：{detection.Family} {detection.Version ?? "版本未识别"}（{DescribeBitness(detection.Bitness)}，检测置信度 {detection.Confidence:P0}）。");
        builder.AppendLine();

        builder.AppendLine("## 0. 一眼结论");
        builder.AppendLine();
        builder.AppendLine($"- 正文候选：{analysis.Candidates.Count} 个（高 {high} / 中 {medium} / 低 {low}）。");
        builder.AppendLine($"- 控件面：{surface.Controls.Count} 个控件、{surface.Bindings.Count} 条绑定；导航建议 include {include} / review {review}。");
        builder.AppendLine($"- 键盘占用：{analysis.Keyboard.Bindings.Count} 条绑定 / {analysis.Keyboard.OccupiedKeys.Count} 个键；静态不可读 {analysis.Keyboard.Unscannable.Count} 处（需要运行期探测）。");
        builder.AppendLine($"- 首选正文入口：{DescribeTopEntry(analysis)}。");
        builder.AppendLine($"- 先做：{DescribeFirstAction(analysis)}");
        foreach (var step in BuildNextSteps(analysis))
        {
            builder.AppendLine("- 顺序：" + step);
        }

        builder.AppendLine();

        AppendTextSection(builder, analysis);
        AppendControlSection(builder, analysis);
        AppendKeyboardSection(builder, analysis);
        AppendNavigationSection(builder, analysis);
        AppendNextStepsSection(builder, analysis);
        AppendBoundarySection(builder, analysis);
        return builder.ToString();
    }

    private static void AppendTextSection(StringBuilder builder, AnalysisReport analysis)
    {
        builder.AppendLine("## 1. 正文候选：可能被误判、可替代的入口");
        builder.AppendLine();
        if (analysis.Candidates.Count == 0)
        {
            builder.AppendLine("本次没有达到阈值的文本候选：可能程序集被裁剪/加密，或文本管线不在已覆盖规则内。");
            builder.AppendLine();
            return;
        }

        builder.AppendLine("| Id | 类别 | 分数 | 证据置信度 | 调用者 | 签名 | 可能问题 |");
        builder.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var candidate in analysis.Candidates.OrderByDescending(c => c.Score).ThenBy(c => c.Id, StringComparer.Ordinal).Take(20))
        {
            builder.AppendLine(
                $"| {candidate.Id} | {candidate.Kind.ToString().ToLowerInvariant()} | {candidate.Score:F0} | " +
                $"{ParseTier(candidate) + "/" + ParseConfidence(candidate)} | {DescribeCallers(candidate)} | " +
                $"`{Truncate(ParseSignature(candidate), 110)}` | {ExplainCandidate(candidate)} |");
        }

        builder.AppendLine();
        builder.AppendLine("### 1.1 首选入口的完整签名（可直接用于 tuning.addHooks.signature）");
        builder.AppendLine();
        foreach (var candidate in analysis.Candidates.OrderByDescending(c => c.Score).Take(5))
        {
            builder.AppendLine($"- {candidate.Id}：`{ParseSignature(candidate)}`");
        }

        builder.AppendLine();
        builder.AppendLine("### 1.2 为什么这些候选可能不是真正文");
        builder.AppendLine();
        builder.AppendLine("- 分数高只代表“像正文”，不代表运行期一定被调用；看“调用者”列和 unverified 清单。");
        builder.AppendLine("- 调用者为 0 的候选可能是死代码、教程残留或 UI 文案，优先人工确认。");
        builder.AppendLine("- 多个候选共享同一类型/字段时，通常只有一个是真的每句入口，其余是刷新/收尾方法；优先选带 string 参数且写入动态文本的那个。");
        builder.AppendLine();
    }

    private static void AppendControlSection(StringBuilder builder, AnalysisReport analysis)
    {
        var surface = analysis.ControlSurface;
        builder.AppendLine("## 2. 控件面：按钮、开关、滑条与绑定关系");
        builder.AppendLine();
        if (surface.Controls.Count == 0)
        {
            builder.AppendLine("本次静态规则没有识别到控件。可能是自定义输入/原生 GUI/IMGUI、控件由脚本动态生成，或 UI 在加密程序集里；");
            builder.AppendLine("这不能证明游戏没有按钮，只说明本规则没找到。");
            builder.AppendLine();
            return;
        }

        builder.AppendLine("| Id | 控件 | 类别 | 标签字段 | 事件处理器 | 置信度 | 建议 |");
        builder.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var control in surface.Controls.Take(20))
        {
            builder.AppendLine(
                $"| {control.Id} | {control.OwnerType}.{control.Member} | {control.Kind} | " +
                $"{(control.LabelField is null ? "（未找到）" : control.LabelField)} | " +
                $"{(control.Handlers.Count == 0 ? "（未发现）" : string.Join("<br>", control.Handlers))} | " +
                $"{control.Confidence:F2} | {control.SuggestedAction} |");
        }

        builder.AppendLine();
        builder.AppendLine("### 2.1 绑定关系（控件 ↔ 标签/处理器/同组控件）");
        builder.AppendLine();
        if (surface.Bindings.Count == 0)
        {
            builder.AppendLine("（没有可列出的绑定）");
        }
        else
        {
            builder.AppendLine("| 从 | 到 | 关系 | 置信度 | 说明 |");
            builder.AppendLine("|---|---|---|---|---|");
            foreach (var binding in surface.Bindings.Take(40))
            {
                builder.AppendLine(
                    $"| {binding.From} | {binding.To} | {binding.Kind} | {binding.Confidence:F2} | {binding.Note} |");
            }
        }

        builder.AppendLine();
        if (surface.Notes.Count > 0)
        {
            builder.AppendLine("边界：");
            foreach (var note in surface.Notes)
            {
                builder.AppendLine("- " + note);
            }

            builder.AppendLine();
        }
    }

    private static void AppendKeyboardSection(StringBuilder builder, AnalysisReport analysis)
    {
        var keyboard = analysis.Keyboard;
        builder.AppendLine("## 2.5 键盘占用：游戏已经绑定了哪些键");
        builder.AppendLine();
        if (keyboard.Bindings.Count == 0)
        {
            builder.AppendLine("没有从静态来源读到键盘绑定。可能是引擎默认键位、输入层在原生 exe/加密脚本里，或游戏只用鼠标/手柄；");
            builder.AppendLine("这不能证明游戏没有键盘操作，只说明本规则没找到；热键选择请按 EngineDefaults 避让，并在真机确认。");
            builder.AppendLine();
        }
        else
        {
            builder.AppendLine("| 键 | 动作 | 来源 | 证据 | 置信度 | 说明 |");
            builder.AppendLine("|---|---|---|---|---|---|");
            foreach (var binding in keyboard.Bindings.Take(40))
            {
                builder.AppendLine(
                    $"| {binding.Key} | {binding.Action} | {binding.Source} | " +
                    $"{(binding.EvidencePath is null ? "（无）" : Truncate(binding.EvidencePath, 60))} | " +
                    $"{binding.Confidence:F2} | {binding.Note} |");
            }

            builder.AppendLine();
            builder.AppendLine("占用键：" + string.Join("、", keyboard.OccupiedKeys.Take(80)));
            builder.AppendLine();
        }

        if (keyboard.EngineDefaults.Count > 0)
        {
            builder.AppendLine("引擎默认键（可被游戏覆盖，选热键时也建议避开）：" + string.Join("、", keyboard.EngineDefaults));
            builder.AppendLine();
        }

        if (keyboard.Unscannable.Count > 0)
        {
            builder.AppendLine("### 2.5.1 静态不可读（需运行期探测或人工确认）");
            builder.AppendLine();
            foreach (var item in keyboard.Unscannable)
            {
                builder.AppendLine($"- {item.Source}：{item.Reason}；建议：{item.SuggestedAction}");
            }

            builder.AppendLine();
        }

        if (keyboard.Notes.Count > 0)
        {
            builder.AppendLine("边界：");
            foreach (var note in keyboard.Notes)
            {
                builder.AppendLine("- " + note);
            }

            builder.AppendLine();
        }
    }
    private static void AppendNavigationSection(StringBuilder builder, AnalysisReport analysis)
    {
        var surface = analysis.ControlSurface;
        builder.AppendLine("## 3. 导航建议：先补哪个控件");
        builder.AppendLine();
        if (surface.Navigation.Count == 0)
        {
            builder.AppendLine("（没有导航候选）");
            builder.AppendLine();
            return;
        }

        builder.AppendLine("| 控件 | 建议 | 置信度 | 理由 |");
        builder.AppendLine("|---|---|---|---|");
        foreach (var navigation in surface.Navigation.Take(20))
        {
            var control = surface.Controls.FirstOrDefault(c => c.Id == navigation.ControlId);
            var label = control is null ? navigation.ControlId : $"{navigation.ControlId}（{control.OwnerType}.{control.Member}）";
            builder.AppendLine($"| {label} | {navigation.Suggest} | {navigation.Confidence:F2} | {navigation.Reason} |");
        }

        builder.AppendLine();
        builder.AppendLine("include=建议纳入导航；review=需要人工/真机确认；record=仅记录，暂不建议投入。");
        builder.AppendLine();
    }

    private static void AppendNextStepsSection(StringBuilder builder, AnalysisReport analysis)
    {
        builder.AppendLine("## 4. 给 AI 的可粘贴动作");
        builder.AppendLine();
        var top = analysis.Candidates.OrderByDescending(c => c.Score).FirstOrDefault();
        if (top is not null)
        {
            builder.AppendLine("### 4.1 指定主钩子（games/<slug>/tuning.json）");
            builder.AppendLine();
            builder.AppendLine($"如果默认主钩子读不到正文，可以优先试 {top.Id}。先 `forge plan` 确认 plan.json 的 patchPoints 里存在该 target，再粘：");
            builder.AppendLine();
            builder.AppendLine("```json");
            builder.AppendLine("{");
            builder.AppendLine("  \"schemaVersion\": 1,");
            builder.AppendLine("  \"mainHook\": { \"target\": \"" + EscapeJson(ToPatchPointTarget(top)) + "\" }");
            builder.AppendLine("}");
            builder.AppendLine("```");
            builder.AppendLine();
            AppendAddHookExample(builder, analysis);
        }

        builder.AppendLine("### 4.2 工作流");
        builder.AppendLine();
        builder.AppendLine("改 tuning.json 后按 `forge plan` → `forge generate` → `forge build` → `forge install --force` → 启动游戏 → `forge verify` 的顺序重跑；");
        builder.AppendLine("不要对旧生成工程直接 `--reuse`（tuning 变了会报 `E_GENERATE_STALE`，这是预期的安全检查）。");
        builder.AppendLine();
    }

    private static void AppendAddHookExample(StringBuilder builder, AnalysisReport analysis)
    {
        var candidate = analysis.Candidates
            .OrderByDescending(c => c.Score)
            .FirstOrDefault(c => ParseSignature(c).Contains("System.String", StringComparison.Ordinal));
        if (candidate is null)
        {
            return;
        }

        var hookTarget = ToAddHookTarget(candidate);
        var signature = ToTuningSignature(ParseSignature(candidate));
        if (hookTarget is null || signature is null)
        {
            return;
        }

        builder.AppendLine("### 4.2 追加一个钩子（addHooks，可选）");
        builder.AppendLine();
        builder.AppendLine("```json");
        builder.AppendLine("{");
        builder.AppendLine("  \"schemaVersion\": 1,");
        builder.AppendLine("  \"addHooks\": [");
        builder.AppendLine("    {");
        builder.AppendLine("      \"target\": \"" + EscapeJson(hookTarget) + "\",");
        builder.AppendLine("      \"signature\": \"" + EscapeJson(signature) + "\",");
        builder.AppendLine("      \"description\": \"来自 a11y-brief 的候选 " + EscapeJson(candidate.Id) + "\"");
        builder.AppendLine("    }");
        builder.AppendLine("  ]");
        builder.AppendLine("}");
        builder.AppendLine("```");
        builder.AppendLine();
    }

    private static void AppendBoundarySection(StringBuilder builder, AnalysisReport analysis)
    {
        builder.AppendLine("## 5. 边界与未验证");
        builder.AppendLine();
        foreach (var line in analysis.Unverified)
        {
            builder.AppendLine("- " + line);
        }

        builder.AppendLine("- 本简报的控件、绑定、导航均为静态启发式结果；运行期是否可聚焦、是否真的朗读，仍需 manual 模式与真机 verify。");
    }

    private static IReadOnlyList<string> BuildNextSteps(AnalysisReport analysis)
    {
        var steps = new List<string>();
        var top = analysis.Candidates.OrderByDescending(c => c.Score).FirstOrDefault();
        if (top is not null)
        {
            steps.Add($"先试 {top.Id} 作为 mainHook（{ToPatchPointTarget(top)}），失败再换下一个高置信候选。");
        }

        var include = analysis.ControlSurface.Navigation
            .Where(n => n.Suggest == "include")
            .OrderByDescending(n => n.Confidence)
            .Take(3)
            .ToList();
        foreach (var navigation in include)
        {
            var control = analysis.ControlSurface.Controls.FirstOrDefault(c => c.Id == navigation.ControlId);
            if (control is not null)
            {
                steps.Add($"导航优先补 {control.Id}（{control.OwnerType}.{control.Member}，置信度 {control.Confidence:F2}）。");
            }
        }

        if (analysis.ControlSurface.Navigation.All(n => n.Suggest != "include"))
        {
            steps.Add("本轮没有高置信导航控件；先人工确认游戏内是否有可聚焦按钮，再决定是否投入控件补丁。");
        }

        return steps;
    }

    private static string DescribeTopEntry(AnalysisReport analysis)
    {
        var top = analysis.Candidates.OrderByDescending(c => c.Score).FirstOrDefault();
        return top is null ? "（无候选）" : $"{top.Id} {ParseSignature(top)}（{top.Score:F0} 分）";
    }

    private static string DescribeFirstAction(AnalysisReport analysis)
    {
        if (analysis.Candidates.Count == 0)
        {
            return "先人工确认文本管线是否在加密程序集/资源表里。";
        }

        if (analysis.ControlSurface.Navigation.Any(n => n.Suggest == "include"))
        {
            return "先用高置信正文入口跑一轮 plan/verify，再按 include 控件补导航。";
        }

        return "先用高置信正文入口跑一轮 plan/build/install/verify，再按运行期日志决定下一轮微调。";
    }

    private static string DescribeBitness(int bitness) => bitness switch
    {
        64 => "64 位",
        32 => "32 位",
        _ => "位数未知",
    };

    private static string ParseTier(TextCandidate candidate)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            string.Join("\n", candidate.Evidence),
            @"tier=([A-Za-z0-9]+);\s*confidence=([A-Za-z0-9]+)");
        return match.Success ? match.Groups[1].Value : "unknown";
    }

    private static string ParseConfidence(TextCandidate candidate)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            string.Join("\n", candidate.Evidence),
            @"tier=([A-Za-z0-9]+);\s*confidence=([A-Za-z0-9]+)");
        return match.Success ? match.Groups[2].Value : "unknown";
    }

    private static int? ParseCallers(TextCandidate candidate)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            string.Join("\n", candidate.Evidence),
            @"程序集内调用者 (\d+) 个");
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)
            ? count
            : null;
    }

    private static string DescribeCallers(TextCandidate candidate)
    {
        var callers = ParseCallers(candidate);
        return callers is null ? "?" : callers.Value.ToString(CultureInfo.InvariantCulture);
    }

    private static string ExplainCandidate(TextCandidate candidate)
    {
        var reasons = new List<string>();
        var callers = ParseCallers(candidate);
        if (callers is 0)
        {
            reasons.Add("无程序集内调用者，可能是死代码/教程残留");
        }

        if (candidate.Score < 50)
        {
            reasons.Add("规则分数低，证据弱");
        }

        if (candidate.Kind == TextCandidateKind.Choice)
        {
            reasons.Add("更像选项回显，不一定是正文");
        }

        if (candidate.Evidence.Any(e => e.Contains("类型级 S1", StringComparison.Ordinal)))
        {
            reasons.Add("仅靠类型级启发式");
        }

        return reasons.Count == 0 ? "规则证据较完整" : string.Join("；", reasons);
    }

    private static string ParseSignature(TextCandidate candidate)
    {
        foreach (var line in candidate.Evidence)
        {
            var index = line.IndexOf("签名：", StringComparison.Ordinal);
            if (index < 0)
            {
                continue;
            }

            var text = line[(index + "签名：".Length)..].Trim();
            var bracket = text.IndexOf(']');
            if (text.StartsWith('[') && bracket > 0)
            {
                text = text[(bracket + 1)..].Trim();
            }

            return text;
        }

        return candidate.Source;
    }

    private static string ToPatchPointTarget(TextCandidate candidate)
    {
        var source = candidate.Source;
        if (source.StartsWith("assembly:", StringComparison.Ordinal))
        {
            source = source["assembly:".Length..];
        }

        return source.Replace("::", ":", StringComparison.Ordinal);
    }

    private static string? ToAddHookTarget(TextCandidate candidate)
    {
        var target = ToPatchPointTarget(candidate);
        var bang = target.IndexOf('!');
        if (bang < 0)
        {
            return target;
        }

        return target[(bang + 1)..];
    }

    private static string? ToTuningSignature(string signature)
    {
        // "System.Void Type::Method(System.String text)" → "System.Void Type:Method(System.String text)"
        var open = signature.IndexOf('(');
        if (open < 0)
        {
            return null;
        }

        var head = signature[..open].Trim();
        var parameters = signature[open..];
        var colon = head.LastIndexOf("::", StringComparison.Ordinal);
        if (colon < 0)
        {
            return signature;
        }

        return head[..colon] + ":" + head[(colon + 2)..] + parameters;
    }

    private static string Truncate(string value, int max)
        => value.Length <= max ? value : value[..(max - 1)] + "…";

    private static string EscapeJson(string value)
        => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
}


using System.Text;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;

namespace GalA11yForge.Core.Auto;

/// <summary>一键流水线结果报告（JSON + Markdown）。只写工作区；机器可读 JSON 是主产物。</summary>
public sealed class AutoReportDocument
{
    public int SchemaVersion { get; set; } = 1;

    public DateTimeOffset GeneratedAt { get; set; }

    public string Product { get; set; } = "GalA11yForge";

    public AutoRunState State { get; set; } = new();
}

public sealed class AutoReportOutput
{
    public string JsonPath { get; set; } = string.Empty;

    public string MarkdownPath { get; set; } = string.Empty;

    public string Markdown { get; set; } = string.Empty;
}

public static class AutoReportWriter
{
    public static AutoReportOutput Write(AutoRunState state, DateTimeOffset? generatedAt = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (string.IsNullOrWhiteSpace(state.WorkspaceRoot) || string.IsNullOrWhiteSpace(state.GameSlug))
        {
            throw new ArgumentException("报告需要 workspaceRoot 与 gameSlug。", nameof(state));
        }

        var now = generatedAt ?? DateTimeOffset.UtcNow;
        var directory = Path.Combine(state.WorkspaceRoot, "reports", state.GameSlug);
        Directory.CreateDirectory(directory);

        var document = new AutoReportDocument { GeneratedAt = now, State = state };
        var markdown = BuildMarkdown(document);
        var jsonPath = Path.Combine(directory, "auto-report.json");
        var markdownPath = Path.Combine(directory, "auto-report.md");

        WriteAtomic(jsonPath, ForgeJson.Serialize(document));
        WriteAtomic(markdownPath, markdown);

        state.ReportJsonPath = jsonPath;
        state.ReportMarkdownPath = markdownPath;

        return new AutoReportOutput { JsonPath = jsonPath, MarkdownPath = markdownPath, Markdown = markdown };
    }

    private static void WriteAtomic(string path, string content)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tmp, path, overwrite: true);
    }

    public static string BuildMarkdown(AutoReportDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var state = document.State;
        var builder = new StringBuilder();
        builder.AppendLine("# 一键无障碍补丁流水线报告");
        builder.AppendLine();
        builder.AppendLine($"- 生成时间：{document.GeneratedAt:yyyy-MM-dd HH:mm:ss zzz}");
        builder.AppendLine($"- 运行 ID：`{state.RunId}`");
        builder.AppendLine($"- 游戏目录：`{state.GamePath}`");
        builder.AppendLine($"- 工作区：`{state.WorkspaceRoot}`");
        builder.AppendLine($"- 结论：**{StatusText(state.Status)}**");
        if (state.DryRun)
        {
            builder.AppendLine("- 模式：dry-run（未写游戏目录）");
        }

        if (state.ResumeCount > 0)
        {
            builder.AppendLine($"- 续跑次数：{state.ResumeCount}");
        }

        builder.AppendLine();
        builder.AppendLine("## 自动化结论与人工验收");
        builder.AppendLine();
        builder.AppendLine("自动检查只能证明“文件/账本/日志证据”，不能代替人耳确认。以下区分两类结论：");
        builder.AppendLine();
        builder.AppendLine("| 类别 | 结论 |");
        builder.AppendLine("|---|---|");
        builder.AppendLine($"| 自动化 | {AutomationConclusion(state)} |");
        builder.AppendLine($"| 人工验收 | {HumanAcceptanceConclusion(state)} |");
        builder.AppendLine();

        if (state.Strategy is not null)
        {
            builder.AppendLine("## 策略选择");
            builder.AppendLine();
            builder.AppendLine($"- 选中策略：**{state.Strategy.Name}**（`{state.Strategy.Id}`）");
            builder.AppendLine($"- 路线：{StrategySelector.RouteText(state.Strategy.Route)}；注入方式：{CapabilityAnalyzer.InjectionWire(state.Strategy.Injection)}");
            builder.AppendLine($"- 得分：兼容性 {state.Strategy.Compatibility} / 可靠性 {state.Strategy.Reliability} / 安全性 {state.Strategy.Safety} → 总分 {state.Strategy.Total}");
            foreach (var reason in state.Strategy.Reasons)
            {
                builder.AppendLine($"- {reason}");
            }

            if (state.Strategy.Risks.Count > 0)
            {
                builder.AppendLine();
                builder.AppendLine("风险：");
                foreach (var risk in state.Strategy.Risks)
                {
                    builder.AppendLine($"- {risk}");
                }
            }

            builder.AppendLine();
        }

        if (state.Capability is not null)
        {
            var capability = state.Capability;
            builder.AppendLine("## 能力评估");
            builder.AppendLine();
            builder.AppendLine("| 项 | 结论 |");
            builder.AppendLine("|---|---|");
            builder.AppendLine($"| 引擎 | {capability.EngineId} {capability.EngineVersion ?? "（版本未识别）"} |");
            builder.AppendLine($"| 运行环境 | {CapabilityAnalyzer.RuntimeWire(capability.Runtime)} |");
            builder.AppendLine($"| 注入方式 | {CapabilityAnalyzer.InjectionWire(capability.Injection)} |");
            builder.AppendLine($"| 文本捕获 | {StrategySelector.LevelText(capability.TextCapture)}（候选 {capability.DialogueCandidateCount}，高分 {capability.HighScoreCandidateCount}） |");
            builder.AppendLine($"| 选项捕获 | {StrategySelector.LevelText(capability.ChoiceCapture)} |");
            builder.AppendLine($"| 键盘控制 | {StrategySelector.LevelText(capability.KeyboardControl)} |");
            builder.AppendLine($"| 语音输出 | {StrategySelector.LevelText(capability.VoiceOutput)} |");
            builder.AppendLine($"| 支持证据 | {StrategySelector.EvidenceText(capability.Evidence)} |");
            builder.AppendLine($"| 就绪度 | {capability.ReadinessScore}/100（仅供排序，不是验收） |");
            builder.AppendLine();
            if (capability.Limitations.Count > 0)
            {
                builder.AppendLine("边界与未验证项：");
                foreach (var limitation in capability.Limitations.Take(30))
                {
                    builder.AppendLine($"- {limitation}");
                }

                builder.AppendLine();
            }
        }

        if (state.Dependencies is not null)
        {
            builder.AppendLine("## 依赖解析");
            builder.AppendLine();
            builder.AppendLine("| 依赖 | 必需 | 状态 | 路径/来源 |");
            builder.AppendLine("|---|---|---|---|");
            foreach (var item in state.Dependencies.Items)
            {
                builder.AppendLine(
                    $"| {item.DisplayName} | {(item.Required ? "是" : "否")} | {DependencyStatusText(item.Status)} | {item.Path ?? item.Source ?? item.SourceHint ?? "—"} |");
            }

            builder.AppendLine();
            if (!state.Dependencies.Ready)
            {
                builder.AppendLine("阻塞依赖：" + string.Join("、", state.Dependencies.BlockingMissing));
                builder.AppendLine();
            }
        }

        builder.AppendLine("## 阶段执行");
        builder.AppendLine();
        builder.AppendLine("| # | 阶段 | 状态 | 尝试 | 摘要 |");
        builder.AppendLine("|---|---|---|---|---|");
        var index = 1;
        foreach (var stage in AutoStages.Ordered)
        {
            var record = state.Stage(stage);
            var summary = (record.Summary ?? string.Empty)
                .Replace("|", "\\|", StringComparison.Ordinal)
                .Replace("\r", " ", StringComparison.Ordinal)
                .Replace("\n", " ", StringComparison.Ordinal);
            if (summary.Length > 120)
            {
                summary = summary[..120] + "…";
            }

            builder.AppendLine($"| {index++} | {stage.DisplayName()} | {StageStatusText(record.Status)} | {record.Attempts} | {summary} |");
        }

        builder.AppendLine();
        if (state.Failure is not null)
        {
            builder.AppendLine("## 失败与诊断");
            builder.AppendLine();
            builder.AppendLine($"- 失败阶段：{state.Diagnosis?.Stage.DisplayName() ?? "—"}");
            builder.AppendLine($"- 错误码：`{state.Failure.Code}`");
            builder.AppendLine($"- 错误：{state.Failure.Message}");
            if (!string.IsNullOrWhiteSpace(state.Failure.Suggestion))
            {
                builder.AppendLine($"- 建议：{state.Failure.Suggestion}");
            }

            if (state.Diagnosis is not null)
            {
                builder.AppendLine($"- 最可能原因：{state.Diagnosis.LikelyCause}");
                builder.AppendLine($"- 可安全自动修复：{(state.Diagnosis.CanAutoRepair ? "是（已尝试）" : "否")}");
                foreach (var repair in state.Diagnosis.SafeRepairs)
                {
                    builder.AppendLine($"  - 修复动作：{repair.Description}");
                }
            }

            builder.AppendLine();
        }

        builder.AppendLine("## 人工待办");
        builder.AppendLine();
        if (state.Todos.Count == 0)
        {
            builder.AppendLine("无。");
        }
        else
        {
            foreach (var todo in state.Todos.OrderByDescending(t => t.Blocking).ThenBy(t => t.Id, StringComparer.Ordinal))
            {
                builder.AppendLine($"### [{(todo.Blocking ? "阻断" : "提示")}] {todo.Id} {todo.Title}");
                if (!string.IsNullOrWhiteSpace(todo.Detail))
                {
                    builder.AppendLine(todo.Detail);
                }

                if (!string.IsNullOrWhiteSpace(todo.SuggestedCommand))
                {
                    builder.AppendLine();
                    builder.AppendLine("```powershell");
                    builder.AppendLine(todo.SuggestedCommand);
                    builder.AppendLine("```");
                }

                if (!string.IsNullOrWhiteSpace(todo.SuggestedAction))
                {
                    builder.AppendLine($"建议：{todo.SuggestedAction}");
                }

                builder.AppendLine();
            }
        }

        builder.AppendLine("## 证据与产物");
        builder.AppendLine();
        foreach (var stage in AutoStages.Ordered)
        {
            var record = state.Stage(stage);
            if (record.Artifacts.Count == 0)
            {
                continue;
            }

            foreach (var artifact in record.Artifacts)
            {
                builder.AppendLine($"- {stage.DisplayName()}：`{artifact}`");
            }
        }

        if (state.ReportJsonPath is not null)
        {
            builder.AppendLine($"- 机器可读报告：`{state.ReportJsonPath}`");
        }

        builder.AppendLine();
        builder.AppendLine("---");
        builder.AppendLine("本报告不包含游戏资源、台词原文或反编译产物。自动通过 ≠ 玩家实际可读；以人工验收结论为准。");
        return builder.ToString();
    }

    private static string AutomationConclusion(AutoRunState state)
    {
        var failed = state.Stages.FirstOrDefault(s => s.Status == AutoStageStatus.Failed);
        if (failed?.Error?.Code == ForgeErrorCodes.EngineUnsupported)
        {
            return $"「{failed.Stage.DisplayName()}」不支持自动处理（{failed.Error.Code}），需要人工处理。请查看下方人工待办。";
        }

        if (failed is not null)
        {
            return $"失败于「{failed.Stage.DisplayName()}」" + (failed.Error is null ? "。" : $"（{failed.Error.Code}）。");
        }

        if (state.Stages.Any(s => s.Status == AutoStageStatus.WaitingForHuman))
        {
            return "暂停，等待人工处理。";
        }

        if (state.Status == AutoRunStatus.DryRunCompleted)
        {
            return "dry-run：仅方案，未安装。";
        }

        var verify = state.Stage(AutoStage.Verify);
        if (verify.Status == AutoStageStatus.Skipped)
        {
            return "验证阶段被跳过（dry-run 或未接线）。";
        }

        return verify.Status is AutoStageStatus.Succeeded
            ? "插件与文件级自检已执行；运行期证据见验证摘要。"
            : "未完成验证。";
    }

    private static string HumanAcceptanceConclusion(AutoRunState state)
    {
        if (state.Todos.Any(t => t.Blocking && t.Category == AutoTodoCategory.Verification))
        {
            return "**待人工验收**：请启动游戏，听 3 句正文与 1 个选项；确认后才能宣称“可读”。";
        }

        if (state.Stage(AutoStage.Verify).Status == AutoStageStatus.Succeeded)
        {
            return "自动检查已通过；仍建议做一次人工走查并记录结果。";
        }

        return "尚未进入人工验收。";
    }

    public static string StatusText(AutoRunStatus status) => status switch
    {
        AutoRunStatus.NotStarted => "未开始",
        AutoRunStatus.Running => "运行中",
        AutoRunStatus.Completed => "完成",
        AutoRunStatus.CompletedWithTodos => "完成（有待人工验收项）",
        AutoRunStatus.NeedsHuman => "需要人工处理",
        AutoRunStatus.Failed => "失败",
        AutoRunStatus.RolledBack => "失败并已回滚",
        AutoRunStatus.Cancelled => "已取消",
        AutoRunStatus.DryRunCompleted => "dry-run 完成",
        _ => status.ToString(),
    };

    public static string StageStatusText(AutoStageStatus status) => status switch
    {
        AutoStageStatus.Pending => "未执行",
        AutoStageStatus.Running => "执行中",
        AutoStageStatus.Succeeded => "成功",
        AutoStageStatus.Failed => "失败",
        AutoStageStatus.Skipped => "跳过",
        AutoStageStatus.WaitingForHuman => "等待人工",
        AutoStageStatus.Cancelled => "已取消",
        _ => status.ToString(),
    };

    public static string DependencyStatusText(DependencyStatus status) => status switch
    {
        DependencyStatus.Present => "已就绪",
        DependencyStatus.AutoInstallable => "可自动补齐",
        DependencyStatus.ManualRequired => "需人工提供",
        DependencyStatus.Missing => "缺失",
        _ => "未知",
    };
}

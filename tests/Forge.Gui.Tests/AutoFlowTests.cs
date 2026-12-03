using System.Text.Json;
using GalA11yForge.Gui.Core;

namespace GalA11yForge.Gui.Tests;

/// <summary>
/// 一键流水线在 GUI 里的呈现契约：结果区要按阶段/策略/待办排成人话，
/// 执行完只念一句话（成没成、停在哪、报告在哪、下一步按什么）。
/// 所有输入都来自 CLI 的 JSON 信封，这里不重算任何业务结论。
/// </summary>
public sealed class AutoFlowTests
{
    private const string CompletedWithTodosJson = """
    {
      "ok": true,
      "command": "auto",
      "message": "一键流水线完成。",
      "data": {
        "runId": "auto-20261203-120000-abcdef",
        "status": "completed_with_todos",
        "slug": "syntheticgal",
        "dryRun": false,
        "resumeCount": 0,
        "strategy": {
          "id": "adapter:renpy",
          "name": "Ren'Py 覆盖层适配器",
          "route": "automatic_with_confirmation",
          "total": 89,
          "rationale": "首选：Ren'Py 覆盖层适配器",
          "risks": ["该引擎路线未完成真实游戏端到端验证。"]
        },
        "dependencies": { "ready": true, "items": [] },
        "stages": [
          { "stage": "detect", "status": "succeeded", "attempts": 1, "summary": "识别为 renpy" },
          { "stage": "analyze", "status": "succeeded", "attempts": 1, "summary": "4 个候选" },
          { "stage": "build", "status": "skipped", "attempts": 1, "summary": "无需编译" },
          { "stage": "install", "status": "succeeded", "attempts": 1, "summary": "9 个文件操作" },
          { "stage": "verify", "status": "succeeded", "attempts": 1, "summary": "自动验证通过" }
        ],
        "todos": [
          { "id": "V-01", "title": "人工体验验收：听 3 句正文", "blocking": false },
          { "id": "C-19", "title": "该引擎未在真实游戏端到端验证", "blocking": false }
        ],
        "reportMarkdownPath": "D:\\ws\\reports\\syntheticgal\\auto-report.md"
      }
    }
    """;

    private const string NeedsHumanJson = """
    {
      "ok": false,
      "command": "auto",
      "code": "E_DEPENDENCY_MISSING",
      "message": "需要人工处理",
      "data": {
        "runId": "auto-20261203-130000-abcdef",
        "status": "needs_human",
        "slug": "syntheticgal",
        "strategy": { "id": "adapter:unity_mono", "name": "Unity Mono 适配器", "route": "automatic", "total": 80 },
        "stages": [
          { "stage": "detect", "status": "succeeded", "attempts": 1 },
          { "stage": "dependencies", "status": "waiting_for_human", "attempts": 1, "summary": "缺少必需依赖" }
        ],
        "todos": [
          {
            "id": "D-bepinex5",
            "title": "缺少必需依赖：BepInEx 5 离线包",
            "blocking": true,
            "suggestedCommand": "forge tools list"
          },
          { "id": "C-19", "title": "未真机验证", "blocking": false }
        ],
        "reportMarkdownPath": "D:\\ws\\reports\\syntheticgal\\auto-report.md"
      }
    }
    """;

    private static ForgeRunOutcome Outcome(int exit, string json)
    {
        // CLI 的 --json 是单行信封；这里把多行测试 JSON 压成单行，走与真实 stdout 相同的解析路径。
        using var document = JsonDocument.Parse(json);
        var compact = JsonSerializer.Serialize(document.RootElement);
        return ForgeRunOutcome.Completed(exit, "forge auto --game D:\\G --json", compact, null, TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void IsAuto_DetectsAutoAndResume()
    {
        Assert.True(AutoFlow.IsAuto("forge auto --game D:\\G --json"));
        Assert.True(AutoFlow.IsAuto("forge auto --game D:\\G --resume --json"));
        Assert.True(AutoFlow.IsResume("forge auto --game D:\\G --resume --json"));
        Assert.False(AutoFlow.IsResume("forge auto --game D:\\G --json"));
        Assert.False(AutoFlow.IsAuto("forge detect --game D:\\G --json"));
        Assert.False(AutoFlow.IsAuto((string?)null));
    }

    [Fact]
    public void Narrate_RendersConclusionStrategyStagesTodosAndReport()
    {
        var data = JsonDocument.Parse(CompletedWithTodosJson).RootElement.GetProperty("data");

        var lines = AutoFlow.Narrate(data);
        var text = string.Join("\n", lines);

        Assert.Contains("结论：完成（仍有待人工验收项）", text);
        Assert.Contains("策略：Ren'Py 覆盖层适配器", text);
        Assert.Contains("自动+人工验收", text);
        Assert.Contains("阶段：共 5 个", text);
        Assert.Contains("识别引擎：成功", text);
        Assert.Contains("构建补丁：跳过", text);
        Assert.Contains("安装补丁：成功", text);
        Assert.Contains("人工待办：2 条", text);
        Assert.Contains("V-01 人工体验验收", text);
        Assert.Contains("报告：D:\\ws\\reports\\syntheticgal\\auto-report.md", text);
    }

    [Fact]
    public void Narrate_MarksBlockingTodosAndShowsSuggestedCommand()
    {
        var data = JsonDocument.Parse(NeedsHumanJson).RootElement.GetProperty("data");

        var lines = AutoFlow.Narrate(data);
        var text = string.Join("\n", lines);

        Assert.Contains("[阻断] D-bepinex5 缺少必需依赖", text);
        Assert.Contains("forge tools list", text);
        Assert.Contains("继续：处理好上面的待办后按 Alt+Z 续跑", text);
        Assert.Contains("阶段：共 2 个", text);
        Assert.Contains("等待人工 1", text);
    }

    [Fact]
    public void Announcement_CompletedWithTodos_DoesNotClaimFullyWorking()
    {
        var outcome = Outcome(5, CompletedWithTodosJson);

        var text = AutoFlow.Announcement(outcome);

        Assert.Contains("一键流水线完成（自动检查通过）", text);
        Assert.Contains("2 条人工验收待办", text);
        Assert.Contains("必须人耳确认", text);
        Assert.Contains("auto-report.md", text);
    }

    [Fact]
    public void Announcement_NeedsHuman_NamesFirstBlockingTodoAndResumeKey()
    {
        var outcome = Outcome(3, NeedsHumanJson);

        var text = AutoFlow.Announcement(outcome);

        Assert.Contains("停住", text);
        Assert.Contains("阻断 1 条", text);
        Assert.Contains("缺少必需依赖：BepInEx 5 离线包", text);
        Assert.Contains("按 Alt+Z 续跑", text);
        Assert.Contains("auto-report.md", text);
    }

    [Fact]
    public void Announcement_Failed_SuggestsDiagnoseAndResume()
    {
        const string json = """
        {"ok":false,"code":"E_ARTIFACT_INVALID","data":{"status":"failed","todos":[]}}
        """;
        var outcome = Outcome(1, json);

        var text = AutoFlow.Announcement(outcome);

        Assert.Contains("失败", text);
        Assert.Contains("Alt+K", text);
        Assert.Contains("Alt+Z", text);
    }

    [Fact]
    public void Announcement_RolledBack_SaysGameDirectoryRestored()
    {
        const string json = """
        {"ok":false,"data":{"status":"rolled_back","todos":[]}}
        """;

        var text = AutoFlow.Announcement(Outcome(5, json));

        Assert.Contains("已按安装账本回滚", text);
        Assert.Contains("Alt+K", text);
    }

    [Fact]
    public void Announcement_WithoutData_FallsBackToGenericHeadline()
    {
        var outcome = ForgeRunOutcome.Completed(0, "forge auto --game D:\\G --json", "{\"ok\":true}", null, TimeSpan.Zero);

        var text = AutoFlow.Announcement(outcome);

        Assert.Contains("一键流水线", text);
    }

    [Fact]
    public void Announcement_ResumeWithoutState_HintsAltWInsteadOfSilentError()
    {
        var outcome = ForgeRunOutcome.Completed(
            2,
            "forge auto --game D:\\G --resume --json",
            "{\"ok\":false,\"command\":\"auto\",\"code\":\"E_ARG_INVALID\",\"message\":\"没有可恢复的一键运行\"}",
            null,
            TimeSpan.Zero);

        var text = AutoFlow.Announcement(outcome);

        Assert.Contains("按 Alt+W", text);
        Assert.Contains("按 Alt+Z 续跑", text);
    }

    [Fact]
    public void Announcement_UsesWorkspaceAndSlugWhenReportPathMissing()
    {
        const string json = """
        {"ok":true,"data":{"status":"completed","slug":"syntheticgal","todos":[]}}
        """;

        var text = AutoFlow.Announcement(Outcome(0, json), @"D:\ws");

        Assert.Contains(@"D:\ws\reports\syntheticgal\auto-report.md", text);
    }

    [Fact]
    public void ResultTextBuilder_LabelsAutoAndIncludesStageData()
    {
        var outcome = Outcome(5, CompletedWithTodosJson);

        var text = ForgeResultTextBuilder.Build(outcome);

        Assert.StartsWith("【一键流水线】", text);
        Assert.Contains("数据：", text);
        Assert.Contains("阶段：共 5 个", text);
        Assert.Contains("人工待办：2 条", text);
    }

    [Fact]
    public void DiagnoseFlow_AnnouncementForAuto_UsesAutoFlow()
    {
        var outcome = Outcome(3, NeedsHumanJson);

        var text = DiagnoseFlow.Announcement(ForgeCommandKind.Auto, outcome);

        Assert.Contains("按 Alt+Z 续跑", text);
        Assert.DoesNotContain("按 Alt+K 可以生成修复简报", text);
    }
}

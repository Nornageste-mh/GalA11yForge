using GalA11yForge.Gui.Core;

namespace GalA11yForge.Gui.Tests;

/// <summary>
/// 播报文案单测。读屏用户看不到结果区之外的任何东西，
/// 「简报在哪 / 错误码是什么 / 下一步按什么」只能靠这一句话，所以措辞要钉住。
/// </summary>
public sealed class DiagnoseFlowTests
{
    private const string Workspace = @"D:\ws\gal";

    [Fact]
    public void DiagnoseSuccess_AnnouncesRepairBriefPath()
    {
        var outcome = Outcome(
            0,
            "{\"ok\":true,\"command\":\"diagnose\",\"code\":null,\"message\":\"诊断完成\",\"data\":{\"repairBriefPath\":\"reports/mystery-lover/REPAIR.md\"}}");

        var text = DiagnoseFlow.Announcement(ForgeCommandKind.Diagnose, outcome, Workspace);

        Assert.Equal("已生成修复简报：reports/mystery-lover/REPAIR.md", text);
    }

    [Fact]
    public void DiagnoseSuccess_FallsBackToWorkspaceConvention()
    {
        var outcome = Outcome(
            0,
            "{\"ok\":true,\"command\":\"diagnose\",\"data\":{\"gameSlug\":\"mystery-lover\"}}");

        var path = DiagnoseFlow.TryGetRepairBriefPath(outcome.Envelope, Workspace);

        Assert.Equal(System.IO.Path.Combine(Workspace, "reports", "mystery-lover", "REPAIR.md"), path);
        Assert.Contains("已生成修复简报：", DiagnoseFlow.Announcement(ForgeCommandKind.Diagnose, outcome, Workspace), StringComparison.Ordinal);
    }

    [Fact]
    public void DiagnoseSuccess_WithoutAnyPath_SaysWhereItIs()
    {
        var outcome = Outcome(0, "{\"ok\":true,\"command\":\"diagnose\",\"message\":\"诊断完成\"}");

        var text = DiagnoseFlow.Announcement(ForgeCommandKind.Diagnose, outcome, null);

        Assert.Equal("诊断完成：已生成修复简报，路径见结果区。", text);
    }

    [Fact]
    public void DiagnosePartialSuccess_WarnsAboutBlockingProblems()
    {
        var outcome = Outcome(
            5,
            "{\"ok\":true,\"command\":\"diagnose\",\"data\":{\"repairMarkdownPath\":\"D:/ws/reports/x/REPAIR.md\"}}");

        var text = DiagnoseFlow.Announcement(ForgeCommandKind.Diagnose, outcome, Workspace);

        Assert.Contains("已生成修复简报：D:/ws/reports/x/REPAIR.md", text, StringComparison.Ordinal);
        Assert.Contains("阻断", text, StringComparison.Ordinal);
    }

    [Fact]
    public void DiagnoseFailure_ReportsErrorCode_WithoutLoopingShortcut()
    {
        var outcome = Outcome(
            3,
            "{\"ok\":false,\"command\":\"diagnose\",\"code\":\"E_DEPENDENCY_MISSING\",\"message\":\"缺少工作区产物\"}");

        var text = DiagnoseFlow.Announcement(ForgeCommandKind.Diagnose, outcome, Workspace);

        Assert.Contains("诊断失败", text, StringComparison.Ordinal);
        Assert.Contains("E_DEPENDENCY_MISSING", text, StringComparison.Ordinal);
        // 诊断自己失败时不要再让用户「按 Alt+K 诊断」，那会绕圈。
        Assert.DoesNotContain(DiagnoseFlow.DiagnoseHint, text, StringComparison.Ordinal);
    }

    [Fact]
    public void DiagnoseCanceled_SaysSo()
    {
        var outcome = ForgeRunOutcome.Canceled("forge diagnose", string.Empty, null, TimeSpan.FromSeconds(1));

        Assert.Equal("诊断已取消。", DiagnoseFlow.Announcement(ForgeCommandKind.Diagnose, outcome, Workspace));
    }

    [Fact]
    public void OtherCommandFailure_AnnouncesCodeAndDiagnoseShortcut()
    {
        var outcome = Outcome(
            2,
            "{\"ok\":false,\"command\":\"build\",\"code\":\"E_GENERATE_EDITS\",\"message\":\"生成工程被改过\"}",
            commandLine: "forge build --game x");

        var text = DiagnoseFlow.Announcement(ForgeCommandKind.Build, outcome, Workspace);

        Assert.Contains("E_GENERATE_EDITS", text, StringComparison.Ordinal);
        Assert.Contains("按 Alt+K 可以生成修复简报。", text, StringComparison.Ordinal);
        Assert.Contains("按 Tab 到结果区", text, StringComparison.Ordinal);
    }

    [Fact]
    public void OtherCommandSuccess_StaysShort()
    {
        var outcome = Outcome(
            0,
            "{\"ok\":true,\"command\":\"build\",\"message\":\"构建完成\"}",
            commandLine: "forge build --game x");

        var text = DiagnoseFlow.Announcement(ForgeCommandKind.Build, outcome, Workspace);

        Assert.DoesNotContain("Alt+K", text, StringComparison.Ordinal);
        Assert.Contains("构建补丁", text, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingErrorCode_IsDescribedHonestly()
    {
        var outcome = Outcome(
            1,
            "{\"ok\":false,\"command\":\"build\",\"message\":\"内部错误\"}",
            commandLine: "forge build --game x");

        var text = DiagnoseFlow.Announcement(ForgeCommandKind.Build, outcome, Workspace);

        Assert.Contains("未知（命令没有给出代码）", text, StringComparison.Ordinal);
    }

    [Fact]
    public void BriefPathLookup_IsCaseInsensitiveAndIgnoresNonStrings()
    {
        var outcome = Outcome(
            0,
            "{\"ok\":true,\"command\":\"diagnose\",\"data\":{\"RepairMarkdownPath\":\"D:/x/REPAIR.md\",\"repairBrief\":12}}");

        Assert.Equal("D:/x/REPAIR.md", DiagnoseFlow.TryGetRepairBriefPath(outcome.Envelope, Workspace));
    }

    [Fact]
    public void BriefPathLookup_ReturnsNullForMissingEnvelope()
    {
        Assert.Null(DiagnoseFlow.TryGetRepairBriefPath(null, Workspace));

        var noData = Outcome(0, "{\"ok\":true,\"command\":\"diagnose\"}");
        Assert.Null(DiagnoseFlow.TryGetRepairBriefPath(noData.Envelope, Workspace));
    }

    private static ForgeRunOutcome Outcome(int exitCode, string json, string commandLine = "forge diagnose")
        => ForgeRunOutcome.Completed(exitCode, commandLine, json, string.Empty, TimeSpan.FromSeconds(1));
}

using GalA11yForge.Gui.Core;

namespace Forge.Gui.Tests;

/// <summary>
/// 0.2.90：工具页的「人话」层 —— 把 CLI 的 JSON / 错误码翻译成状态行摘要，
/// 以及旧版 <c>forge.exe</c> 没有 selfcheck / serve 时的降级提示。
/// </summary>
public sealed class ToolFeedbackTests
{
    private const string InstallSuccessJson = """
        {"ok":true,"command":"tools","subcommand":"install","messages":[],"tool":{"id":"bepinex5","displayName":"BepInEx 5","status":"ready","statusText":"已就绪","message":"随包工具 BepInEx 5 校验通过；随包工具不进缓存、不复制作。","path":"C:\\repo\\tools\\bepinex\\BepInEx_win_x64_5.4.23.5.zip","version":"5.4.23.5","changed":false}}
        """;

    private const string PrunePreviewJson = """
        {"ok":true,"command":"tools","subcommand":"prune","applied":false,"deleteCount":3,"deletableBytes":2048,"tempDirectories":["tmp-a","tmp-b"],"tempBytes":1024,"warnings":[],"items":[]}
        """;

    private const string PruneAppliedJson = """
        {"ok":true,"command":"tools","subcommand":"prune","applied":true,"deleteCount":2,"deletableBytes":3072,"result":{"deletedEntries":2,"deletedBytes":3072,"deletedTempDirectories":1,"deletedTempBytes":1024,"failures":0}}
        """;

    private static ForgeRunOutcome Outcome(int exitCode, string stdout, string stderr = "")
        => ForgeRunOutcome.Completed(exitCode, "forge", stdout, stderr, TimeSpan.FromSeconds(1));

    [Fact]
    public void BuildInstallSummary_NamesToolVersionAndMessage()
    {
        var summary = ToolFeedback.BuildInstallSummary(InstallSuccessJson);

        Assert.Contains("已校验：BepInEx 5（bepinex5）", summary);
        Assert.Contains("已就绪", summary);
        Assert.Contains("版本 5.4.23.5", summary);
        Assert.Contains("随包工具不进缓存", summary);
    }

    [Fact]
    public void BuildInstallSummary_UsesUpdatedWordingAndFallsBackOnGarbage()
    {
        const string changedJson = """
            {"ok":true,"tool":{"id":"ghidra","displayName":"Ghidra","statusText":"已就绪","version":"12.1.4","changed":true}}
            """;

        Assert.StartsWith("已更新：Ghidra（ghidra）", ToolFeedback.BuildInstallSummary(changedJson));

        var fallback = ToolFeedback.BuildInstallSummary("不是 JSON");
        Assert.Contains("没有解析到工具详情", fallback);
    }

    [Fact]
    public void BuildPruneSummary_ReportsPreviewAndAppliedResults()
    {
        var preview = ToolFeedback.BuildPruneSummary(PrunePreviewJson, applied: false);
        Assert.Contains("可清理 3 个过期包", preview);
        Assert.Contains("2 个临时目录", preview);
        Assert.Contains("共 3 KB", preview);
        Assert.Contains("可以点", preview);

        var applied = ToolFeedback.BuildPruneSummary(PruneAppliedJson, applied: true);
        Assert.Contains("已清理缓存：删除 2 个过期包", applied);
        Assert.Contains("1 个临时目录", applied);
        Assert.Contains("释放 4 KB", applied);
        Assert.DoesNotContain("删除失败", applied);
    }

    [Fact]
    public void IsUnknownToolSubcommand_RecognisesOldCliErrors()
    {
        // 旧 CLI 对 `tools selfcheck` 的真实回复：exit 2 + E_ARG_INVALID + 「未知的 tools 子命令」。
        var oldCliJson = """
            {"ok":false,"command":"","code":"E_ARG_INVALID","message":"未知的 tools 子命令：selfcheck。","suggestion":"可用子命令：list、install <id>、prune。"}
            """;
        Assert.True(ToolFeedback.IsUnknownToolSubcommand(Outcome(2, oldCliJson), "selfcheck"));

        // 没有 --json 时走 stderr 人类可读文案。
        var stderr = "错误 [E_ARG_INVALID]：未知命令：serve。";
        Assert.True(ToolFeedback.IsUnknownToolSubcommand(Outcome(2, string.Empty, stderr), "serve"));

        // 正常安装失败不算「命令缺失」。
        var installFailure = """
            {"ok":false,"code":"E_TOOL_INSTALL","message":"下载失败"}
            """;
        Assert.False(ToolFeedback.IsUnknownToolSubcommand(Outcome(3, installFailure), "selfcheck"));
        Assert.False(ToolFeedback.IsUnknownToolSubcommand(null, "selfcheck"));
    }

    [Fact]
    public void DescribeSelfcheckFailure_FallsBackToComponentHint()
    {
        var oldCliJson = """
            {"ok":false,"code":"E_ARG_INVALID","message":"未知的 tools 子命令：selfcheck。"}
            """;

        var text = ToolFeedback.DescribeSelfcheckFailure(Outcome(2, oldCliJson));
        Assert.Equal(ToolFeedback.SelfcheckUnavailableHint, text);
        Assert.Contains("0.2.90", text);
    }

    [Fact]
    public void DescribeFailure_ExplainsDiscoverOnlyAndLaunchFailures()
    {
        var discoverOnly = """
            {"ok":false,"code":"E_TOOL_DISCOVER_ONLY","message":"JDK 只能探测，不能安装。","suggestion":"请手动安装 JDK 21。"}
            """;
        var text = ToolFeedback.DescribeFailure(Outcome(3, discoverOnly), "安装失败");
        Assert.Contains("只能探测", text);
        Assert.Contains("请手动安装 JDK 21", text);

        var launch = ForgeRunOutcome.LaunchFailed("forge", "文件不存在", TimeSpan.Zero);
        var launchText = ToolFeedback.DescribeFailure(launch, "读取工具清单失败");
        Assert.Contains("没能启动 forge.exe", launchText);
        Assert.Contains("文件不存在", launchText);
    }

    [Fact]
    public void Confirmations_SayWhatWillHappen()
    {
        var tool = new ToolEntry
        {
            Id = "ghidra",
            DisplayName = "Ghidra",
            Kind = ToolKind.AutoDownload,
            Version = "12.1.4",
            SizeBytes = 569_000_000,
            SizeLabel = "543.3 MB",
            Readiness = ToolReadiness.NeedsDownload,
            StatusText = "需下载",
        };

        var install = ToolFeedback.DescribeInstallConfirmation(tool);
        Assert.Contains("Ghidra", install);
        Assert.Contains("12.1.4", install);
        Assert.Contains("联网", install);
        Assert.Contains("543.3 MB", install);

        var prune = ToolFeedback.DescribePruneConfirmation(deletableBytes: 4096, deleteCount: 2, tempDirectories: 1);
        Assert.Contains("删除 2 个过期包", prune);
        Assert.Contains("1 个临时目录", prune);
        Assert.Contains("4 KB", prune);
        Assert.Contains("继续吗", prune);
    }

    [Fact]
    public void BuildSelfcheckSummary_ReportsErrorsAndWarnings()
    {
        const string failedJson = """
            {"ok":false,"command":"tools","subcommand":"selfcheck","data":{"toolId":"bepinex5","total":3,"passed":1,"warnings":1,"errors":2,"checks":[],"reports":[]}}
            """;

        var text = ToolFeedback.BuildSelfcheckSummary(failedJson);

        Assert.NotNull(text);
        Assert.Contains("「bepinex5」", text);
        Assert.Contains("2 个错误", text);
        Assert.Contains("1 条警告", text);
        Assert.Contains("重跑自检", text);
    }

    [Fact]
    public void BuildSelfcheckSummary_PassesAndFallsBackWhenUnparsable()
    {
        const string passJson = """
            {"ok":true,"command":"tools","subcommand":"selfcheck","data":{"toolId":"framework","total":4,"passed":4,"warnings":0,"errors":0,"checks":[],"reports":[]}}
            """;

        var text = ToolFeedback.BuildSelfcheckSummary(passJson);

        Assert.NotNull(text);
        Assert.Contains("「framework」自检通过", text);
        Assert.Contains("共 4 项检查", text);

        Assert.Null(ToolFeedback.BuildSelfcheckSummary("not json at all"));
        Assert.Null(ToolFeedback.BuildSelfcheckSummary(""));
        Assert.Null(ToolFeedback.BuildSelfcheckSummary(null));
    }
}

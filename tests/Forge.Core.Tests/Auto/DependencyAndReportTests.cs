using GalA11yForge.Core.Auto;

namespace GalA11yForge.Core.Tests.Auto;

public sealed class DependencyAndReportTests
{
    [Fact]
    public void Resolve_AllPresent_IsReady()
    {
        var requirements = new[]
        {
            Req("game-exe", required: true),
            Req("framework", required: true),
        };
        var probes = new Dictionary<string, DependencyProbeResult>(StringComparer.OrdinalIgnoreCase)
        {
            ["game-exe"] = new() { Id = "game-exe", Present = true, Path = @"D:\game\game.exe" },
            ["framework"] = new() { Id = "framework", Present = true, Path = @"D:\app\Framework" },
        };

        var report = DependencyResolver.Resolve(requirements, probes);

        Assert.True(report.Ready);
        Assert.Empty(report.BlockingMissing);
        Assert.All(report.Items, item => Assert.Equal(DependencyStatus.Present, item.Status));
    }

    [Fact]
    public void Resolve_MissingRequired_BlocksWithTodo()
    {
        var report = DependencyResolver.Resolve(
            new[] { Req("framework", required: true) },
            new Dictionary<string, DependencyProbeResult>());

        Assert.False(report.Ready);
        Assert.Contains("framework", report.BlockingMissing);
        Assert.Contains(report.Todos, t => t.Id == "D-framework" && t.Blocking);
    }

    [Fact]
    public void Resolve_AutoInstallable_IsNotBlocking()
    {
        var requirement = Req("bepinex5", required: true);
        requirement.AutoInstallable = true;

        var report = DependencyResolver.Resolve(
            new[] { requirement },
            new Dictionary<string, DependencyProbeResult>());

        Assert.True(report.Ready);
        Assert.Contains("bepinex5", report.AutoInstallable);
        Assert.DoesNotContain("bepinex5", report.BlockingMissing);
    }

    [Fact]
    public void Resolve_DownloadableWithoutNetwork_IsManualRequired()
    {
        var requirement = Req("bepinex5", required: true);
        requirement.Downloadable = true;

        var report = DependencyResolver.Resolve(
            new[] { requirement },
            new Dictionary<string, DependencyProbeResult>(),
            allowAutoInstall: false,
            allowNetwork: false);

        Assert.False(report.Ready);
        Assert.Contains("bepinex5", report.ManualRequired);
        Assert.Contains(report.Todos, t => t.Id == "D-bepinex5");
    }

    [Fact]
    public void Resolve_DownloadableWithNetwork_IsAutoInstallable()
    {
        var requirement = Req("bepinex5", required: true);
        requirement.Downloadable = true;
        requirement.License = "LGPL-2.1";
        requirement.PinnedVersion = "5.4.23.5";
        requirement.SourceUrl = "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.5/x.zip";
        requirement.Sha256 = new string('a', 64);

        var report = DependencyResolver.Resolve(
            new[] { requirement },
            new Dictionary<string, DependencyProbeResult>(),
            allowAutoInstall: false,
            allowNetwork: true);

        Assert.True(report.Ready);
        Assert.Contains("bepinex5", report.AutoInstallable);
    }

    [Fact]
    public void Resolve_OptionalMissing_IsNotBlocking()
    {
        var report = DependencyResolver.Resolve(
            new[] { Req("speech-runtime", required: false) },
            new Dictionary<string, DependencyProbeResult>());

        Assert.True(report.Ready);
        Assert.Empty(report.BlockingMissing);
    }

    [Fact]
    public void RequirementsFor_UnityMono_ListsLoaderDotnetFramework()
    {
        var strategy = new AutoStrategy
        {
            Id = "adapter:unity_mono",
            AdapterEngineId = "unity_mono",
            Injection = InjectionKind.BepInEx5,
        };
        var capability = new CapabilityProfile
        {
            EngineId = "unity_mono",
            Injection = InjectionKind.BepInEx5,
            RequiresFramework = true,
        };

        var ids = DependencyResolver.RequirementsFor(strategy, capability).Select(r => r.Id).ToList();

        Assert.Contains("game-exe", ids);
        Assert.Contains("bepinex5", ids);
        Assert.Contains("dotnet", ids);
        Assert.Contains("framework", ids);
        Assert.Contains("speech-runtime", ids);
        Assert.DoesNotContain("il2cpp-interop", ids);
    }

    [Fact]
    public void RequirementsFor_Renpy_NeedsNoLoader()
    {
        var strategy = new AutoStrategy
        {
            Id = "adapter:renpy",
            AdapterEngineId = "renpy",
            Injection = InjectionKind.RenpyOverlay,
        };
        var capability = new CapabilityProfile { EngineId = "renpy", Injection = InjectionKind.RenpyOverlay };

        var ids = DependencyResolver.RequirementsFor(strategy, capability).Select(r => r.Id).ToList();

        Assert.Contains("game-exe", ids);
        Assert.DoesNotContain("bepinex5", ids);
        Assert.DoesNotContain("dotnet", ids);
    }

    [Fact]
    public void Report_WritesJsonAndMarkdown()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "forge-auto-report", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var state = AutoRunState.Create(
            "run-report",
            @"D:\fixtures\game",
            "fixture-game",
            workspace,
            dryRun: false,
            DateTimeOffset.UtcNow,
            new AutoPipelineOptions { GamePath = @"D:\fixtures\game", WorkspaceRoot = workspace });
        state.Status = AutoRunStatus.NeedsHuman;
        state.Strategy = new AutoStrategy
        {
            Id = "adapter:unity_mono",
            Name = "Unity Mono 适配器",
            Route = AutoStrategyRoute.AutomaticWithConfirmation,
            Injection = InjectionKind.BepInEx5,
            Total = 78,
        };
        state.Capability = new CapabilityProfile
        {
            EngineId = "unity_mono",
            TextCapture = CapabilityLevel.Strong,
            VoiceOutput = CapabilityLevel.Strong,
        };
        state.Todos.Add(AutoTodo.Create(
            "V-1",
            "人工验收：听 3 句台词",
            blocking: true,
            category: AutoTodoCategory.Verification,
            suggestedCommand: "forge auto --game <游戏目录> --resume"));
        state.Stage(AutoStage.Install).Status = AutoStageStatus.Succeeded;
        state.Stage(AutoStage.Install).Summary = "已安装 12 个文件";
        state.Stage(AutoStage.Verify).Status = AutoStageStatus.WaitingForHuman;

        var output = AutoReportWriter.Write(state, DateTimeOffset.UtcNow);

        Assert.True(File.Exists(output.JsonPath));
        Assert.True(File.Exists(output.MarkdownPath));
        Assert.Contains("# 一键无障碍补丁流水线报告", output.Markdown);
        Assert.Contains("策略选择", output.Markdown);
        Assert.Contains("人工待办", output.Markdown);
        Assert.Contains("V-1", output.Markdown);
        Assert.Contains("待人工验收", output.Markdown);
        Assert.Equal(output.JsonPath, state.ReportJsonPath);
    }

    [Fact]
    public void ExitCodes_MapStatuses()
    {
        Assert.Equal(0, AutoExitCodes.FromStatus(AutoRunStatus.Completed));
        Assert.Equal(5, AutoExitCodes.FromStatus(AutoRunStatus.CompletedWithTodos));
        Assert.Equal(3, AutoExitCodes.FromStatus(AutoRunStatus.NeedsHuman));
        Assert.Equal(1, AutoExitCodes.FromStatus(AutoRunStatus.Failed));
        Assert.Equal(5, AutoExitCodes.FromStatus(AutoRunStatus.RolledBack));
        Assert.Equal(130, AutoExitCodes.FromStatus(AutoRunStatus.Cancelled));
        Assert.Equal(
            4,
            AutoExitCodes.FromStatus(
                AutoRunStatus.Failed,
                GalA11yForge.Core.Results.ForgeError.Create(
                    GalA11yForge.Core.Results.ForgeErrorCodes.EngineUnsupported,
                    "unsupported",
                    null)));
    }

    [Fact]
    public void Diagnosis_DependencyFailure_SuggestsSafeRefresh()
    {
        var diagnosis = AutoDiagnosisEngine.Diagnose(
            AutoStage.Dependencies,
            GalA11yForge.Core.Results.ForgeError.Create(
                GalA11yForge.Core.Results.ForgeErrorCodes.DependencyMissing,
                "缺少 BepInEx 包。",
                "放置离线包。"));

        Assert.True(diagnosis.CanAutoRepair);
        Assert.Contains(diagnosis.SafeRepairs, r => r.Kind == AutoRepairKind.RefreshDependencies);
        Assert.Contains(diagnosis.HumanTodos, t => t.Category == AutoTodoCategory.Dependency);
    }

    [Fact]
    public void Diagnosis_GenerateEdits_DoesNotAutoForce()
    {
        var diagnosis = AutoDiagnosisEngine.Diagnose(
            AutoStage.Generate,
            GalA11yForge.Core.Results.ForgeError.Create(
                GalA11yForge.Core.Results.ForgeErrorCodes.GenerateEdits,
                "生成工程有手改。",
                "用 --reuse 或 --force。"));

        Assert.False(diagnosis.CanAutoRepair);
        Assert.Contains(diagnosis.HumanTodos, t => t.Id == "X-EDITS" && t.Blocking);
    }

    [Fact]
    public void DependencySourcePolicy_TrustedPinnedHttps_IsAllowed()
    {
        var decision = GalA11yForge.Core.Tools.DependencySourcePolicy.Evaluate(
            new GalA11yForge.Core.Tools.DependencySourceDefinition
            {
                Id = "ghidra",
                Version = "12.2",
                SourceUrl = "https://github.com/NationalSecurityAgency/ghidra/releases/download/x/ghidra.zip",
                Sha256 = new string('a', 64),
                License = "Apache-2.0",
            },
            allowNetwork: true,
            userAuthorized: true,
            offlineMode: false);

        Assert.True(decision.Allowed);
        Assert.Contains("受信任", decision.Summary);
    }

    [Theory]
    [InlineData(null, "12.2", "https://github.com/x/y.zip", "缺少固定 sha256")]
    [InlineData("latest", "latest", "https://github.com/x/y.zip", "版本未固定")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "1.0", "http://github.com/x/y.zip", "不是 https")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "1.0", "https://evil.example.com/x.zip", "不在受信任清单")]
    public void DependencySourcePolicy_Unsatisfied_IsBlockedWithReason(
        string? sha, string version, string url, string expectedReason)
    {
        var decision = GalA11yForge.Core.Tools.DependencySourcePolicy.Evaluate(
            new GalA11yForge.Core.Tools.DependencySourceDefinition
            {
                Id = "tool",
                Version = version,
                SourceUrl = url,
                Sha256 = sha,
                License = "MIT",
            },
            allowNetwork: true,
            userAuthorized: true,
            offlineMode: false);

        Assert.False(decision.Allowed);
        Assert.Contains(decision.Reasons, reason => reason.Contains(expectedReason, StringComparison.Ordinal));
        Assert.False(string.IsNullOrWhiteSpace(decision.Remediation));
    }

    [Fact]
    public void DependencySourcePolicy_OfflineOrUnauthorized_IsBlocked()
    {
        var definition = new GalA11yForge.Core.Tools.DependencySourceDefinition
        {
            Id = "tool",
            Version = "1.0",
            SourceUrl = "https://github.com/x/y.zip",
            Sha256 = new string('a', 64),
            License = "MIT",
        };

        Assert.False(GalA11yForge.Core.Tools.DependencySourcePolicy.Evaluate(
            definition, allowNetwork: true, userAuthorized: true, offlineMode: true).Allowed);
        Assert.False(GalA11yForge.Core.Tools.DependencySourcePolicy.Evaluate(
            definition, allowNetwork: false, userAuthorized: true, offlineMode: false).Allowed);
    }

    [Fact]
    public void Resolve_DownloadableWithoutPinnedSha_IsManualRequiredNotAuto()
    {
        var requirement = new DependencyRequirement
        {
            Id = "ghidra",
            DisplayName = "Ghidra",
            Required = true,
            Downloadable = true,
            License = "Apache-2.0",
            PinnedVersion = "12.2",
            SourceUrl = "https://github.com/x/y.zip",
            // 故意不给 sha256：策略必须拒绝自动下载。
        };

        var report = DependencyResolver.Resolve(
            new[] { requirement },
            new Dictionary<string, DependencyProbeResult>(),
            allowAutoInstall: false,
            allowNetwork: true);

        Assert.False(report.Ready);
        var item = Assert.Single(report.Items);
        Assert.Equal(DependencyStatus.ManualRequired, item.Status);
        Assert.Contains("sha256", item.DownloadDecision ?? item.Remediation ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(report.Todos, todo => todo.Id == "D-ghidra" && todo.Blocking);
    }

    private static DependencyRequirement Req(string id, bool required)
        => new() { Id = id, DisplayName = id, Required = required };
}

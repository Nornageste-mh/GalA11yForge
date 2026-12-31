using GalA11yForge.Adapters;
using GalA11yForge.Core.Auto;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Detection;

namespace GalA11yForge.Adapters.KiriKiriZ.Tests;

/// <summary>
/// M1（识别与规划）+ D1（识别与策略）+ D2（脱离 Unity BepInEx）合成测试。
/// </summary>
public sealed class M1_DetectionAndPlanningTests
{
    [Fact]
    public void BuiltInAdapter_RegistersKiriKiriZ_WithStandalonePluginAndSyntheticEvidence()
    {
        Assert.True(BuiltInAdapters.TryGet(KiriKiriZConstants.EngineId, out var adapter));
        Assert.Equal(KiriKiriZConstants.EngineId, adapter.EngineId);
        Assert.Equal(EngineEvidenceLevel.SyntheticOnly, adapter.Evidence);
        Assert.False(adapter.RequiresFramework);
        Assert.NotNull(adapter.Analyzer);
        Assert.NotNull(adapter.Planner);
        Assert.NotNull(adapter.Generator);
        Assert.NotNull(adapter.Builder);
        Assert.NotNull(adapter.DeployerFactory);
        Assert.NotNull(adapter.Verifier);

        Assert.Equal(InjectionKind.StandalonePlugin, CapabilityAnalyzer.InjectionFor("kirikiriz"));
        Assert.Equal(InjectionKind.StandalonePlugin, CapabilityAnalyzer.InjectionFor("kirikiri_z"));
        Assert.Equal("standalone-plugin", CapabilityAnalyzer.InjectionWire(InjectionKind.StandalonePlugin));
        Assert.Equal("kirikiriz", EngineAliasMap.ToContractId("kirikiri_z"));
    }

    [Fact]
    public async Task S1_Positive_AnalyzePlanGenerate_NeverWritesGameDirectory()
    {
        var root = SyntheticKiriKiriFixtures.CreateTempRoot("m1-s1");
        try
        {
            var gameDir = SyntheticKiriKiriFixtures.CreateS1Positive(root);
            var before = SyntheticKiriKiriFixtures.SnapshotDirectory(gameDir);

            var adapter = new KiriKiriZAdapter();
            var ctx = new GameContext { GameDirectory = gameDir, Slug = "s1-kkz" };
            var det = new EngineDetection { Family = "kirikiriz", Bitness = 32, Confidence = 0.90 };

            var analyzed = await adapter.AnalyzeAsync(ctx, det);
            Assert.True(analyzed.Ok);
            Assert.Equal(32, analyzed.Value!.Detection.Bitness);
            Assert.Contains(analyzed.Value.Unverified, u => u.Contains("独立插件加载能力：未确认"));
            Assert.Contains(analyzed.Value.Unverified, u => u.Contains("前台正文来源与语言一致性：未确认"));

            var planned = await adapter.PlanAsync(ctx, analyzed.Value);
            Assert.True(planned.Ok);
            Assert.Equal(PlanRoute.AutomaticWithConfirmation, planned.Value!.Route);
            Assert.Single(planned.Value.Artifacts);
            Assert.Equal(KiriKiriZConstants.PluginRelativePath, planned.Value.Artifacts[0].RelativePath);
            Assert.NotNull(planned.Value.Hotkeys);
            Assert.NotEmpty(planned.Value.Hotkeys!);

            var genDir = Path.Combine(root, "gen");
            var generated = await adapter.GenerateAsync(ctx, planned.Value, genDir);
            Assert.True(generated.Ok);
            Assert.Equal("prism-single-entry", generated.Value!.Metadata["speechGateway"]);
            Assert.Equal("0", generated.Value.Metadata["vendorDirectBackends"]);
            Assert.Equal(KiriKiriZConstants.PrismPinnedVersion, generated.Value.Metadata["prismVersion"]);

            // 预览、分析、规划、生成全程不得触碰游戏目录
            var after = SyntheticKiriKiriFixtures.SnapshotDirectory(gameDir);
            Assert.Equal(before, after);
        }
        finally
        {
            SyntheticKiriKiriFixtures.SafeDelete(root);
        }
    }

    [Fact]
    public async Task S2_Negatives_AreRejectedWithClearReason_AndZeroGameWrites()
    {
        var root = SyntheticKiriKiriFixtures.CreateTempRoot("m1-s2");
        try
        {
            var adapter = new KiriKiriZAdapter();

            // 1) KiriKiri 2 被拒
            var kk2 = SyntheticKiriKiriFixtures.CreateS2KiriKiri2(root);
            var kk2Res = await adapter.AnalyzeAsync(
                new GameContext { GameDirectory = kk2, Slug = "kk2" },
                new EngineDetection { Family = "kirikiri_2", Bitness = 32, Confidence = 0.80 });
            Assert.False(kk2Res.Ok);
            Assert.Equal(ForgeErrorCodes.EngineUnsupported, kk2Res.Error!.Code);

            // 2) x64 进程被拒
            var x64 = SyntheticKiriKiriFixtures.CreateS2X64(root);
            var x64Before = SyntheticKiriKiriFixtures.SnapshotDirectory(x64);
            var x64Analysis = await adapter.AnalyzeAsync(
                new GameContext { GameDirectory = x64, Slug = "x64" },
                new EngineDetection { Family = "kirikiriz", Bitness = 64, Confidence = 0.90 });
            var x64Plan = await adapter.PlanAsync(new GameContext { GameDirectory = x64, Slug = "x64" }, x64Analysis.Value!);
            Assert.False(x64Plan.Ok);
            Assert.Contains("64", x64Plan.Error!.Message);
            Assert.Equal(x64Before, SyntheticKiriKiriFixtures.SnapshotDirectory(x64));

            // 3) 缺 plugin/ 被拒
            var noPlugin = SyntheticKiriKiriFixtures.CreateS2MissingPluginDir(root);
            var npAnalysis = await adapter.AnalyzeAsync(
                new GameContext { GameDirectory = noPlugin, Slug = "np" },
                new EngineDetection { Family = "kirikiriz", Bitness = 32, Confidence = 0.90 });
            var npPlan = await adapter.PlanAsync(new GameContext { GameDirectory = noPlugin, Slug = "np" }, npAnalysis.Value!);
            Assert.False(npPlan.Ok);
            Assert.Contains("plugin/", npPlan.Error!.Message);

            // 4) 同名文件冲突被拒
            var conflict = SyntheticKiriKiriFixtures.CreateS2NameConflict(root);
            var cfAnalysis = await adapter.AnalyzeAsync(
                new GameContext { GameDirectory = conflict, Slug = "cf" },
                new EngineDetection { Family = "kirikiriz", Bitness = 32, Confidence = 0.90 });
            var cfPlan = await adapter.PlanAsync(new GameContext { GameDirectory = conflict, Slug = "cf" }, cfAnalysis.Value!);
            Assert.False(cfPlan.Ok);
            Assert.Contains("同名", cfPlan.Error!.Message);

            // 5) 已有外部补丁被拒
            var ext = SyntheticKiriKiriFixtures.CreateS2ExternalPatch(root);
            var extAnalysis = await adapter.AnalyzeAsync(
                new GameContext { GameDirectory = ext, Slug = "ext" },
                new EngineDetection { Family = "kirikiriz", Bitness = 32, Confidence = 0.90 });
            var extPlan = await adapter.PlanAsync(new GameContext { GameDirectory = ext, Slug = "ext" }, extAnalysis.Value!);
            Assert.False(extPlan.Ok);
            Assert.Contains("a11y.dll", extPlan.Error!.Message);
        }
        finally
        {
            SyntheticKiriKiriFixtures.SafeDelete(root);
        }
    }

    [Fact]
    public async Task D2_BuildWithoutCompiler_ReportsKiriKiriZToolchainMissing_NotUnityBepInEx()
    {
        var root = SyntheticKiriKiriFixtures.CreateTempRoot("d2-build");
        try
        {
            var gameDir = SyntheticKiriKiriFixtures.CreateS1Positive(root);
            var adapter = new KiriKiriZAdapter(nativeCompiler: null);
            var ctx = new GameContext { GameDirectory = gameDir, Slug = "s1" };
            var an = await adapter.AnalyzeAsync(ctx, new EngineDetection { Family = "kirikiriz", Bitness = 32, Confidence = 0.9 });
            var pl = await adapter.PlanAsync(ctx, an.Value!);
            var gen = await adapter.GenerateAsync(ctx, pl.Value!, Path.Combine(root, "gen"));

            var built = await adapter.BuildAsync(ctx, gen.Value!);
            Assert.False(built.Ok);
            Assert.Equal(ForgeErrorCodes.DependencyMissing, built.Error!.Code);
            Assert.Contains("x86", built.Error.Message);
            Assert.DoesNotContain("Unity", built.Error.Message);
        }
        finally
        {
            SyntheticKiriKiriFixtures.SafeDelete(root);
        }
    }

    [Fact]
    public async Task D2_BuildRejectsWrongBitnessArtifact()
    {
        var root = SyntheticKiriKiriFixtures.CreateTempRoot("d2-wrongbits");
        try
        {
            var gameDir = SyntheticKiriKiriFixtures.CreateS1Positive(root);
            var badCompiler = (string _, string outPath, CancellationToken _) =>
            {
                SyntheticKiriKiriFixtures.WriteMinimalPe(outPath, is64Bit: true); // 故意产出 64 位
                return Task.FromResult(ForgeResult<string>.Success(outPath));
            };
            var adapter = new KiriKiriZAdapter(badCompiler);
            var ctx = new GameContext { GameDirectory = gameDir, Slug = "s1" };
            var an = await adapter.AnalyzeAsync(ctx, new EngineDetection { Family = "kirikiriz", Bitness = 32, Confidence = 0.9 });
            var pl = await adapter.PlanAsync(ctx, an.Value!);
            var gen = await adapter.GenerateAsync(ctx, pl.Value!, Path.Combine(root, "gen"));

            var built = await adapter.BuildAsync(ctx, gen.Value!);
            Assert.False(built.Ok);
            Assert.Equal(ForgeErrorCodes.ArtifactInvalid, built.Error!.Code);
            Assert.Contains("32", built.Error.Message);
        }
        finally
        {
            SyntheticKiriKiriFixtures.SafeDelete(root);
        }
    }

    [Fact]
    public void D1_StrategySelector_AddsBlockingTodoForUnverifiedStandalonePlugin()
    {
        var adapterFact = BuiltInAdapters.Find(KiriKiriZConstants.EngineId)!.ToFact()!;
        var capability = new CapabilityProfile
        {
            EngineId = KiriKiriZConstants.EngineId,
            DetectionConfidence = 0.95,
            Runtime = RuntimeKind.Native,
            Injection = InjectionKind.StandalonePlugin,
            Evidence = EngineEvidenceLevel.SyntheticOnly,
            CanGenerate = true,
            CanDeploy = true,
            TextCapture = CapabilityLevel.Strong,
            KeyboardControl = CapabilityLevel.Strong,
            Loader = LoaderCompatibility.NotApplicable,
        };

        var selection = StrategySelector.Select(new StrategySelectionInput
        {
            Capability = capability,
            Adapter = adapterFact,
        });
        Assert.NotNull(selection.Selected);
        Assert.Equal(AutoStrategyRoute.HumanRequired, selection.Selected!.Route);
        Assert.Contains(selection.Todos, t => t.Id == "S-KKZ-01" && t.Blocking);
    }

    [Fact]
    public async Task M1_GameInstallProbe_IsolatesSameSlugDifferentDirectories_AndDetectsHashTamper()
    {
        var root = SyntheticKiriKiriFixtures.CreateTempRoot("m1-probe");
        try
        {
            var ws = new GalA11yForge.Core.Workspaces.ForgeWorkspace(Path.Combine(root, "ws"));
            var copyA = SyntheticKiriKiriFixtures.CreateS1Positive(Path.Combine(root, "a"));
            var copyB = SyntheticKiriKiriFixtures.CreateS1Positive(Path.Combine(root, "b"));
            var buildDir = Path.Combine(root, "build");
            Directory.CreateDirectory(buildDir);
            var tpm = Path.Combine(buildDir, KiriKiriZConstants.PluginFileName);
            SyntheticKiriKiriFixtures.WriteMinimalPe(tpm, is64Bit: false);

            var deployer = new GalA11yForge.Adapters.KiriKiriZ.Deploy.KiriKiriZDeployer(ws);
            var deployed = await deployer.DeployAsync(
                new GameContext { GameDirectory = copyA, Slug = "shared-slug" },
                new BuildResult { OutputDirectory = buildDir, Artifacts = [tpm] });
            Assert.True(deployed.Ok);

            var probe = new GalA11yForge.Build.GameInstallProbe();
            var checkA = probe.CheckInstall(copyA, KiriKiriZConstants.EngineId, ws, "shared-slug");
            var checkB = probe.CheckInstall(copyB, KiriKiriZConstants.EngineId, ws, "shared-slug");
            Assert.NotNull(checkA);
            Assert.True(checkA!.Complete);
            // 同名但不同目录的副本 B 绝不能被误判为已安装
            Assert.Null(checkB);

            // 篡改副本 A 插件后不得再判为完整安装
            File.AppendAllText(Path.Combine(copyA, KiriKiriZConstants.PluginRelativePath), "tamper");
            var tampered = probe.CheckInstall(copyA, KiriKiriZConstants.EngineId, ws, "shared-slug");
            Assert.NotNull(tampered);
            Assert.False(tampered!.Complete);
        }
        finally
        {
            SyntheticKiriKiriFixtures.SafeDelete(root);
        }
    }
}

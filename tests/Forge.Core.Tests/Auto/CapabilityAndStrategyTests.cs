using GalA11yForge.Core.Auto;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Core.Tests.Auto;

public sealed class CapabilityAndStrategyTests
{
    [Fact]
    public void Capability_NoAdapter_IsBlockingAndUnready()
    {
        var profile = CapabilityAnalyzer.Analyze(new CapabilityInput
        {
            Detection = Detection("kirikiriz", confidence: 0.9),
            Analysis = Analysis(Detection("kirikiriz")),
            Adapter = null,
            GhidraAvailable = false,
        });

        Assert.False(profile.AdapterAvailable);
        Assert.Contains(profile.Todos, t => t.Id == "C-10" && t.Blocking);
        Assert.True(profile.ReadinessScore < 30);
    }

    [Fact]
    public void Capability_UnknownWithoutAnalysis_SaysUnknownNotFakeSuccess()
    {
        var profile = CapabilityAnalyzer.Analyze(new CapabilityInput
        {
            Detection = Detection("unknown", confidence: 0),
        });

        Assert.Equal(CapabilityLevel.Unknown, profile.TextCapture);
        Assert.Contains(profile.Todos, t => t.Id == "C-01");
        Assert.Equal(RuntimeKind.Unknown, profile.Runtime);
    }

    [Fact]
    public void Capability_UnityMonoWithStrongDialogue_IsStrong()
    {
        var detection = Detection("unity_mono", version: "2021.3.16f1", confidence: 0.95);
        var analysis = Analysis(detection);
        analysis.Candidates.Add(Candidate(TextCandidateKind.Dialogue, 88, "FakeDialogueManager:set_text"));
        analysis.Candidates.Add(Candidate(TextCandidateKind.Choice, 75, "FakeChoice:show"));
        analysis.Keyboard.Bindings.Add(new KeyboardBinding { Key = "Enter", Action = "submit" });

        var profile = CapabilityAnalyzer.Analyze(new CapabilityInput
        {
            Detection = detection,
            Analysis = analysis,
            Adapter = MonoAdapter(EngineEvidenceLevel.RealGameVerified),
            Loader = LoaderCompatibility.Supported,
            Voice = new VoiceFacts { BackendAvailable = true, Backends = { "NVDA" } },
        });

        Assert.Equal(CapabilityLevel.Strong, profile.TextCapture);
        Assert.Equal(CapabilityLevel.Strong, profile.ChoiceCapture);
        Assert.Equal(CapabilityLevel.Partial, profile.KeyboardControl);
        Assert.Equal(CapabilityLevel.Strong, profile.VoiceOutput);
        Assert.Equal(InjectionKind.BepInEx5, profile.Injection);
        Assert.Equal(RuntimeKind.Mono, profile.Runtime);
        Assert.True(profile.ReadinessScore >= 70);
        Assert.DoesNotContain(profile.Todos, t => t.Id == "C-19");
    }

    [Fact]
    public void Capability_Il2CppWithoutCandidates_BlocksOnTextCapture()
    {
        var detection = Detection("unity_il2cpp", confidence: 0.9);
        var profile = CapabilityAnalyzer.Analyze(new CapabilityInput
        {
            Detection = detection,
            Analysis = Analysis(detection),
            Adapter = new AdapterFact
            {
                EngineId = "unity_il2cpp",
                HasAnalyzer = true,
                HasPlanner = true,
                HasGenerator = true,
                HasDeployer = true,
                RequiresIl2CppInterop = true,
                Evidence = EngineEvidenceLevel.RealGamePartial,
            },
        });

        Assert.Equal(CapabilityLevel.None, profile.TextCapture);
        Assert.Contains(profile.Todos, t => t.Id == "C-12" && t.Blocking);
        Assert.True(profile.RequiresInterop);
    }

    [Fact]
    public void Capability_PartialScore_ProducesWarningNotBlock()
    {
        var detection = Detection("unity_mono", confidence: 0.9);
        var analysis = Analysis(detection);
        analysis.Candidates.Add(Candidate(TextCandidateKind.Dialogue, 52, "SomeType:Show"));

        var profile = CapabilityAnalyzer.Analyze(new CapabilityInput
        {
            Detection = detection,
            Analysis = analysis,
            Adapter = MonoAdapter(EngineEvidenceLevel.SyntheticOnly),
        });

        Assert.Equal(CapabilityLevel.Partial, profile.TextCapture);
        Assert.Contains(profile.Todos, t => t.Id == "C-13" && !t.Blocking);
        Assert.Contains(profile.Todos, t => t.Id == "C-19" && !t.Blocking);
    }

    [Fact]
    public void Strategy_VerifiedAdapterStrongText_IsAutomatic()
    {
        var capability = StrongMonoCapability(EngineEvidenceLevel.RealGameVerified);
        var selection = StrategySelector.Select(new StrategySelectionInput
        {
            Capability = capability,
            Adapter = MonoAdapter(EngineEvidenceLevel.RealGameVerified),
        });

        Assert.NotNull(selection.Selected);
        Assert.Equal(AutoStrategyRoute.Automatic, selection.Selected!.Route);
        Assert.Equal("adapter:unity_mono", selection.Selected.Id);
        Assert.True(selection.Selected.Total >= StrategySelector.AutomaticThreshold);
    }

    [Fact]
    public void Strategy_SyntheticEvidence_RequiresHumanAcceptance()
    {
        var capability = StrongMonoCapability(EngineEvidenceLevel.SyntheticOnly);
        var selection = StrategySelector.Select(new StrategySelectionInput
        {
            Capability = capability,
            Adapter = MonoAdapter(EngineEvidenceLevel.SyntheticOnly),
        });

        Assert.Equal(AutoStrategyRoute.AutomaticWithConfirmation, selection.Selected!.Route);
    }

    [Fact]
    public void Strategy_NoAdapterWithGhidra_IsHumanRequiredNotFakeSuccess()
    {
        var detection = Detection("kirikiriz", confidence: 0.9);
        var capability = CapabilityAnalyzer.Analyze(new CapabilityInput
        {
            Detection = detection,
            Analysis = Analysis(detection),
            Adapter = null,
            GhidraAvailable = true,
            HasRootExecutable = true,
        });

        var selection = StrategySelector.Select(new StrategySelectionInput
        {
            Capability = capability,
            Adapter = null,
            GhidraAvailable = true,
            HasRootExecutable = true,
        });

        Assert.Equal(AutoStrategyRoute.HumanRequired, selection.Selected!.Route);
        Assert.StartsWith("ghidra", selection.Selected.Id);
        Assert.Contains(selection.Todos, t => t.Blocking);
    }

    [Fact]
    public void Strategy_NoAdapterNoGhidra_IsUnsupported()
    {
        var detection = Detection("unknown", confidence: 0);
        var capability = CapabilityAnalyzer.Analyze(new CapabilityInput
        {
            Detection = detection,
            Analysis = Analysis(detection),
        });

        var selection = StrategySelector.Select(new StrategySelectionInput
        {
            Capability = capability,
            GhidraAvailable = false,
            HasRootExecutable = false,
        });

        Assert.Equal(AutoStrategyRoute.Unsupported, selection.Selected!.Route);
        Assert.Equal("unsupported", selection.Selected.Id);
        Assert.Contains(selection.Todos, t => t.Blocking);
    }

    [Fact]
    public void Strategy_UnsupportedLoader_IsHumanRequired()
    {
        var capability = StrongMonoCapability(EngineEvidenceLevel.RealGameVerified);
        capability.Loader = LoaderCompatibility.Unsupported;
        var selection = StrategySelector.Select(new StrategySelectionInput
        {
            Capability = capability,
            Adapter = MonoAdapter(EngineEvidenceLevel.RealGameVerified),
        });

        Assert.Equal(AutoStrategyRoute.HumanRequired, selection.Selected!.Route);
        Assert.Contains(selection.Selected.Todos, t => t.Id == "S-10" && t.Blocking);
    }

    [Fact]
    public void Strategy_RanksCandidatesByWeightedScore()
    {
        var capability = StrongMonoCapability(EngineEvidenceLevel.RealGameVerified);
        var strong = MonoAdapter(EngineEvidenceLevel.RealGameVerified);
        var weak = new AdapterFact
        {
            EngineId = "unity_mono",
            Name = "弱适配器",
            HasAnalyzer = true,
            Evidence = EngineEvidenceLevel.Unknown,
        };

        var selection = StrategySelector.Select(new StrategySelectionInput
        {
            Capability = capability,
            Adapter = weak,
            AlternativeAdapters = { strong },
        });

        Assert.True(selection.Candidates[0].Total >= selection.Candidates[1].Total);
        Assert.Equal("adapter:unity_mono", selection.Selected!.Id);
        Assert.True(selection.Selected!.Total >= StrategySelector.AutomaticThreshold);
    }

    // ---- helpers ----

    private static EngineDetection Detection(string engine, string? version = null, double confidence = 0.9)
        => new()
        {
            Family = engine,
            Version = version,
            Bitness = 64,
            Confidence = confidence,
            Evidence = { "file:fixture.exe", "file:fixture_Data/Managed/Assembly-CSharp.dll" },
        };

    private static AnalysisReport Analysis(EngineDetection detection) => new()
    {
        Detection = detection,
        GamePath = @"D:\fixtures",
    };

    private static TextCandidate Candidate(TextCandidateKind kind, double score, string source)
        => new() { Id = "tc-" + Guid.NewGuid().ToString("N")[..6], Kind = kind, Score = score, Source = source };

    private static AdapterFact MonoAdapter(EngineEvidenceLevel evidence) => new()
    {
        EngineId = "unity_mono",
        Name = "Unity Mono 适配器",
        Version = "1.0.0",
        HasAnalyzer = true,
        HasPlanner = true,
        HasGenerator = true,
        HasDeployer = true,
        RequiresFramework = true,
        Evidence = evidence,
    };

    private static CapabilityProfile StrongMonoCapability(EngineEvidenceLevel evidence)
    {
        var detection = Detection("unity_mono", "2021.3.16f1", 0.95);
        var analysis = Analysis(detection);
        analysis.Candidates.Add(Candidate(TextCandidateKind.Dialogue, 88, "DialogueManager:set_text"));
        analysis.Candidates.Add(Candidate(TextCandidateKind.Choice, 78, "Choice:show"));
        return CapabilityAnalyzer.Analyze(new CapabilityInput
        {
            Detection = detection,
            Analysis = analysis,
            Adapter = MonoAdapter(evidence),
            Loader = LoaderCompatibility.Supported,
            Voice = new VoiceFacts { BackendAvailable = true },
        });
    }
}

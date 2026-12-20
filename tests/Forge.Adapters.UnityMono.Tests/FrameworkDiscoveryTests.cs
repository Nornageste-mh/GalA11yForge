using GalA11yForge.Adapters.UnityMono.Internal;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Adapters.UnityMono.Tests;

public sealed class FrameworkDiscoveryTests
{
    [Fact]
    public void Locate_DiscoversManagedVnFrameworkAssemblies_AndFiltersThirdPartyNoise()
    {
        var root = Path.Combine(Path.GetTempPath(), "gala11y-asmdef-" + Guid.NewGuid().ToString("N")[..8]);
        var managed = Path.Combine(root, "Demo_Data", "Managed");
        Directory.CreateDirectory(managed);
        try
        {
            File.WriteAllBytes(Path.Combine(managed, "Assembly-CSharp.dll"), new byte[64]);
            File.WriteAllBytes(Path.Combine(managed, "Elringus.Naninovel.Runtime.dll"), new byte[64]);
            File.WriteAllBytes(Path.Combine(managed, "Fungus.dll"), new byte[64]);
            File.WriteAllBytes(Path.Combine(managed, "DOTween.dll"), new byte[64]);
            File.WriteAllBytes(Path.Combine(managed, "TapSDK.Core.Runtime.dll"), new byte[64]);
            File.WriteAllBytes(Path.Combine(managed, "BestHTTP.dll"), new byte[64]);
            File.WriteAllBytes(Path.Combine(managed, "UnityEngine.CoreModule.dll"), new byte[64]);

            var result = UnityMonoDiscovery.Locate(GameContext.Create(root, root, "demo"));
            Assert.True(result.Ok, result.Error?.Message);
            var names = result.Value!.AdditionalAssemblyPaths.Select(Path.GetFileName).ToList();

            Assert.Contains("Elringus.Naninovel.Runtime.dll", names);
            Assert.Contains("Fungus.dll", names);
            Assert.DoesNotContain("DOTween.dll", names);
            Assert.DoesNotContain("TapSDK.Core.Runtime.dll", names);
            Assert.DoesNotContain("BestHTTP.dll", names);
            Assert.DoesNotContain("UnityEngine.CoreModule.dll", names);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Planner_PreservesNonPrimaryAssembly_WithoutAssemblyCSharpPrefix()
    {
        var planner = new UnityMonoPlanner();
        var ctx = GameContext.Create(@"C:\fake\aliya", @"C:\fake\ws", "aliya");
        var report = new AnalysisReport
        {
            GamePath = ctx.GameDirectory,
            Detection = new EngineDetection
            {
                Family = UnityMonoAdapter.EngineId,
                Version = "2022.3.1f1",
                Bitness = 64,
                Confidence = 0.95,
            },
            Candidates = new List<TextCandidate>
            {
                new()
                {
                    Id = "c-fungus",
                    Kind = TextCandidateKind.Dialogue,
                    Source = "assembly:Fungus.dll!/Fungus.TextAdapter::set_Text",
                    Score = 92,
                    Evidence = new List<string>
                    {
                        "置信度：high",
                        "签名：[Fungus.dll] System.Void Fungus.TextAdapter::set_Text(System.String value)",
                    },
                },
                new()
                {
                    Id = "c-primary",
                    Kind = TextCandidateKind.Dialogue,
                    Source = "assembly:Assembly-CSharp.dll!/DialogueUI::ShowLine",
                    Score = 90,
                    Evidence = new List<string>
                    {
                        "置信度：high",
                        "签名：[Assembly-CSharp.dll] System.Void DialogueUI::ShowLine(System.String text)",
                    },
                },
            },
        };

        var result = await planner.PlanAsync(ctx, report);
        Assert.True(result.Ok, result.Error?.Message);
        var targets = result.Value!.PatchPoints.Select(p => p.Target).ToList();
        Assert.Contains("Fungus.TextAdapter:set_Text", targets);
        Assert.DoesNotContain("Assembly-CSharp.dll!/Fungus.TextAdapter:set_Text", targets);
        Assert.Contains("Assembly-CSharp.dll!/DialogueUI:ShowLine", targets);
    }
}

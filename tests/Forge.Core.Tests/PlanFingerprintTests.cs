using GalA11yForge.Core.Generation;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Core.Tests;

public sealed class PlanFingerprintTests
{
    private static void AssertChangedBy(Action<PatchPlan> mutate)
    {
        var reference = PlanFingerprint.Compute(TestData.Plan());
        var plan = TestData.Plan();
        mutate(plan);
        Assert.NotEqual(reference, PlanFingerprint.Compute(plan));
    }

    [Fact]
    public void Compute_IsStableAndLowercaseSha256()
    {
        var first = PlanFingerprint.Compute(TestData.Plan());
        var second = PlanFingerprint.Compute(TestData.Plan());

        Assert.Equal(first, second);
        Assert.Equal(64, first.Length);
        Assert.Matches("^[0-9a-f]{64}$", first);
    }

    [Fact]
    public void Compute_IgnoresGamePathAndTopLevelConfidence()
    {
        var first = TestData.Plan();
        var second = TestData.Plan();
        second.Target.GamePath = "E:\\Other\\Sample";
        second.Confidence = 0.12;

        Assert.Equal(PlanFingerprint.Compute(first), PlanFingerprint.Compute(second));
    }

    [Fact]
    public void Compute_IgnoresPatchPointOrder()
    {
        var first = TestData.Plan();
        first.PatchPoints.Add(new PatchPoint
        {
            Id = "pp-002",
            Kind = PatchPointKind.Config,
            Target = "BepInEx/config.cfg",
            Confidence = 0.5,
            Description = "配置",
        });
        var second = TestData.Plan();
        second.PatchPoints.Add(new PatchPoint
        {
            Id = "pp-002",
            Kind = PatchPointKind.Config,
            Target = "BepInEx/config.cfg",
            Confidence = 0.5,
            Description = "配置",
        });
        second.PatchPoints.Reverse();

        Assert.Equal(PlanFingerprint.Compute(first), PlanFingerprint.Compute(second));
    }

    [Fact]
    public void Compute_RoundsConfidenceToFourDecimals()
    {
        var first = TestData.Plan();
        first.PatchPoints[0].Confidence = 0.12344;
        var second = TestData.Plan();
        second.PatchPoints[0].Confidence = 0.1234;

        Assert.Equal(PlanFingerprint.Compute(first), PlanFingerprint.Compute(second));
    }

    [Fact]
    public void Compute_ChangesWhenPatchPointTargetChanges()
        => AssertChangedBy(plan => plan.PatchPoints[0].Target = "OtherManager::ShowText");

    [Fact]
    public void Compute_ChangesWhenPatchPointDescriptionChanges()
        => AssertChangedBy(plan => plan.PatchPoints[0].Description = "改了描述");

    [Fact]
    public void Compute_ChangesWhenPatchPointConfidenceChanges()
        => AssertChangedBy(plan => plan.PatchPoints[0].Confidence = 0.8001);

    [Fact]
    public void Compute_ChangesWhenPatchPointIsPrimaryChanges()
        => AssertChangedBy(plan => plan.PatchPoints[0].IsPrimary = true);

    [Fact]
    public void Compute_ChangesWhenPatchPointKindChanges()
        => AssertChangedBy(plan => plan.PatchPoints[0].Kind = PatchPointKind.Config);

    [Fact]
    public void Compute_ChangesWhenRouteChanges()
        => AssertChangedBy(plan => plan.Route = PlanRoute.Automatic);

    [Fact]
    public void Compute_ChangesWhenEngineVersionChanges()
        => AssertChangedBy(plan => plan.Target.EngineVersion = "2022.3.0f1");

    [Fact]
    public void Compute_ChangesWhenArtifactPathChanges()
        => AssertChangedBy(plan => plan.Artifacts[0].RelativePath = "src/Other/Other.csproj");

    [Fact]
    public void Compute_ChangesWhenManualTodoBlockingChanges()
        => AssertChangedBy(plan => plan.ManualTodo[0].Blocking = false);

    [Fact]
    public void Compute_ChangesWhenManualTodoDetailChanges()
        => AssertChangedBy(plan => plan.ManualTodo[0].Detail = "换了一句说明");

    [Fact]
    public void Compute_ChangesWhenRiskSeverityChanges()
        => AssertChangedBy(plan => plan.Risks[0].Severity = RiskSeverity.Low);

    [Fact]
    public void Compute_NonFiniteConfidenceDoesNotThrow()
    {
        var nan = TestData.Plan();
        nan.PatchPoints[0].Confidence = double.NaN;
        var zero = TestData.Plan();
        zero.PatchPoints[0].Confidence = 0;

        var fingerprint = PlanFingerprint.Compute(nan);

        Assert.Equal(fingerprint, PlanFingerprint.Compute(zero));
    }

    [Fact]
    public void Compute_NullPlanThrows()
        => Assert.Throws<ArgumentNullException>(() => PlanFingerprint.Compute(null!));
}

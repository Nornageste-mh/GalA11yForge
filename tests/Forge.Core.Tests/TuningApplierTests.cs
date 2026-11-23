using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Tuning;

namespace GalA11yForge.Core.Tests;

public sealed class TuningApplierTests
{
    private static TuningHook Hook(string target = "Game.Text:SetText", string signature = "System.Void Game.Text:SetText(System.String text)")
        => new() { Target = target, Signature = signature };

    private static PatchPlan PlanWithSecondHook()
    {
        var plan = TestData.Plan();
        plan.PatchPoints.Add(new PatchPoint
        {
            Id = "pp-002",
            Kind = PatchPointKind.Hook,
            Target = "ChoiceManager::Show",
            CandidateId = "tc-002",
            Confidence = 0.6,
            Description = "选择支显示时朗读选项",
        });
        return plan;
    }

    [Fact]
    public void Apply_EmptyTuning_ReturnsNewPlanWithoutChanges()
    {
        var plan = TestData.Plan();

        var result = TuningApplier.Apply(plan, new TuningDocument(), "sample-game");

        Assert.True(result.Ok);
        var application = result.Value!;
        Assert.Equal("games/sample-game/tuning.json", application.SourcePath);
        Assert.Null(application.MainHookPointId);
        Assert.Empty(application.AddedPointIds);
        Assert.Empty(application.DroppedPointIds);
        Assert.Empty(application.Warnings);
        Assert.NotNull(application.AppliedPlan);
        Assert.NotSame(plan, application.AppliedPlan);
        Assert.Equal(plan.PatchPoints.Count, application.AppliedPlan!.PatchPoints.Count);
    }

    [Fact]
    public void Apply_DoesNotMutateInputPlan()
    {
        var plan = TestData.Plan();
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook> { Hook() },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.True(result.Ok);
        Assert.Single(plan.PatchPoints);
        Assert.NotSame(plan.PatchPoints[0], result.Value!.AppliedPlan!.PatchPoints[0]);
        Assert.Equal(2, result.Value.AppliedPlan.PatchPoints.Count);
    }

    [Fact]
    public void Apply_RejectsUnsupportedSchemaVersion()
    {
        var tuning = new TuningDocument { SchemaVersion = 2 };

        var result = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("schemaVersion", result.Error.Message);
        Assert.Contains("修正示例", result.Error.Message);
        Assert.Contains("tuning.json", result.Error.Message);
    }

    [Fact]
    public void Apply_AddHooks_GeneratesDeterministicCecilPoints()
    {
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook>
            {
                Hook("Game.Text:SetText", "System.Void Game.Text:SetText(System.String text)"),
                Hook("Game.Choice:Show", "System.Void Game.Choice:Show(System.String text)"),
            },
        };

        var first = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");
        var second = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");

        Assert.True(first.Ok);
        Assert.True(second.Ok);
        var application = first.Value!;
        Assert.Equal(new[] { "tuning_001", "tuning_002" }, application.AddedPointIds);
        Assert.Equal(new[] { "tuning_001", "tuning_002" }, second.Value!.AddedPointIds);

        var applied = application.AppliedPlan!;
        Assert.Equal(3, applied.PatchPoints.Count);
        var added = applied.PatchPoints.Skip(1).ToList();
        Assert.All(added, point => Assert.Equal(PatchPointKind.Hook, point.Kind));
        Assert.All(added, point => Assert.Equal(0.9, point.Confidence));
        Assert.All(added, point => Assert.StartsWith(TuningApplier.CecilSignaturePrefix, point.Description));
        Assert.Equal(
            TuningApplier.CecilSignaturePrefix + "System.Void Game.Text:SetText(System.String text)",
            added[0].Description);
    }

    [Fact]
    public void Apply_AddHooks_SkipsIdsAlreadyUsedByPlan()
    {
        var plan = TestData.Plan();
        plan.PatchPoints.Add(new PatchPoint
        {
            Id = "tuning_001",
            Kind = PatchPointKind.Config,
            Target = "BepInEx/config.cfg",
            Description = "已有配置点",
        });
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook> { Hook("Game.X:Y", "System.Void Game.X:Y()") },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.True(result.Ok);
        Assert.Equal(new[] { "tuning_002" }, result.Value!.AddedPointIds);
    }

    [Fact]
    public void Apply_AddHooks_DuplicateTargetsAmongThemselves_ReturnsProfileError()
    {
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook>
            {
                Hook("Game.X:Y", "System.Void Game.X:Y()"),
                Hook("Game.X:Y", "System.Void Game.X:Y(System.String text)"),
            },
        };

        var result = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("addHooks[1].target", result.Error.Message);
        Assert.Contains("重复", result.Error.Message);
        Assert.Contains("addHooks", result.Error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Game.Text SetText")]
    [InlineData("Game.Text")]
    [InlineData("Game..Text:SetText")]
    public void Apply_RejectsInvalidAddHookTarget(string target)
    {
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook> { Hook(target, "System.Void Game.X:Y(System.String text)") },
        };

        var result = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("addHooks[0].target", result.Error.Message);
        Assert.Contains("修正示例", result.Error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("System.Void Game.X:Y")]
    [InlineData("System.Void Game.X:Y(System.String text")]
    [InlineData("System.Void Game.X:Y)(System.String text")]
    [InlineData("(System.String text)")]
    public void Apply_RejectsInvalidAddHookSignature(string signature)
    {
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook> { Hook("Game.X:Y", signature) },
        };

        var result = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("addHooks[0].signature", result.Error.Message);
    }

    [Fact]
    public void Apply_RejectsAddHookTargetDuplicatingPlanTarget()
    {
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook> { Hook("DialogueManager::ShowText") },
        };

        var result = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("重复", result.Error.Message);
    }

    [Fact]
    public void Apply_DropPoints_MatchesIdCaseInsensitively()
    {
        var tuning = new TuningDocument
        {
            DropPoints = new List<string> { "PP-001" },
        };

        var result = TuningApplier.Apply(PlanWithSecondHook(), tuning, "sample-game");

        Assert.True(result.Ok);
        Assert.Equal(new[] { "pp-001" }, result.Value!.DroppedPointIds);
        var remaining = Assert.Single(result.Value.AppliedPlan!.PatchPoints);
        Assert.Equal("pp-002", remaining.Id);
    }

    [Fact]
    public void Apply_DropPoints_MatchesCandidateIdCaseInsensitively()
    {
        var tuning = new TuningDocument
        {
            DropPoints = new List<string> { "TC-001" },
        };

        var result = TuningApplier.Apply(PlanWithSecondHook(), tuning, "sample-game");

        Assert.True(result.Ok);
        Assert.Equal(new[] { "pp-001" }, result.Value!.DroppedPointIds);
        var remaining = Assert.Single(result.Value.AppliedPlan!.PatchPoints);
        Assert.Equal("pp-002", remaining.Id);
    }

    [Fact]
    public void Apply_DropPoints_UnknownIdReturnsProfileError_WithAvailableIds()
    {
        var tuning = new TuningDocument
        {
            DropPoints = new List<string> { "pp-999" },
        };

        var result = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("dropPoints", result.Error.Message);
        Assert.Contains("pp-999", result.Error.Message);
        Assert.Contains("pp-001", result.Error.Message);
        Assert.Contains("可用 id", result.Error.Message);
        Assert.Contains("修正示例", result.Error.Message);
    }

    [Fact]
    public void Apply_EmptyDropPointItem_AddsWarning()
    {
        var tuning = new TuningDocument
        {
            DropPoints = new List<string> { "  " },
        };

        var result = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");

        Assert.True(result.Ok);
        Assert.Empty(result.Value!.DroppedPointIds);
        Assert.Contains(result.Value.Warnings, warning => warning.Contains("dropPoints[0]"));
    }

    [Fact]
    public void Apply_DroppingAllHooks_ReturnsProfileError()
    {
        var tuning = new TuningDocument
        {
            DropPoints = new List<string> { "pp-001" },
        };

        var result = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("tuning 把钩子全删了", result.Error.Message);
        Assert.Contains("没有可生成内容", result.Error.Message);
    }

    [Fact]
    public void Apply_MainHookByPointId_SetsPrimaryAndClearsOthers()
    {
        var plan = PlanWithSecondHook();
        plan.PatchPoints[1].IsPrimary = true;
        var tuning = new TuningDocument
        {
            MainHook = new TuningMainHook { PointId = "pp-001" },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.True(result.Ok);
        var application = result.Value!;
        Assert.Equal("pp-001", application.MainHookPointId);
        Assert.True(application.AppliedPlan!.PatchPoints[0].IsPrimary);
        Assert.False(application.AppliedPlan.PatchPoints[1].IsPrimary);
        // 纯函数：入参里的 IsPrimary 不被改动
        Assert.True(plan.PatchPoints[1].IsPrimary);
        Assert.False(plan.PatchPoints[0].IsPrimary);
    }

    [Fact]
    public void Apply_MainHookByTarget_SetsPrimary()
    {
        var tuning = new TuningDocument
        {
            MainHook = new TuningMainHook { Target = "DialogueManager::ShowText" },
        };

        var result = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");

        Assert.True(result.Ok);
        Assert.Equal("pp-001", result.Value!.MainHookPointId);
        Assert.True(result.Value.AppliedPlan!.PatchPoints[0].IsPrimary);
    }

    [Fact]
    public void Apply_MainHookPointIdTakesPrecedenceOverTarget()
    {
        var tuning = new TuningDocument
        {
            MainHook = new TuningMainHook { PointId = "pp-001", Target = "Missing::Target" },
        };

        var result = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");

        Assert.True(result.Ok);
        Assert.Equal("pp-001", result.Value!.MainHookPointId);
    }

    [Fact]
    public void Apply_MainHookNotFound_ReportsAvailablePoints()
    {
        var tuning = new TuningDocument
        {
            MainHook = new TuningMainHook { PointId = "pp-999" },
        };

        var result = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("mainHook.pointId", result.Error.Message);
        Assert.Contains("pp-999", result.Error.Message);
        Assert.Contains("pp-001", result.Error.Message);
    }

    [Fact]
    public void Apply_MainHookEmpty_ReturnsError()
    {
        var tuning = new TuningDocument
        {
            MainHook = new TuningMainHook(),
        };

        var result = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("mainHook", result.Error.Message);
    }

    [Fact]
    public void Apply_EmptySlug_UsesPlainSourcePath()
    {
        var result = TuningApplier.Apply(TestData.Plan(), new TuningDocument(), string.Empty);

        Assert.True(result.Ok);
        Assert.Equal("tuning.json", result.Value!.SourcePath);
    }

    [Fact]
    public void AppliedPlan_SerializesPrimaryFlagAsCamelCase()
    {
        var tuning = new TuningDocument
        {
            MainHook = new TuningMainHook { Target = "DialogueManager::ShowText" },
        };
        var result = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");
        Assert.True(result.Ok);

        var json = ForgeJson.Serialize(result.Value!.AppliedPlan);

        Assert.Contains("\"isPrimary\": true", json);
        Assert.DoesNotContain("\"IsPrimary\"", json);
    }

    [Fact]
    public void Apply_DropPoints_CanDropAddedTuningPoints()
    {
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook>
            {
                Hook("Game.A:One", "System.Void Game.A:One()"),
                Hook("Game.B:Two", "System.Void Game.B:Two()"),
            },
            DropPoints = new List<string> { "tuning_002" },
        };

        var result = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");

        Assert.True(result.Ok);
        var application = result.Value!;
        Assert.Equal(new[] { "tuning_001" }, application.AddedPointIds);
        Assert.Equal(new[] { "tuning_002" }, application.DroppedPointIds);
        Assert.Equal(2, application.AppliedPlan!.PatchPoints.Count);
        Assert.DoesNotContain(application.AppliedPlan.PatchPoints, point => point.Id == "tuning_002");
    }

    [Fact]
    public void Apply_DropPoints_UnknownIdListsTuningIdsToo()
    {
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook> { Hook("Game.A:One", "System.Void Game.A:One()") },
            DropPoints = new List<string> { "tuning_999" },
        };

        var result = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("tuning_999", result.Error.Message);
        Assert.Contains("pp-001", result.Error.Message);
        Assert.Contains("tuning_001", result.Error.Message);
    }

    [Fact]
    public void Apply_DropAndAdd_SameTargetIsAllowedWhenOldPointDropped()
    {
        var tuning = new TuningDocument
        {
            DropPoints = new List<string> { "pp-001" },
            AddHooks = new List<TuningHook> { Hook("DialogueManager::ShowText") },
        };

        var result = TuningApplier.Apply(TestData.Plan(), tuning, "sample-game");

        Assert.True(result.Ok);
        var application = result.Value!;
        var point = Assert.Single(application.AppliedPlan!.PatchPoints);
        Assert.Equal("tuning_001", point.Id);
        Assert.Equal("DialogueManager::ShowText", point.Target);
        Assert.Equal(new[] { "pp-001" }, application.DroppedPointIds);
        Assert.Equal(new[] { "tuning_001" }, application.AddedPointIds);
    }

    [Fact]
    public void Apply_AddHooks_DuplicateWithRemainingPlanPoint_ReturnsProfileError()
    {
        var tuning = new TuningDocument
        {
            DropPoints = new List<string> { "pp-001" },
            AddHooks = new List<TuningHook> { Hook("ChoiceManager::Show") },
        };

        var result = TuningApplier.Apply(PlanWithSecondHook(), tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("pp-002", result.Error.Message);
        Assert.Contains("重复", result.Error.Message);
        Assert.Contains("dropPoints", result.Error.Message);
    }

    [Fact]
    public void Apply_NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => TuningApplier.Apply(null!, new TuningDocument(), "sample-game"));
        Assert.Throws<ArgumentNullException>(() => TuningApplier.Apply(TestData.Plan(), null!, "sample-game"));
    }

    [Fact]
    public void Apply_AddHooks_NakedTargetDuplicatingPrefixedPlanTarget_ReturnsProfileError()
    {
        var plan = TestData.Plan();
        plan.PatchPoints[0].Target = "Assembly-CSharp.dll!/UIText:PushButton";
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook> { Hook("UIText:PushButton", "System.Void UIText:PushButton()") },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("pp-001", result.Error.Message);
        Assert.Contains("重复", result.Error.Message);
        Assert.Contains("dropPoints", result.Error.Message);
        Assert.Contains("UIText:PushButton", result.Error.Message);
    }

    [Fact]
    public void Apply_AddHooks_PrefixedTargetDuplicatingNakedPlanTarget_ReturnsProfileError()
    {
        var plan = TestData.Plan();
        plan.PatchPoints[0].Target = "UIText:PushButton";
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook>
            {
                Hook("Assembly-CSharp.dll!/UIText:PushButton", "System.Void UIText:PushButton()"),
            },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("pp-001", result.Error.Message);
        Assert.Contains("重复", result.Error.Message);
    }

    [Fact]
    public void Apply_AddHooks_BracketPrefixedPlanTarget_IsDetectedAsDuplicate()
    {
        var plan = TestData.Plan();
        plan.PatchPoints[0].Target = "[Assembly-CSharp.dll] UIText:PushButton";
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook> { Hook("UIText:PushButton", "System.Void UIText:PushButton()") },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("pp-001", result.Error.Message);
    }

    [Fact]
    public void Apply_AddHooks_TargetComparisonIsCaseInsensitive()
    {
        var plan = TestData.Plan();
        plan.PatchPoints[0].Target = "UIText:PushButton";
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook> { Hook("uitext:pushbutton", "System.Void UIText:PushButton()") },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("大小写", result.Error.Message);
        Assert.Contains("真实写法是「UIText:PushButton」", result.Error.Message);
    }

    [Fact]
    public void Apply_MainHookByTarget_MatchesWhenPlanTargetHasAssemblyPrefix()
    {
        var plan = TestData.Plan();
        plan.PatchPoints[0].Target = "Assembly-CSharp.dll!/UIText:PushButton";
        var tuning = new TuningDocument
        {
            MainHook = new TuningMainHook { Target = "UIText:PushButton" },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.True(result.Ok);
        Assert.Equal("pp-001", result.Value!.MainHookPointId);
        Assert.True(result.Value.AppliedPlan!.PatchPoints[0].IsPrimary);
    }

    [Fact]
    public void Apply_MainHookByTarget_MatchesWhenTuningTargetHasAssemblyPrefix()
    {
        var plan = TestData.Plan();
        plan.PatchPoints[0].Target = "UIText:PushButton";
        var tuning = new TuningDocument
        {
            MainHook = new TuningMainHook { Target = "Assembly-CSharp.dll!/UIText:PushButton" },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.True(result.Ok);
        Assert.Equal("pp-001", result.Value!.MainHookPointId);
    }

    [Fact]
    public void Apply_MainHookByTarget_MatchesBracketPrefixedPlanTarget()
    {
        var plan = TestData.Plan();
        plan.PatchPoints[0].Target = "[Assembly-CSharp.dll] UIText:PushButton";
        var tuning = new TuningDocument
        {
            MainHook = new TuningMainHook { Target = "UIText:PushButton" },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.True(result.Ok);
        Assert.Equal("pp-001", result.Value!.MainHookPointId);
    }

    [Fact]
    public void Apply_MainHookNotFound_ExampleUsesFirstAvailablePointId()
    {
        var plan = PlanWithSecondHook();
        plan.PatchPoints.RemoveAt(0);
        var tuning = new TuningDocument
        {
            MainHook = new TuningMainHook { PointId = "pp-999" },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Contains("{\"mainHook\":{\"pointId\":\"pp-002\"}}", result.Error!.Message);
        Assert.DoesNotContain("pp-001", result.Error.Message);
    }

    [Fact]
    public void Apply_MainHookEmpty_ExampleUsesFirstAvailablePointId()
    {
        var plan = PlanWithSecondHook();
        plan.PatchPoints.RemoveAt(0);
        var tuning = new TuningDocument { MainHook = new TuningMainHook() };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Contains("{\"mainHook\":{\"pointId\":\"pp-002\"}}", result.Error!.Message);
        Assert.DoesNotContain("pp-001", result.Error.Message);
    }

    [Fact]
    public void Apply_MainHookWithNoAvailablePoints_OmitsExample()
    {
        var plan = TestData.Plan();
        plan.PatchPoints.Clear();
        var tuning = new TuningDocument { MainHook = new TuningMainHook() };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.DoesNotContain("修正示例", result.Error!.Message);
        Assert.DoesNotContain("pp-001", result.Error.Message);
    }

    [Fact]
    public void Apply_DropPoints_UnknownIdExampleUsesFirstAvailablePointId()
    {
        var plan = PlanWithSecondHook();
        plan.PatchPoints.RemoveAt(0);
        var tuning = new TuningDocument { DropPoints = new List<string> { "nope" } };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Contains("{\"dropPoints\":[\"pp-002\"]}", result.Error!.Message);
        Assert.DoesNotContain("pp-001", result.Error.Message);
    }

    [Fact]
    public void Apply_DropPoints_UnknownIdWithNoAvailablePoints_OmitsExample()
    {
        var plan = TestData.Plan();
        plan.PatchPoints.Clear();
        var tuning = new TuningDocument { DropPoints = new List<string> { "nope" } };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.DoesNotContain("修正示例", result.Error!.Message);
    }
    [Fact]
    public void Apply_AddHooks_UnknownTarget_WhenKnownTargetsProvided_ReturnsProfileError_WithAvailableTargets()
    {
        var plan = TestData.Plan();
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook> { Hook(target: "UIText:ThisMethodDoesNotExist") },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game", new[] { "Game.Text:SetText" });

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("在分析结果里找不到方法", result.Error.Message);
        Assert.Contains("ThisMethodDoesNotExist", result.Error.Message);
        Assert.Contains("Game.Text:SetText", result.Error.Message);
        Assert.Contains("--allow-missing-hook", result.Error.Message);
    }

    [Fact]
    public void Apply_AddHooks_UnknownTarget_WhenAllowed_AddsWarningAndLowConfidencePoint()
    {
        var plan = TestData.Plan();
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook> { Hook(target: "UIText:ThisMethodDoesNotExist") },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game", new[] { "Game.Text:SetText" }, allowMissingTargets: true);

        Assert.True(result.Ok);
        var application = result.Value!;
        Assert.Single(application.Warnings);
        Assert.Contains("--allow-missing-hook", application.Warnings[0]);
        var added = application.AppliedPlan!.PatchPoints.Single(p => p.Id == "tuning_001");
        Assert.Equal(0.5, added.Confidence);
        Assert.Contains("存在性未校验", added.Description);
    }

    [Fact]
    public void Apply_AddHooks_KnownTarget_WhenKnownTargetsProvided_Succeeds()
    {
        var plan = TestData.Plan();
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook> { Hook(target: "Game.Text:SetText") },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game", new[] { "Game.Text:SetText" });

        Assert.True(result.Ok);
        Assert.Empty(result.Value!.Warnings);
        var added = result.Value.AppliedPlan!.PatchPoints.Single(p => p.Id == "tuning_001");
        Assert.Equal(0.9, added.Confidence);
    }

    [Fact]
    public void Apply_AddHooks_SignatureMethodNameMismatch_ReturnsProfileError()
    {
        var plan = TestData.Plan();
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook>
            {
                new() { Target = "Game.Text:SetText", Signature = "System.Void Game.Text:SetOther(System.String text)" },
            },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game", new[] { "Game.Text:SetText" });

        Assert.False(result.Ok);
        Assert.Contains("方法名", result.Error!.Message);
        Assert.Contains("签名必须来自分析证据", result.Error.Message);
    }

    [Fact]
    public void Apply_AddHooks_NullKnownTargets_SkipsExistenceValidation()
    {
        var plan = TestData.Plan();
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook> { Hook(target: "UIText:ThisMethodDoesNotExist") },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.True(result.Ok);
        Assert.Empty(result.Value!.Warnings);
    }

    [Fact]
    public void Apply_AddHooks_EmptyParameterSignatureAgainstEvidence_ReturnsProfileError()
    {
        var plan = TestData.Plan();
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook>
            {
                new() { Target = "Game.Text:SetText", Signature = "System.Void Game.Text:SetText()" },
            },
        };
        var knownSignatures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Game.Text:SetText"] = "System.Void Game.Text:SetText(System.String text)",
        };

        var result = TuningApplier.Apply(
            plan,
            tuning,
            "sample-game",
            new[] { "Game.Text:SetText" },
            allowMissingTargets: false,
            knownMethodSignatures: knownSignatures);

        Assert.False(result.Ok);
        Assert.Contains("签名与分析证据不一致", result.Error!.Message);
        Assert.Contains("System.Void Game.Text:SetText(System.String text)", result.Error.Message);
    }

    [Fact]
    public void Apply_AddHooks_UnknownTargetExample_UsesEvidenceSignature()
    {
        var plan = TestData.Plan();
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook> { Hook(target: "UIText:ThisMethodDoesNotExist") },
        };
        var knownSignatures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Game.Text:SetText"] = "System.Void Game.Text:SetText(System.String text)",
        };

        var result = TuningApplier.Apply(
            plan,
            tuning,
            "sample-game",
            new[] { "Game.Text:SetText" },
            allowMissingTargets: false,
            knownMethodSignatures: knownSignatures);

        Assert.False(result.Ok);
        Assert.Contains("--allow-missing-hook", result.Error!.Message);
        Assert.Contains("System.Void Game.Text:SetText(System.String text)", result.Error.Message);
    }

    [Fact]
    public void Apply_DropPoints_AllHooks_ExampleUsesFirstPlanHook()
    {
        var plan = TestData.Plan();
        var tuning = new TuningDocument
        {
            DropPoints = new List<string> { "pp-001" },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("至少保留一个钩子", result.Error.Message);
        Assert.Contains("DialogueManager::ShowText", result.Error.Message);
        Assert.DoesNotContain("Game.Text:SetText", result.Error.Message);
    }

    [Fact]
    public void Apply_AddHooks_EmptyTarget_ExampleUsesKnownEvidence()
    {
        var plan = TestData.Plan();
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook> { Hook(target: " ") },
        };
        var knownSignatures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Game.Text:SetText"] = "System.Void Game.Text:SetText(System.String text)",
        };

        var result = TuningApplier.Apply(
            plan,
            tuning,
            "sample-game",
            new[] { "Game.Text:SetText" },
            allowMissingTargets: false,
            knownMethodSignatures: knownSignatures);

        Assert.False(result.Ok);
        Assert.Contains("System.Void Game.Text:SetText(System.String text)", result.Error!.Message);
    }

    [Fact]
    public void Apply_MainHookByTarget_LowercaseCaseMismatch_ReturnsProfileError()
    {
        var plan = TestData.Plan();
        plan.PatchPoints[0].Target = "UIText:PushButton";
        var tuning = new TuningDocument
        {
            MainHook = new TuningMainHook { Target = "uitext:pushbutton" },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("大小写", result.Error.Message);
        Assert.Contains("UIText:PushButton", result.Error.Message);
    }

    [Fact]
    public void Apply_MainHookToChoicePointWithoutTextParameter_AddsPollingFallbackWarning()
    {
        var plan = TestData.Plan();
        plan.PatchPoints.Add(new PatchPoint
        {
            Id = "hook-003",
            Kind = PatchPointKind.Hook,
            Target = "Game.Choice::ShowOption",
            Confidence = 0.8,
            Description = TuningApplier.CecilSignaturePrefix
                + "System.Void Game.Choice::ShowOption(System.Int32 index)",
        });
        var tuning = new TuningDocument
        {
            MainHook = new TuningMainHook { PointId = "hook-003" },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.True(result.Ok);
        Assert.Contains(result.Value!.Warnings, w => w.Contains("轮询兜底"));
    }

    [Fact]
    public void Apply_AddHooks_SignatureMismatchForPlanTarget_ExampleDropsPlanPointFirst()
    {
        var plan = TestData.Plan();
        var tuning = new TuningDocument
        {
            AddHooks = new List<TuningHook>
            {
                Hook("DialogueManager:ShowText", "System.Void DialogueManager::ShowText()"),
            },
        };
        var knownSignatures = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DialogueManager:ShowText"] = "System.Void DialogueManager::ShowText(System.String text)",
        };

        var result = TuningApplier.Apply(
            plan,
            tuning,
            "sample-game",
            new[] { "DialogueManager:ShowText" },
            allowMissingTargets: false,
            knownMethodSignatures: knownSignatures);

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("dropPoints", result.Error.Message);
        Assert.Contains("pp-001", result.Error.Message);
    }
}
using System.Globalization;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Tuning;

namespace GalA11yForge.Core.Tests;

/// <summary>
/// A2 / A3 / A4 的 Core 侧行为（task-73）：
/// <list type="bullet">
///   <item>A2：maxHooks 默认 6、可由 tuning.json 顶层 maxHooks 覆盖；超限按「主出口 &gt; tuning 手工钩子 &gt; 置信度」截断，
///         每条进 <see cref="PatchPlan.SkippedHooks"/> 并带 warning，绝不静默丢弃。</item>
///   <item>A3：analyze 里存在但 plan 未选中的方法，addHooks 直接用证据的真实大小写放行并标 <c>source=tuning</c>；
///         真正未知的方法仍要 allowMissingHook。</item>
///   <item>A4：tuning.json 顶层 allowMissingHook 与 CLI 等价，并写回 plan.Generation 供 generate/build/install 继承。</item>
/// </list>
/// </summary>
public sealed class TuningGenerationSettingsTests
{
    private static TuningHook Hook(
        string target,
        string signature = "System.Void Game.Text:SetText(System.String text)")
        => new() { Target = target, Signature = signature };

    private static PatchPlan PlanWithHooks(int count)
    {
        var plan = TestData.Plan();
        plan.PatchPoints.Clear();
        for (var i = 1; i <= count; i++)
        {
            var index = i.ToString("000", CultureInfo.InvariantCulture);
            plan.PatchPoints.Add(new PatchPoint
            {
                Id = "hook-" + index,
                Kind = PatchPointKind.Hook,
                Target = "Game.UI.Screen" + index + ":set_Text",
                CandidateId = "tc-" + index,
                Confidence = 0.9 - ((i - 1) * 0.01),
                Description = "在文本设置前朗读台词",
            });
        }

        return plan;
    }

    [Fact]
    public void Apply_SeventhHook_IsNotSilentlyDropped_AndIsRecordedInSkippedHooks()
    {
        // A2 实机反馈：6 个 plan 钩子 + 第 7 个 addHook 曾被静默 break 丢掉。
        var plan = PlanWithHooks(6);
        var tuning = new TuningDocument
        {
            AddHooks = [Hook("Game.Text:SetText")],
        };

        var result = TuningApplier.Apply(
            plan,
            tuning,
            "sample-game",
            ["Game.Text:SetText"]);

        Assert.True(result.Ok);
        var applied = result.Value!.AppliedPlan!;

        // 保留的仍是 6 个：tuning 手工钩子优先级高于 plan 钩子，因此被挤出的是置信度最低的 hook-006。
        var hooks = applied.PatchPoints.Where(p => p.Kind == PatchPointKind.Hook).ToList();
        Assert.Equal(6, hooks.Count);
        Assert.Contains(hooks, p => string.Equals(p.Target, "Game.Text:SetText", StringComparison.Ordinal));
        Assert.DoesNotContain(hooks, p => p.Id == "hook-006");

        // 第 7 个点在 plan.json 里必须“可见”：skippedHooks 带 target/reason/confidence，warnings 指向 maxHooks。
        var skipped = Assert.Single(applied.SkippedHooks);
        Assert.Equal("hook-006", skipped.PointId);
        Assert.Equal("Game.UI.Screen006:set_Text", skipped.Target);
        Assert.Equal("max_hooks", skipped.Reason);
        Assert.NotNull(skipped.Confidence);
        Assert.Contains("maxHooks=6", skipped.Message, StringComparison.Ordinal);

        Assert.Contains(result.Value.Warnings, w => w.Contains("maxHooks=6", StringComparison.Ordinal));
        Assert.Contains(result.Value.Warnings, w => w.Contains("被截断", StringComparison.Ordinal));
        Assert.Contains(result.Value.Warnings, w => w.Contains("保留前 6 个", StringComparison.Ordinal));

        // 生效设置写回 plan，下游 generate/build/install 继承。
        Assert.Equal(6, applied.Generation.MaxHooks);
    }

    [Fact]
    public void Apply_TuningMaxHooksEight_KeepsEightHooks()
    {
        // 任务要求：maxHooks 可配（tuning.json 顶层），设成 8 时能产出 8 个钩子。
        var plan = PlanWithHooks(6);
        var tuning = new TuningDocument
        {
            MaxHooks = 8,
            AddHooks =
            [
                Hook("Game.Extra:One", "System.Void Game.Extra:One(System.String text)"),
                Hook("Game.Extra:Two", "System.Void Game.Extra:Two(System.String text)"),
                Hook("Game.Extra:Three", "System.Void Game.Extra:Three(System.String text)"),
            ],
        };

        var result = TuningApplier.Apply(
            plan,
            tuning,
            "sample-game",
            ["Game.Extra:One", "Game.Extra:Two", "Game.Extra:Three"]);

        Assert.True(result.Ok);
        var applied = result.Value!.AppliedPlan!;
        Assert.Equal(8, applied.Generation.MaxHooks);
        Assert.Equal(8, applied.PatchPoints.Count(p => p.Kind == PatchPointKind.Hook));

        // 9 个候选只截断 1 个，且被截断的是置信度最低的 plan 钩子（tuning 三条全部保留）。
        var skipped = Assert.Single(applied.SkippedHooks);
        Assert.Equal("hook-006", skipped.PointId);
        Assert.Equal("max_hooks", skipped.Reason);
        Assert.All(
            applied.PatchPoints.Where(p => p.Kind == PatchPointKind.Hook),
            p => Assert.True(p.Source is null || p.Source == "tuning"));
        Assert.Contains(
            applied.PatchPoints,
            p => string.Equals(p.Target, "Game.Extra:Three", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_WhenAllTuningHooksAreTruncated_WarnsThatDllHashWillNotChange()
    {
        // 主出口优先级最高（IsPrimary）占满名额时，tuning 新增钩子会被截断；
        // 这时必须明确说“本次不会编译任何新增钩子，DLL 哈希不会变化”，而不是报“新增 1”。
        var plan = PlanWithHooks(6);
        foreach (var point in plan.PatchPoints)
        {
            point.IsPrimary = true;
        }

        var tuning = new TuningDocument
        {
            AddHooks = [Hook("Game.Text:SetText")],
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game", ["Game.Text:SetText"]);

        Assert.True(result.Ok);
        var applied = result.Value!.AppliedPlan!;
        Assert.DoesNotContain(
            applied.PatchPoints,
            p => string.Equals(p.Target, "Game.Text:SetText", StringComparison.Ordinal));
        Assert.Contains(
            result.Value.Warnings,
            w => w.Contains("DLL 哈希不会变化", StringComparison.Ordinal));
        Assert.Contains(applied.SkippedHooks, s => s.Reason == "max_hooks");
    }

    [Fact]
    public void Apply_PlanGenerationMaxHooks_IsInheritedWhenTuningDoesNotOverride()
    {
        // generate/build/install 从 plan 继承：plan.Generation.MaxHooks 生效，tuning 未配置时不回落到默认 6。
        var plan = PlanWithHooks(4);
        plan.Generation = new PlanGenerationSettings { MaxHooks = 2 };

        var result = TuningApplier.Apply(plan, new TuningDocument(), "sample-game");

        Assert.True(result.Ok);
        var applied = result.Value!.AppliedPlan!;
        Assert.Equal(2, applied.Generation.MaxHooks);
        Assert.Equal(2, applied.PatchPoints.Count(p => p.Kind == PatchPointKind.Hook));
        // 4 个 plan 钩子只留 2 个：hook-003、hook-004 都被截断，两条都必须进 skippedHooks。
        Assert.Equal(2, applied.SkippedHooks.Count);
        Assert.Contains(applied.SkippedHooks, s => s.PointId == "hook-003");
        Assert.Contains(applied.SkippedHooks, s => s.PointId == "hook-004");
    }

    [Fact]
    public void Apply_MainHookPoint_SurvivesTruncation()
    {
        var plan = PlanWithHooks(3);
        var tuning = new TuningDocument
        {
            MaxHooks = 2,
            MainHook = new TuningMainHook { PointId = "hook-003" },
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.True(result.Ok);
        var applied = result.Value!.AppliedPlan!;
        var hooks = applied.PatchPoints.Where(p => p.Kind == PatchPointKind.Hook).ToList();
        Assert.Equal(2, hooks.Count);

        // 主出口必须保留；另一个名额给置信度最高的 hook-001。
        Assert.Contains(hooks, p => p.Id == "hook-003" && p.IsPrimary);
        Assert.Contains(hooks, p => p.Id == "hook-001");
        Assert.Equal("hook-002", Assert.Single(applied.SkippedHooks).PointId);
    }

    [Fact]
    public void Apply_ExtraReferences_AreMergedAndDedupedIntoPlanGeneration()
    {
        // B1：plan 继承的 extraReferences 与 tuning 新增的合并，去空白、大小写不敏感去重，保留首次出现顺序。
        var plan = PlanWithHooks(2);
        plan.Generation = new PlanGenerationSettings
        {
            ExtraReferences = ["UnityEngine.UI.dll", "MyGame.Extra.dll"],
        };
        var tuning = new TuningDocument
        {
            ExtraReferences = ["mygame.extra.DLL", " Unity.TextMeshPro.dll ", ""],
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game");

        Assert.True(result.Ok, result.Error?.Message);
        var applied = result.Value!.AppliedPlan!;
        Assert.Equal(
            ["UnityEngine.UI.dll", "MyGame.Extra.dll", "Unity.TextMeshPro.dll"],
            applied.Generation.ExtraReferences);
    }

    [Fact]
    public void Load_ExtraReferences_AreNormalizedAndInvalidShapeIsRejected()
    {
        using var folder = new TempFolder();
        folder.File("tuning.json", """
            { "schemaVersion": 1, "extraReferences": [" UnityEngine.UI.dll ", "Unity.TextMeshPro.dll", "unityengine.ui.DLL"] }
            """);
        var path = Path.Combine(folder.Root, "tuning.json");

        var ok = TuningStore.Load(path);

        Assert.True(ok.Ok, ok.Error?.Message);
        Assert.Equal(["UnityEngine.UI.dll", "Unity.TextMeshPro.dll"], ok.Value!.ExtraReferences);

        folder.File("tuning.json", """{ "schemaVersion": 1, "extraReferences": "UnityEngine.UI.dll" }""");
        var badShape = TuningStore.Load(path);
        Assert.False(badShape.Ok);
        Assert.Equal("E_PROFILE_INVALID", badShape.Error!.Code);
        Assert.Contains("extraReferences", badShape.Error.Message, StringComparison.Ordinal);

        folder.File("tuning.json", """{ "schemaVersion": 1, "extraReferences": [""] }""");
        var empty = TuningStore.Load(path);
        Assert.False(empty.Ok);
        Assert.Contains("extraReferences[0]", empty.Error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_AllowMissingHookFromTuning_IsEquivalentToCliFlag_AndPersistsIntoPlan()
    {
        // A4：不再需要每个子命令都传 --allow-missing-hook；tuning.json 顶层一次配置，
        // 生效值写回 plan.Generation，generate/build/install 从 plan 继承。
        var plan = PlanWithHooks(1);
        var tuning = new TuningDocument
        {
            AllowMissingHook = true,
            AddHooks = [Hook("Ghost.Game:SetText")],
        };

        var result = TuningApplier.Apply(
            plan,
            tuning,
            "sample-game",
            ["Game.UI.Screen001:set_Text"]);

        Assert.True(result.Ok);
        var applied = result.Value!.AppliedPlan!;
        Assert.True(applied.Generation.AllowMissingHook);

        var added = Assert.Single(
            applied.PatchPoints,
            p => string.Equals(p.Target, "Ghost.Game:SetText", StringComparison.Ordinal));
        Assert.Equal("tuning", added.Source);
        Assert.Equal(0.5, added.Confidence);

        Assert.Contains(
            result.Value.Warnings,
            w => w.Contains("allowMissingHook", StringComparison.Ordinal)
                 || w.Contains("--allow-missing-hook", StringComparison.Ordinal));

        // 存在性未校验的点要进人工待办，安装后能对照语音日志确认。
        Assert.Contains(applied.ManualTodo, t => t.Id == "manual-tuning_001");
    }

    [Fact]
    public void Apply_KnownButUnselectedMethod_IsAllowedWithEvidenceCasing()
    {
        // A3：analyze 里存在、但 plan 没选中的方法，addHooks 应当直接放行（不再要求 allow-missing-hook），
        // target 自动规范化成证据里的真实大小写，并标 source=tuning。
        var plan = PlanWithHooks(1);
        var tuning = new TuningDocument
        {
            AddHooks = [Hook("game.text:settext")],
        };

        var result = TuningApplier.Apply(
            plan,
            tuning,
            "sample-game",
            ["Game.Text:SetText"]);

        Assert.True(result.Ok);
        var applied = result.Value!.AppliedPlan!;
        var added = Assert.Single(
            applied.PatchPoints,
            p => string.Equals(p.Source, "tuning", StringComparison.Ordinal));
        Assert.Equal("Game.Text:SetText", added.Target);

        // 已知未选中不是“存在性未校验”，不需要 warning / manualTodo。
        Assert.Empty(result.Value.Warnings);
        Assert.DoesNotContain(applied.ManualTodo, t => t.Id == "manual-tuning_001");
    }

    [Fact]
    public void Apply_UnknownMethod_StillRequiresAllowMissingHook()
    {
        // A3 的另一半：真正未知的方法仍然要被挡住，否则等于把所有拼写错误都放行。
        var unknown = new TuningDocument
        {
            AddHooks = [Hook("Typo.Missing:SetText")],
        };

        var rejected = TuningApplier.Apply(
            PlanWithHooks(1),
            unknown,
            "sample-game",
            ["Game.Text:SetText"]);

        Assert.False(rejected.Ok);
        Assert.Equal("E_PROFILE_INVALID", rejected.Error!.Code);
        Assert.Contains("在分析结果里找不到方法", rejected.Error.Message, StringComparison.Ordinal);
        Assert.Contains("--allow-missing-hook", rejected.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_SignatureWithoutStringParameter_ProducesVisibleWarning()
    {
        // A3：无参签名保持现状（允许），但要明说“没有可读文本形参，生成器不会产出朗读钩子”。
        var plan = PlanWithHooks(1);
        var tuning = new TuningDocument
        {
            AddHooks = [Hook("Game.Text:Refresh", "System.Void Game.Text:Refresh()")],
        };

        var result = TuningApplier.Apply(plan, tuning, "sample-game", ["Game.Text:Refresh"]);

        Assert.True(result.Ok);
        Assert.Contains(
            result.Value!.Warnings,
            w => w.Contains("System.String", StringComparison.Ordinal)
                 && w.Contains("不会产出朗读钩子", StringComparison.Ordinal));
    }

    [Fact]
    public void Load_MaxHooksOutOfRange_IsRejectedWithFieldError()
    {
        using var folder = new TempFolder();
        var path = Path.Combine(folder.Root, "tuning.json");
        folder.File("tuning.json", """{ "schemaVersion": 1, "maxHooks": 99 }""");

        var result = TuningStore.Load(path);

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("maxHooks", result.Error.Message, StringComparison.Ordinal);
        Assert.Contains("1..32", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_MaxHooksWrongType_IsRejected()
    {
        using var folder = new TempFolder();
        var path = Path.Combine(folder.Root, "tuning.json");
        folder.File("tuning.json", """{ "schemaVersion": 1, "maxHooks": "8" }""");

        var result = TuningStore.Load(path);

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("maxHooks", result.Error.Message, StringComparison.Ordinal);
        Assert.Contains("整数", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_AllowMissingHookWrongType_IsRejected()
    {
        using var folder = new TempFolder();
        var path = Path.Combine(folder.Root, "tuning.json");
        folder.File("tuning.json", """{ "schemaVersion": 1, "allowMissingHook": "yes" }""");

        var result = TuningStore.Load(path);

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("allowMissingHook", result.Error.Message, StringComparison.Ordinal);
        Assert.Contains("布尔", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_KnownIl2CppUnselectedTarget_ShortFormIsAcceptedAndCanonicalized()
    {
        // 实机 A3 回归（SiliconHeart）：analyze 找到、plan 未选中的 IL2CPP 方法，
        // 用户按 README 写短形式 Type:Method(参数) 也必须能加；写进 plan 的 target 必须是
        // 生成器可解析的「Assembly!Type::Method(参数)」，不能是用户随手写的短形式。
        var plan = PlanWithHooks(3);
        const string evidenceTarget =
            "Elringus.Naninovel.Runtime.dll!Naninovel.UI.UITextPrinter::set_PrintedText(System.String|value)";
        const string signature =
            "System.Void Naninovel.UI.UITextPrinter::set_PrintedText(System.String value)";
        var tuning = new TuningDocument
        {
            AddHooks =
            [
                new TuningHook
                {
                    Target = "Naninovel.UI.UITextPrinter:set_PrintedText(System.String|value)",
                    Signature = signature,
                },
            ],
        };
        var knownSignatures = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [evidenceTarget] = signature,
        };

        var result = TuningApplier.Apply(
            plan,
            tuning,
            "siliconheart",
            [evidenceTarget],
            allowMissingTargets: false,
            knownSignatures);

        Assert.True(result.Ok, result.Error?.Message);
        var applied = Assert.IsType<TuningApplication>(result.Value).AppliedPlan!;
        var added = Assert.Single(applied.PatchPoints.Where(p => p.Id.StartsWith("tuning_", StringComparison.Ordinal)));
        Assert.Equal(evidenceTarget, added.Target);
    }

    [Fact]
    public void Load_ReadsMaxHooksAndAllowMissingHook()
    {
        using var folder = new TempFolder();
        var path = Path.Combine(folder.Root, "tuning.json");
        folder.File("tuning.json", """{ "schemaVersion": 1, "maxHooks": 8, "allowMissingHook": true }""");

        var result = TuningStore.Load(path);

        Assert.True(result.Ok);
        var document = Assert.IsType<TuningDocument>(result.Value);
        Assert.Equal(8, document.MaxHooks);
        Assert.True(document.AllowMissingHook);
    }
}

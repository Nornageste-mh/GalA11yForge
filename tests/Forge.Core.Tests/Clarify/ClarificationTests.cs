using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Core.Tests;

/// <summary>
/// clarify 澄清表：问题目录、答案合并、plan 待办与落盘。
/// 关键约束：只映射工具真的处理得了的字段；无法自动处理的必须进 manualTodo，不能假装已解决。
/// </summary>
public sealed class ClarificationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "forge-clarify-tests", Guid.NewGuid().ToString("N"));

    public ClarificationTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private static AnalysisReport BuildAnalysis(string family = "tyranoscript")
    {
        return new AnalysisReport
        {
            Detection = new EngineDetection
            {
                Family = family,
                Version = "5.00",
                Confidence = 0.92,
            },
            Keyboard = new KeyboardSurfaceReport(),
        };
    }

    [Fact]
    public void Catalog_BuildsTenQuestionsWithConservativeDefaults()
    {
        var sheet = ClarificationCatalog.Build(BuildAnalysis(), "demo");

        Assert.Equal(10, sheet.Questions.Count);
        Assert.Contains(sheet.Questions, q => q.Id == ClarificationCatalog.FullKeyboard);
        Assert.Contains(sheet.Questions, q => q.Id == ClarificationCatalog.OccupiedKeysList);
        Assert.Contains(sheet.Questions, q => q.Id == ClarificationCatalog.Qte);

        // 默认值只作为“当前假设”，不能是 Confirmed。
        var keyboard = sheet.Answers[ClarificationCatalog.FullKeyboard];
        Assert.Equal("default", keyboard.Source);
        Assert.False(keyboard.Confirmed);
        Assert.False(sheet.IsAnswered(ClarificationCatalog.FullKeyboard));

        var fullKeyboard = sheet.Questions.Single(q => q.Id == ClarificationCatalog.FullKeyboard);
        Assert.True(fullKeyboard.ImportantForQuality);
        Assert.Equal(ClarificationEffect.AffectsAnalysis, fullKeyboard.Effect);
    }

    [Fact]
    public void ApplyToAnalysis_ConfirmedKeyboardAnswersAreMerged()
    {
        var analysis = BuildAnalysis();
        var sheet = ClarificationCatalog.Build(analysis, "demo");

        Assert.True(ClarificationStore.ApplyAnswer(sheet, ClarificationCatalog.FullKeyboard, "是（完全键盘可玩）").Ok);
        Assert.True(ClarificationStore.ApplyAnswer(sheet, ClarificationCatalog.OccupiedKeysList, "F5,回车,Enter").Ok);
        ClarificationMerger.ApplyToAnalysis(analysis, sheet);

        Assert.True(analysis.Keyboard.KeyboardOnlyEvidence);
        Assert.Contains("Enter", analysis.Keyboard.OccupiedKeys);
        Assert.Contains("F5", analysis.Keyboard.OccupiedKeys);
        Assert.Contains(
            analysis.Keyboard.Bindings,
            b => b.Key == "F5" && b.Source == ClarificationMerger.UserClarifySource && b.Confidence == 1.0);
        Assert.Contains(analysis.Keyboard.Notes, n => n.Contains("全程用键盘", StringComparison.Ordinal));
    }

    [Fact]
    public void AddToPlan_UnansweredImportantBecomesTodo_AndKeyListCoversOccupiedKeys()
    {
        var analysis = BuildAnalysis();
        var sheet = ClarificationCatalog.Build(analysis, "demo");
        Assert.True(ClarificationStore.ApplyAnswer(sheet, ClarificationCatalog.OccupiedKeysList, "F5,Enter").Ok);
        Assert.True(ClarificationStore.ApplyAnswer(sheet, ClarificationCatalog.Qte, "有快速反应环节").Ok);

        var plan = new PatchPlan();
        ClarificationMerger.AddToPlan(plan, sheet);

        // 已回答的 QTE 要如实进人工待办；occupied-keys 已被键名列表覆盖，不再出现“未回答”噪音。
        Assert.Contains(plan.ManualTodo, t => t.Id == ClarificationMerger.ManualTodoPrefix + ClarificationCatalog.Qte);
        Assert.DoesNotContain(plan.ManualTodo, t => t.Id == ClarificationMerger.ManualTodoPrefix + ClarificationCatalog.OccupiedKeys);
        Assert.Contains(plan.ManualTodo, t => t.Id == ClarificationMerger.ManualTodoPrefix + ClarificationCatalog.VoiceOver);

        var qteTodo = plan.ManualTodo.Single(t => t.Id == ClarificationMerger.ManualTodoPrefix + ClarificationCatalog.Qte);
        Assert.Contains("不能自动", qteTodo.Detail, StringComparison.Ordinal);
        Assert.False(qteTodo.Blocking);
    }

    [Fact]
    public void Store_SaveLoad_AndUnknownAnswerIsRejected()
    {
        var workspace = new ForgeWorkspace(_root);
        var sheet = ClarificationCatalog.Build(BuildAnalysis(), "demo");
        Assert.True(ClarificationStore.ApplyAnswer(sheet, ClarificationCatalog.FullKeyboard, "是（完全键盘可玩）").Ok);

        var saved = ClarificationStore.Save(workspace, "demo", sheet);
        Assert.True(saved.Ok);

        var loaded = ClarificationStore.TryLoad(workspace, "demo", out var warning);
        Assert.Null(warning);
        Assert.NotNull(loaded);
        Assert.Equal("demo", loaded!.GameSlug);
        Assert.True(loaded.IsAnswered(ClarificationCatalog.FullKeyboard));

        var unknown = ClarificationStore.ApplyAnswer(loaded, "no-such-question", "是");
        Assert.False(unknown.Ok);
        Assert.Equal(ForgeErrorCodes.ArgumentInvalid, unknown.Error!.Code);
        Assert.Contains("full-keyboard", unknown.Error.Message, StringComparison.Ordinal);
    }
}

using GalA11yForge.Adapters.Renpy.Internal;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Adapters.Renpy.Tests;

public sealed class ControlSurfaceTests
{
    private readonly RenpyAdapter _adapter = new();

    [Fact]
    public async Task Analyze_ScansScreenControlsAndMenuChoices()
    {
        using var fixture = new RenpyFixture();
        fixture.WriteText(
            Path.Combine(fixture.GameDirectory, "game", "screens.rpy"),
            "screen main_menu():\n" +
            "    tag menu\n" +
            "    textbutton _(\"开始游戏\") action Start()\n" +
            "    textbutton \"读取存档\" action ShowMenu(\"load\")\n" +
            "    textbutton save_text action FileSave(1)\n" +
            "    imagebutton idle \"images/start.png\" action Start()\n" +
            "    bar value Preference(\"text speed\")\n" +
            "    key \"K_F5\" action QuickSave()\n" +
            "\n" +
            "    for i in range(3):\n" +
            "        textbutton \"循环选项\" action Return(i)\n" +
            "\n" +
            "screen say(who, what):\n" +
            "    text who id \"who\"\n" +
            "    text what id \"what\"\n");
        fixture.WriteText(
            Path.Combine(fixture.GameDirectory, "game", "script.rpy"),
            "label start:\n" +
            "    \"synthetic line\"\n" +
            "    menu:\n" +
            "        \"选项甲\":\n" +
            "            return\n" +
            "        \"选项甲\":\n" +
            "            return\n" +
            "        \"选项乙\" if flag:\n" +
            "            return\n" +
            "    return\n" +
            "\n" +
            "label extra_scene:\n" +
            "    menu named_choice:\n" +
            "        \"第三个选项\":\n" +
            "            return\n");

        var report = await AnalyzeAsync(fixture);
        var surface = report.ControlSurface;

        Assert.Equal(10, surface.Controls.Count);
        Assert.Equal(surface.Controls.Count, surface.Navigation.Count);
        Assert.All(surface.Controls, c => Assert.Matches("^ctl-\\d{3}$", c.Id));
        Assert.Equal(surface.Controls.Count, surface.Controls.Select(c => c.Id).Distinct().Count());
        Assert.All(surface.Controls, c => Assert.InRange(c.Confidence, 0.7, 0.9));
        Assert.All(surface.Controls, c => Assert.NotEmpty(c.Evidence));

        // screen 里的文本按钮：有字面量 → include；文本不是字面量 → review。
        var startButton = Assert.Single(surface.Controls.Where(c => c.Member == "开始游戏"));
        Assert.Equal("main_menu", startButton.OwnerType);
        Assert.Equal("button", startButton.Kind);
        Assert.Equal("text", startButton.LabelField);
        Assert.Equal("screen", startButton.LabelSource);
        Assert.Equal("include", startButton.SuggestedAction);
        Assert.Equal(0.85, startButton.Confidence, 3);
        Assert.Contains("（screen main_menu 的 textbutton）", startButton.Evidence[0], StringComparison.Ordinal);

        var loadButton = Assert.Single(surface.Controls.Where(c => c.Member == "读取存档"));
        Assert.Equal("include", loadButton.SuggestedAction);

        var anonymousButton = Assert.Single(
            surface.Controls.Where(c => c.Kind == "button" && c.Member.StartsWith("line ", StringComparison.Ordinal)
                                        && c.Evidence[0].Contains("textbutton", StringComparison.Ordinal)));
        Assert.Equal("review", anonymousButton.SuggestedAction);
        Assert.Equal("none", anonymousButton.LabelSource);
        Assert.Null(anonymousButton.LabelField);
        Assert.Equal(0.7, anonymousButton.Confidence, 3);

        var imageButton = Assert.Single(
            surface.Controls.Where(c => c.Evidence[0].Contains("imagebutton", StringComparison.Ordinal)));
        Assert.Equal("button", imageButton.Kind);
        Assert.Equal("review", imageButton.SuggestedAction);
        Assert.Contains("图片：images/start.png", imageButton.Evidence[0], StringComparison.Ordinal);

        var bar = Assert.Single(surface.Controls.Where(c => c.Kind == "bar"));
        Assert.Equal("review", bar.SuggestedAction);
        Assert.Equal(0.75, bar.Confidence, 3);

        var keyControl = Assert.Single(surface.Controls.Where(c => c.Kind == "key"));
        Assert.Equal("F5", keyControl.Member);
        Assert.Equal("review", keyControl.SuggestedAction);
        Assert.Equal(0.75, keyControl.Confidence, 3);

        // 循环里同一文本的按钮只记录一份，并在 Notes 里说明未展开。
        var loopButton = Assert.Single(surface.Controls.Where(c => c.Member == "循环选项"));
        Assert.Equal("include", loopButton.SuggestedAction);

        // menu 选项：字面量、带 if 条件、重名去重、显式 menu 名字作为 owner。
        var choiceA = Assert.Single(surface.Controls.Where(c => c.Member == "选项甲"));
        Assert.Equal("choice", choiceA.Kind);
        Assert.Equal("start", choiceA.OwnerType);
        Assert.Equal("include", choiceA.SuggestedAction);
        Assert.Contains("menu 选项", choiceA.Evidence[0], StringComparison.Ordinal);
        Assert.Contains("label start", choiceA.Evidence[0], StringComparison.Ordinal);

        var choiceB = Assert.Single(surface.Controls.Where(c => c.Member == "选项乙"));
        Assert.Equal(0.8, choiceB.Confidence, 3);
        Assert.Contains("if 条件", choiceB.Evidence[0], StringComparison.Ordinal);

        var namedChoice = Assert.Single(surface.Controls.Where(c => c.Member == "第三个选项"));
        Assert.Equal("named_choice", namedChoice.OwnerType);

        // 每个控件都有导航建议，建议值来自 SuggestedAction。
        foreach (var control in surface.Controls)
        {
            var navigation = Assert.Single(surface.Navigation.Where(n => n.ControlId == control.Id));
            Assert.Equal(control.SuggestedAction, navigation.Suggest);
            Assert.False(string.IsNullOrWhiteSpace(navigation.Reason));
        }

        // 控件标签/事件绑定。
        var startLabelBinding = Assert.Single(
            surface.Bindings.Where(b => b.From == startButton.Id && b.Kind == "label"));
        Assert.Equal("screen:main_menu", startLabelBinding.To);
        Assert.Equal(0.9, startLabelBinding.Confidence, 3);

        var startHandlerBinding = Assert.Single(
            surface.Bindings.Where(b => b.From == startButton.Id && b.Kind == "handler"));
        Assert.Equal("handler:main_menu.Start()", startHandlerBinding.To);

        var choiceLabelBinding = Assert.Single(
            surface.Bindings.Where(b => b.From == choiceA.Id && b.Kind == "label"));
        Assert.Equal("menu:start", choiceLabelBinding.To);

        var namedLabelBinding = Assert.Single(
            surface.Bindings.Where(b => b.From == namedChoice.Id && b.Kind == "label"));
        Assert.Equal("menu:named_choice", namedLabelBinding.To);

        var menuGroup = Assert.Single(
            surface.Bindings.Where(b => b.Kind == "menu-group" && b.From == choiceA.Id && b.To == choiceB.Id));
        Assert.Equal(0.4, menuGroup.Confidence, 3);

        Assert.Contains(
            surface.Notes,
            n => n.Contains("静态扫 screen 文本与 menu 选项", StringComparison.Ordinal));
        Assert.Contains(surface.Notes, n => n.Contains("循环", StringComparison.Ordinal));
        Assert.Contains(surface.Notes, n => n.Contains("imagemap", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Analyze_NoScreenOrMenu_ReportsHonestEmptyState()
    {
        using var fixture = new RenpyFixture();

        var report = await AnalyzeAsync(fixture);
        var surface = report.ControlSurface;

        Assert.Empty(surface.Controls);
        Assert.Empty(surface.Navigation);
        Assert.Empty(surface.Bindings);
        Assert.Contains(
            surface.Notes,
            n => n.Contains("未在可读 .rpy 中发现 screen 定义或 menu 选项", StringComparison.Ordinal));
        Assert.Contains(
            surface.Notes,
            n => n.Contains("静态扫 screen 文本与 menu 选项", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Analyze_MoreThanControlCap_TruncatesAndNotes()
    {
        using var fixture = new RenpyFixture();
        var script = new System.Text.StringBuilder();
        script.Append("screen gal_many():\n");
        for (var i = 0; i < 50; i++)
        {
            script.Append("    textbutton \"按钮")
                .Append(i.ToString("D2", System.Globalization.CultureInfo.InvariantCulture))
                .Append("\" action Return(")
                .Append(i.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Append(")\n");
        }

        fixture.WriteText(Path.Combine(fixture.GameDirectory, "game", "many.rpy"), script.ToString());

        var report = await AnalyzeAsync(fixture);
        var surface = report.ControlSurface;

        Assert.Equal(RenpyControlSurface.MaxControls, surface.Controls.Count);
        Assert.Equal(
            Enumerable.Range(1, RenpyControlSurface.MaxControls)
                .Select(i => "ctl-" + i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture)),
            surface.Controls.Select(c => c.Id));
        Assert.Contains(surface.Notes, n => n.Contains("超过上限 40 个", StringComparison.Ordinal));
        Assert.Equal(RenpyControlSurface.MaxControls, surface.Navigation.Count);
        Assert.Equal(
            RenpyControlSurface.MaxControls * 2,
            surface.Bindings.Count(b => b.Kind is "label" or "handler"));
    }

    [Fact]
    public async Task Analyze_DoesNotScanGeneratedOverlayDirectories()
    {
        using var fixture = new RenpyFixture().WithExistingOverlay();
        fixture.WriteText(
            Path.Combine(fixture.GameDirectory, "game", "a11y_platform", "99_controls.rpy"),
            "screen a11y_overlay_menu():\n" +
            "    textbutton \"覆盖层按钮\" action Return()\n");
        fixture.WriteText(
            Path.Combine(fixture.GameDirectory, "game", "a11y_game", "98_controls.rpy"),
            "screen a11y_game_menu():\n" +
            "    textbutton \"游戏覆盖层按钮\" action Return()\n");

        var report = await AnalyzeAsync(fixture);
        var surface = report.ControlSurface;

        Assert.Empty(surface.Controls);
        Assert.Empty(surface.Navigation);
        Assert.Contains(surface.Notes, n => n.Contains("已跳过", StringComparison.Ordinal));
        Assert.Contains(surface.Notes, n => n.Contains("a11y_platform", StringComparison.Ordinal));
    }

    private async Task<AnalysisReport> AnalyzeAsync(RenpyFixture fixture)
    {
        var context = fixture.Context();
        var detection = await _adapter.DetectAsync(context);
        Assert.True(detection.Ok, detection.Error?.Message);
        var result = await _adapter.AnalyzeAsync(context, detection.Value!);
        Assert.True(result.Ok, result.Error?.Message);
        return result.Value!;
    }
}

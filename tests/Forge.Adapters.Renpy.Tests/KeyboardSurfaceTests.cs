using GalA11yForge.Adapters.Renpy.Internal;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Adapters.Renpy.Tests;

public sealed class KeyboardSurfaceTests
{
    private readonly RenpyAdapter _adapter = new();

    [Fact]
    public async Task Analyze_ScansKeyStatementsAndKeymapAssignments()
    {
        using var fixture = new RenpyFixture();
        fixture.WriteText(
            Path.Combine(fixture.GameDirectory, "game", "keyboard.rpy"),
            "# synthetic keyboard evidence\n" +
            "init python:\n" +
            "    config.keymap['skip'] = [\n" +
            "        \"K_TAB\",\n" +
            "        \"K_LCTRL\",\n" +
            "        \"K_RCTRL\",\n" +
            "    ]\n" +
            "    config.keymap['hide_windows'] = [\"K_h\"]\n" +
            "    config.keymap = {\n" +
            "        \"rollback\": [\"K_PAGEUP\"],\n" +
            "        \"game_menu\": [\"K_ESCAPE\"],\n" +
            "    }\n" +
            "    config.keymap['quick_save'].append(\"K_F5\")\n" +
            "\n" +
            "screen quick_menu():\n" +
            "    key \"K_F5\" action QuickSave()\n" +
            "    key \"K_F9\" action QuickLoad()\n" +
            "    key \"K_a\" action SomeAction()\n" +
            "\n" +
            "label after_keys:\n" +
            "    \"done\"\n");

        var report = await AnalyzeAsync(fixture);
        var keyboard = report.Keyboard;

        Assert.Equal(4, report.Candidates.Count);

        // key 语句 → rpy-key；config.keymap 赋值 → keymap，两者分开记录。
        Assert.Equal(9, keyboard.Bindings.Count);
        var f5KeyStatement = Assert.Single(keyboard.Bindings.Where(b => b.Key == "F5" && b.Source == "rpy-key"));
        Assert.Contains("QuickSave", f5KeyStatement.Action, StringComparison.Ordinal);
        Assert.Equal(0.8, f5KeyStatement.Confidence, 3);
        Assert.StartsWith("game/keyboard.rpy:", f5KeyStatement.EvidencePath, StringComparison.Ordinal);

        var f5Keymap = Assert.Single(keyboard.Bindings.Where(b => b.Key == "F5" && b.Source == "keymap"));
        Assert.Equal("quick_save", f5Keymap.Action);
        Assert.Equal(0.9, f5Keymap.Confidence, 3);

        var f9 = Assert.Single(keyboard.Bindings.Where(b => b.Key == "F9"));
        Assert.Equal("QuickLoad()", f9.Action);

        var a = Assert.Single(keyboard.Bindings.Where(b => b.Key == "A"));
        Assert.Contains("SomeAction", a.Action, StringComparison.Ordinal);

        var tab = Assert.Single(keyboard.Bindings.Where(b => b.Key == "Tab"));
        Assert.Equal("skip", tab.Action);
        Assert.Equal("keymap", tab.Source);

        var ctrl = Assert.Single(keyboard.Bindings.Where(b => b.Key == "Ctrl"));
        Assert.Equal("skip", ctrl.Action);
        Assert.Contains("K_LCTRL", ctrl.Note, StringComparison.Ordinal);
        Assert.Contains("K_RCTRL", ctrl.Note, StringComparison.Ordinal);

        var hide = Assert.Single(keyboard.Bindings.Where(b => b.Key == "H"));
        Assert.Equal("hide_windows", hide.Action);

        var pageUp = Assert.Single(keyboard.Bindings.Where(b => b.Key == "PageUp"));
        Assert.Equal("rollback", pageUp.Action);
        Assert.Equal("keymap", pageUp.Source);

        var escape = Assert.Single(keyboard.Bindings.Where(b => b.Key == "Escape"));
        Assert.Equal("game_menu", escape.Action);

        Assert.All(keyboard.Bindings, binding =>
        {
            Assert.False(string.IsNullOrWhiteSpace(binding.Key));
            Assert.False(string.IsNullOrWhiteSpace(binding.Action));
            Assert.False(string.IsNullOrWhiteSpace(binding.Source));
            Assert.False(string.IsNullOrWhiteSpace(binding.EvidencePath));
            Assert.False(string.IsNullOrWhiteSpace(binding.Note));
        });

        Assert.Equal(8, keyboard.OccupiedKeys.Count);
        Assert.Equal(
            new[] { "A", "Ctrl", "Escape", "F5", "F9", "H", "PageUp", "Tab" },
            keyboard.OccupiedKeys);

        // 引擎默认键位单独给出，且不会被塞进 Bindings。
        Assert.Equal(10, keyboard.EngineDefaults.Count);
        Assert.Contains("UpArrow", keyboard.EngineDefaults);
        Assert.Contains("Enter", keyboard.EngineDefaults);
        Assert.Contains("Space", keyboard.EngineDefaults);
        Assert.DoesNotContain(keyboard.Bindings, b => b.Key == "Space");
        Assert.DoesNotContain(keyboard.Bindings, b => b.Key == "Enter");
        Assert.DoesNotContain(keyboard.Bindings, b => b.Key == "DownArrow");
        Assert.False(keyboard.KeyboardOnlyEvidence);

        // 夹具里的假 RPA 打不开：必须诚实记为 Unscannable，而不是静默当“没有键位”。
        Assert.Contains(
            keyboard.Unscannable,
            u => u.Source.Contains("archive.rpa", StringComparison.Ordinal) && u.SuggestedAction == "runtime-probe");
        Assert.All(keyboard.Unscannable, u => Assert.False(string.IsNullOrWhiteSpace(u.Reason)));

        Assert.Contains(keyboard.Notes, n => n.Contains("静态", StringComparison.Ordinal));
        Assert.Contains(keyboard.Notes, n => n.Contains("EngineDefaults", StringComparison.Ordinal));
        Assert.Contains(keyboard.Notes, n => n.Contains("keymap", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Analyze_NoKeyboardEvidence_ReportsHonestEmptyState()
    {
        using var fixture = new RenpyFixture();

        var report = await AnalyzeAsync(fixture);
        var keyboard = report.Keyboard;

        Assert.Empty(keyboard.Bindings);
        Assert.Empty(keyboard.OccupiedKeys);
        Assert.NotEmpty(keyboard.EngineDefaults);
        Assert.False(keyboard.KeyboardOnlyEvidence);
        Assert.Contains(
            keyboard.Notes,
            n => n.Contains("未在可读 .rpy 中发现 key 语句", StringComparison.Ordinal));
        Assert.Contains(keyboard.Unscannable, u => u.Reason.Contains("RPA", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Analyze_DoesNotScanGeneratedOverlayDirectories()
    {
        using var fixture = new RenpyFixture().WithExistingOverlay();
        fixture.WriteText(
            Path.Combine(fixture.GameDirectory, "game", "a11y_platform", "99_keys.rpy"),
            "screen a11y_overlay_keys():\n" +
            "    key \"K_F6\" action ShowMenu(\"save\")\n");
        fixture.WriteText(
            Path.Combine(fixture.GameDirectory, "game", "a11y_game", "98_keys.rpy"),
            "screen a11y_game_keys():\n" +
            "    key \"K_F7\" action QuickSave()\n");

        var report = await AnalyzeAsync(fixture);
        var keyboard = report.Keyboard;

        Assert.DoesNotContain(keyboard.Bindings, b => b.Key == "F6");
        Assert.DoesNotContain(keyboard.Bindings, b => b.Key == "F7");
        Assert.Contains(keyboard.Notes, n => n.Contains("已跳过", StringComparison.Ordinal));
        Assert.Contains(keyboard.Notes, n => n.Contains("a11y_platform", StringComparison.Ordinal));
        Assert.All(
            keyboard.Bindings,
            b => Assert.True(b.Source is "rpy-key" or "keymap", "未知来源：" + b.Source));

        // 覆盖层被跳过时也要说明，不能把“跳过”说成“游戏没有键位证据”。
        Assert.Contains(
            report.Keyboard.Notes,
            n => n.Contains("覆盖层", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Analyze_MoreThanBindingCap_TruncatesAndNotes()
    {
        using var fixture = new RenpyFixture();
        var script = new System.Text.StringBuilder();
        script.Append("screen many_keys():\n");
        for (var i = 0; i < 130; i++)
        {
            script.Append("    key \"K_F5\" action CapAction(")
                .Append(i.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Append(")\n");
        }

        fixture.WriteText(Path.Combine(fixture.GameDirectory, "game", "many_keys.rpy"), script.ToString());

        var report = await AnalyzeAsync(fixture);
        var keyboard = report.Keyboard;

        Assert.Equal(RenpyKeyboardSurface.MaxBindings, keyboard.Bindings.Count);
        Assert.Contains(keyboard.Notes, n => n.Contains("超过上限 120 条", StringComparison.Ordinal));
        Assert.Contains(keyboard.Notes, n => n.Contains("截断", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("K_F5", "F5")]
    [InlineData("repeat_K_F5", "F5")]
    [InlineData("K_LCTRL", "Ctrl")]
    [InlineData("K_RCTRL", "Ctrl")]
    [InlineData("K_KP4", "KeyPad4")]
    [InlineData("K_KP_4", "KeyPad4")]
    [InlineData("K_UP", "UpArrow")]
    [InlineData("K_RIGHT", "RightArrow")]
    [InlineData("K_a", "A")]
    [InlineData("K_7", "7")]
    [InlineData("K_RETURN", "Enter")]
    [InlineData("K_ESCAPE", "Escape")]
    [InlineData("K_PAGEUP", "PageUp")]
    [InlineData("Enter", "Enter")]
    public void Normalize_MapsKnownKeysyms(string raw, string expected)
    {
        Assert.Equal(expected, RenpyKeyNormalizer.Normalize(raw));
        Assert.True(RenpyKeyNormalizer.TryNormalize(raw, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("K_MOUSE1")]
    [InlineData("K_UNKNOWN_KEYSYM")]
    [InlineData("")]
    public void Normalize_UnknownKeysym_KeepsRawTextAndFlagsUnverified(string raw)
    {
        Assert.False(RenpyKeyNormalizer.TryNormalize(raw, out _));
        Assert.False(string.IsNullOrWhiteSpace(RenpyKeyNormalizer.Normalize(raw)));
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

using GalA11yForge.Core.Keyboard;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Core.Tests;

public sealed class HotkeyAllocatorTests
{
    [Fact]
    public void Allocate_SkipsGameOccupiedKeys_WithAliasNormalization()
    {
        var keyboard = new KeyboardSurfaceReport
        {
            OccupiedKeys = new List<string> { "F2", "Equals", "K_F5" },
            EngineDefaults = new List<string> { "F3" },
        };

        var result = HotkeyAllocator.Allocate(
            keyboard,
            new HotkeyRequest[]
            {
                new() { ActionId = "repeat", DisplayName = "重读", Candidates = new[] { "=", "F8", "F9" } },
                new() { ActionId = "nav", DisplayName = "导航", Candidates = new[] { "F2", "F8", "F9" } },
                new() { ActionId = "hover", DisplayName = "悬停", Candidates = new[] { "F3", "F5", "F10" } },
            });

        Assert.Equal("F8", result[0].AssignedKey);
        Assert.Contains("=", result[0].SkippedKeys);

        // F2 被游戏占用，F8 已被 repeat 占用 → 顺延到 F9
        Assert.Equal("F9", result[1].AssignedKey);
        Assert.Contains("F2", result[1].SkippedKeys);
        Assert.Contains("F8", result[1].SkippedKeys);

        // F3 在 EngineDefaults、F5 与 K_F5 等价 → 顺延到 F10
        Assert.Equal("F10", result[2].AssignedKey);
        Assert.Contains("F3", result[2].SkippedKeys);
        Assert.Contains("F5", result[2].SkippedKeys);
    }

    [Fact]
    public void Allocate_MarksSkipped_WhenAllCandidatesOccupied()
    {
        var keyboard = new KeyboardSurfaceReport
        {
            OccupiedKeys = new List<string> { "F2", "F8" },
        };

        var result = HotkeyAllocator.Allocate(
            keyboard,
            new HotkeyRequest[]
            {
                new() { ActionId = "nav", DisplayName = "导航", Candidates = new[] { "F2", "F8" } },
            });

        Assert.True(result[0].Skipped);
        Assert.Null(result[0].AssignedKey);
        Assert.Equal(string.Empty, HotkeyAllocator.ResolveAssignedKey(result, "nav", "F2"));
    }

    [Fact]
    public void JsKeyScanner_DetectsKeyStringsKeyCodesAndLayaKeyboard()
    {
        var root = Path.Combine(Path.GetTempPath(), "gala11y-jskeys-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(
                Path.Combine(root, "script.js"),
                """
                window.addEventListener('keydown', function(e) {
                    if (e.key === 'F2') { openLog(); }
                    if (e.keyCode === 115) { quickSave(); }
                    if (e.keyCode === Keyboard.F3) { hideUi(); }
                });
                """);

            var report = JsKeyScanner.ScanDirectory(root);
            Assert.Contains("F2", report.OccupiedKeys);
            Assert.Contains("F3", report.OccupiedKeys);
            Assert.Contains("F4", report.OccupiedKeys);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

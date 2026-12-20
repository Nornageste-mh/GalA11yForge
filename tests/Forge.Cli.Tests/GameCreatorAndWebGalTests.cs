using System.Text;
using GalA11yForge.Build;
using GalA11yForge.Core.Keyboard;
using GalA11yForge.Core.Models;
using GalA11yForge.Detection.GameCreator;
using GalA11yForge.Detection.WebGal;

namespace GalA11yForge.Cli.Tests;

public sealed class GameCreatorAndWebGalTests
{
    [Fact]
    public async Task GameCreator_FullLifecycle_SkipsOccupiedKeys_DeploysAndRollsBackCleanly()
    {
        var root = Path.Combine(Path.GetTempPath(), "gala11y-gc-" + Guid.NewGuid().ToString("N")[..8]);
        var gameDir = Path.Combine(root, "game");
        var outDir = Path.Combine(root, "out");
        Directory.CreateDirectory(gameDir);
        Directory.CreateDirectory(outDir);
        try
        {
            const string originalIndex = "<!--this application is released on [GameCreator]-->\n<html><body><script src=\"script.js\"></script></body></html>";
            File.WriteAllText(Path.Combine(gameDir, "index.html"), originalIndex, new UTF8Encoding(false));
            // 模拟游戏自己占用了 F2 与 F4
            File.WriteAllText(
                Path.Combine(gameDir, "script.js"),
                "document.addEventListener('keydown', e => { if (e.key === 'F2' || e.keyCode === 115) return; });",
                new UTF8Encoding(false));

            var adapter = new GameCreatorAdapter();
            var ctx = GameContext.Create(gameDir, root, "gc-demo");
            var detection = new EngineDetection { Family = GameCreatorHookCatalog.EngineId, Confidence = 0.95, Bitness = 64 };

            var analysis = await adapter.AnalyzeAsync(ctx, detection);
            Assert.True(analysis.Ok, analysis.Error?.Message);
            Assert.Contains("F2", analysis.Value!.Keyboard!.OccupiedKeys);
            Assert.Contains("F4", analysis.Value.Keyboard.OccupiedKeys);

            var plan = await adapter.PlanAsync(ctx, analysis.Value);
            Assert.True(plan.Ok, plan.Error?.Message);
            // F2 与 F4 被占用 → 自动跳过并改用备选键
            Assert.NotEqual("F2", HotkeyAllocator.ResolveAssignedKey(plan.Value!.Hotkeys, "nav_toggle", "F2"));
            Assert.NotEqual("F4", HotkeyAllocator.ResolveAssignedKey(plan.Value.Hotkeys, "read_screen", "F4"));

            var gen = await adapter.GenerateAsync(ctx, plan.Value, outDir);
            Assert.True(gen.Ok, gen.Error?.Message);
            var jsText = File.ReadAllText(Path.Combine(outDir, "gala11y", "GalA11y_GameCreator.js"));
            Assert.DoesNotContain("\"F2\"", jsText);

            var deploy = HtmlScriptDeployer.Deploy(HtmlScriptDeploySpec.GameCreator, gameDir, outDir, null);
            Assert.True(deploy.Ok, deploy.Error?.Message);
            Assert.Contains(HtmlScriptDeploySpec.GameCreator.InjectedLine, File.ReadAllText(Path.Combine(gameDir, "index.html")));

            var rollback = HtmlScriptDeployer.Rollback(HtmlScriptDeploySpec.GameCreator, gameDir);
            Assert.True(rollback.Ok, rollback.Error?.Message);
            Assert.Equal(originalIndex, File.ReadAllText(Path.Combine(gameDir, "index.html")));
            Assert.False(File.Exists(Path.Combine(gameDir, "gala11y", "GalA11y_GameCreator.js")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task WebGal_FullLifecycle_SkipsOccupiedKeys_DeploysAndRollsBackCleanly()
    {
        var root = Path.Combine(Path.GetTempPath(), "gala11y-wg-" + Guid.NewGuid().ToString("N")[..8]);
        var gameDir = Path.Combine(root, "game");
        var outDir = Path.Combine(root, "out");
        Directory.CreateDirectory(Path.Combine(gameDir, "game", "scene"));
        Directory.CreateDirectory(Path.Combine(gameDir, "assets"));
        Directory.CreateDirectory(outDir);
        try
        {
            const string originalIndex = "<!doctype html><html><body><div id=\"root\"></div></body></html>";
            File.WriteAllText(Path.Combine(gameDir, "index.html"), originalIndex, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(gameDir, "assets", "index.js"), "if (e.key === 'F2') { toggle(); }", new UTF8Encoding(false));

            var adapter = new WebGalAdapter();
            var ctx = GameContext.Create(gameDir, root, "wg-demo");
            var detection = new EngineDetection { Family = WebGalHookCatalog.EngineId, Confidence = 0.95, Bitness = 64 };

            var analysis = await adapter.AnalyzeAsync(ctx, detection);
            Assert.True(analysis.Ok, analysis.Error?.Message);
            Assert.Contains("F2", analysis.Value!.Keyboard!.OccupiedKeys);

            var plan = await adapter.PlanAsync(ctx, analysis.Value);
            Assert.True(plan.Ok, plan.Error?.Message);
            Assert.NotEqual("F2", HotkeyAllocator.ResolveAssignedKey(plan.Value!.Hotkeys, "nav_toggle", "F2"));

            var gen = await adapter.GenerateAsync(ctx, plan.Value, outDir);
            Assert.True(gen.Ok, gen.Error?.Message);
            Assert.True(File.Exists(Path.Combine(outDir, "gala11y", "GalA11y_WebGAL.js")));

            var deploy = HtmlScriptDeployer.Deploy(HtmlScriptDeploySpec.WebGal, gameDir, outDir, null);
            Assert.True(deploy.Ok, deploy.Error?.Message);
            Assert.Contains(HtmlScriptDeploySpec.WebGal.InjectedLine, File.ReadAllText(Path.Combine(gameDir, "index.html")));

            var rollback = HtmlScriptDeployer.Rollback(HtmlScriptDeploySpec.WebGal, gameDir);
            Assert.True(rollback.Ok, rollback.Error?.Message);
            Assert.Equal(originalIndex, File.ReadAllText(Path.Combine(gameDir, "index.html")));
            Assert.False(File.Exists(Path.Combine(gameDir, "gala11y", "GalA11y_WebGAL.js")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

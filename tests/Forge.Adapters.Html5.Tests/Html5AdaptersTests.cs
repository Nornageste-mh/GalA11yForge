using System.Security.Cryptography;
using System.Text;
using GalA11yForge.Adapters.GameCreator;
using GalA11yForge.Adapters.WebGal;
using GalA11yForge.Build;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Adapters.Html5.Tests;

/// <summary>
/// GameCreator 与 WebGAL 适配器综合回归测试：
/// 覆盖引擎拒识、占用键扫描跳过、无障碍运行期契约（正文与界面缓存隔离、输入框保护、
/// 隐藏页暂停、Laya Canvas 控件遍历、悬停揭示、Shift+Tab 反向导航）以及 WAL 部署/幂等/零差异回滚。
/// </summary>
public sealed class Html5AdaptersTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "gala11y-html5-tests-" + Guid.NewGuid().ToString("N"));

    public Html5AdaptersTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // 清理失败不影响测试结果
        }
    }

    [Fact]
    public async Task GameCreator_RejectsWrongEngine()
    {
        var gameDir = CreateDir("gc-wrong");
        var adapter = new GameCreatorAdapter();
        var ctx = new GameContext { GameDirectory = gameDir, Slug = "gc-wrong" };
        var det = new EngineDetection { Family = "webgal", Confidence = 0.9 };

        var res = await adapter.AnalyzeAsync(ctx, det);
        Assert.False(res.Ok);
        Assert.Contains("gamecreator", res.Error!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GameCreator_OccupiedKeys_AreSkippedInPlanAndGeneratedScript()
    {
        var gameDir = CreateDir("gc-keys");
        File.WriteAllText(Path.Combine(gameDir, "index.html"), "<html><body><canvas></canvas></body></html>", Encoding.UTF8);
        // 模拟游戏脚本占用了 F2 与 F4
        File.WriteAllText(Path.Combine(gameDir, "script.js"), "window.addEventListener('keydown', e => { if (e.key === 'F2' || e.key === 'F4') toggle(); });", Encoding.UTF8);

        var adapter = new GameCreatorAdapter();
        var ctx = new GameContext { GameDirectory = gameDir, Slug = "gc-keys" };
        var det = new EngineDetection { Family = "gamecreator", Confidence = 0.95 };

        var analyzed = await adapter.AnalyzeAsync(ctx, det);
        Assert.True(analyzed.Ok, analyzed.Error?.Message);

        var planned = await adapter.PlanAsync(ctx, analyzed.Value!);
        Assert.True(planned.Ok, planned.Error?.Message);
        Assert.NotEmpty(planned.Value!.Warnings);

        var outDir = CreateDir("gc-out");
        var gen = await adapter.GenerateAsync(ctx, planned.Value!, outDir);
        Assert.True(gen.Ok, gen.Error?.Message);
        Assert.NotEqual("F2", gen.Value!.Metadata["navKey"]);
        Assert.NotEqual("F4", gen.Value!.Metadata["screenKey"]);

        var js = File.ReadAllText(Path.Combine(outDir, GameCreatorAdapter.PluginRelativePath.Replace('/', Path.DirectorySeparatorChar)), Encoding.UTF8);
        Assert.Contains("function isEditableTarget", js, StringComparison.Ordinal);
        Assert.Contains("function announceUi", js, StringComparison.Ordinal);
        Assert.Contains("function speakDialogue", js, StringComparison.Ordinal);
        Assert.Contains("document.hidden", js, StringComparison.Ordinal);
        Assert.Contains("collectLayaNodes", js, StringComparison.Ordinal);
        Assert.Contains("Laya.HTMLDivElement", js, StringComparison.Ordinal);
        Assert.Contains("isHudNoise", js, StringComparison.Ordinal);
        Assert.Contains("ev.shiftKey", js, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GameCreator_DeployVerifyAndRollback_RestoresByteExactIndexHtml()
    {
        var gameDir = CreateDir("gc-deploy-game");
        var wsDir = CreateDir("gc-deploy-ws");
        var outDir = CreateDir("gc-deploy-out");
        const string originalHtml = "<!doctype html><html><head><title>GC</title></head><body><script src=\"script.js\"></script></body></html>\n";
        var indexPath = Path.Combine(gameDir, "index.html");
        File.WriteAllText(indexPath, originalHtml, new UTF8Encoding(false));
        var beforeHash = Sha256(indexPath);

        var adapter = new GameCreatorAdapter();
        var ctx = new GameContext { GameDirectory = gameDir, WorkspaceRoot = wsDir, Slug = "gc-deploy" };
        var det = new EngineDetection { Family = "gamecreator", Confidence = 0.95 };

        var an = await adapter.AnalyzeAsync(ctx, det);
        var pl = await adapter.PlanAsync(ctx, an.Value!);
        var gen = await adapter.GenerateAsync(ctx, pl.Value!, outDir);
        Assert.True(gen.Ok, gen.Error?.Message);

        var ws = new ForgeWorkspace(wsDir);
        var deployed = HtmlScriptDeployer.Deploy(HtmlScriptDeploySpec.GameCreator, gameDir, outDir, ws);
        Assert.True(deployed.Ok, deployed.Error?.Message);
        Assert.False(deployed.Value!.AlreadyInstalled);
        Assert.True(File.Exists(Path.Combine(gameDir, "gala11y", "GalA11y_GameCreator.js")));
        Assert.Contains("GalA11y_GameCreator.js", File.ReadAllText(indexPath, Encoding.UTF8), StringComparison.Ordinal);

        // 幂等重复部署不报错、不重复注入
        var redeployed = HtmlScriptDeployer.Deploy(HtmlScriptDeploySpec.GameCreator, gameDir, outDir, ws);
        Assert.True(redeployed.Ok, redeployed.Error?.Message);
        Assert.True(redeployed.Value!.AlreadyInstalled);

        // 回滚后 index.html 逐字节还原、新增脚本与目录全部清理
        var rolledBack = HtmlScriptDeployer.Rollback(HtmlScriptDeploySpec.GameCreator, gameDir);
        Assert.True(rolledBack.Ok, rolledBack.Error?.Message);
        Assert.Equal(beforeHash, Sha256(indexPath));
        Assert.False(File.Exists(Path.Combine(gameDir, "gala11y", "GalA11y_GameCreator.js")));
        Assert.False(File.Exists(Path.Combine(gameDir, "index.html.gala11y.bak")));
    }

    [Fact]
    public async Task WebGal_RejectsWrongEngine()
    {
        var gameDir = CreateDir("wg-wrong");
        var adapter = new WebGalAdapter();
        var ctx = new GameContext { GameDirectory = gameDir, Slug = "wg-wrong" };
        var det = new EngineDetection { Family = "gamecreator", Confidence = 0.9 };

        var res = await adapter.AnalyzeAsync(ctx, det);
        Assert.False(res.Ok);
        Assert.Contains("webgal", res.Error!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WebGal_GenerateDeployAndRollback_HardenedContractsAndZeroDiff()
    {
        var gameDir = CreateDir("wg-game");
        var wsDir = CreateDir("wg-ws");
        var outDir = CreateDir("wg-out");
        Directory.CreateDirectory(Path.Combine(gameDir, "game", "scene"));
        const string originalHtml = "<!doctype html><html><body><div id=\"root\"></div></body></html>";
        var indexPath = Path.Combine(gameDir, "index.html");
        File.WriteAllText(indexPath, originalHtml, new UTF8Encoding(false));
        var beforeHash = Sha256(indexPath);

        var adapter = new WebGalAdapter();
        var ctx = new GameContext { GameDirectory = gameDir, WorkspaceRoot = wsDir, Slug = "wg-test" };
        var det = new EngineDetection { Family = "webgal", Confidence = 0.95 };

        var an = await adapter.AnalyzeAsync(ctx, det);
        Assert.True(an.Ok, an.Error?.Message);
        var pl = await adapter.PlanAsync(ctx, an.Value!);
        Assert.True(pl.Ok, pl.Error?.Message);
        var gen = await adapter.GenerateAsync(ctx, pl.Value!, outDir);
        Assert.True(gen.Ok, gen.Error?.Message);

        var js = File.ReadAllText(Path.Combine(outDir, WebGalAdapter.PluginRelativePath.Replace('/', Path.DirectorySeparatorChar)), Encoding.UTF8);
        Assert.Contains("function isEditableTarget", js, StringComparison.Ordinal);
        Assert.Contains("function announceUi", js, StringComparison.Ordinal);
        Assert.Contains("function speakDialogue", js, StringComparison.Ordinal);
        Assert.Contains("document.hidden", js, StringComparison.Ordinal);
        Assert.Contains("focusNavItem", js, StringComparison.Ordinal);
        Assert.Contains("ev.shiftKey", js, StringComparison.Ordinal);
        Assert.Contains("lastDialogue", js, StringComparison.Ordinal);

        var ws = new ForgeWorkspace(wsDir);
        var deployed = HtmlScriptDeployer.Deploy(HtmlScriptDeploySpec.WebGal, gameDir, outDir, ws);
        Assert.True(deployed.Ok, deployed.Error?.Message);
        Assert.True(File.Exists(Path.Combine(gameDir, "gala11y", "GalA11y_WebGAL.js")));

        var rolledBack = HtmlScriptDeployer.Rollback(HtmlScriptDeploySpec.WebGal, gameDir);
        Assert.True(rolledBack.Ok, rolledBack.Error?.Message);
        Assert.Equal(beforeHash, Sha256(indexPath));
        Assert.False(File.Exists(Path.Combine(gameDir, "gala11y", "GalA11y_WebGAL.js")));
    }

    private string CreateDir(string name)
    {
        var path = Path.Combine(_tempRoot, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static string Sha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }
}

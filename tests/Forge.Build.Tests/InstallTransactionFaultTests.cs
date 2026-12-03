using System.Text;
using System.Text.Json;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Transactions;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Build.Tests;

/// <summary>
/// 故障注入：用 Observer 在“写到第 N 个文件后”抛出异常模拟进程崩溃（不触发部署器自动回滚），
/// 然后调用统一事务恢复，检查最终文件内容与 SHA-256，而不是只看函数返回值。
/// </summary>
public sealed class InstallTransactionFaultTests
{
    // ---------- Ren'Py 覆盖层 ----------

    [Fact]
    public void Overlay_CrashAfterFirstWrite_RecoveryRemovesAddedFile_AndKeepsGameIntact()
    {
        using var area = new TempArea();
        var originalVbs = "' original speech bridge\n";
        var vbsPath = area.GameFile("a11y_say.vbs", originalVbs);
        var originalVbsHash = FileHashes.Sha256File(vbsPath);
        CreateOverlayGeneration(area);

        var (plan, deployer) = PlanOverlay(area, new CrashObserver(afterWrites: 1));
        var crash = Assert.Throws<SimulatedCrashException>(() => deployer.DeployWithPlan(area.CreateContext(), plan));
        Assert.Contains("模拟崩溃", crash.Message);

        Assert.True(area.GameExists("game/a11y_platform/00_contract.rpy"), "崩溃时第一个文件应已写入。");

        var recovery = InstallTransactionRecovery.RecoverForGame(area.CreateWorkspace(), area.GameDirectory);

        Assert.True(recovery.Ok, recovery.Error?.Message);
        Assert.Single(recovery.Value!);
        Assert.True(recovery.Value![0].Success);
        Assert.False(area.GameExists("game/a11y_platform/00_contract.rpy"), "新增文件应被恢复流程删除。");
        Assert.Equal(originalVbsHash, FileHashes.Sha256File(vbsPath));
        Assert.False(File.Exists(Path.Combine(
            area.WorkspaceRoot, "games", "sample-game", "05-deploy", "install-manifest.json")), "崩溃时账本不应存在。");
    }

    [Fact]
    public void Overlay_CrashAfterAllWrites_BeforeManifest_RecoveryRestoresReplacedFile()
    {
        using var area = new TempArea();
        var originalVbs = "' original speech bridge\n";
        var vbsPath = area.GameFile("a11y_say.vbs", originalVbs);
        var originalHash = FileHashes.Sha256File(vbsPath);
        CreateOverlayGeneration(area);

        var (plan, deployer) = PlanOverlay(area, new CrashObserver(afterWrites: 2));
        Assert.Throws<SimulatedCrashException>(() => deployer.DeployWithPlan(area.CreateContext(), plan));

        Assert.NotEqual(originalHash, FileHashes.Sha256File(vbsPath));

        var recovery = InstallTransactionRecovery.RecoverForGame(area.CreateWorkspace(), area.GameDirectory);

        Assert.True(recovery.Ok);
        Assert.Equal(originalHash, FileHashes.Sha256File(vbsPath));
        Assert.False(area.GameExists("game/a11y_platform/00_contract.rpy"));
        Assert.Empty(Directory.GetFiles(
            Path.Combine(area.WorkspaceRoot, "transactions"), "*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith("txn.json", StringComparison.OrdinalIgnoreCase))
            .Select(path => InstallTransaction.TryLoadDocument(Path.GetDirectoryName(path)!))
            .Where(doc => doc is not null && InstallTransaction.IsOpen(doc!)));
    }

    [Fact]
    public void Overlay_UserEditsFileAfterCrash_RecoveryReportsConflictAndPreservesUserContent()
    {
        using var area = new TempArea();
        area.GameFile("a11y_say.vbs", "' original\n");
        CreateOverlayGeneration(area);

        var (plan, deployer) = PlanOverlay(area, new CrashObserver(afterWrites: 2));
        Assert.Throws<SimulatedCrashException>(() => deployer.DeployWithPlan(area.CreateContext(), plan));

        var userBytes = Encoding.UTF8.GetBytes("' 用户自己改的桥接脚本\n");
        File.WriteAllBytes(Path.Combine(area.GameDirectory, "a11y_say.vbs"), userBytes);

        var recovery = InstallTransactionRecovery.RecoverForGame(area.CreateWorkspace(), area.GameDirectory);

        Assert.False(recovery.Ok);
        Assert.Equal("E_ROLLBACK_CONFLICT", recovery.Error!.Code);
        Assert.Equal(userBytes, File.ReadAllBytes(Path.Combine(area.GameDirectory, "a11y_say.vbs")));
    }

    [Fact]
    public void Overlay_TargetLockedByAnotherProcess_FailsWithoutChangingGameFiles()
    {
        using var area = new TempArea();
        var original = "' original speech bridge\n";
        var vbsPath = area.GameFile("a11y_say.vbs", original);
        var before = FileHashes.Sha256File(vbsPath);
        CreateOverlayGeneration(area);

        var (plan, deployer) = PlanOverlay(area, observer: null);
        using var locked = new FileStream(vbsPath, FileMode.Open, FileAccess.Read, FileShare.None);

        var result = deployer.DeployWithPlan(area.CreateContext(), plan);

        Assert.False(result.Ok);
        locked.Dispose();
        Assert.Equal(before, FileHashes.Sha256File(vbsPath));
    }

    // ---------- RPG Maker ----------

    [Fact]
    public void RpgMaker_CrashAfterPluginsWrite_RecoveryRestoresPluginsJs_AndRemovesPlugin()
    {
        using var area = new TempArea();
        var originalPlugins = "var $plugins =\r\n[\r\n{\"name\":\"OtherPlugin\",\"status\":true,\"description\":\"other\"}\r\n];\r\n";
        var pluginsPath = area.GameFile("www/js/plugins.js", originalPlugins);
        area.GameFile("www/js/plugins/OtherPlugin.js", "// other plugin");
        var originalHash = FileHashes.Sha256File(pluginsPath);
        var source = WriteRpgPluginSource(area);

        var deployer = new RpgMakerDeployer();
        var options = new RpgMakerDeployOptions { Observer = new CrashObserver(afterWrites: 1) };

        Assert.Throws<SimulatedCrashException>(() => deployer.Deploy(area.CreateContext(), "rpgmaker_mv", source, options));

        Assert.NotEqual(originalHash, FileHashes.Sha256File(pluginsPath));
        Assert.True(area.GameExists("www/js/plugins/GalA11y_RPGMaker.js") is false,
            "第一次写入应是 plugins.js；插件文件尚未写。");
        Assert.False(File.Exists(Path.Combine(area.GameDirectory, ".gala11y", "install-manifest.json")));

        var recovery = InstallTransactionRecovery.RecoverForGame(area.CreateWorkspace(), area.GameDirectory);

        Assert.True(recovery.Ok, recovery.Error?.Message);
        Assert.Equal(originalHash, FileHashes.Sha256File(pluginsPath));
        Assert.Equal(originalPlugins, File.ReadAllText(pluginsPath));
        Assert.False(area.GameExists("www/js/plugins/GalA11y_RPGMaker.js"));
    }

    // ---------- 工具 ----------

    private static (OverlayDeploymentPlan Plan, OverlayDeployer Deployer) PlanOverlay(TempArea area, IDeploymentObserver? observer)
    {
        var deployer = new OverlayDeployer(
            area.CreateWorkspace(),
            new OverlayDeployOptions
            {
                GenerationDirectory = OverlayGenerationDirectory(area),
                DeploymentId = "dep-fault-test",
                Observer = observer,
            });
        var plan = deployer.Plan(area.CreateContext());
        Assert.True(plan.Ok, plan.Error?.Message);
        return (plan.Value!, deployer);
    }

    private static string OverlayGenerationDirectory(TempArea area)
        => Path.Combine(area.WorkspaceRoot, "games", "sample-game", "03-generate");

    private static void CreateOverlayGeneration(TempArea area)
    {
        var root = OverlayGenerationDirectory(area);
        Directory.CreateDirectory(root);
        var files = new (string Path, string Content)[]
        {
            ("game/a11y_platform/00_contract.rpy", "init python:\n    pass\n"),
            ("a11y_say.vbs", "' generated speech bridge\n"),
        };
        var manifestFiles = new List<object>();
        foreach (var (relative, content) in files)
        {
            var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content, new UTF8Encoding(false));
            manifestFiles.Add(new
            {
                path = relative,
                role = "overlay",
                bytes = new FileInfo(path).Length,
                sha256 = FileHashes.Sha256File(path),
            });
        }

        File.WriteAllText(
            Path.Combine(root, OverlayDeployer.OverlayManifestFileName),
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["schema"] = OverlayDeployer.OverlaySchema,
                ["generator"] = "gala11y-forge-renpy",
                ["generator_version"] = "0.2.1.0",
                ["patch_version"] = "0.1.0.0",
                ["created_at"] = "2026-11-14T00:00:00+00:00",
                ["game"] = new { root = area.GameDirectory, name = "sample-game", engine = "renpy", python_major = 2, is_steam = false },
                ["files"] = manifestFiles,
            }, new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(false));

        File.WriteAllText(
            Path.Combine(root, OverlayDeployer.DeployPlanFileName),
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["schema"] = OverlayDeployer.DeployPlanSchema,
                ["game_root"] = area.GameDirectory,
                ["guard"] = "workspace-only",
                ["conflict_overlay"] = false,
                ["steps"] = files.Select(file => new { op = "copy", source = file.Path, target = file.Path, sha256 = "0" }).ToList(),
                ["verify"] = Array.Empty<string>(),
            }, new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(false));
    }

    private static string WriteRpgPluginSource(TempArea area)
    {
        var directory = Path.Combine(area.Root, "plugin-src");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "GalA11y_RPGMaker.js");
        File.WriteAllText(path, "// GalA11y RPG Maker plugin v1\nvar GalA11y = {};\n", new UTF8Encoding(false));
        return path;
    }

    private sealed class SimulatedCrashException : Exception
    {
        public SimulatedCrashException(string message)
            : base(message)
        {
        }
    }

    /// <summary>写到第 N 个文件后抛异常：异常类型不在部署器 catch 过滤器里，等价于进程崩溃。</summary>
    private sealed class CrashObserver : IDeploymentObserver
    {
        private readonly int _afterWrites;
        private int _writes;

        public CrashObserver(int afterWrites) => _afterWrites = afterWrites;

        public void OnFileWritten(string relativePath, string? sha256, int index, int total)
        {
            _writes++;
            if (_writes >= _afterWrites)
            {
                throw new SimulatedCrashException($"模拟崩溃：写完 {relativePath} 之后进程退出");
            }
        }
    }
}

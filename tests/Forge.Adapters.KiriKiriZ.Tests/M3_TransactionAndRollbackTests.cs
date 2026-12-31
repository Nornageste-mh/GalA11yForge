using GalA11yForge.Adapters.KiriKiriZ.Deploy;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Transactions;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Adapters.KiriKiriZ.Tests;

/// <summary>
/// M3（安装安全与故障演练 R01–R07）+ D3（统一事务与回滚）合成测试。
/// 全部在隔离临时目录执行，绝不触碰任何真实游戏或 Steam 库。
/// </summary>
public sealed class M3_TransactionAndRollbackTests
{
    private static BuildResult CreateSyntheticTpmBuild(string root)
    {
        var outDir = Path.Combine(root, "build-out");
        Directory.CreateDirectory(outDir);
        var tpmPath = Path.Combine(outDir, KiriKiriZConstants.PluginFileName);
        SyntheticKiriKiriFixtures.WriteMinimalPe(tpmPath, is64Bit: false, extraAscii: "GALA11Y_KKZ_SYNTHETIC");
        return new BuildResult
        {
            OutputDirectory = outDir,
            Artifacts = [tpmPath],
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["relativePath"] = KiriKiriZConstants.PluginRelativePath,
                ["version"] = KiriKiriZConstants.AdapterVersion,
            },
        };
    }

    [Fact]
    public async Task R01_PreWriteChecksFail_ZeroDiffInGameDirectory()
    {
        var root = SyntheticKiriKiriFixtures.CreateTempRoot("r01");
        try
        {
            var ws = new ForgeWorkspace(Path.Combine(root, "ws"));
            var deployer = new KiriKiriZDeployer(ws);
            var build = CreateSyntheticTpmBuild(root);

            // 1) 同名文件冲突
            var conflictDir = SyntheticKiriKiriFixtures.CreateS2NameConflict(root);
            var beforeConflict = SyntheticKiriKiriFixtures.SnapshotDirectory(conflictDir);
            var rConflict = await deployer.DeployAsync(new GameContext { GameDirectory = conflictDir, Slug = "r01-cf" }, build);
            Assert.False(rConflict.Ok);
            Assert.Equal(ForgeErrorCodes.RollbackConflict, rConflict.Error!.Code);
            Assert.Equal(beforeConflict, SyntheticKiriKiriFixtures.SnapshotDirectory(conflictDir));

            // 2) 越界路径
            var okDir = SyntheticKiriKiriFixtures.CreateS1Positive(root);
            var beforeOk = SyntheticKiriKiriFixtures.SnapshotDirectory(okDir);
            var badPathBuild = new BuildResult
            {
                OutputDirectory = build.OutputDirectory,
                Artifacts = build.Artifacts,
                Metadata = new Dictionary<string, string> { ["relativePath"] = "../escape.tpm" },
            };
            var rEscape = await deployer.DeployAsync(new GameContext { GameDirectory = okDir, Slug = "r01-esc" }, badPathBuild);
            Assert.False(rEscape.Ok);
            Assert.Equal(ForgeErrorCodes.PathUnsafe, rEscape.Error!.Code);
            Assert.Equal(beforeOk, SyntheticKiriKiriFixtures.SnapshotDirectory(okDir));

            // 3) 缺少 plugin/
            var noPlugin = SyntheticKiriKiriFixtures.CreateS2MissingPluginDir(root);
            var beforeNoPlugin = SyntheticKiriKiriFixtures.SnapshotDirectory(noPlugin);
            var rNoPlugin = await deployer.DeployAsync(new GameContext { GameDirectory = noPlugin, Slug = "r01-np" }, build);
            Assert.False(rNoPlugin.Ok);
            Assert.Equal(ForgeErrorCodes.GameWriteDenied, rNoPlugin.Error!.Code);
            Assert.Equal(beforeNoPlugin, SyntheticKiriKiriFixtures.SnapshotDirectory(noPlugin));
        }
        finally
        {
            SyntheticKiriKiriFixtures.SafeDelete(root);
        }
    }

    [Fact]
    public async Task R02_MidWriteCrash_BlocksSecondInstall_AndRecoversToZeroDiff()
    {
        var root = SyntheticKiriKiriFixtures.CreateTempRoot("r02");
        try
        {
            var ws = new ForgeWorkspace(Path.Combine(root, "ws"));
            var gameDir = SyntheticKiriKiriFixtures.CreateS1Positive(root);
            var baseline = SyntheticKiriKiriFixtures.SnapshotDirectory(gameDir);
            var build = CreateSyntheticTpmBuild(root);
            var ctx = new GameContext { GameDirectory = gameDir, Slug = "r02-crash" };

            // 在写入首个文件后、账本提交前模拟进程崩溃
            var crashingDeployer = new KiriKiriZDeployer(ws, afterWriteHook: _ => throw new IOException("模拟断电中断"));
            var crashed = await crashingDeployer.DeployAsync(ctx, build);
            Assert.False(crashed.Ok);

            // 此时游戏目录存在未提交事务：再次尝试安装必须被事务拦截（绝不叠加写入）
            var open = InstallTransaction.FindOpenForGame(ws, gameDir);
            Assert.Single(open);
            var secondDeployer = new KiriKiriZDeployer(ws);
            var blocked = await secondDeployer.DeployAsync(ctx, build);
            Assert.False(blocked.Ok);

            // 通过统一 WAL 恢复器还原
            var recovered = InstallTransactionRecovery.Recover(ws, open[0]);
            Assert.True(recovered.Ok);
            Assert.Equal(baseline, SyntheticKiriKiriFixtures.SnapshotDirectory(gameDir));
            Assert.Empty(InstallTransaction.FindOpenForGame(ws, gameDir));
        }
        finally
        {
            SyntheticKiriKiriFixtures.SafeDelete(root);
        }
    }

    [Fact]
    public async Task R03_R04_R07_DuplicateInstall_UserFilesProtected_HashConflictHalts_AndCleanUninstallZeroDiff()
    {
        var root = SyntheticKiriKiriFixtures.CreateTempRoot("r0347");
        try
        {
            var ws = new ForgeWorkspace(Path.Combine(root, "ws"));
            var gameDir = SyntheticKiriKiriFixtures.CreateS1Positive(root);
            var baseline = SyntheticKiriKiriFixtures.SnapshotDirectory(gameDir);
            var build = CreateSyntheticTpmBuild(root);
            var ctx = new GameContext { GameDirectory = gameDir, Slug = "r0347-kkz" };
            var deployer = new KiriKiriZDeployer(ws);

            // 正常安装：只新增 1 个 .tpm，不写 Prism / NVDA DLL / 账本到游戏目录
            var deployed = await deployer.DeployAsync(ctx, build);
            Assert.True(deployed.Ok);
            var tpmTarget = Path.Combine(gameDir, "plugin", KiriKiriZConstants.PluginFileName);
            Assert.True(File.Exists(tpmTarget));
            Assert.False(File.Exists(Path.Combine(gameDir, "prism.dll")));

            // R03：重复安装被拒
            var dup = await deployer.DeployAsync(ctx, build);
            Assert.False(dup.Ok);
            Assert.Equal(ForgeErrorCodes.RollbackConflict, dup.Error!.Code);

            // R04：安装后用户新增存档与无关文件
            var saveDir = Path.Combine(gameDir, "savedata");
            Directory.CreateDirectory(saveDir);
            var userSave = Path.Combine(saveDir, "slot01.ksd");
            File.WriteAllText(userSave, "user-save-bytes");

            // R04：用户修改本次插件内容 → 哈希冲突，必须停止自动删除
            var originalBytes = File.ReadAllBytes(tpmTarget);
            File.WriteAllBytes(tpmTarget, [0x01, 0x02, 0x03]);
            var conflictRollback = await deployer.RollbackAsync(ctx, deployed.Value!.Manifest);
            Assert.False(conflictRollback.Ok);
            Assert.Equal(ForgeErrorCodes.RollbackConflict, conflictRollback.Error!.Code);
            Assert.True(File.Exists(tpmTarget)); // 未误删
            Assert.True(File.Exists(userSave));  // 用户存档完整保留

            // 恢复原插件字节后执行 R07 正常卸载 + R03 重复回滚幂等
            File.WriteAllBytes(tpmTarget, originalBytes);
            var cleanRollback = await deployer.RollbackAsync(ctx, deployed.Value.Manifest);
            Assert.True(cleanRollback.Ok);
            Assert.Single(cleanRollback.Value!.DeletedFiles);
            Assert.False(File.Exists(tpmTarget));
            Assert.True(File.Exists(userSave)); // 用户存档仍完整保留

            // R03：重复回滚幂等，不改动任何文件
            var secondRollback = await deployer.RollbackAsync(ctx, deployed.Value.Manifest);
            Assert.True(secondRollback.Ok);
            Assert.True(secondRollback.Value!.AlreadyClean);

            // R07：排除用户新增存档后，与安装前基线逐文件零差异
            File.Delete(userSave);
            Directory.Delete(saveDir);
            Assert.Equal(baseline, SyntheticKiriKiriFixtures.SnapshotDirectory(gameDir));
        }
        finally
        {
            SyntheticKiriKiriFixtures.SafeDelete(root);
        }
    }

    [Fact]
    public async Task R05_R06_CorruptOrWrongCopyManifest_RefusesAutoCleanup_AndVerifyDetectsMissingFile()
    {
        var root = SyntheticKiriKiriFixtures.CreateTempRoot("r056");
        try
        {
            var ws = new ForgeWorkspace(Path.Combine(root, "ws"));
            var copyA = SyntheticKiriKiriFixtures.CreateS1Positive(root);
            var copyBRoot = Path.Combine(root, "copyB");
            Directory.CreateDirectory(copyBRoot);
            var copyB = SyntheticKiriKiriFixtures.CreateS1Positive(copyBRoot);

            var build = CreateSyntheticTpmBuild(root);
            var deployer = new KiriKiriZDeployer(ws);
            var ctxA = new GameContext { GameDirectory = copyA, Slug = "copy-a" };
            var ctxB = new GameContext { GameDirectory = copyB, Slug = "copy-b" };

            var depA = await deployer.DeployAsync(ctxA, build);
            Assert.True(depA.Ok);

            // R05：损坏账本拒绝自动清理
            var corruptPath = Path.Combine(root, "corrupt-deploy.json");
            File.WriteAllText(corruptPath, "{ not valid json");
            var rCorrupt = await deployer.RollbackFromManifestFileAsync(ctxA, corruptPath);
            Assert.False(rCorrupt.Ok);
            Assert.Equal(ForgeErrorCodes.ArtifactInvalid, rCorrupt.Error!.Code);

            // R05：A 的账本指向 B → 拒绝操作 B，A 和 B 均不受损
            var rWrongCopy = await deployer.RollbackAsync(ctxB, depA.Value!.Manifest);
            Assert.False(rWrongCopy.Ok);
            Assert.Equal(ForgeErrorCodes.RollbackConflict, rWrongCopy.Error!.Code);

            // R06：验证器核对安装文件（存在→通过，删除后→失败）
            var adapter = new KiriKiriZAdapter();
            var vOk = await adapter.VerifyAsync(ctxA, depA.Value);
            Assert.True(vOk.Ok);
            Assert.True(vOk.Value!.Passed);

            File.Delete(Path.Combine(copyA, "plugin", KiriKiriZConstants.PluginFileName));
            var vMissing = await adapter.VerifyAsync(ctxA, depA.Value);
            Assert.True(vMissing.Ok);
            Assert.False(vMissing.Value!.Passed);
        }
        finally
        {
            SyntheticKiriKiriFixtures.SafeDelete(root);
        }
    }
}

using System.Text;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Build.Tests;

/// <summary>
/// R7-01：工作区被复制/移动后，账本里的 workspacePath 仍指向原工作区。
/// 这类账本不能被当成“当前工作区的旧账本”复用，也不能让 backupRoot 校验把真实原因盖掉。
/// </summary>
public sealed class InstallManifestWorkspaceTests
{
    [Fact]
    public void Validate_ManifestFromCopiedWorkspace_ReportsBothWorkspacePaths()
    {
        using var area = new TempArea();
        var workspace = area.CreateWorkspace();
        var manifest = CreateManifest(area);
        var saved = InstallManifestStore.Save(workspace, manifest);
        Assert.True(saved.Ok, saved.Error?.ToString());

        var copyRoot = CopyDirectory(area.WorkspaceRoot, Path.Combine(area.Root, "workspace-copy"));
        var copiedWorkspace = new ForgeWorkspace(copyRoot, area.GameDirectory);
        var copiedManifestPath = Path.Combine(copyRoot, Path.GetRelativePath(area.WorkspaceRoot, saved.Value!));

        var copied = InstallManifestValidation.Validate(copiedWorkspace, manifest, requireBackupFiles: false);
        Assert.False(copied.Ok);
        Assert.Equal(ForgeErrorCodes.PathUnsafe, copied.Error!.Code);
        Assert.Contains(area.WorkspaceRoot, copied.Error.Message);
        Assert.Contains(copyRoot, copied.Error.Message);
        Assert.Contains("用原工作区", copied.Error.Suggestion!);
        Assert.DoesNotContain("backupRoot 不在工作区", copied.Error.Message);

        var loaded = InstallManifestStore.Load(copiedWorkspace, copiedManifestPath);
        Assert.False(loaded.Ok);
        Assert.Contains(area.WorkspaceRoot, loaded.Error!.Message);
        Assert.Contains(copyRoot, loaded.Error.Message);

        // 原工作区自己的账本行为不变。
        var original = InstallManifestValidation.Validate(workspace, manifest);
        Assert.True(original.Ok, original.Error?.ToString());
    }

    [Fact]
    public void TryIsRolledBack_DistinguishesMissingCorruptAndCopiedLedger()
    {
        using var area = new TempArea();
        var workspace = area.CreateWorkspace();
        var manifest = CreateManifest(area);
        var saved = InstallManifestStore.Save(workspace, manifest);
        Assert.True(saved.Ok, saved.Error?.ToString());
        var savedPath = saved.Value!;

        var missing = InstallManifestStore.TryIsRolledBack(
            workspace,
            Path.Combine(area.WorkspaceRoot, "05-deploy", "missing.json"));
        Assert.True(missing.Ok, missing.Error?.ToString());
        Assert.False(missing.Value);

        var copyRoot = CopyDirectory(area.WorkspaceRoot, Path.Combine(area.Root, "workspace-copy"));
        var copiedWorkspace = new ForgeWorkspace(copyRoot, area.GameDirectory);
        var copiedManifestPath = Path.Combine(copyRoot, Path.GetRelativePath(area.WorkspaceRoot, savedPath));
        var copied = InstallManifestStore.TryIsRolledBack(copiedWorkspace, copiedManifestPath);
        Assert.False(copied.Ok);
        Assert.Contains(area.WorkspaceRoot, copied.Error!.Message);
        Assert.Contains(copyRoot, copied.Error.Message);

        manifest.RolledBack = true;
        var resaved = InstallManifestStore.Save(workspace, manifest);
        Assert.True(resaved.Ok, resaved.Error?.ToString());
        var rolledBack = InstallManifestStore.TryIsRolledBack(workspace, savedPath);
        Assert.True(rolledBack.Ok, rolledBack.Error?.ToString());
        Assert.True(rolledBack.Value);

        File.WriteAllText(savedPath, "{ not-json", new UTF8Encoding(false));
        var corrupt = InstallManifestStore.TryIsRolledBack(workspace, savedPath);
        Assert.False(corrupt.Ok);
        Assert.Equal(ForgeErrorCodes.ArtifactInvalid, corrupt.Error!.Code);
    }

    [Fact]
    public void TryIsRolledBack_TreatsManifestOfRecoveredTransactionAsRolledBack()
    {
        using var area = new TempArea();
        var workspace = area.CreateWorkspace();
        var manifest = CreateManifest(area);
        var saved = InstallManifestStore.Save(workspace, manifest);
        Assert.True(saved.Ok, saved.Error?.ToString());

        var transactionDir = Path.Combine(area.WorkspaceRoot, "transactions", "dep-recovered-123");
        Directory.CreateDirectory(transactionDir);
        File.WriteAllText(
            Path.Combine(transactionDir, "txn.json"),
            GalA11yForge.Core.Serialization.ForgeJson.Serialize(new
            {
                transactionId = "dep-recovered-123",
                deploymentId = manifest.DeploymentId,
                state = "recovered",
                gameDirectory = area.GameDirectory,
                workspaceRoot = area.WorkspaceRoot,
            }),
            new UTF8Encoding(false));

        var effectiveRollback = InstallManifestStore.TryIsRolledBack(workspace, saved.Value!);
        Assert.True(effectiveRollback.Ok, effectiveRollback.Error?.ToString());
        Assert.True(effectiveRollback.Value);
    }

    [Fact]
    public async Task Deploy_OnCopiedWorkspace_ReportsWorkspaceMismatchInsteadOfGenericConflict()
    {
        using var area = new TempArea();
        PrepareGame(area);
        var package = TestArtifacts.CreateBepInExPackage(Path.Combine(area.Root, "downloads"));
        var plugin = TestArtifacts.CreatePluginArtifact(area.WorkspaceRoot);
        var build = TestArtifacts.CreateBuildResult(plugin);
        var context = area.CreateContext();

        var first = new PluginDeployer(
            area.CreateWorkspace(),
            Options("dep-copy-111", package, allowRedeploy: false));
        var installed = await first.DeployAsync(context, build);
        Assert.True(installed.Ok, installed.Error?.ToString());

        var copyRoot = CopyDirectory(area.WorkspaceRoot, Path.Combine(area.Root, "workspace-copy"));
        // 构建产物必须位于被部署工作区内；为副本工作区单独生成一份（内容与首次安装相同）。
        var copiedPlugin = TestArtifacts.CreatePluginArtifact(copyRoot);
        var copiedBuild = TestArtifacts.CreateBuildResult(copiedPlugin);
        var copiedWorkspace = new ForgeWorkspace(copyRoot, area.GameDirectory);
        var copied = new PluginDeployer(
            copiedWorkspace,
            Options("dep-copy-222", package, allowRedeploy: false));

        var copiedPlan = copied.Plan(context, copiedBuild);
        Assert.False(copiedPlan.Ok);
        Assert.Equal(ForgeErrorCodes.PathUnsafe, copiedPlan.Error!.Code);
        Assert.Contains(area.WorkspaceRoot, copiedPlan.Error.Message);
        Assert.Contains(copyRoot, copiedPlan.Error.Message);
        Assert.Contains("用原工作区", copiedPlan.Error.Suggestion!);
        Assert.DoesNotContain("目标工作区已有部署账本", copiedPlan.Error.Message);

        // 明确确认接管（--force）时允许继续，但要警告“旧账本无法读取、不会合并旧基线”。
        var takeover = new PluginDeployer(
            copiedWorkspace,
            Options("dep-copy-333", package, allowRedeploy: true));
        var takeoverPlan = takeover.Plan(context, copiedBuild);
        Assert.True(takeoverPlan.Ok, takeoverPlan.Error?.ToString());
        Assert.Contains(
            takeoverPlan.Value!.Warnings,
            warning => warning.Contains("无法读取") && warning.Contains("接管"));

        // 原工作区的账本仍可正常回滚：复制工作区不应破坏原工作区。
        var manifestPath = Path.Combine(area.WorkspaceRoot, "games", "sample-game", "05-deploy", InstallManifestStore.FileName);
        var rollback = first.RollbackFromFile(context, manifestPath);
        Assert.True(rollback.Ok, rollback.Error?.ToString());
        Assert.False(area.GameExists("winhttp.dll"));
        Assert.Equal("old-doorstop", area.GameText("doorstop_config.ini"));
        Assert.True(area.GameExists("BepInEx/plugins/OldA11y.dll"));
    }

    private static InstallManifest CreateManifest(TempArea area)
    {
        var manifest = TestArtifacts.Manifest(
            area,
            Path.Combine(area.WorkspaceRoot, "backup", "dep-test-123"),
            TestArtifacts.AddEntry("winhttp.dll"));
        return manifest;
    }

    private static DeploymentOptions Options(string deploymentId, string packagePath, bool allowRedeploy)
        => new()
        {
            DeploymentId = deploymentId,
            BepInExPackagePath = packagePath,
            BepInExVersion = "5.4.23.5",
            BepInExSha256 = null,
            VerifyPackageHash = false,
            PluginName = "A11yPlugin",
            PluginVersion = "0.1.0.0",
            AdditionalRemovals = new List<string> { "BepInEx/plugins/OldA11y.dll" },
            AllowRedeploy = allowRedeploy,
        };

    private static void PrepareGame(TempArea area)
    {
        area.GameFile("doorstop_config.ini", "old-doorstop");
        area.GameFile("BepInEx/plugins/OldA11y.dll", "old-plugin");
        area.GameFile("BepInEx/core/old.dat", "old-core");
    }

    private static string CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }

        return destination;
    }
}

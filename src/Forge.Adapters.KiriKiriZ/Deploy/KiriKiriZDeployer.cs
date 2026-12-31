using System.Security.Cryptography;
using System.Text.Json;
using GalA11yForge.Core.Abstractions;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Transactions;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Adapters.KiriKiriZ.Deploy;

/// <summary>
/// KiriKiri Z 独立插件部署器（严格接入 <see cref="InstallTransaction"/> WAL 事务）：
/// - 首批只允许在既有 <c>plugin/</c> 下新增 <c>plugin/GalA11y_KiriKiriZ.tpm</c>；
/// - 绝不替换或修改任何游戏原件，绝不把 Prism / NVDA / ZDSR DLL 或账本写入游戏目录；
/// - 回滚只认本次事务账本，校验文件哈希（用户改过插件时停止自动删除并列出冲突），完整保留用户存档与无关文件。
/// </summary>
public sealed class KiriKiriZDeployer : IDeployer
{
    private readonly ForgeWorkspace _workspace;
    private readonly Action<string>? _afterWriteHook;
    private readonly IInstallTransactionJournal? _journalOverride;

    public KiriKiriZDeployer(
        ForgeWorkspace workspace,
        Action<string>? afterWriteHook = null,
        IInstallTransactionJournal? journalOverride = null)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _afterWriteHook = afterWriteHook;
        _journalOverride = journalOverride;
    }

    public Task<ForgeResult<DeployResult>> DeployAsync(
        GameContext context,
        BuildResult build,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(build);
        cancellationToken.ThrowIfCancellationRequested();

        var gameDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.GameDirectory));
        if (!Directory.Exists(gameDir))
        {
            return Task.FromResult(ForgeResult<DeployResult>.Failure(
                ForgeErrorCodes.ArgumentInvalid, $"游戏目录不存在：{gameDir}"));
        }

        var sourceArtifact = build.Artifacts.FirstOrDefault(File.Exists);
        if (string.IsNullOrWhiteSpace(sourceArtifact))
        {
            return Task.FromResult(ForgeResult<DeployResult>.Failure(
                ForgeErrorCodes.ArtifactInvalid,
                "构建结果中找不到可部署的 .tpm 文件。"));
        }

        var relPath = build.Metadata.TryGetValue("relativePath", out var metaRel) && !string.IsNullOrWhiteSpace(metaRel)
            ? metaRel.Replace('\\', '/')
            : KiriKiriZConstants.PluginRelativePath;

        if (!KiriKiriZConstants.IsAllowedPluginRelativePath(relPath))
        {
            return Task.FromResult(ForgeResult<DeployResult>.Failure(
                ForgeErrorCodes.PathUnsafe,
                $"越界或非法目标路径：{relPath}（仅允许新增 {KiriKiriZConstants.PluginRelativePath} 或 {KiriKiriZConstants.RootPluginRelativePath}）。"));
        }

        // R01 写入前检查：若目标在 plugin/ 下则既有 plugin/ 必须存在；不得存在同名文件、不得写入越界路径
        if (relPath.StartsWith(KiriKiriZConstants.PluginDirectoryName + "/", StringComparison.OrdinalIgnoreCase))
        {
            var pluginDir = Path.Combine(gameDir, KiriKiriZConstants.PluginDirectoryName);
            if (!Directory.Exists(pluginDir))
            {
                return Task.FromResult(ForgeResult<DeployResult>.Failure(
                    ForgeErrorCodes.GameWriteDenied,
                    "目标目录缺少既有 plugin/ 目录，拒绝写入。"));
            }
        }

        var targetPath = Path.Combine(gameDir, relPath.Replace('/', Path.DirectorySeparatorChar));
        if (!PathSafety.IsUnder(gameDir, targetPath))
        {
            return Task.FromResult(ForgeResult<DeployResult>.Failure(
                ForgeErrorCodes.PathUnsafe, $"目标路径越出游戏目录：{targetPath}"));
        }

        if (File.Exists(targetPath))
        {
            return Task.FromResult(ForgeResult<DeployResult>.Failure(
                ForgeErrorCodes.RollbackConflict,
                $"目标路径已存在同名文件 {relPath}（首批只允许新增，绝不覆盖原文件或重复叠加安装）。"));
        }

        var slug = context.Slug ?? PathSafety.SlugFromGameDirectory(gameDir);
        var deploymentId = $"kkz-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}";
        var manifestDir = Path.Combine(_workspace.RootPath, "games", slug, "05-deploy");
        var manifestPath = Path.Combine(manifestDir, "deploy.json");
        var backupRoot = Path.Combine(_workspace.RootPath, "backup", slug, deploymentId);

        var entry = new InstallTransactionEntry
        {
            RelativePath = relPath,
            Action = DeployFileAction.Add,
            ExistedBefore = false,
            Sha256After = KiriKiriZAdapter.ComputeSha256(sourceArtifact),
        };

        var txnResult = InstallTransaction.Begin(
            _workspace,
            gameDir,
            KiriKiriZConstants.EngineId,
            deploymentId,
            manifestPath,
            [entry],
            journal: _journalOverride);

        if (!txnResult.Ok || txnResult.Value is null)
        {
            return Task.FromResult(ForgeResult<DeployResult>.Failure(
                txnResult.Error ?? ForgeError.Create(ForgeErrorCodes.TransactionOpen, "无法开启安装事务。")));
        }

        using var txn = txnResult.Value;
        try
        {
            txn.BeforeWrite(relPath);
            File.Copy(sourceArtifact, targetPath, overwrite: false);
            var actualSha = KiriKiriZAdapter.ComputeSha256(targetPath);
            txn.AfterWrite(relPath, actualSha);

            // 测试可在此注入进程中断（R02：首个文件写入后、账本提交前中断）
            _afterWriteHook?.Invoke(relPath);

            Directory.CreateDirectory(manifestDir);
            Directory.CreateDirectory(backupRoot);

            var manifest = new DeployManifest
            {
                SchemaVersion = 1,
                DeploymentId = deploymentId,
                GamePath = gameDir,
                BackupRoot = backupRoot,
                CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
                RollbackHint = $"forge verify --rollback --game \"{gameDir}\"",
                Files =
                [
                    new DeployFileEntry
                    {
                        RelativePath = relPath,
                        Action = DeployFileAction.Add,
                        ExistedBefore = false,
                        Sha256After = actualSha,
                    },
                ],
            };

            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, ForgeJson.Options));
            txn.MarkManifestSaved(manifestPath, KiriKiriZAdapter.ComputeSha256(manifestPath));
            txn.Commit();

            return Task.FromResult(ForgeResult<DeployResult>.Success(new DeployResult
            {
                Manifest = manifest,
                BackupDirectory = backupRoot,
            }));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ForgeResult<DeployResult>.Failure(ForgeError.Create(
                ForgeErrorCodes.Io,
                $"KiriKiri Z 部署中断或写入失败：{ex.Message}",
                "事务已保留在工作区；请运行恢复/回滚以还原目录。")));
        }
    }

    public Task<ForgeResult<DeployRollbackResult>> RollbackAsync(
        GameContext context,
        DeployManifest manifest,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(manifest);
        cancellationToken.ThrowIfCancellationRequested();

        var gameDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.GameDirectory));
        if (string.IsNullOrWhiteSpace(manifest.GamePath))
        {
            return Task.FromResult(ForgeResult<DeployRollbackResult>.Failure(
                ForgeErrorCodes.ArtifactInvalid, "账本缺少目标游戏路径，拒绝自动清理。"));
        }

        var manifestGame = Path.TrimEndingDirectorySeparator(Path.GetFullPath(manifest.GamePath));
        if (!string.Equals(gameDir, manifestGame, StringComparison.OrdinalIgnoreCase))
        {
            // R05：账本指向其他副本时严禁操作当前目录
            return Task.FromResult(ForgeResult<DeployRollbackResult>.Failure(
                ForgeErrorCodes.RollbackConflict,
                $"账本指向其他副本（{manifestGame}），与当前目录（{gameDir}）不匹配；已停止自动处理以防误删。"));
        }

        var deleted = new List<string>();
        var restored = new List<string>();

        for (var i = manifest.Files.Count - 1; i >= 0; i--)
        {
            var entry = manifest.Files[i];
            var targetPath = Path.Combine(gameDir, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!PathSafety.IsUnder(gameDir, targetPath))
            {
                return Task.FromResult(ForgeResult<DeployRollbackResult>.Failure(
                    ForgeErrorCodes.PathUnsafe, $"账本包含越界路径：{entry.RelativePath}"));
            }

            if (entry.Action == DeployFileAction.Add && !entry.ExistedBefore)
            {
                if (!File.Exists(targetPath))
                {
                    continue; // R03：重复回滚幂等，不报错
                }

                // R04：若用户修改了本次安装的插件，哈希不一致时停止自动删除，交人工复核
                if (!string.IsNullOrWhiteSpace(entry.Sha256After))
                {
                    var currentSha = KiriKiriZAdapter.ComputeSha256(targetPath);
                    if (!string.Equals(currentSha, entry.Sha256After, StringComparison.OrdinalIgnoreCase))
                    {
                        return Task.FromResult(ForgeResult<DeployRollbackResult>.Failure(ForgeError.Create(
                            ForgeErrorCodes.RollbackConflict,
                            $"文件 {entry.RelativePath} 的哈希与安装账本不一致（可能已被用户修改），已停止自动删除。",
                            "请人工确认该文件后手动处理。")));
                    }
                }

                File.Delete(targetPath);
                deleted.Add(entry.RelativePath);
            }
        }

        return Task.FromResult(ForgeResult<DeployRollbackResult>.Success(new DeployRollbackResult
        {
            DeletedFiles = deleted,
            RestoredFiles = restored,
            AlreadyClean = deleted.Count == 0 && restored.Count == 0,
        }));
    }

    /// <summary>从账本文件加载并执行回滚（R05：账本损坏时如实报错，不猜测文件归属）。</summary>
    public Task<ForgeResult<DeployRollbackResult>> RollbackFromManifestFileAsync(
        GameContext context,
        string manifestPath,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(manifestPath))
        {
            return Task.FromResult(ForgeResult<DeployRollbackResult>.Failure(
                ForgeErrorCodes.ArtifactMissing, $"找不到安装账本：{manifestPath}"));
        }

        DeployManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<DeployManifest>(File.ReadAllText(manifestPath), ForgeJson.Options);
        }
        catch (JsonException ex)
        {
            return Task.FromResult(ForgeResult<DeployRollbackResult>.Failure(
                ForgeErrorCodes.ArtifactInvalid, $"安装账本 JSON 已损坏：{ex.Message}（不猜测文件归属，保留现场）。"));
        }

        if (manifest is null || string.IsNullOrWhiteSpace(manifest.DeploymentId) || manifest.Files is null)
        {
            return Task.FromResult(ForgeResult<DeployRollbackResult>.Failure(
                ForgeErrorCodes.ArtifactInvalid, "安装账本结构不完整，拒绝自动清理。"));
        }

        return RollbackAsync(context, manifest, cancellationToken);
    }
}

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GalA11yForge.Core;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Transactions;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Build;

/// <summary>HTML5/Electron/NW.js 引擎（GameCreator / WebGAL 等）的通用部署规范。</summary>
public sealed class HtmlScriptDeploySpec
{
    public required string Family { get; init; }

    public required string PluginName { get; init; }

    /// <summary>生成目录与目标目录中 JS 相对路径，例如 <c>gala11y/GalA11y_GameCreator.js</c>。</summary>
    public required string PluginRelativePath { get; init; }

    public string IndexHtmlRelativePath { get; init; } = "index.html";

    public string BackupRelativePath { get; init; } = "index.html.gala11y.bak";

    public string ManifestKind => $"gala11y.{Family}-deploy/1";

    public string InjectedLine => $"<script src=\"./{PluginRelativePath}\"></script>";

    public static HtmlScriptDeploySpec GameCreator { get; } = new()
    {
        Family = "gamecreator",
        PluginName = "GalA11y_GameCreator",
        PluginRelativePath = "gala11y/GalA11y_GameCreator.js",
    };

    public static HtmlScriptDeploySpec WebGal { get; } = new()
    {
        Family = "webgal",
        PluginName = "GalA11y_WebGAL",
        PluginRelativePath = "gala11y/GalA11y_WebGAL.js",
    };
}

public sealed class HtmlScriptManifest
{
    public int SchemaVersion { get; set; } = 1;

    public string Kind { get; set; } = string.Empty;

    public string DeploymentId { get; set; } = string.Empty;

    public string Family { get; set; } = string.Empty;

    public string GamePath { get; set; } = string.Empty;

    public string WorkspacePath { get; set; } = string.Empty;

    public string CreatedAt { get; set; } = string.Empty;

    public string PluginName { get; set; } = string.Empty;

    public string PluginVersion { get; set; } = string.Empty;

    public string PluginRelativePath { get; set; } = string.Empty;

    public string PluginSha256 { get; set; } = string.Empty;

    public string IndexHtmlRelativePath { get; set; } = "index.html";

    public string IndexHtmlShaBefore { get; set; } = string.Empty;

    public string IndexHtmlShaAfter { get; set; } = string.Empty;

    public string InjectedLine { get; set; } = string.Empty;

    public string BackupRelativePath { get; set; } = "index.html.gala11y.bak";

    public string BackupSha256 { get; set; } = string.Empty;

    public bool RolledBack { get; set; }

    public string? RolledBackAt { get; set; }
}

public sealed class HtmlScriptDeploymentOutcome
{
    public HtmlScriptManifest Manifest { get; set; } = new();

    public string ManifestPath { get; set; } = string.Empty;

    public string IndexHtmlPath { get; set; } = string.Empty;

    public string BackupPath { get; set; } = string.Empty;

    public string PluginPath { get; set; } = string.Empty;

    public bool AlreadyInstalled { get; set; }

    public bool DryRun { get; set; }

    public List<string> Warnings { get; set; } = new();
}

/// <summary>
/// 面向 HTML5 / Electron / NW.js 引擎（GameCreator、WebGAL）的 WAL 事务部署与回滚器：
/// 复制 JS 载荷、备份 index.html、在 &lt;/body&gt;（或文件尾）前注入 script 标签、写 .gala11y/install-manifest.json；
/// 回滚按账本恢复 index.html（字节级 SHA256 还原）并清理新增文件与空目录。
/// </summary>
public static class HtmlScriptDeployer
{
    public const string ManifestDirectoryName = ".gala11y";
    public const string ManifestFileName = "install-manifest.json";

    public static string GetManifestPath(string gameDirectory)
        => Path.Combine(gameDirectory, ManifestDirectoryName, ManifestFileName);

    public static ForgeResult<HtmlScriptDeploymentOutcome> Deploy(
        HtmlScriptDeploySpec spec,
        string gameDirectory,
        string generatedDirectory,
        ForgeWorkspace? workspace,
        bool force = false,
        bool dryRun = false)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return ForgeResult<HtmlScriptDeploymentOutcome>.Failure(
                ForgeErrorCodes.ArgumentInvalid,
                $"游戏目录不存在：{gameDirectory}",
                "检查 --game 参数。");
        }

        var indexPath = Path.Combine(gameDirectory, spec.IndexHtmlRelativePath);
        if (!File.Exists(indexPath))
        {
            return ForgeResult<HtmlScriptDeploymentOutcome>.Failure(
                ForgeErrorCodes.ArtifactMissing,
                $"游戏目录缺少 {spec.IndexHtmlRelativePath}，无法注入 {spec.Family} 无障碍脚本。",
                "确认 --game 指向包含 index.html 的游戏根目录。");
        }

        var sourcePlugin = Path.Combine(generatedDirectory, spec.PluginRelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(sourcePlugin))
        {
            var flat = Path.Combine(generatedDirectory, Path.GetFileName(spec.PluginRelativePath));
            if (File.Exists(flat))
            {
                sourcePlugin = flat;
            }
            else
            {
                return ForgeResult<HtmlScriptDeploymentOutcome>.Failure(
                    ForgeErrorCodes.ArtifactMissing,
                    $"生成目录缺少脚本文件：{spec.PluginRelativePath}",
                    "先运行 forge generate 重新生成补丁。");
            }
        }

        var manifestPath = GetManifestPath(gameDirectory);
        var backupPath = Path.Combine(gameDirectory, spec.BackupRelativePath);
        var targetPluginPath = Path.Combine(gameDirectory, spec.PluginRelativePath.Replace('/', Path.DirectorySeparatorChar));

        // 幂等检查：若已由本工具安装且未强制重装
        if (File.Exists(manifestPath) && !force)
        {
            try
            {
                var existing = ForgeJson.Deserialize<HtmlScriptManifest>(File.ReadAllText(manifestPath, Encoding.UTF8));
                if (existing is not null
                    && !existing.RolledBack
                    && string.Equals(existing.Family, spec.Family, StringComparison.OrdinalIgnoreCase)
                    && File.Exists(targetPluginPath))
                {
                    return ForgeResult<HtmlScriptDeploymentOutcome>.Success(new HtmlScriptDeploymentOutcome
                    {
                        Manifest = existing,
                        ManifestPath = manifestPath,
                        IndexHtmlPath = indexPath,
                        BackupPath = backupPath,
                        PluginPath = targetPluginPath,
                        AlreadyInstalled = true,
                        DryRun = dryRun,
                    });
                }
            }
            catch
            {
                // 损坏账本继续走覆盖/重装
            }
        }

        var indexBytesBefore = File.ReadAllBytes(indexPath);
        var indexTextBefore = Encoding.UTF8.GetString(indexBytesBefore);
        var indexShaBefore = ComputeSha256(indexBytesBefore);

        string indexTextAfter;
        if (indexTextBefore.Contains(spec.InjectedLine, StringComparison.OrdinalIgnoreCase))
        {
            indexTextAfter = indexTextBefore;
        }
        else
        {
            var bodyClose = indexTextBefore.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
            if (bodyClose >= 0)
            {
                indexTextAfter = indexTextBefore.Insert(bodyClose, "    " + spec.InjectedLine + Environment.NewLine);
            }
            else
            {
                indexTextAfter = indexTextBefore + Environment.NewLine + spec.InjectedLine + Environment.NewLine;
            }
        }

        var indexBytesAfter = Encoding.UTF8.GetBytes(indexTextAfter);
        var pluginBytes = File.ReadAllBytes(sourcePlugin);
        var deploymentId = "dep-" + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
            + "-" + Guid.NewGuid().ToString("N")[..8];

        var manifest = new HtmlScriptManifest
        {
            Kind = spec.ManifestKind,
            DeploymentId = deploymentId,
            Family = spec.Family,
            GamePath = Path.GetFullPath(gameDirectory),
            WorkspacePath = workspace?.RootPath ?? string.Empty,
            CreatedAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            PluginName = spec.PluginName,
            PluginVersion = ForgeInfo.Version,
            PluginRelativePath = spec.PluginRelativePath,
            PluginSha256 = ComputeSha256(pluginBytes),
            IndexHtmlRelativePath = spec.IndexHtmlRelativePath,
            IndexHtmlShaBefore = indexShaBefore,
            IndexHtmlShaAfter = ComputeSha256(indexBytesAfter),
            InjectedLine = spec.InjectedLine,
            BackupRelativePath = spec.BackupRelativePath,
            BackupSha256 = indexShaBefore,
        };

        if (dryRun)
        {
            return ForgeResult<HtmlScriptDeploymentOutcome>.Success(new HtmlScriptDeploymentOutcome
            {
                Manifest = manifest,
                ManifestPath = manifestPath,
                IndexHtmlPath = indexPath,
                BackupPath = backupPath,
                PluginPath = targetPluginPath,
                DryRun = true,
            });
        }

        InstallTransaction? transaction = null;
        if (workspace is not null)
        {
            var txnResult = InstallTransactionBridge.Begin(
                workspace,
                gameDirectory,
                spec.Family,
                deploymentId,
                manifestPath,
                new[]
                {
                    new InstallTransactionEntry
                    {
                        RelativePath = spec.IndexHtmlRelativePath,
                        Action = DeployFileAction.Replace,
                        ExistedBefore = true,
                        Sha256Before = indexShaBefore,
                        Sha256After = manifest.IndexHtmlShaAfter,
                        SizeBefore = indexBytesBefore.LongLength,
                        SizeAfter = indexBytesAfter.LongLength,
                    },
                    new InstallTransactionEntry
                    {
                        RelativePath = spec.PluginRelativePath,
                        Action = DeployFileAction.Add,
                        ExistedBefore = false,
                        Sha256After = manifest.PluginSha256,
                        SizeAfter = pluginBytes.LongLength,
                    },
                },
                null);
            if (!txnResult.Ok || txnResult.Value is null)
            {
                return ForgeResult<HtmlScriptDeploymentOutcome>.Failure(txnResult.Error!);
            }

            transaction = txnResult.Value;
        }

        var backupCreated = false;
        var indexWritten = false;
        var pluginWritten = false;
        try
        {
            // 1) 写备份 index.html.gala11y.bak（若不存在）
            if (!File.Exists(backupPath))
            {
                File.WriteAllBytes(backupPath, indexBytesBefore);
                backupCreated = true;
            }

            // 2) 写 JS 载荷
            var pluginDir = Path.GetDirectoryName(targetPluginPath);
            if (!string.IsNullOrEmpty(pluginDir))
            {
                Directory.CreateDirectory(pluginDir);
            }

            File.WriteAllBytes(targetPluginPath, pluginBytes);
            pluginWritten = true;

            // 3) 更新 index.html
            File.WriteAllBytes(indexPath, indexBytesAfter);
            indexWritten = true;

            // 4) 写安装账本
            var manifestDir = Path.GetDirectoryName(manifestPath);
            if (!string.IsNullOrEmpty(manifestDir))
            {
                Directory.CreateDirectory(manifestDir);
            }

            var manifestJson = Encoding.UTF8.GetBytes(ForgeJson.Serialize(manifest));
            File.WriteAllBytes(manifestPath, manifestJson);

            if (transaction is not null)
            {
                transaction.Commit();
                transaction.Dispose();
                transaction = null;
            }
        }
        catch (Exception ex)
        {
            var restoredCleanly = true;
            try
            {
                if (indexWritten && File.Exists(backupPath))
                {
                    File.Copy(backupPath, indexPath, overwrite: true);
                }

                if (pluginWritten && File.Exists(targetPluginPath))
                {
                    File.Delete(targetPluginPath);
                }

                if (backupCreated && File.Exists(backupPath))
                {
                    File.Delete(backupPath);
                }
            }
            catch
            {
                restoredCleanly = false;
            }

            if (transaction is not null)
            {
                InstallTransactionBridge.MarkAfterRollback(transaction, restoredCleanly, ex.Message);
                transaction.Dispose();
            }

            return ForgeResult<HtmlScriptDeploymentOutcome>.Failure(
                ForgeErrorCodes.Io,
                $"{spec.Family} 安装失败（已尝试事务回滚）：{ex.Message}",
                "检查游戏是否正在运行或目录是否只读。");
        }

        return ForgeResult<HtmlScriptDeploymentOutcome>.Success(new HtmlScriptDeploymentOutcome
        {
            Manifest = manifest,
            ManifestPath = manifestPath,
            IndexHtmlPath = indexPath,
            BackupPath = backupPath,
            PluginPath = targetPluginPath,
        });
    }

    public static ForgeResult<HtmlScriptDeploymentOutcome> Rollback(
        HtmlScriptDeploySpec spec,
        string gameDirectory)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var manifestPath = GetManifestPath(gameDirectory);
        if (!File.Exists(manifestPath))
        {
            return ForgeResult<HtmlScriptDeploymentOutcome>.Failure(
                ForgeErrorCodes.ArtifactMissing,
                $"未找到 {spec.Family} 安装账本：{manifestPath}",
                "该目录可能尚未安装或已被回滚。");
        }

        var manifest = ForgeJson.Deserialize<HtmlScriptManifest>(File.ReadAllText(manifestPath, Encoding.UTF8));
        if (manifest is null)
        {
            return ForgeResult<HtmlScriptDeploymentOutcome>.Failure(
                ForgeErrorCodes.ArtifactInvalid,
                "安装账本损坏，无法自动回滚。",
                $"可手动将 {spec.BackupRelativePath} 覆盖回 {spec.IndexHtmlRelativePath}。");
        }

        var indexPath = Path.Combine(gameDirectory, manifest.IndexHtmlRelativePath);
        var backupPath = Path.Combine(gameDirectory, manifest.BackupRelativePath);
        var pluginPath = Path.Combine(gameDirectory, manifest.PluginRelativePath.Replace('/', Path.DirectorySeparatorChar));

        if (File.Exists(backupPath))
        {
            File.Copy(backupPath, indexPath, overwrite: true);
            File.Delete(backupPath);
        }

        if (File.Exists(pluginPath))
        {
            File.Delete(pluginPath);
            TryDeleteEmptyDir(Path.GetDirectoryName(pluginPath));
        }

        if (File.Exists(manifestPath))
        {
            File.Delete(manifestPath);
            TryDeleteEmptyDir(Path.GetDirectoryName(manifestPath));
        }

        manifest.RolledBack = true;
        manifest.RolledBackAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        return ForgeResult<HtmlScriptDeploymentOutcome>.Success(new HtmlScriptDeploymentOutcome
        {
            Manifest = manifest,
            ManifestPath = manifestPath,
            IndexHtmlPath = indexPath,
            BackupPath = backupPath,
            PluginPath = pluginPath,
        });
    }

    private static void TryDeleteEmptyDir(string? dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            return;
        }

        try
        {
            if (!Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir);
            }
        }
        catch
        {
            // 忽略非空目录
        }
    }

    private static string ComputeSha256(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}

using System.Globalization;
using System.Text;
using System.Text.Json;
using GalA11yForge.Core;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Transactions;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Build;

/// <summary>RPG Maker 部署参数。</summary>
public sealed class RpgMakerDeployOptions
{
    /// <summary>目标已安装或账本已存在时是否允许重新部署（会保留最初备份基线）。</summary>
    public bool Force { get; set; }

    /// <summary>部署 ID；缺省按时间生成。</summary>
    public string? DeploymentId { get; set; }

    /// <summary>写入账本的插件版本；缺省用 ForgeInfo.Version。</summary>
    public string? PluginVersion { get; set; }

    /// <summary>可选：每写成功一个文件时回调（测试注入崩溃；正常流程为 null）。</summary>
    public IDeploymentObserver? Observer { get; set; }
}

/// <summary>写入 plugins.js 的注册项。</summary>
public sealed class RpgMakerRegistration
{
    public string Name { get; set; } = RpgMakerDeployer.PluginName;

    public bool Status { get; set; } = true;

    public string Description { get; set; } = RpgMakerDeployer.RegistrationDescription;
}

/// <summary>账本里的单个文件条目。</summary>
public sealed class RpgMakerManifestFile
{
    public string RelativePath { get; set; } = string.Empty;

    public DeployFileAction Action { get; set; } = DeployFileAction.Add;

    public bool ExistedBefore { get; set; }

    public string? BackupPath { get; set; }

    public string? Sha256Before { get; set; }

    public string? Sha256After { get; set; }

    public long? SizeBefore { get; set; }

    public long? SizeAfter { get; set; }
}

/// <summary>
/// RPG Maker MV/MZ 部署账本：记录插件相对路径、plugins.js 注册项、每个文件的
/// SHA-256 与备份相对路径，供 <c>verify --rollback</c> 逆序回滚。
/// </summary>
public sealed class RpgMakerManifest
{
    public const string CurrentKind = "gala11y.rpgmaker.js-plugin/1";

    public int SchemaVersion { get; set; } = 1;

    public string Kind { get; set; } = CurrentKind;

    public string DeploymentId { get; set; } = string.Empty;

    public string Family { get; set; } = string.Empty;

    public string GamePath { get; set; } = string.Empty;

    public string GameFingerprint { get; set; } = string.Empty;

    public string CreatedAt { get; set; } = string.Empty;

    public string PluginName { get; set; } = RpgMakerDeployer.PluginName;

    public string? PluginVersion { get; set; }

    public string PluginsRelativePath { get; set; } = string.Empty;

    public string PluginRelativePath { get; set; } = string.Empty;

    public RpgMakerRegistration Registration { get; set; } = new();

    public List<RpgMakerManifestFile> Files { get; set; } = new();

    public bool RolledBack { get; set; }

    public string? RolledBackAt { get; set; }

    public string? RollbackHint { get; set; }
}

/// <summary>RPG Maker 部署结果。</summary>
public sealed class RpgMakerDeploymentOutcome
{
    public RpgMakerManifest Manifest { get; set; } = new();

    public string ManifestPath { get; set; } = string.Empty;

    public string? BackupPath { get; set; }

    public string PluginsPath { get; set; } = string.Empty;

    public string PluginPath { get; set; } = string.Empty;

    public bool AlreadyInstalled { get; set; }

    public List<string> Warnings { get; set; } = new();

    public string ToJson() => ForgeJson.Serialize(this);
}

/// <summary>
/// 把 GalA11y_RPGMaker.js 安装进 RPG Maker MV/MZ 游戏目录：
/// 校验路径 → 备份 plugins.js → 复制插件 → 解析并追加 <c>$plugins</c> 注册项 → 写
/// <c>.gala11y/install-manifest.json</c>；回滚按账本逆序删除注册项、恢复插件与 plugins.js。
/// 只触碰 <c>js/plugins.js</c> 与 <c>js/plugins/GalA11y_RPGMaker.js</c>，不碰 data/audio/img 存档与用户其他插件。
/// </summary>
public sealed class RpgMakerDeployer
{
    public const string PluginName = "GalA11y_RPGMaker";
    public const string RegistrationDescription = "GalA11y Demo";
    public const string ManifestDirectoryName = ".gala11y";
    public const string ManifestFileName = "install-manifest.json";
    public const string BackupSuffix = ".gala11y.bak";

    public static string DefaultManifestPath(string gameDirectory)
        => Path.Combine(gameDirectory, ManifestDirectoryName, ManifestFileName);

    /// <summary>宽松识别 RPG Maker MV/MZ 家族名。</summary>
    public static bool TryNormalizeFamily(string? family, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(family))
        {
            return false;
        }

        switch (family.Trim().ToLowerInvariant())
        {
            case "rpgmaker_mv":
            case "rpgmaker-mv":
            case "mv":
                normalized = "rpgmaker_mv";
                return true;
            case "rpgmaker_mz":
            case "rpgmaker-mz":
            case "mz":
                normalized = "rpgmaker_mz";
                return true;
            default:
                return false;
        }
    }

    /// <summary>安装插件并写账本；同一安装重复调用为空操作（AlreadyInstalled=true）。</summary>
    public ForgeResult<RpgMakerDeploymentOutcome> Deploy(
        GameContext context,
        string family,
        string pluginSourcePath,
        RpgMakerDeployOptions? options = null)
    {
        options ??= new RpgMakerDeployOptions();
        var warnings = new List<string>();

        if (context is null)
        {
            return Failure<RpgMakerDeploymentOutcome>(ForgeErrorCodes.ArgumentInvalid, "缺少游戏上下文。");
        }

        if (!TryNormalizeFamily(family, out var normalizedFamily))
        {
            return Failure<RpgMakerDeploymentOutcome>(
                ForgeErrorCodes.ArgumentInvalid,
                $"不支持的 RPG Maker 家族：{family}。",
                "支持 rpgmaker_mv / rpgmaker_mz（也接受 mv / mz 简写）。");
        }

        if (string.IsNullOrWhiteSpace(pluginSourcePath))
        {
            return Failure<RpgMakerDeploymentOutcome>(ForgeErrorCodes.ArgumentInvalid, "缺少插件源文件路径。");
        }

        string sourceFull;
        try
        {
            sourceFull = Path.GetFullPath(pluginSourcePath);
        }
        catch (Exception ex) when (IsPathException(ex))
        {
            return Failure<RpgMakerDeploymentOutcome>(ForgeErrorCodes.ArgumentInvalid, $"插件源路径无效：{ex.Message}");
        }

        if (!File.Exists(sourceFull))
        {
            return Failure<RpgMakerDeploymentOutcome>(
                ForgeErrorCodes.ArtifactMissing,
                $"找不到插件源文件：{sourceFull}",
                "确认构建已生成 GalA11y_RPGMaker.js，或用 --plugin 指定路径。");
        }

        string gameDirectory;
        try
        {
            gameDirectory = EnsureGameDirectory(context.GameDirectory);
        }
        catch (ForgePathException ex)
        {
            return ForgeResult<RpgMakerDeploymentOutcome>.Failure(ex.Error);
        }

        var layout = RpgMakerLayout.For(normalizedFamily);
        if (!TryResolve(gameDirectory, layout.PluginsRelativePath, out var pluginsFull, out var pathError))
        {
            return Failure<RpgMakerDeploymentOutcome>(pathError!);
        }

        if (!TryResolve(gameDirectory, layout.PluginRelativePath, out var pluginFull, out pathError))
        {
            return Failure<RpgMakerDeploymentOutcome>(pathError!);
        }

        if (!TryResolve(gameDirectory, layout.ManifestRelativePath, out var manifestFull, out pathError))
        {
            return Failure<RpgMakerDeploymentOutcome>(pathError!);
        }

        if (!File.Exists(pluginsFull))
        {
            return Failure<RpgMakerDeploymentOutcome>(
                ForgeErrorCodes.ArtifactMissing,
                $"未找到 {layout.PluginsRelativePath}；这可能不是 RPG Maker {normalizedFamily} 游戏目录。",
                "用 --game 指向包含 www（MV）或 js（MZ）目录的游戏根目录。");
        }

        var pluginDirectory = Path.GetDirectoryName(pluginFull)!;
        if (!Directory.Exists(pluginDirectory))
        {
            return Failure<RpgMakerDeploymentOutcome>(
                ForgeErrorCodes.ArtifactMissing,
                $"插件目录不存在：{layout.PluginRelativePath} 的父目录。",
                "确认游戏完整安装，且 js/plugins（MV 为 www/js/plugins）目录未被删除。");
        }

        byte[] sourceBytes;
        try
        {
            sourceBytes = File.ReadAllBytes(sourceFull);
        }
        catch (Exception ex) when (IsIo(ex))
        {
            return Failure<RpgMakerDeploymentOutcome>(ForgeErrorCodes.Io, $"读取插件源文件失败：{ex.Message}");
        }

        if (sourceBytes.Length == 0)
        {
            return Failure<RpgMakerDeploymentOutcome>(ForgeErrorCodes.ArtifactInvalid, "插件源文件为空，拒绝部署。");
        }

        var sourceHash = FileHashes.Sha256Bytes(sourceBytes);

        byte[] pluginsBytes;
        try
        {
            pluginsBytes = File.ReadAllBytes(pluginsFull);
        }
        catch (Exception ex) when (IsIo(ex))
        {
            return Failure<RpgMakerDeploymentOutcome>(ForgeErrorCodes.Io, $"读取 {layout.PluginsRelativePath} 失败：{ex.Message}");
        }

        var pluginsHadBom = HasUtf8Bom(pluginsBytes);
        string pluginsText;
        try
        {
            pluginsText = DecodeUtf8(pluginsBytes, pluginsHadBom);
        }
        catch (DecoderFallbackException ex)
        {
            return Failure<RpgMakerDeploymentOutcome>(
                ForgeErrorCodes.ArtifactInvalid,
                $"{layout.PluginsRelativePath} 不是有效的 UTF-8 文本：{ex.Message}",
                "确认文件未被第三方工具改写；可先用备份恢复后重试。");
        }

        var originalPluginsHash = FileHashes.Sha256Bytes(pluginsBytes);
        var originalPluginsSize = pluginsBytes.LongLength;

        if (!TryParsePlugins(pluginsText, out var parsedPlugins, out var parseError))
        {
            return Failure<RpgMakerDeploymentOutcome>(
                ForgeErrorCodes.ArtifactInvalid,
                $"无法解析 {layout.PluginsRelativePath} 的 $plugins 数组：{parseError}",
                $"该文件可能被编辑器或其他插件改坏了；未写入任何文件。先还原备份（{layout.PluginsRelativePath}{BackupSuffix}）或手改修好后再 install；也可以运行 forge diagnose 生成修复简报。");
        }

        var registrationPresent = parsedPlugins.Contains(PluginName);

        RpgMakerManifest? previous = null;        if (File.Exists(manifestFull))
        {
            var loadResult = LoadManifest(manifestFull);
            if (!loadResult.Ok)
            {
                return ForgeResult<RpgMakerDeploymentOutcome>.Failure(loadResult.Error!);
            }

            previous = loadResult.Value!;
            if (!string.Equals(previous.Family, normalizedFamily, StringComparison.OrdinalIgnoreCase))
            {
                return Failure<RpgMakerDeploymentOutcome>(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"已有账本属于 {previous.Family}，与本次 {normalizedFamily} 不符。",
                    "同一游戏不要混用 MV/MZ 账本；先回滚旧账本后再安装。");
            }

            if (!PathGuard.SamePath(previous.GamePath, gameDirectory))
            {
                return Failure<RpgMakerDeploymentOutcome>(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"已有账本记录的游戏目录是 {previous.GamePath}，与本次 {gameDirectory} 不符。",
                    "移走 .gala11y/install-manifest.json，或在其记录的游戏上回滚后重试。");
            }
        }

        var pluginExists = File.Exists(pluginFull);
        var pluginContentSame = pluginExists && FileHashes.MatchesFile(pluginFull, sourceHash);
        var needsPluginsChange = !registrationPresent;
        var needsPluginChange = !pluginContentSame;
        var needsWrite = needsPluginsChange || needsPluginChange;

        var prevPluginsEntry = FindEntry(previous, layout.PluginsRelativePath);
        var prevPluginEntry = FindEntry(previous, layout.PluginRelativePath);

        if (previous is null && registrationPresent)
        {
            return Failure<RpgMakerDeploymentOutcome>(
                ForgeErrorCodes.ArtifactInvalid,
                $"{layout.PluginsRelativePath} 已包含 {PluginName} 注册项，但缺少 {layout.ManifestRelativePath} 账本，无法确定安装前基线。",
                "若确认是残留安装：先恢复 plugins.js 备份，或手动移除注册项与插件文件后重试。");
        }

        if (!needsWrite)
        {
            if (previous is null)
            {
                return Failure<RpgMakerDeploymentOutcome>(
                    ForgeErrorCodes.Internal,
                    "内部状态异常：未找到账本，但也没有可写内容。");
            }

            // 已安装且无需写入时也检查回滚基线：备份被改过要提示，否则用户会以为还能正常回滚。
            var alreadyPluginsEntry = FindEntry(previous, layout.PluginsRelativePath);
            if (alreadyPluginsEntry is { ExistedBefore: true } &&
                !string.IsNullOrWhiteSpace(alreadyPluginsEntry.BackupPath) &&
                IsHash(alreadyPluginsEntry.Sha256Before))
            {
                if (!TryResolve(gameDirectory, alreadyPluginsEntry.BackupPath!, out var alreadyBackupFull, out _))
                {
                    warnings.Add($"账本记录的备份路径无效：{alreadyPluginsEntry.BackupPath}；回滚基线可能不可用。");
                }
                else if (!File.Exists(alreadyBackupFull))
                {
                    warnings.Add($"账本记录的备份 {alreadyPluginsEntry.BackupPath} 已不存在；回滚将无法精确还原 plugins.js。");
                }
                else if (!FileHashes.MatchesFile(alreadyBackupFull, alreadyPluginsEntry.Sha256Before!))
                {
                    warnings.Add(
                        $"账本记录的备份 {alreadyPluginsEntry.BackupPath} 已被修改（哈希与安装前基线不符）；回滚会保留该备份但可能无法精确还原。加 --force 重新部署可重建基线。");
                }
            }

            return ForgeResult<RpgMakerDeploymentOutcome>.Success(
                BuildOutcome(previous, manifestFull, layout, alreadyInstalled: true, warnings));
        }

        if (previous is not null && !options.Force)
        {
            return Failure<RpgMakerDeploymentOutcome>(
                ForgeErrorCodes.ArtifactInvalid,
                $"该游戏已安装 {PluginName}，但插件源或 {layout.PluginsRelativePath} 与账本不一致。",
                "在命令里加 --force 重新部署（会保留最初备份基线，不影响回滚）。");
        }

        // ---- plugins.js 基线（首次安装前内容；--force 时必须沿用旧账本的最初基线）----
        string pluginsShaBefore;
        string pluginsBackupRelativePath;
        long pluginsSizeBefore;
        if (prevPluginsEntry is not null)
        {
            if (!prevPluginsEntry.ExistedBefore ||
                !IsHash(prevPluginsEntry.Sha256Before) ||
                string.IsNullOrWhiteSpace(prevPluginsEntry.BackupPath))
            {
                return Failure<RpgMakerDeploymentOutcome>(
                    ForgeErrorCodes.ArtifactInvalid,
                    "已有账本的 plugins.js 基线不完整（缺少原始备份或哈希），无法安全重装。",
                    "先回滚旧部署，或移走 .gala11y/install-manifest.json 后从干净 plugins.js 重新安装。");
            }

            pluginsShaBefore = prevPluginsEntry.Sha256Before!;
            pluginsBackupRelativePath = prevPluginsEntry.BackupPath!;
            pluginsSizeBefore = prevPluginsEntry.SizeBefore ?? originalPluginsSize;
        }
        else
        {
            pluginsShaBefore = originalPluginsHash;
            pluginsBackupRelativePath = layout.PluginsRelativePath + BackupSuffix;
            pluginsSizeBefore = originalPluginsSize;
        }

        if (!TryResolve(gameDirectory, pluginsBackupRelativePath, out var pluginsBackupFull, out pathError))
        {
            return Failure<RpgMakerDeploymentOutcome>(pathError!);
        }

        var pluginsBackupResult = EnsurePluginsBackup(
            gameDirectory,
            pluginsFull,
            pluginsBackupFull,
            pluginsBackupRelativePath,
            pluginsShaBefore,
            hasPreviousManifest: previous is not null,
            options.Force,
            warnings);
        if (!pluginsBackupResult.Ok)
        {
            return ForgeResult<RpgMakerDeploymentOutcome>.Failure(pluginsBackupResult.Error!);
        }

        // ---- 插件文件基线 ----
        bool pluginExistedBefore;
        string? pluginShaBefore;
        string? pluginBackupRelativePath;
        if (prevPluginEntry is not null)
        {
            pluginExistedBefore = prevPluginEntry.ExistedBefore;
            pluginShaBefore = prevPluginEntry.Sha256Before;
            pluginBackupRelativePath = prevPluginEntry.BackupPath;
        }
        else
        {
            pluginExistedBefore = pluginExists;
            pluginShaBefore = pluginExists ? FileHashes.Sha256File(pluginFull) : null;
            pluginBackupRelativePath = pluginExists ? layout.PluginRelativePath + BackupSuffix : null;
        }

        string? pluginBackupFull = null;
        long pluginSizeBefore = 0;
        if (pluginExistedBefore)
        {
            if (!IsHash(pluginShaBefore) || string.IsNullOrWhiteSpace(pluginBackupRelativePath))
            {
                return Failure<RpgMakerDeploymentOutcome>(
                    ForgeErrorCodes.ArtifactInvalid,
                    "已有账本的插件文件基线不完整（缺少原始备份或哈希），无法安全重装。",
                    "先回滚旧部署，或移走 .gala11y/install-manifest.json 后重新安装。");
            }

            if (!TryResolve(gameDirectory, pluginBackupRelativePath!, out pluginBackupFull, out pathError))
            {
                return Failure<RpgMakerDeploymentOutcome>(pathError!);
            }

            var pluginBackupResult = EnsureFileBackup(
                gameDirectory,
                pluginFull,
                pluginBackupFull,
                pluginBackupRelativePath!,
                pluginShaBefore!,
                hasPreviousManifest: previous is not null,
                options.Force,
                warnings);
            if (!pluginBackupResult.Ok)
            {
                return ForgeResult<RpgMakerDeploymentOutcome>.Failure(pluginBackupResult.Error!);
            }

            pluginSizeBefore = new FileInfo(pluginBackupFull).Length;
        }

        // 先算“写后哈希”（纯计算，不写盘），随后用 WAL 事务记录计划再开始写。
        string pluginsShaAfter;
        long pluginsSizeAfter;
        byte[]? newPluginsBytes = null;
        if (needsPluginsChange)
        {
            var newPluginsText = InsertRegistration(pluginsText, parsedPlugins);
            newPluginsBytes = EncodeUtf8(newPluginsText, pluginsHadBom);
            pluginsShaAfter = FileHashes.Sha256Bytes(newPluginsBytes);
            pluginsSizeAfter = newPluginsBytes.LongLength;
        }
        else
        {
            pluginsShaAfter = originalPluginsHash;
            pluginsSizeAfter = originalPluginsSize;
        }

        var deploymentId = string.IsNullOrWhiteSpace(options.DeploymentId)
            ? "rpgmaker-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
            : options.DeploymentId!.Trim();

        // 0.2.90 WAL：写游戏目录前先持久化计划与安装前字节；崩溃后不依赖账本也能还原。
        var transactionWorkspace = new ForgeWorkspace(context.WorkspaceRoot, gameDirectory);
        var transactionResult = InstallTransactionBridge.Begin(
            transactionWorkspace,
            gameDirectory,
            normalizedFamily,
            deploymentId,
            manifestFull,
            new[]
            {
                new InstallTransactionEntry
                {
                    RelativePath = layout.PluginsRelativePath,
                    Action = DeployFileAction.Replace,
                    ExistedBefore = true,
                    // 注意：事务恢复的目标是“本次安装前”的字节（--force 重装时就是已安装状态），
                    // 不是账本里最初安装前的基线；基线仍由 manifest 单独保存。
                    Sha256Before = originalPluginsHash,
                    Sha256After = pluginsShaAfter,
                    SizeBefore = originalPluginsSize,
                    SizeAfter = pluginsSizeAfter,
                },
                new InstallTransactionEntry
                {
                    RelativePath = layout.PluginRelativePath,
                    Action = pluginExistedBefore ? DeployFileAction.Replace : DeployFileAction.Add,
                    ExistedBefore = pluginExistedBefore,
                    Sha256Before = pluginExistedBefore ? FileHashes.Sha256File(pluginFull) : null,
                    Sha256After = sourceHash,
                    SizeBefore = pluginExistedBefore ? new FileInfo(pluginFull).Length : 0,
                    SizeAfter = sourceBytes.LongLength,
                },
            },
            null);
        if (!transactionResult.Ok || transactionResult.Value is null)
        {
            return ForgeResult<RpgMakerDeploymentOutcome>.Failure(transactionResult.Error!);
        }

        using var transaction = transactionResult.Value;

        // ---- 写 plugins.js（先解析成功后再改）----
        if (needsPluginsChange)
        {
            transaction.BeforeWrite(layout.PluginsRelativePath);
            try
            {
                WriteAtomic(pluginsFull, newPluginsBytes!);
            }
            catch (Exception ex) when (IsIo(ex))
            {
                InstallTransactionBridge.MarkAfterRollback(transaction, true, $"写入 plugins.js 失败：{ex.Message}");
                return Failure<RpgMakerDeploymentOutcome>(
                    ForgeErrorCodes.Io,
                    $"写入 {layout.PluginsRelativePath} 失败：{ex.Message}",
                    "检查文件是否被游戏或编辑器占用、是否有写权限后重试。");
            }

            transaction.AfterWrite(layout.PluginsRelativePath, pluginsShaAfter);
            options.Observer?.OnFileWritten(layout.PluginsRelativePath, pluginsShaAfter, 1, 2);
        }

        // ---- 写插件文件 ----
        if (needsPluginChange)
        {
            transaction.BeforeWrite(layout.PluginRelativePath);
            var warningsBeforePluginWrite = warnings.Count;
            try
            {
                WriteAtomic(pluginFull, sourceBytes);
            }
            catch (Exception ex) when (IsIo(ex))
            {
                RestoreAfterFailedInstall(
                    pluginsFull,
                    needsPluginsChange ? pluginsBackupFull : null,
                    pluginFull,
                    pluginExistedBefore ? pluginBackupFull : null,
                    pluginExistedBefore,
                    warnings);
                InstallTransactionBridge.MarkAfterRollback(
                    transaction,
                    warnings.Count == warningsBeforePluginWrite,
                    $"写入插件文件失败：{ex.Message}");
                return Failure<RpgMakerDeploymentOutcome>(
                    ForgeErrorCodes.Io,
                    $"写入 {layout.PluginRelativePath} 失败：{ex.Message}",
                    "检查文件占用/权限；本次安装已尽力还原，请确认 textures/plugins.js 与插件文件状态。");
            }

            transaction.AfterWrite(layout.PluginRelativePath, sourceHash);
            options.Observer?.OnFileWritten(layout.PluginRelativePath, sourceHash, 2, 2);
        }

        // ---- 写账本 ----

        var manifest = new RpgMakerManifest
        {
            DeploymentId = deploymentId,
            Family = normalizedFamily,
            GamePath = gameDirectory,
            GameFingerprint = ComputeFingerprint(normalizedFamily, gameDirectory, pluginsShaBefore),
            CreatedAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            PluginVersion = string.IsNullOrWhiteSpace(options.PluginVersion)
                ? ForgeInfo.Version
                : options.PluginVersion!.Trim(),
            PluginsRelativePath = layout.PluginsRelativePath,
            PluginRelativePath = layout.PluginRelativePath,
            RollbackHint = "forge verify --rollback --game <游戏目录>",
            Files =
            {
                new RpgMakerManifestFile
                {
                    RelativePath = layout.PluginsRelativePath,
                    Action = DeployFileAction.Replace,
                    ExistedBefore = true,
                    BackupPath = pluginsBackupRelativePath,
                    Sha256Before = pluginsShaBefore,
                    Sha256After = pluginsShaAfter,
                    SizeBefore = pluginsSizeBefore,
                    SizeAfter = pluginsSizeAfter,
                },
                new RpgMakerManifestFile
                {
                    RelativePath = layout.PluginRelativePath,
                    Action = pluginExistedBefore ? DeployFileAction.Replace : DeployFileAction.Add,
                    ExistedBefore = pluginExistedBefore,
                    BackupPath = pluginExistedBefore ? pluginBackupRelativePath : null,
                    Sha256Before = pluginExistedBefore ? pluginShaBefore : null,
                    Sha256After = sourceHash,
                    SizeBefore = pluginExistedBefore ? pluginSizeBefore : null,
                    SizeAfter = sourceBytes.LongLength,
                },
            },
        };

        try
        {
            WriteAbsolute(manifestFull, ForgeJson.Serialize(manifest));
        }
        catch (Exception ex) when (IsIo(ex))
        {
            var warningsBeforeRestore = warnings.Count;
            RestoreAfterFailedInstall(
                pluginsFull,
                needsPluginsChange ? pluginsBackupFull : null,
                pluginFull,
                pluginExistedBefore ? pluginBackupFull : null,
                pluginExistedBefore,
                warnings);
            InstallTransactionBridge.MarkAfterRollback(
                transaction,
                warnings.Count == warningsBeforeRestore,
                "写入部署账本失败：" + ex.Message);
            return Failure<RpgMakerDeploymentOutcome>(
                ForgeErrorCodes.Io,
                $"写入部署账本失败：{ex.Message}",
                "检查 .gala11y 目录写权限；本次安装已尽力还原。");
        }

        var commitError = InstallTransactionBridge.Commit(transaction, manifestFull, null);
        if (commitError is not null)
        {
            return ForgeResult<RpgMakerDeploymentOutcome>.Failure(commitError);
        }

        return ForgeResult<RpgMakerDeploymentOutcome>.Success(
            BuildOutcome(manifest, manifestFull, layout, alreadyInstalled: false, warnings));
    }

    /// <summary>Deploy 的异步包装（IDeployer 接线由后续任务负责）。</summary>
    public Task<ForgeResult<RpgMakerDeploymentOutcome>> DeployAsync(
        GameContext context,
        string family,
        string pluginSourcePath,
        RpgMakerDeployOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Deploy(context, family, pluginSourcePath, options));
    }

    /// <summary>按游戏目录下的默认账本回滚。</summary>
    public ForgeResult<RollbackReport> Rollback(GameContext context, RollbackOptions? options = null)
    {
        if (context is null)
        {
            return Failure<RollbackReport>(ForgeErrorCodes.ArgumentInvalid, "缺少游戏上下文。");
        }

        string gameDirectory;
        try
        {
            gameDirectory = EnsureGameDirectory(context.GameDirectory);
        }
        catch (ForgePathException ex)
        {
            return ForgeResult<RollbackReport>.Failure(ex.Error);
        }

        return RollbackFromFile(context, DefaultManifestPath(gameDirectory), options);
    }

    /// <summary>从指定账本回滚；账本不存在视为已干净（幂等）。</summary>
    public ForgeResult<RollbackReport> RollbackFromFile(
        GameContext context,
        string manifestPath,
        RollbackOptions? options = null)
    {
        options ??= new RollbackOptions();
        if (context is null)
        {
            return Failure<RollbackReport>(ForgeErrorCodes.ArgumentInvalid, "缺少游戏上下文。");
        }

        if (string.IsNullOrWhiteSpace(manifestPath))
        {
            return Failure<RollbackReport>(ForgeErrorCodes.ArgumentInvalid, "缺少部署账本路径。");
        }

        string gameDirectory;
        try
        {
            gameDirectory = EnsureGameDirectory(context.GameDirectory);
        }
        catch (ForgePathException ex)
        {
            return ForgeResult<RollbackReport>.Failure(ex.Error);
        }

        string manifestFull;
        try
        {
            manifestFull = Path.GetFullPath(manifestPath);
        }
        catch (Exception ex) when (IsPathException(ex))
        {
            return Failure<RollbackReport>(ForgeErrorCodes.ArgumentInvalid, $"部署账本路径无效：{ex.Message}");
        }

        if (!PathSafety.IsUnder(gameDirectory, manifestFull))
        {
            return Failure<RollbackReport>(
                ForgeErrorCodes.PathUnsafe,
                $"部署账本不在游戏目录内：{manifestFull}",
                "只允许回滚游戏目录下的 .gala11y/install-manifest.json。");
        }

        var report = new RollbackReport
        {
            GameDirectory = gameDirectory,
            WorkspaceRoot = context.WorkspaceRoot,
            ManifestPath = manifestFull,
        };

        if (!File.Exists(manifestFull))
        {
            report.AlreadyClean = true;
            report.Ok = true;
            report.Warnings.Add("未找到 RPG Maker 部署账本（可能已回滚过），未写入任何文件。");
            return ForgeResult<RollbackReport>.Success(report);
        }

        var loadResult = LoadManifest(manifestFull);
        if (!loadResult.Ok)
        {
            return ForgeResult<RollbackReport>.Failure(loadResult.Error!);
        }

        var manifest = loadResult.Value!;
        report.DeploymentId = manifest.DeploymentId;

        if (manifest.RolledBack)
        {
            report.AlreadyClean = true;
            report.Ok = true;
            report.Warnings.Add("该部署账本已标记为已回滚，跳过重复回滚，未写入任何文件。");
            return ForgeResult<RollbackReport>.Success(report);
        }

        if (!TryNormalizeFamily(manifest.Family, out var normalizedFamily))
        {
            return Failure<RollbackReport>(
                ForgeErrorCodes.ArtifactInvalid,
                $"账本记录的家族不受支持：{manifest.Family}。",
                "该账本可能不属于 RPG Maker 部署；请人工检查 .gala11y/install-manifest.json。");
        }

        var layout = RpgMakerLayout.For(normalizedFamily);

        if (!PathGuard.SamePath(manifest.GamePath, gameDirectory))
        {
            return Failure<RollbackReport>(
                ForgeErrorCodes.ArtifactInvalid,
                $"账本记录的游戏目录是 {manifest.GamePath}，与本次 {gameDirectory} 不符。",
                "在账本记录的游戏目录上回滚。");
        }

        if (manifest.Files.Count != 2 ||
            FindEntry(manifest, layout.PluginsRelativePath) is null ||
            FindEntry(manifest, layout.PluginRelativePath) is null)
        {
            return Failure<RollbackReport>(
                ForgeErrorCodes.ArtifactInvalid,
                "账本文件清单异常（RPG Maker 部署应恰好记录 plugins.js 与插件文件两条），拒绝回滚以免触碰用户文件。",
                "人工检查 .gala11y/install-manifest.json；或恢复备份后移走该账本。");
        }

        if (!TryResolve(gameDirectory, layout.PluginsRelativePath, out var pluginsFull, out var pathError) ||
            !TryResolve(gameDirectory, layout.PluginRelativePath, out var pluginFull, out pathError))
        {
            return Failure<RollbackReport>(pathError!);
        }

        var pluginsEntry = FindEntry(manifest, layout.PluginsRelativePath)!;
        var pluginEntry = FindEntry(manifest, layout.PluginRelativePath)!;

        // 先恢复 plugins.js 注册项，再删插件文件：写注册文件是最可能因只读/占用失败的一步，
        // 放在前面失败时插件与账本仍在，游戏状态可重试，不会留下“注册没了、插件还在”的半成品。
        var pluginsRollback = RollbackPluginsFile(
            gameDirectory,
            pluginsFull,
            pluginsEntry,
            options,
            report);
        if (pluginsRollback is not null)
        {
            if (pluginsRollback.Code == ForgeErrorCodes.Io)
            {
                return ForgeResult<RollbackReport>.Failure(ForgeError.Create(
                    ForgeErrorCodes.Partial,
                    $"回滚未完成：还原 plugins.js 失败（{pluginsRollback.Message}）；插件未删除，账本与备份已保留。",
                    "关闭占用 plugins.js 的游戏/编辑器，或取消只读后重试 verify --rollback；重跑会继续完成剩余步骤。"));
            }

            return ForgeResult<RollbackReport>.Failure(pluginsRollback);
        }

        var pluginRollback = RollbackPluginFile(
            gameDirectory,
            pluginFull,
            pluginEntry,
            options,
            report);
        if (pluginRollback is not null)
        {
            if (report.RestoredFiles.Count > 0)
            {
                report.Warnings.Add(
                    $"plugins.js 已还原，但删除插件文件失败（已还原 {report.RestoredFiles.Count} 个文件）；账本保留，修复占用/权限后可重试。");
                return ForgeResult<RollbackReport>.Failure(ForgeError.Create(
                    ForgeErrorCodes.Partial,
                    $"回滚未完成：插件文件删除失败（{pluginRollback.Message}）；plugins.js 已还原，账本与备份已保留。",
                    "关闭占用插件的游戏/编辑器后重试 verify --rollback；重跑会继续完成剩余步骤。"));
            }

            return ForgeResult<RollbackReport>.Failure(pluginRollback);
        }

        // 只清理本次成功使用并已还原的备份文件，避免在游戏目录留下 .gala11y.bak。
        foreach (var entry in manifest.Files)
        {
            if (!entry.ExistedBefore ||
                string.IsNullOrWhiteSpace(entry.BackupPath) ||
                !report.RestoredFiles.Contains(entry.RelativePath))
            {
                continue;
            }

            if (!TryResolve(gameDirectory, entry.BackupPath!, out var backupFull, out _))
            {
                continue;
            }

            try
            {
                if (!File.Exists(backupFull))
                {
                    continue;
                }

                if (FileHashes.MatchesFile(backupFull, entry.Sha256Before!))
                {
                    File.Delete(backupFull);
                }
                else
                {
                    report.Warnings.Add(
                        $"备份 {entry.BackupPath} 已被修改（哈希与账本基线不符），已保留未删除；请人工核对是否还需要它。");
                }
            }
            catch (Exception ex) when (IsIo(ex))
            {
                report.Warnings.Add($"清理备份 {entry.BackupPath} 失败：{ex.Message}");
            }
        }

        // 删除账本与空的 .gala11y 目录。
        try
        {
            File.Delete(manifestFull);
            var manifestDirectory = Path.GetDirectoryName(manifestFull)!;
            if (Directory.Exists(manifestDirectory) &&
                !Directory.EnumerateFileSystemEntries(manifestDirectory).Any())
            {
                Directory.Delete(manifestDirectory);
                report.CleanedDirectories.Add(ManifestDirectoryName);
            }
        }
        catch (Exception ex) when (IsIo(ex))
        {
            return Failure<RollbackReport>(
                ForgeErrorCodes.Io,
                $"回滚已完成，但删除账本失败：{ex.Message}",
                "文件可能被占用；关闭游戏/编辑器后重试 verify --rollback。");
        }

        report.Ok = true;
        return ForgeResult<RollbackReport>.Success(report);
    }

    /// <summary>
    /// R10-P1-01：账本缺失时扫描本工具在该游戏留下的痕迹（只读，不写盘）。
    /// 返回存在的相对路径列表；空列表表示确实没有本工具残留。
    /// </summary>
    public static List<string> FindResiduals(string gameDirectory, string family)
    {
        var residuals = new List<string>();
        if (string.IsNullOrWhiteSpace(gameDirectory) ||
            !Directory.Exists(gameDirectory) ||
            !TryNormalizeFamily(family, out var normalizedFamily))
        {
            return residuals;
        }

        var layout = RpgMakerLayout.For(normalizedFamily);
        if (TryResolve(gameDirectory, layout.PluginRelativePath, out var pluginFull, out _) && File.Exists(pluginFull))
        {
            residuals.Add(layout.PluginRelativePath);
        }

        if (TryResolve(gameDirectory, layout.PluginsRelativePath, out var pluginsFull, out _) &&
            File.Exists(pluginsFull) &&
            ContainsRegistration(pluginsFull))
        {
            residuals.Add(layout.PluginsRelativePath);
        }

        var backupRelative = layout.PluginsRelativePath + BackupSuffix;
        if (TryResolve(gameDirectory, backupRelative, out var backupFull, out _) && File.Exists(backupFull))
        {
            residuals.Add(backupRelative);
        }

        return residuals;
    }

    /// <summary>
    /// R10-P1-01：账本缺失但检测到残留时，--force 的接管回滚。
    /// 先用 .gala11y.bak 还原被改写的 plugins.js（覆盖前另存当前文件），再删除本工具新增的插件文件；
    /// 缺少备份时明确拒绝，不做不可恢复的改写。
    /// </summary>
    public static ForgeResult<RollbackReport> TakeoverResiduals(GameContext context, string family, RollbackOptions? options = null)
    {
        options ??= new RollbackOptions();
        if (context is null)
        {
            return Failure<RollbackReport>(ForgeErrorCodes.ArgumentInvalid, "缺少游戏上下文。");
        }

        string gameDirectory;
        try
        {
            gameDirectory = EnsureGameDirectory(context.GameDirectory);
        }
        catch (ForgePathException ex)
        {
            return ForgeResult<RollbackReport>.Failure(ex.Error);
        }

        if (!TryNormalizeFamily(family, out var normalizedFamily))
        {
            return Failure<RollbackReport>(ForgeErrorCodes.ArtifactInvalid, $"账本缺失且无法识别 RPG Maker 家族：{family}。");
        }

        var layout = RpgMakerLayout.For(normalizedFamily);
        var report = new RollbackReport
        {
            GameDirectory = gameDirectory,
            WorkspaceRoot = context.WorkspaceRoot,
            ManifestPath = DefaultManifestPath(gameDirectory),
        };

        if (!TryResolve(gameDirectory, layout.PluginsRelativePath, out var pluginsFull, out var pluginsError))
        {
            return Failure<RollbackReport>(pluginsError!);
        }

        if (!TryResolve(gameDirectory, layout.PluginRelativePath, out var pluginFull, out var pluginError))
        {
            return Failure<RollbackReport>(pluginError!);
        }

        var backupRelative = layout.PluginsRelativePath + BackupSuffix;
        if (!TryResolve(gameDirectory, backupRelative, out var backupFull, out var backupError))
        {
            return Failure<RollbackReport>(backupError!);
        }

        var pluginsExist = File.Exists(pluginsFull);
        var registration = pluginsExist && ContainsRegistration(pluginsFull);
        var backupExists = File.Exists(backupFull);

        if (registration)
        {
            if (!backupExists)
            {
                return Failure<RollbackReport>(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"检测到 plugins.js 里的 {PluginName} 注册项，但缺少备份 {backupRelative}，无法自动、安全地还原。",
                    "人工删掉 plugins.js 中 GalA11y_RPGMaker 的注册条目，或从你自己的备份恢复；确认后再运行 verify --rollback。");
            }

            // 先保存当前文件，避免 --force 覆盖后无法追溯/恢复用户改动。
            var guardRelative = layout.PluginsRelativePath + ".gala11y.before-force.bak";
            if (!TryResolve(gameDirectory, guardRelative, out var guardFull, out var guardError))
            {
                return Failure<RollbackReport>(guardError!);
            }

            try
            {
                File.Copy(pluginsFull, guardFull, overwrite: true);
                File.Copy(backupFull, pluginsFull, overwrite: true);
                report.RestoredFiles.Add(layout.PluginsRelativePath);
            }
            catch (Exception ex) when (IsIo(ex))
            {
                return Failure<RollbackReport>(ForgeErrorCodes.Io, $"接管还原 plugins.js 失败：{ex.Message}", "关闭游戏/编辑器后重试。");
            }
        }
        else if (!pluginsExist && backupExists)
        {
            try
            {
                File.Copy(backupFull, pluginsFull, overwrite: false);
                report.RestoredFiles.Add(layout.PluginsRelativePath);
            }
            catch (Exception ex) when (IsIo(ex))
            {
                return Failure<RollbackReport>(ForgeErrorCodes.Io, $"从残留备份恢复 plugins.js 失败：{ex.Message}");
            }
        }

        if (File.Exists(pluginFull))
        {
            try
            {
                File.Delete(pluginFull);
                report.DeletedFiles.Add(layout.PluginRelativePath);
            }
            catch (Exception ex) when (IsIo(ex))
            {
                return Failure<RollbackReport>(ForgeErrorCodes.Io, $"删除插件文件失败：{ex.Message}");
            }
        }

        try
        {
            if (backupExists && (registration || report.RestoredFiles.Contains(layout.PluginsRelativePath)))
            {
                File.Delete(backupFull);
                report.DeletedFiles.Add(backupRelative);
            }
            else if (backupExists)
            {
                // 仅剩备份且与当前 plugins.js 不同：可能是用户自己的备份，保留并说明。
                var currentSha = File.Exists(pluginsFull) ? FileHashes.Sha256File(pluginsFull) : null;
                if (currentSha is not null && FileHashes.MatchesFile(backupFull, currentSha))
                {
                    File.Delete(backupFull);
                    report.DeletedFiles.Add(backupRelative);
                }
                else
                {
                    report.Warnings.Add($"保留 {backupRelative}：它与当前 plugins.js 不同，可能不是本工具生成的备份，请人工确认后再删除。");
                }
            }

            var manifestDirectory = Path.Combine(gameDirectory, ManifestDirectoryName);
            if (Directory.Exists(manifestDirectory) &&
                !Directory.EnumerateFileSystemEntries(manifestDirectory).Any())
            {
                Directory.Delete(manifestDirectory);
                report.CleanedDirectories.Add(ManifestDirectoryName);
            }
        }
        catch (Exception ex) when (IsIo(ex))
        {
            report.Warnings.Add($"清理残留备份/目录失败：{ex.Message}");
        }

        report.Ok = true;
        report.Warnings.Add(
            $"账本缺失，--force 已按残留接管回滚：还原 {report.RestoredFiles.Count} 个文件、删除 {report.DeletedFiles.Count} 个本工具文件。"
            + (registration
                ? " 覆盖前的 plugins.js 已另存为 " + layout.PluginsRelativePath + ".gala11y.before-force.bak。"
                : string.Empty));
        return ForgeResult<RollbackReport>.Success(report);
    }

    private static bool ContainsRegistration(string pluginsFull)
    {
        try
        {
            var text = File.ReadAllText(pluginsFull, Encoding.UTF8);
            return text.Contains("\"" + PluginName + "\"", StringComparison.Ordinal)
                || text.Contains("'" + PluginName + "'", StringComparison.Ordinal)
                || text.Contains(PluginName + ".js", StringComparison.Ordinal);
        }
        catch (Exception ex) when (IsIo(ex))
        {
            return false;
        }
    }
    private static ForgeError? RollbackPluginFile(
        string gameDirectory,
        string pluginFull,
        RpgMakerManifestFile entry,
        RollbackOptions options,
        RollbackReport report)
    {
        if (!File.Exists(pluginFull))
        {
            report.SkippedFiles.Add(entry.RelativePath);
            return null;
        }

        string currentHash;
        try
        {
            currentHash = FileHashes.Sha256File(pluginFull);
        }
        catch (Exception ex) when (IsIo(ex))
        {
            return ForgeError.Create(ForgeErrorCodes.Io, $"读取插件文件失败：{ex.Message}");
        }

        if (!FileHashes.EqualsHash(currentHash, entry.Sha256After))
        {
            if (!options.Force)
            {
                report.SkippedFiles.Add(entry.RelativePath);
                report.HashMismatches.Add(entry.RelativePath);
                report.Warnings.Add($"{entry.RelativePath} 安装后已被改动，未删除/恢复；确认要强制回滚请加 --force。");
                return null;
            }

            report.Warnings.Add($"{entry.RelativePath} 安装后被改动，--force 仍按账本回滚。");
        }

        if (entry.ExistedBefore)
        {
            var backupError = ResolveBackup(gameDirectory, entry, out var backupFull);
            if (backupError is not null)
            {
                return backupError;
            }

            if (!FileHashes.MatchesFile(backupFull, entry.Sha256Before!))
            {
                return ForgeError.Create(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"插件备份哈希与账本不符：{entry.BackupPath}",
                    "移走被改动的备份文件，或人工恢复原始插件文件后重试。");
            }

            try
            {
                File.Copy(backupFull, pluginFull, overwrite: true);
            }
            catch (Exception ex) when (IsIo(ex))
            {
                return ForgeError.Create(ForgeErrorCodes.Io, $"恢复插件备份失败：{ex.Message}");
            }

            report.RestoredFiles.Add(entry.RelativePath);
            return null;
        }

        try
        {
            File.Delete(pluginFull);
        }
        catch (Exception ex) when (IsIo(ex))
        {
            return ForgeError.Create(ForgeErrorCodes.Io, $"删除插件文件失败：{ex.Message}");
        }

        report.DeletedFiles.Add(entry.RelativePath);
        return null;
    }

    private static ForgeError? RollbackPluginsFile(
        string gameDirectory,
        string pluginsFull,
        RpgMakerManifestFile entry,
        RollbackOptions options,
        RollbackReport report)
    {
        if (!File.Exists(pluginsFull))
        {
            var missingBackup = ResolveBackup(gameDirectory, entry, out var backupForMissing);
            if (missingBackup is null && FileHashes.MatchesFile(backupForMissing, entry.Sha256Before!))
            {
                try
                {
                    File.Copy(backupForMissing, pluginsFull, overwrite: true);
                }
                catch (Exception ex) when (IsIo(ex))
                {
                    return ForgeError.Create(ForgeErrorCodes.Io, $"恢复 plugins.js 备份失败：{ex.Message}");
                }

                report.RestoredFiles.Add(entry.RelativePath);
                report.Warnings.Add($"{entry.RelativePath} 缺失，已从备份恢复。");
                return null;
            }

            return ForgeError.Create(
                ForgeErrorCodes.ArtifactInvalid,
                $"{entry.RelativePath} 缺失，且没有可用备份，无法恢复注册项前的基线。");
        }

        byte[] currentBytes;
        try
        {
            currentBytes = File.ReadAllBytes(pluginsFull);
        }
        catch (Exception ex) when (IsIo(ex))
        {
            return ForgeError.Create(ForgeErrorCodes.Io, $"读取 {entry.RelativePath} 失败：{ex.Message}");
        }

        var currentHash = FileHashes.Sha256Bytes(currentBytes);
        var hadBom = HasUtf8Bom(currentBytes);

        string currentText;
        try
        {
            currentText = DecodeUtf8(currentBytes, hadBom);
        }
        catch (DecoderFallbackException ex)
        {
            return ForgeError.Create(
                ForgeErrorCodes.ArtifactInvalid,
                $"{entry.RelativePath} 不是有效 UTF-8：{ex.Message}",
                "可人工恢复 plugins.js 备份后移走账本。");
        }

        var registrationPresent = TryParsePlugins(currentText, out var parsed, out _) && parsed.Contains(PluginName);
        if (!registrationPresent)
        {
            if (FileHashes.EqualsHash(currentHash, entry.Sha256Before))
            {
                report.SkippedFiles.Add(entry.RelativePath);
                return null;
            }

            var noRegistrationBackupError = RestoreExactBackup(
                gameDirectory,
                pluginsFull,
                entry,
                currentHash,
                entry.Sha256After,
                report,
                out var restoredExact);
            if (noRegistrationBackupError is not null)
            {
                return noRegistrationBackupError;
            }

            if (restoredExact)
            {
                return null;
            }

            report.Warnings.Add(
                $"{entry.RelativePath} 中没有 {PluginName} 注册项，且当前内容与安装后记录不同（可能安装后被其他工具改写）；未改动该文件。");
            report.SkippedFiles.Add(entry.RelativePath);
            return null;
        }

        var removedText = RemoveRegistration(currentText, parsed);
        var removedBytes = EncodeUtf8(removedText, hadBom);
        var removedHash = FileHashes.Sha256Bytes(removedBytes);

        if (FileHashes.EqualsHash(removedHash, entry.Sha256Before))
        {
            return WritePluginsFile(pluginsFull, removedBytes, report, entry);
        }

        // 删除注册项后仍不等于安装前基线（可能有格式差异），优先用备份精确还原；
        // 仅当安装后文件未被改动过（当前哈希==Sha256After）才这样做，避免覆盖用户编辑。
        if (FileHashes.EqualsHash(currentHash, entry.Sha256After))
        {
            var restoreBackupError = RestoreExactBackup(
                gameDirectory,
                pluginsFull,
                entry,
                currentHash,
                entry.Sha256After,
                report,
                out var restoredFromBackup);
            if (restoreBackupError is not null)
            {
                return restoreBackupError;
            }

            if (restoredFromBackup)
            {
                return null;
            }
        }

        var writeError = WritePluginsFile(pluginsFull, removedBytes, report, entry);
        if (writeError is null)
        {
            report.Warnings.Add(
                $"{entry.RelativePath} 已移除 {PluginName} 注册项，但内容与账本基线不同（检测到安装后编辑或格式差异）；请人工核对或用备份恢复。");
        }

        return writeError;
    }

    private static ForgeError? WritePluginsFile(
        string pluginsFull,
        byte[] bytes,
        RollbackReport report,
        RpgMakerManifestFile entry)
    {
        try
        {
            WriteAtomic(pluginsFull, bytes);
        }
        catch (Exception ex) when (IsIo(ex))
        {
            return ForgeError.Create(ForgeErrorCodes.Io, $"回滚写入 {entry.RelativePath} 失败：{ex.Message}");
        }

        report.RestoredFiles.Add(entry.RelativePath);
        return null;
    }

    private static ForgeError? RestoreExactBackup(
        string gameDirectory,
        string targetFull,
        RpgMakerManifestFile entry,
        string currentHash,
        string? installedHash,
        RollbackReport report,
        out bool restored)
    {
        restored = false;
        if (!FileHashes.EqualsHash(currentHash, installedHash))
        {
            return null;
        }

        var backupError = ResolveBackup(gameDirectory, entry, out var backupFull);
        if (backupError is not null || !FileHashes.MatchesFile(backupFull, entry.Sha256Before!))
        {
            return backupError;
        }

        try
        {
            var backupBytes = File.ReadAllBytes(backupFull);
            WriteAtomic(targetFull, backupBytes);
        }
        catch (Exception ex) when (IsIo(ex))
        {
            return ForgeError.Create(ForgeErrorCodes.Io, $"用备份精确还原 {entry.RelativePath} 失败：{ex.Message}");
        }

        restored = true;
        report.RestoredFiles.Add(entry.RelativePath);
        return null;
    }

    private static ForgeResult<bool> EnsurePluginsBackup(
        string gameDirectory,
        string pluginsFull,
        string backupFull,
        string backupRelativePath,
        string expectedShaBefore,
        bool hasPreviousManifest,
        bool force,
        List<string> warnings)
    {
        if (File.Exists(backupFull))
        {
            var backupHash = FileHashes.Sha256File(backupFull);
            if (FileHashes.EqualsHash(backupHash, expectedShaBefore))
            {
                return ForgeResult<bool>.Success(true);
            }

            if (hasPreviousManifest)
            {
                return ForgeResult<bool>.Failure(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"plugins.js 备份 {backupRelativePath} 的哈希与账本基线不符（备份 {ShortHash(backupHash)}，账本 {ShortHash(expectedShaBefore)}）。",
                    "移走/修复该备份，或先回滚旧账本后重试。");
            }

            if (!force)
            {
                return ForgeResult<bool>.Failure(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"发现已存在的 {backupRelativePath}（哈希 {ShortHash(backupHash)}），与当前 plugins.js 不同。",
                    "确认该备份不属于其他工具后，加 --force 重新部署（会先归档旧备份，不覆盖）。");
            }

            var archivedRelative = UniqueArchiveRelative(backupRelativePath);
            var archivedFull = PathGuard.ResolveGameRelative(gameDirectory, archivedRelative);
            var archiveOrdinal = 1;
            while (File.Exists(archivedFull))
            {
                archivedRelative = UniqueArchiveRelative(backupRelativePath, archiveOrdinal++);
                archivedFull = PathGuard.ResolveGameRelative(gameDirectory, archivedRelative);
            }

            try
            {
                File.Move(backupFull, archivedFull);
            }
            catch (Exception ex) when (IsIo(ex))
            {
                return ForgeResult<bool>.Failure(ForgeErrorCodes.Io, $"归档旧备份 {backupRelativePath} 失败：{ex.Message}");
            }

            warnings.Add($"已有不同哈希的 {backupRelativePath}，--force 已将其归档为 {archivedRelative}（不覆盖原备份）。");
        }

        try
        {
            var bytes = File.ReadAllBytes(pluginsFull);
            WriteAtomic(backupFull, bytes);
        }
        catch (Exception ex) when (IsIo(ex))
        {
            return ForgeResult<bool>.Failure(ForgeErrorCodes.Io, $"备份 plugins.js 失败：{ex.Message}");
        }

        return ForgeResult<bool>.Success(true);
    }

    private static string UniqueArchiveRelative(string backupRelativePath, int ordinal = 0)
    {
        var suffix = ".gala11y." +
            DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) +
            (ordinal > 0 ? "-" + ordinal.ToString(CultureInfo.InvariantCulture) : string.Empty) +
            ".bak";
        var name = Path.GetFileName(backupRelativePath);
        var baseName = name.EndsWith(BackupSuffix, StringComparison.OrdinalIgnoreCase)
            ? name[..^BackupSuffix.Length]
            : name;
        var directory = Path.GetDirectoryName(backupRelativePath);
        var archiveName = baseName + suffix;
        return string.IsNullOrEmpty(directory) ? archiveName : Path.Combine(directory, archiveName).Replace('\\', '/');
    }

    private static ForgeResult<bool> EnsureFileBackup(
        string gameDirectory,
        string targetFull,
        string backupFull,
        string backupRelativePath,
        string expectedShaBefore,
        bool hasPreviousManifest,
        bool force,
        List<string> warnings)
    {
        if (File.Exists(backupFull))
        {
            var backupHash = FileHashes.Sha256File(backupFull);
            if (FileHashes.EqualsHash(backupHash, expectedShaBefore))
            {
                return ForgeResult<bool>.Success(true);
            }

            if (hasPreviousManifest)
            {
                return ForgeResult<bool>.Failure(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"插件备份 {backupRelativePath} 的哈希与账本基线不符。",
                    "移走/修复该备份，或先回滚旧账本后重试。");
            }

            if (!force)
            {
                return ForgeResult<bool>.Failure(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"发现已存在的 {backupRelativePath}，与目标插件文件基线不同。",
                    "确认该备份不属于其他工具后，加 --force 重新部署（会先归档旧备份）。");
            }

            var archivedRelative = UniqueArchiveRelative(backupRelativePath);
            var archivedFull = PathGuard.ResolveGameRelative(gameDirectory, archivedRelative);
            var archiveOrdinal = 1;
            while (File.Exists(archivedFull))
            {
                archivedRelative = UniqueArchiveRelative(backupRelativePath, archiveOrdinal++);
                archivedFull = PathGuard.ResolveGameRelative(gameDirectory, archivedRelative);
            }

            try
            {
                File.Move(backupFull, archivedFull);
            }
            catch (Exception ex) when (IsIo(ex))
            {
                return ForgeResult<bool>.Failure(ForgeErrorCodes.Io, $"归档旧备份 {backupRelativePath} 失败：{ex.Message}");
            }

            warnings.Add($"已有不同哈希的 {backupRelativePath}，--force 已将其归档为 {archivedRelative}。");
        }

        try
        {
            var bytes = File.ReadAllBytes(targetFull);
            WriteAtomic(backupFull, bytes);
        }
        catch (Exception ex) when (IsIo(ex))
        {
            return ForgeResult<bool>.Failure(ForgeErrorCodes.Io, $"备份插件文件失败：{ex.Message}");
        }

        return ForgeResult<bool>.Success(true);
    }

    private static void RestoreAfterFailedInstall(
        string pluginsFull,
        string? pluginsBackupFull,
        string pluginFull,
        string? pluginBackupFull,
        bool pluginExistedBefore,
        List<string> warnings)
    {
        try
        {
            if (pluginsBackupFull is not null && File.Exists(pluginsBackupFull))
            {
                WriteAtomic(pluginsFull, File.ReadAllBytes(pluginsBackupFull));
            }
        }
        catch (Exception ex) when (IsIo(ex))
        {
            warnings.Add($"安装失败后还原 plugins.js 也失败：{ex.Message}，请用 {pluginsBackupFull} 手工恢复。");
        }

        try
        {
            if (pluginExistedBefore)
            {
                if (pluginBackupFull is not null && File.Exists(pluginBackupFull))
                {
                    WriteAtomic(pluginFull, File.ReadAllBytes(pluginBackupFull));
                }
            }
            else if (File.Exists(pluginFull))
            {
                File.Delete(pluginFull);
            }
        }
        catch (Exception ex) when (IsIo(ex))
        {
            warnings.Add($"安装失败后还原插件文件也失败：{ex.Message}");
        }
    }

    private static RpgMakerDeploymentOutcome BuildOutcome(
        RpgMakerManifest manifest,
        string manifestFull,
        RpgMakerLayout layout,
        bool alreadyInstalled,
        List<string> warnings)
    {
        var pluginsEntry = FindEntry(manifest, layout.PluginsRelativePath);
        return new RpgMakerDeploymentOutcome
        {
            Manifest = manifest,
            ManifestPath = manifestFull,
            BackupPath = pluginsEntry?.BackupPath,
            PluginsPath = layout.PluginsRelativePath,
            PluginPath = layout.PluginRelativePath,
            AlreadyInstalled = alreadyInstalled,
            Warnings = warnings,
        };
    }

    private static ForgeResult<RpgMakerManifest> LoadManifest(string manifestFull)
    {
        string text;
        try
        {
            text = File.ReadAllText(manifestFull, new UTF8Encoding(false, true));
        }
        catch (Exception ex) when (IsIo(ex) || ex is DecoderFallbackException)
        {
            return ForgeResult<RpgMakerManifest>.Failure(
                ForgeErrorCodes.Io,
                $"读取 RPG Maker 部署账本失败：{ex.Message}");
        }

        try
        {
            var manifest = ForgeJson.Deserialize<RpgMakerManifest>(text);
            if (manifest is null)
            {
                return ForgeResult<RpgMakerManifest>.Failure(
                    ForgeErrorCodes.ArtifactInvalid,
                    "RPG Maker 部署账本为空或格式不正确。");
            }

            if (!string.Equals(manifest.Kind, RpgMakerManifest.CurrentKind, StringComparison.Ordinal))
            {
                return ForgeResult<RpgMakerManifest>.Failure(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"账本 Kind={manifest.Kind}，不是 RPG Maker 部署账本。");
            }

            if (manifest.Files is null || manifest.Files.Count == 0)
            {
                return ForgeResult<RpgMakerManifest>.Failure(
                    ForgeErrorCodes.ArtifactInvalid,
                    "RPG Maker 部署账本缺少文件清单。");
            }

            return ForgeResult<RpgMakerManifest>.Success(manifest);
        }
        catch (JsonException ex)
        {
            return ForgeResult<RpgMakerManifest>.Failure(
                ForgeErrorCodes.ArtifactInvalid,
                $"RPG Maker 部署账本 JSON 解析失败：{ex.Message}",
                "移走/修复 .gala11y/install-manifest.json 后重试。");
        }
    }

    private static RpgMakerManifestFile? FindEntry(RpgMakerManifest? manifest, string relativePath)
        => manifest?.Files.FirstOrDefault(
            file => string.Equals(file.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase));

    private static ForgeError? ResolveBackup(
        string gameDirectory,
        RpgMakerManifestFile entry,
        out string backupFull)
    {
        backupFull = string.Empty;
        if (!IsHash(entry.Sha256Before) || string.IsNullOrWhiteSpace(entry.BackupPath))
        {
            return ForgeError.Create(
                ForgeErrorCodes.ArtifactInvalid,
                $"账本条目缺少备份路径或基线哈希：{entry.RelativePath}");
        }

        if (!TryResolve(gameDirectory, entry.BackupPath!, out backupFull, out var error))
        {
            return error;
        }

        return null;
    }

    private static string ComputeFingerprint(string family, string gameDirectory, string pluginsShaBefore)
    {
        var text = string.Concat(
            "gala11y-rpgmaker|",
            family,
            "|",
            gameDirectory.ToLowerInvariant(),
            "|",
            pluginsShaBefore);
        return FileHashes.Sha256Bytes(Encoding.UTF8.GetBytes(text));
    }

    private static bool TryParsePlugins(string text, out ParsedPlugins parsed, out string? error)
    {
        parsed = new ParsedPlugins();
        error = null;

        var tokenIndex = text.IndexOf("$plugins", StringComparison.Ordinal);
        if (tokenIndex < 0)
        {
            error = "未找到 $plugins 赋值";
            return false;
        }

        var index = tokenIndex + "$plugins".Length;
        if (!SkipTrivia(text, ref index) || index >= text.Length || text[index] != '=')
        {
            error = "$plugins 后缺少 '='";
            return false;
        }

        index++;
        if (!SkipTrivia(text, ref index) || index >= text.Length || text[index] != '[')
        {
            error = "$plugins 的值不是数组";
            return false;
        }

        var arrayStart = index;
        var depth = 0;
        var arrayEnd = -1;
        for (var i = arrayStart; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '"' or '\'' or '`')
            {
                if (!SkipQuoted(text, ref i))
                {
                    error = "字符串未闭合";
                    return false;
                }

                continue;
            }

            if (c == '/' && i + 1 < text.Length && (text[i + 1] == '/' || text[i + 1] == '*'))
            {
                if (!SkipComment(text, ref i))
                {
                    error = "注释未闭合";
                    return false;
                }

                continue;
            }

            if (c == '[')
            {
                depth++;
                continue;
            }

            if (c == ']')
            {
                depth--;
                if (depth == 0)
                {
                    arrayEnd = i;
                    break;
                }

                if (depth < 0)
                {
                    error = "方括号不匹配";
                    return false;
                }
            }
        }

        if (arrayEnd < 0)
        {
            error = "$plugins 数组未闭合";
            return false;
        }

        parsed.ArrayStart = arrayStart;
        parsed.ArrayEnd = arrayEnd;

        var elementStart = arrayStart + 1;
        depth = 0;
        for (var i = arrayStart + 1; i < arrayEnd; i++)
        {
            var c = text[i];
            if (c is '"' or '\'' or '`')
            {
                if (!SkipQuoted(text, ref i))
                {
                    error = "字符串未闭合";
                    return false;
                }

                continue;
            }

            if (c == '/' && i + 1 < text.Length && (text[i + 1] == '/' || text[i + 1] == '*'))
            {
                if (!SkipComment(text, ref i))
                {
                    error = "注释未闭合";
                    return false;
                }

                continue;
            }

            if (c is '[' or '{' or '(')
            {
                depth++;
                continue;
            }

            if (c is ']' or '}' or ')')
            {
                depth--;
                continue;
            }

            if (c == ',' && depth == 0)
            {
                if (!TryAddPluginEntry(text, elementStart, i, parsed, out error))
                {
                    return false;
                }

                elementStart = i + 1;
            }
        }

        return TryAddPluginEntry(text, elementStart, arrayEnd, parsed, out error);
    }

    private static bool TryAddPluginEntry(
        string text,
        int start,
        int end,
        ParsedPlugins parsed,
        out string? error)
    {
        error = null;
        var trimmedStart = start;
        while (trimmedStart < end && char.IsWhiteSpace(text[trimmedStart]))
        {
            trimmedStart++;
        }

        if (!SkipTriviaBounded(text, ref trimmedStart, end))
        {
            error = "元素前注释未闭合";
            return false;
        }

        var trimmedEnd = end;
        while (trimmedEnd > trimmedStart && char.IsWhiteSpace(text[trimmedEnd - 1]))
        {
            trimmedEnd--;
        }

        if (trimmedEnd <= trimmedStart)
        {
            return true;
        }

        var raw = text[trimmedStart..trimmedEnd];
        try
        {
            using var document = JsonDocument.Parse(
                raw,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "插件项不是对象";
                return false;
            }

            string? name = null;
            if (document.RootElement.TryGetProperty("name", out var nameElement) &&
                nameElement.ValueKind == JsonValueKind.String)
            {
                name = nameElement.GetString();
            }

            parsed.Entries.Add(new ParsedPluginEntry
            {
                Start = trimmedStart,
                End = trimmedEnd,
                Name = name,
            });
            return true;
        }
        catch (JsonException)
        {
            error = "插件项不是合法 JSON：" + Shorten(raw);
            return false;
        }
    }

    private static bool SkipTriviaBounded(string text, ref int index, int end)
    {
        while (index < end)
        {
            if (char.IsWhiteSpace(text[index]))
            {
                index++;
                continue;
            }

            if (text[index] == '/' && index + 1 < end && (text[index + 1] == '/' || text[index + 1] == '*'))
            {
                if (!SkipComment(text, ref index))
                {
                    return false;
                }

                index++;
                continue;
            }

            return true;
        }

        return true;
    }

    private static bool SkipTrivia(string text, ref int index)
    {
        while (index < text.Length)
        {
            if (char.IsWhiteSpace(text[index]))
            {
                index++;
                continue;
            }

            if (text[index] == '/' && index + 1 < text.Length &&
                (text[index + 1] == '/' || text[index + 1] == '*'))
            {
                if (!SkipComment(text, ref index))
                {
                    return false;
                }

                index++;
                continue;
            }

            return true;
        }

        return true;
    }

    private static bool SkipQuoted(string text, ref int index)
    {
        var quote = text[index];
        index++;
        while (index < text.Length)
        {
            var c = text[index];
            if (c == '\\')
            {
                index += 2;
                continue;
            }

            if (c == quote)
            {
                return true;
            }

            index++;
        }

        return false;
    }

    private static bool SkipComment(string text, ref int index)
    {
        if (index + 1 >= text.Length)
        {
            return false;
        }

        if (text[index + 1] == '/')
        {
            index += 2;
            while (index < text.Length && text[index] != '\r' && text[index] != '\n')
            {
                index++;
            }

            index--;
            return true;
        }

        if (text[index + 1] == '*')
        {
            var close = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
            if (close < 0)
            {
                return false;
            }

            index = close + 1;
            return true;
        }

        return false;
    }

    private static string InsertRegistration(string text, ParsedPlugins parsed)
    {
        var contentEnd = parsed.ArrayEnd;
        while (contentEnd > parsed.ArrayStart + 1 && char.IsWhiteSpace(text[contentEnd - 1]))
        {
            contentEnd--;
        }

        var needComma = contentEnd > parsed.ArrayStart + 1 && text[contentEnd - 1] != ',';
        var eol = DetectEol(text);
        var indent = IndentAt(text, contentEnd > parsed.ArrayStart + 1 ? contentEnd - 1 : parsed.ArrayStart);
        var entryText = string.Concat(
            "{\"name\":\"",
            PluginName,
            "\",\"status\":true,\"description\":\"",
            RegistrationDescription,
            "\"}");
        var insertion = (needComma ? "," : string.Empty) + eol + indent + entryText;
        return string.Concat(text.AsSpan(0, contentEnd), insertion, text.AsSpan(contentEnd));
    }

    private static string RemoveRegistration(string text, ParsedPlugins parsed)
    {
        var entry = parsed.Entries.FirstOrDefault(
            item => string.Equals(item.Name, PluginName, StringComparison.Ordinal));
        if (entry is null)
        {
            return text;
        }

        var after = entry.End;
        while (after < text.Length && char.IsWhiteSpace(text[after]))
        {
            after++;
        }

        if (after < text.Length && text[after] == ',')
        {
            return string.Concat(text.AsSpan(0, entry.Start), text.AsSpan(after + 1));
        }

        var before = entry.Start - 1;
        while (before >= 0 && char.IsWhiteSpace(text[before]))
        {
            before--;
        }

        if (before >= 0 && text[before] == ',')
        {
            return string.Concat(text.AsSpan(0, before), text.AsSpan(entry.End));
        }

        return string.Concat(text.AsSpan(0, entry.Start), text.AsSpan(entry.End));
    }

    private static string DetectEol(string text)
        => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    private static string IndentAt(string text, int position)
    {
        var lineStart = position;
        while (lineStart > 0 && text[lineStart - 1] != '\n' && text[lineStart - 1] != '\r')
        {
            lineStart--;
        }

        var end = lineStart;
        while (end < text.Length && (text[end] == ' ' || text[end] == '\t'))
        {
            end++;
        }

        return text[lineStart..end];
    }

    private static bool HasUtf8Bom(byte[] bytes)
        => bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

    private static string DecodeUtf8(byte[] bytes, bool hasBom)
    {
        var offset = hasBom ? 3 : 0;
        return new UTF8Encoding(false, true).GetString(bytes, offset, bytes.Length - offset);
    }

    private static byte[] EncodeUtf8(string text, bool withBom)
    {
        var body = new UTF8Encoding(false, true).GetBytes(text);
        if (!withBom)
        {
            return body;
        }

        var result = new byte[body.Length + 3];
        result[0] = 0xEF;
        result[1] = 0xBB;
        result[2] = 0xBF;
        body.CopyTo(result, 3);
        return result;
    }

    private static void WriteAtomic(string path, byte[] bytes)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch (Exception ex) when (IsIo(ex))
            {
                // 清理临时文件失败不影响主流程。
            }
        }
    }

    private static void WriteAbsolute(string path, string text)
    {
        var bytes = new UTF8Encoding(false, true).GetBytes(text);
        WriteAtomic(path, bytes);
    }

    private static bool TryResolve(
        string gameDirectory,
        string relativePath,
        out string fullPath,
        out ForgeError? error)
    {
        fullPath = string.Empty;
        error = null;
        try
        {
            fullPath = PathGuard.ResolveGameRelative(gameDirectory, relativePath);
            return true;
        }
        catch (ForgePathException ex)
        {
            error = ex.Error;
            return false;
        }
    }

    private static string EnsureGameDirectory(string? gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory))
        {
            throw new ForgePathException(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                "缺少游戏目录。",
                "用 --game 指定 RPG Maker 游戏根目录（MV 含 www，MZ 含 js）。"));
        }

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));
        if (!Directory.Exists(full))
        {
            throw new ForgePathException(ForgeError.Create(
                ForgeErrorCodes.ArtifactMissing,
                $"游戏目录不存在：{full}",
                "确认 --game 指向游戏安装目录。"));
        }

        if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
        {
            throw new ForgePathException(ForgeError.Create(
                ForgeErrorCodes.PathUnsafe,
                $"游戏目录是重解析点（junction/符号链接）：{full}",
                "请使用真实目录，避免写出预期位置。"));
        }

        return full;
    }

    private static bool IsHash(string? value)
        => !string.IsNullOrWhiteSpace(value) && FileHashes.IsSha256(value);

    private static string ShortHash(string? value)
        => string.IsNullOrEmpty(value) ? "(空)" : value.Length <= 12 ? value : value[..12] + "…";

    private static string Shorten(string value)
        => value.Length <= 80 ? value : value[..77] + "…";

    private static bool IsIo(Exception exception)
        => exception is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException;

    private static bool IsPathException(Exception exception)
        => exception is ArgumentException or NotSupportedException or PathTooLongException;

    private static ForgeResult<T> Failure<T>(ForgeError error)
        => ForgeResult<T>.Failure(error);

    private static ForgeResult<T> Failure<T>(string code, string message, string? suggestion = null)
        => ForgeResult<T>.Failure(code, message, suggestion);

    private readonly record struct RpgMakerLayout(
        string Family,
        string PluginsRelativePath,
        string PluginRelativePath,
        string ManifestRelativePath)
    {
        public static RpgMakerLayout For(string family)
            => string.Equals(family, "rpgmaker_mv", StringComparison.Ordinal)
                ? new RpgMakerLayout(
                    family,
                    "www/js/plugins.js",
                    "www/js/plugins/" + PluginName + ".js",
                    ManifestDirectoryName + "/" + ManifestFileName)
                : new RpgMakerLayout(
                    family,
                    "js/plugins.js",
                    "js/plugins/" + PluginName + ".js",
                    ManifestDirectoryName + "/" + ManifestFileName);
    }

    private sealed class ParsedPlugins
    {
        public int ArrayStart { get; set; }

        public int ArrayEnd { get; set; }

        public List<ParsedPluginEntry> Entries { get; } = new();

        public bool Contains(string name)
            => Entries.Any(entry => string.Equals(entry.Name, name, StringComparison.Ordinal));
    }

    private sealed class ParsedPluginEntry
    {
        public int Start { get; init; }

        public int End { get; init; }

        public string? Name { get; init; }
    }
}

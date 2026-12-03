using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using GalA11yForge.Core;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Transactions;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Build;

/// <summary>TyranoScript 部署参数。</summary>
public sealed class TyranoDeployOptions
{
    /// <summary>目标已有账本或冲突时是否允许重新部署（归档旧账本，不删用户文件）。</summary>
    public bool Force { get; set; }

    /// <summary>部署 ID；缺省按时间生成。</summary>
    public string? DeploymentId { get; set; }

    /// <summary>写入账本的插件版本；缺省用 ForgeInfo.Version。</summary>
    public string? PluginVersion { get; set; }

    /// <summary>可选：每写成功一个文件时回调（测试注入崩溃；正常流程为 null）。</summary>
    public IDeploymentObserver? Observer { get; set; }
}

/// <summary>账本里的新增文件条目。</summary>
public sealed class TyranoManifestFile
{
    public string RelativePath { get; set; } = string.Empty;

    public string Sha256 { get; set; } = string.Empty;

    public long Size { get; set; }
}

/// <summary>
/// TyranoScript 部署账本：index.html 原始/安装后 SHA、注入行、备份路径、新增文件列表，
/// 供 <c>verify --rollback</c> 还原。
/// </summary>
public sealed class TyranoManifest
{
    public int SchemaVersion { get; set; } = 1;

    public string Kind { get; set; } = TyranoDeployer.ManifestKind;

    public string DeploymentId { get; set; } = string.Empty;

    public string Family { get; set; } = "tyranoscript";

    public string GamePath { get; set; } = string.Empty;

    public string WorkspacePath { get; set; } = string.Empty;

    public string CreatedAt { get; set; } = string.Empty;

    public string PluginName { get; set; } = TyranoDeployer.PluginName;

    public string PluginVersion { get; set; } = string.Empty;

    public string IndexHtmlRelativePath { get; set; } = TyranoDeployer.IndexHtmlRelativePath;

    public string IndexHtmlShaBefore { get; set; } = string.Empty;

    public string IndexHtmlShaAfter { get; set; } = string.Empty;

    public string InjectedLine { get; set; } = string.Empty;

    public string BackupRelativePath { get; set; } = TyranoDeployer.BackupRelativePath;

    public string BackupSha256 { get; set; } = string.Empty;

    public List<TyranoManifestFile> NewFiles { get; set; } = new();

    public bool RolledBack { get; set; }

    public string? RolledBackAt { get; set; }

    public string RollbackHint { get; set; } = string.Empty;
}

/// <summary>TyranoScript 部署结果。</summary>
public sealed class TyranoDeploymentOutcome
{
    public TyranoManifest Manifest { get; set; } = new();

    public string ManifestPath { get; set; } = string.Empty;

    public string IndexHtmlPath { get; set; } = string.Empty;

    public string BackupPath { get; set; } = string.Empty;

    public bool AlreadyInstalled { get; set; }

    public bool DryRun { get; set; }

    public List<string> Warnings { get; set; } = new();

    public string ToJson() => ForgeJson.Serialize(this);
}

/// <summary>
/// TyranoScript 安装/回滚：复制 <c>data/others/gala11y/GalA11y_Tyrano.js</c>、备份并改写
/// <c>index.html</c>（在 <c>&lt;/body&gt;</c> 前注入 script），写 <c>.gala11y/install-manifest.json</c>。
/// 只写 index.html、data/others/gala11y/**、.gala11y/**，不碰 .ks/音频/图片。
/// </summary>
public static class TyranoDeployer
{
    public const string PluginName = "GalA11y_Tyrano";
    public const string PluginRelativePath = "data/others/gala11y/GalA11y_Tyrano.js";
    public const string IndexHtmlRelativePath = "index.html";
    public const string BackupRelativePath = "index.html.gala11y.bak";
    public const string ManifestDirectoryName = ".gala11y";
    public const string ManifestFileName = "install-manifest.json";
    public const string ManifestKind = "gala11y.tyrano-deploy/1";
    public const string InjectedLine =
        "<script src=\"./data/others/gala11y/GalA11y_Tyrano.js\"></script>";

    /// <summary>注入块的起止标记：生成的 uninstall.ps1 按同一契约识别自己的注入。</summary>
    public const string BeginMarker = "<!-- gala11y:tyrano:begin -->";
    public const string EndMarker = "<!-- gala11y:tyrano:end -->";

    private const string InjectionTagPattern =
        @"<\s*script\b[^>]*gala11y[^>]*>.*?</\s*script\s*>";

    private const string InjectionBlockPattern =
        @"<!--\s*gala11y:tyrano:begin\s*-->.*?<!--\s*gala11y:tyrano:end\s*-->";

    private const string InjectionStrayMarkerPattern =
        @"<!--\s*gala11y:tyrano:(?:begin|end)\s*-->";

    private const string InjectionMarkerPattern =
        @"(?:<\s*script\b[^>]*(?:gala11y|GalA11y)|<!--\s*(?:gala11y|GalA11y))";

    private static readonly Regex InjectionTagRegex = new(
        InjectionTagPattern,
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static readonly Regex InjectionBlockRegex = new(
        InjectionBlockPattern,
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static readonly Regex InjectionStrayMarkerRegex = new(
        InjectionStrayMarkerPattern,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex InjectionMarkerRegex = new(
        InjectionMarkerPattern,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>默认账本路径：&lt;game&gt;/.gala11y/install-manifest.json。</summary>
    public static string DefaultManifestPath(string gameDirectory)
        => Path.Combine(gameDirectory, ManifestDirectoryName, ManifestFileName);

    /// <summary>安装 TyranoScript 语音桥。</summary>
    public static ForgeResult<TyranoDeploymentOutcome> Deploy(
        GameContext context,
        string pluginSourcePath,
        TyranoDeployOptions? options = null)
    {
        options ??= new TyranoDeployOptions();
        var warnings = new List<string>();
        InstallTransaction? transaction = null;
        try
        {
            var gameDirectory = EnsureGameDirectory(context.GameDirectory);
            if (string.IsNullOrWhiteSpace(pluginSourcePath) || !File.Exists(pluginSourcePath))
            {
                return Failure<TyranoDeploymentOutcome>(
                    ForgeErrorCodes.ArtifactMissing,
                    $"找不到插件源文件：{pluginSourcePath}",
                    "用 --plugin 指向生成的 GalA11y_Tyrano.js。");
            }

            var sourceFull = Path.GetFullPath(pluginSourcePath);
            var sourceSha = FileHashes.Sha256File(sourceFull);
            var sourceSize = new FileInfo(sourceFull).Length;

            if (!TryResolve(gameDirectory, IndexHtmlRelativePath, out var indexFull, out var indexError))
            {
                return Failure<TyranoDeploymentOutcome>(indexError!);
            }

            if (!TryResolve(gameDirectory, PluginRelativePath, out var pluginFull, out var pluginError))
            {
                return Failure<TyranoDeploymentOutcome>(pluginError!);
            }

            if (!TryResolve(gameDirectory, BackupRelativePath, out var backupFull, out var backupError))
            {
                return Failure<TyranoDeploymentOutcome>(backupError!);
            }

            var manifestFull = DefaultManifestPath(gameDirectory);
            if (!File.Exists(indexFull))
            {
                return Failure<TyranoDeploymentOutcome>(
                    ForgeErrorCodes.ArtifactMissing,
                    $"找不到 {IndexHtmlRelativePath}：{indexFull}",
                    "确认 --game 指向 TyranoScript 游戏根目录（index.html 与 data/ 同级）。");
            }

            var indexBytes = File.ReadAllBytes(indexFull);
            var shaBefore = FileHashes.Sha256Bytes(indexBytes);
            string indexText;
            bool hasBom;
            try
            {
                hasBom = HasUtf8Bom(indexBytes);
                indexText = DecodeUtf8(indexBytes, hasBom);
            }
            catch (DecoderFallbackException ex)
            {
                return Failure<TyranoDeploymentOutcome>(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"index.html 不是有效 UTF-8：{ex.Message}",
                    "请用 UTF-8 保存 index.html 后再安装。");
            }

            var hasExistingInjection = InjectionMarkerRegex.IsMatch(indexText);
            var previous = LoadPreviousManifest(manifestFull, warnings);
            var previousUsable = previous is { RolledBack: false };

            if (previousUsable)
            {
                var previousEntry = FindNewFile(previous!, PluginRelativePath);
                var installedView =
                    string.Equals(shaBefore, previous!.IndexHtmlShaAfter, StringComparison.OrdinalIgnoreCase)
                    && File.Exists(pluginFull)
                    && string.Equals(FileHashes.Sha256File(pluginFull), previousEntry?.Sha256, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(previousEntry?.Sha256, sourceSha, StringComparison.OrdinalIgnoreCase);
                if (installedView)
                {
                    return ForgeResult<TyranoDeploymentOutcome>.Success(new TyranoDeploymentOutcome
                    {
                        Manifest = previous,
                        ManifestPath = manifestFull,
                        IndexHtmlPath = indexFull,
                        BackupPath = backupFull,
                        AlreadyInstalled = true,
                        DryRun = context.DryRun,
                        Warnings = warnings,
                    });
                }

                if (!options.Force)
                {
                    return Failure<TyranoDeploymentOutcome>(
                        ForgeErrorCodes.ArtifactInvalid,
                        $"目标游戏已有部署账本：{manifestFull}",
                        "先执行 verify --rollback 回滚上一次部署，或加 --force 重新部署（会归档旧账本，保留最初备份基线，不删用户文件）。");
                }
            }

            if (File.Exists(manifestFull) && previous is null && !options.Force)
            {
                return Failure<TyranoDeploymentOutcome>(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"已有部署账本无法读取：{manifestFull}",
                    "加 --force 归档旧账本后接管（不删用户文件），或先手工修复/移走该账本。");
            }

            if (hasExistingInjection && !options.Force && !previousUsable)
            {
                return Failure<TyranoDeploymentOutcome>(
                    ForgeErrorCodes.ArtifactInvalid,
                    "index.html 已包含 GalA11y 注入标记，但缺少本工具账本，无法确定安装前状态。",
                    "确认这是本工具旧安装时，加 --force 接管（会先备份当前 index.html，再规范化注入，不删用户文件）。");
            }

            if (!TryFindInjectionPoint(indexText, out _))
            {
                return Failure<TyranoDeploymentOutcome>(
                    ForgeErrorCodes.ArtifactInvalid,
                    "index.html 里找不到注入点 </body>，未写入任何文件。",
                    "确认这是 TyranoScript 的入口 index.html；若页面结构不同，请手工加回 </body> 后重试。");
            }

            var contentText = hasExistingInjection ? RemoveInjectionTags(indexText) : indexText;
            var eol = DetectEol(contentText);
            var injectionBlock = string.Concat(BeginMarker, eol, InjectedLine, eol, EndMarker);
            var injectedText = InjectBeforeBodyClose(contentText, injectionBlock);
            var injectedBytes = EncodeUtf8(injectedText, hasBom);
            var shaAfter = FileHashes.Sha256Bytes(injectedBytes);

            // 旧账本可正常读取时沿用最初基线（首次安装前状态），保证 --force 重装后回滚仍回到最初。
            var reusePreviousBaseline = previousUsable
                && IsHash(previous!.IndexHtmlShaBefore)
                && File.Exists(backupFull)
                && string.Equals(FileHashes.Sha256File(backupFull), previous.IndexHtmlShaBefore, StringComparison.OrdinalIgnoreCase);
            var baselineSha = reusePreviousBaseline ? previous!.IndexHtmlShaBefore : shaBefore;
            var backupSha = baselineSha;

            if (previous is not null && !reusePreviousBaseline && !options.Force && !previous.RolledBack)
            {
                return Failure<TyranoDeploymentOutcome>(
                    ForgeErrorCodes.ArtifactInvalid,
                    "旧账本要求的最初备份不存在或哈希不一致，无法安全保留回滚基线。",
                    "加 --force 接管（以当前 index.html 为新基线，旧账本归档），或手工恢复 index.html.gala11y.bak 后重试。");
            }

            var deploymentId = string.IsNullOrWhiteSpace(options.DeploymentId)
                ? "dep-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" +
                  Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..8]
                : options.DeploymentId!;
            var pluginVersion = string.IsNullOrWhiteSpace(options.PluginVersion)
                ? ForgeInfo.Version
                : options.PluginVersion!;

            var manifest = BuildManifest(
                context,
                gameDirectory,
                deploymentId,
                pluginVersion,
                shaBefore,
                shaAfter,
                baselineSha,
                backupSha,
                sourceSha,
                sourceSize,
                warnings);

            if (context.DryRun)
            {
                return ForgeResult<TyranoDeploymentOutcome>.Success(new TyranoDeploymentOutcome
                {
                    Manifest = manifest,
                    ManifestPath = manifestFull,
                    IndexHtmlPath = indexFull,
                    BackupPath = backupFull,
                    DryRun = true,
                    Warnings = warnings,
                });
            }

            var pluginExisted = File.Exists(pluginFull);
            var pluginSame = pluginExisted && string.Equals(FileHashes.Sha256File(pluginFull), sourceSha, StringComparison.OrdinalIgnoreCase);

            // 写盘前冲突预检：保证失败时不留下半装状态。
            if (pluginExisted && !pluginSame && !options.Force)
            {
                return Failure<TyranoDeploymentOutcome>(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"已存在内容不同的插件文件：{pluginFull}",
                    "加 --force 归档旧插件后重新部署（不删用户文件）。");
            }

            if (!reusePreviousBaseline && File.Exists(backupFull))
            {
                var existingBackupSha = FileHashes.Sha256File(backupFull);
                if (!string.Equals(existingBackupSha, shaBefore, StringComparison.OrdinalIgnoreCase) && !options.Force)
                {
                    return Failure<TyranoDeploymentOutcome>(
                        ForgeErrorCodes.ArtifactInvalid,
                        $"已存在与当前 index.html 不一致的备份：{backupFull}",
                        "确认要归档旧备份并重建时加 --force。");
                }
            }

            bool backupCreated = false;
            bool indexWritten = false;
            bool pluginWritten = false;
            bool manifestWritten = false;
            string? archivedPluginFull = null;
            string? previousArchiveFull = null;

            // 0.2.90 WAL：写游戏目录前先持久化计划与安装前字节；崩溃后不依赖账本也能还原。
            var pluginShaBeforeCurrent = pluginExisted ? FileHashes.Sha256File(pluginFull) : null;
            var transactionWorkspace = new ForgeWorkspace(context.WorkspaceRoot, gameDirectory);
            var transactionResult = InstallTransactionBridge.Begin(
                transactionWorkspace,
                gameDirectory,
                "tyranoscript",
                deploymentId,
                manifestFull,
                new[]
                {
                    new InstallTransactionEntry
                    {
                        RelativePath = IndexHtmlRelativePath,
                        Action = DeployFileAction.Replace,
                        ExistedBefore = true,
                        Sha256Before = shaBefore,
                        Sha256After = shaAfter,
                        SizeBefore = indexBytes.LongLength,
                        SizeAfter = injectedBytes.LongLength,
                    },
                    new InstallTransactionEntry
                    {
                        RelativePath = PluginRelativePath,
                        Action = pluginExisted ? DeployFileAction.Replace : DeployFileAction.Add,
                        ExistedBefore = pluginExisted,
                        Sha256Before = pluginShaBeforeCurrent,
                        Sha256After = sourceSha,
                        SizeBefore = pluginExisted ? new FileInfo(pluginFull).Length : 0,
                        SizeAfter = sourceSize,
                    },
                },
                null);
            if (!transactionResult.Ok || transactionResult.Value is null)
            {
                return Failure<TyranoDeploymentOutcome>(transactionResult.Error!);
            }

            transaction = transactionResult.Value;

            try
            {
                previousArchiveFull = ArchivePreviousManifest(manifestFull, warnings);

                if (!reusePreviousBaseline)
                {
                    var backupResult = EnsureIndexBackup(backupFull, indexBytes, shaBefore, options.Force, warnings);
                    if (!backupResult.Ok)
                    {
                        InstallTransactionBridge.MarkAfterRollback(transaction, true, "index.html 备份失败");
                        return Failure<TyranoDeploymentOutcome>(backupResult.Error!);
                    }

                    backupCreated = backupResult.Value;
                }

                if (pluginExisted && !pluginSame)
                {
                    archivedPluginFull = UniqueArchivePath(pluginFull, 0);
                    File.Move(pluginFull, archivedPluginFull);
                    warnings.Add($"已归档旧插件：{archivedPluginFull}");
                }

                if (!pluginSame)
                {
                    transaction.BeforeWrite(PluginRelativePath);
                    WriteAtomic(pluginFull, File.ReadAllBytes(sourceFull));
                    transaction.AfterWrite(PluginRelativePath, sourceSha);
                    options.Observer?.OnFileWritten(PluginRelativePath, sourceSha, 1, 2);
                    pluginWritten = true;
                }

                if (!string.Equals(shaAfter, shaBefore, StringComparison.OrdinalIgnoreCase) || !File.Exists(indexFull))
                {
                    transaction.BeforeWrite(IndexHtmlRelativePath);
                    WriteAtomic(indexFull, injectedBytes);
                    transaction.AfterWrite(IndexHtmlRelativePath, shaAfter);
                    options.Observer?.OnFileWritten(IndexHtmlRelativePath, shaAfter, 2, 2);
                    indexWritten = true;
                }

                WriteAtomic(manifestFull, EncodeUtf8(ForgeJson.Serialize(manifest), withBom: false));
                manifestWritten = true;
            }
            catch (Exception ex) when (IsIo(ex))
            {
                try
                {
                    if (previousArchiveFull is not null && File.Exists(previousArchiveFull) && !File.Exists(manifestFull))
                    {
                        File.Move(previousArchiveFull, manifestFull, overwrite: true);
                    }
                }
                catch (Exception restoreEx) when (IsIo(restoreEx))
                {
                    warnings.Add($"安装失败后还原旧账本失败：{restoreEx.Message}，原账本在 {previousArchiveFull}");
                }

                var warningsBeforeRestore = warnings.Count;
                RestoreAfterFailedInstall(
                    indexFull,
                    backupFull,
                    pluginFull,
                    archivedPluginFull,
                    pluginWritten,
                    indexWritten,
                    backupCreated,
                    manifestWritten,
                    warnings);
                InstallTransactionBridge.MarkAfterRollback(
                    transaction,
                    warnings.Count == warningsBeforeRestore,
                    $"写入 TyranoScript 部署文件失败：{ex.Message}");
                return Failure<TyranoDeploymentOutcome>(
                    ForgeErrorCodes.Io,
                    $"写入 TyranoScript 部署文件失败：{ex.Message}",
                    "已尽力还原 index.html 与插件；请检查目录权限后重试。");
            }

            var commitError = InstallTransactionBridge.Commit(
                transaction,
                manifestFull,
                null);
            if (commitError is not null)
            {
                return Failure<TyranoDeploymentOutcome>(commitError);
            }

            return ForgeResult<TyranoDeploymentOutcome>.Success(new TyranoDeploymentOutcome
            {
                Manifest = manifest,
                ManifestPath = manifestFull,
                IndexHtmlPath = indexFull,
                BackupPath = backupFull,
                DryRun = false,
                Warnings = warnings,
            });
        }
        catch (ForgePathException ex)
        {
            transaction?.MarkNeedsManual("路径异常：" + ex.Error.Message);
            return Failure<TyranoDeploymentOutcome>(ex.Error);
        }
        catch (Exception ex) when (IsIo(ex))
        {
            transaction?.MarkNeedsManual("部署异常：" + ex.Message);
            return Failure<TyranoDeploymentOutcome>(
                ForgeErrorCodes.Io,
                $"TyranoScript 部署失败：{ex.Message}",
                "检查游戏目录权限与磁盘空间后重试。");
        }
        finally
        {
            transaction?.Dispose();
        }
    }

    /// <summary>异步包装。</summary>
    public static Task<ForgeResult<TyranoDeploymentOutcome>> DeployAsync(
        GameContext context,
        string pluginSourcePath,
        TyranoDeployOptions? options = null)
        => Task.FromResult(Deploy(context, pluginSourcePath, options));

    /// <summary>按默认账本回滚。</summary>
    public static ForgeResult<RollbackReport> Rollback(GameContext context, RollbackOptions? options = null)
    {
        var gameDirectory = EnsureGameDirectory(context.GameDirectory);
        return RollbackFromFile(context, DefaultManifestPath(gameDirectory), options);
    }

    /// <summary>按指定账本回滚；账本不存在或已回滚时返回 AlreadyClean（幂等）。</summary>
    public static ForgeResult<RollbackReport> RollbackFromFile(
        GameContext context,
        string manifestPath,
        RollbackOptions? options = null)
    {
        options ??= new RollbackOptions();
        var warnings = new List<string>();
        try
        {
            var gameDirectory = EnsureGameDirectory(context.GameDirectory);
            if (string.IsNullOrWhiteSpace(manifestPath))
            {
                return Failure<RollbackReport>(ForgeErrorCodes.ArgumentInvalid, "缺少账本路径。");
            }

            var manifestFull = Path.GetFullPath(manifestPath);
            if (!PathSafety.IsUnder(gameDirectory, manifestFull))
            {
                return Failure<RollbackReport>(
                    ForgeErrorCodes.PathUnsafe,
                    $"账本路径不在游戏目录内：{manifestFull}",
                    "只允许回滚当前游戏的 .gala11y/install-manifest.json。");
            }

            if (!File.Exists(manifestFull))
            {
                return ForgeResult<RollbackReport>.Success(new RollbackReport
                {
                    GameDirectory = gameDirectory,
                    WorkspaceRoot = context.WorkspaceRoot,
                    ManifestPath = manifestFull,
                    DryRun = context.DryRun,
                    AlreadyClean = true,
                    Ok = true,
                    Warnings = warnings,
                });
            }

            var loaded = LoadManifest(manifestFull);
            if (!loaded.Ok)
            {
                return Failure<RollbackReport>(loaded.Error!);
            }

            var manifest = loaded.Value!;
            if (!string.Equals(manifest.Family, "tyranoscript", StringComparison.OrdinalIgnoreCase))
            {
                return Failure<RollbackReport>(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"账本 family 不是 tyranoscript：{manifest.Family}",
                    "确认回滚的是 TyranoScript 安装账本。");
            }

            if (!string.IsNullOrWhiteSpace(manifest.WorkspacePath) &&
                !string.IsNullOrWhiteSpace(context.WorkspaceRoot) &&
                !PathGuard.SamePath(manifest.WorkspacePath, context.WorkspaceRoot))
            {
                return Failure<RollbackReport>(
                    ForgeErrorCodes.PathUnsafe,
                    $"账本属于工作区 {manifest.WorkspacePath}，当前工作区是 {context.WorkspaceRoot}；复制/移动工作区后账本不能直接复用。",
                    "用原工作区回滚；或删除当前游戏的 .gala11y/install-manifest.json 后重新安装。");
            }

            if (!string.IsNullOrWhiteSpace(manifest.GamePath) && !PathGuard.SamePath(manifest.GamePath, gameDirectory))
            {
                return Failure<RollbackReport>(
                    ForgeErrorCodes.PathUnsafe,
                    $"账本属于游戏目录 {manifest.GamePath}，当前游戏目录是 {gameDirectory}；复制/移动游戏目录后账本不能直接复用。",
                    "用原游戏目录回滚；或删除当前游戏的 .gala11y/install-manifest.json 后重新安装。");
            }

            if (manifest.RolledBack)
            {
                warnings.Add("该账本已标记为已回滚，跳过重复回滚。");
                return ForgeResult<RollbackReport>.Success(new RollbackReport
                {
                    DeploymentId = manifest.DeploymentId,
                    GameDirectory = gameDirectory,
                    WorkspaceRoot = context.WorkspaceRoot,
                    ManifestPath = manifestFull,
                    DryRun = context.DryRun,
                    AlreadyClean = true,
                    Ok = true,
                    Warnings = warnings,
                });
            }

            if (!TryResolve(gameDirectory, manifest.IndexHtmlRelativePath, out var indexFull, out var indexError))
            {
                return Failure<RollbackReport>(indexError!);
            }

            if (!TryResolve(gameDirectory, PluginRelativePath, out var pluginFull, out var pluginError))
            {
                return Failure<RollbackReport>(pluginError!);
            }

            if (!TryResolve(gameDirectory, manifest.BackupRelativePath, out var backupFull, out var backupError))
            {
                return Failure<RollbackReport>(backupError!);
            }

            if (!File.Exists(backupFull))
            {
                return Failure<RollbackReport>(
                    ForgeErrorCodes.ArtifactMissing,
                    $"回滚备份不存在：{backupFull}",
                    "备份可能已被移动/删除；无法安全还原 index.html。");
            }

            var backupSha = FileHashes.Sha256File(backupFull);
            if (!string.Equals(backupSha, manifest.IndexHtmlShaBefore, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(backupSha, manifest.BackupSha256, StringComparison.OrdinalIgnoreCase))
            {
                return Failure<RollbackReport>(
                    ForgeErrorCodes.ArtifactInvalid,
                    "备份 index.html.gala11y.bak 的 SHA 与账本不一致，拒绝回滚。",
                    "备份可能被修改；请手工核对备份内容后处理。");
            }

            string? indexShaCurrent = File.Exists(indexFull) ? FileHashes.Sha256File(indexFull) : null;
            var indexModified = !string.Equals(indexShaCurrent, manifest.IndexHtmlShaAfter, StringComparison.OrdinalIgnoreCase);
            if (indexModified && !options.Force)
            {
                return Failure<RollbackReport>(
                    ForgeErrorCodes.ArtifactInvalid,
                    "index.html 在安装后被修改（SHA 与安装后不一致），拒绝回滚以免覆盖手改内容。",
                    "确认要放弃这些修改时加 --force 回滚。");
            }

            var pluginEntry = FindNewFile(manifest, PluginRelativePath);
            var pluginExists = File.Exists(pluginFull);
            var pluginModified = pluginExists
                && !string.Equals(FileHashes.Sha256File(pluginFull), pluginEntry?.Sha256, StringComparison.OrdinalIgnoreCase);
            if (pluginModified && !options.Force)
            {
                return Failure<RollbackReport>(
                    ForgeErrorCodes.ArtifactInvalid,
                    "插件文件在安装后被修改，拒绝直接删除。",
                    "确认要删除修改过的插件时加 --force 回滚。");
            }

            var report = new RollbackReport
            {
                DeploymentId = manifest.DeploymentId,
                GameDirectory = gameDirectory,
                WorkspaceRoot = context.WorkspaceRoot,
                ManifestPath = manifestFull,
                DryRun = context.DryRun,
                Ok = true,
            };

            var order = 0;
            report.Actions.Add(new RollbackAction
            {
                Order = order++,
                Action = DeployRollbackAction.Restore,
                RelativePath = manifest.IndexHtmlRelativePath,
                BackupPath = manifest.BackupRelativePath,
                Outcome = "planned",
                Sha256Expected = manifest.IndexHtmlShaBefore,
                Sha256Actual = backupSha,
            });
            if (pluginExists)
            {
                report.Actions.Add(new RollbackAction
                {
                    Order = order++,
                    Action = DeployRollbackAction.Delete,
                    RelativePath = PluginRelativePath,
                    Outcome = "planned",
                    Sha256Expected = pluginEntry?.Sha256,
                    Sha256Actual = pluginModified ? FileHashes.Sha256File(pluginFull) : pluginEntry?.Sha256,
                });
            }

            if (context.DryRun)
            {
                report.DryRun = true;
                foreach (var action in report.Actions)
                {
                    action.Outcome = "planned";
                }

                return ForgeResult<RollbackReport>.Success(report);
            }

            try
            {
                WriteAtomic(indexFull, File.ReadAllBytes(backupFull));
                report.RestoredFiles.Add(manifest.IndexHtmlRelativePath);
                report.Actions[0].Outcome = "restored";

                if (pluginExists)
                {
                    File.Delete(pluginFull);
                    report.DeletedFiles.Add(PluginRelativePath);
                    report.Actions.First(action => action.Action == DeployRollbackAction.Delete).Outcome = "deleted";
                }

                File.Delete(backupFull);
                report.DeletedFiles.Add(manifest.BackupRelativePath);

                File.Delete(manifestFull);
                report.DeletedFiles.Add(ManifestDirectoryName + "/" + ManifestFileName);

                if (Directory.Exists(Path.GetDirectoryName(pluginFull)!))
                {
                    var pluginDirectory = Path.GetDirectoryName(pluginFull)!;
                    if (!Directory.EnumerateFileSystemEntries(pluginDirectory).Any())
                    {
                        Directory.Delete(pluginDirectory, recursive: false);
                        report.CleanedDirectories.Add(PluginRelativePath[..PluginRelativePath.LastIndexOf('/')]);
                        var othersDirectory = Path.GetDirectoryName(pluginDirectory)!;
                        if (Directory.Exists(othersDirectory) && !Directory.EnumerateFileSystemEntries(othersDirectory).Any())
                        {
                            Directory.Delete(othersDirectory, recursive: false);
                        }
                    }
                }

                var manifestDirectory = Path.GetDirectoryName(manifestFull)!;
                if (Directory.Exists(manifestDirectory) && !Directory.EnumerateFileSystemEntries(manifestDirectory).Any())
                {
                    Directory.Delete(manifestDirectory, recursive: false);
                    report.CleanedDirectories.Add(ManifestDirectoryName);
                }
            }
            catch (Exception ex) when (IsIo(ex))
            {
                report.Ok = false;
                report.Errors.Add($"回滚写入失败：{ex.Message}");
                if (!report.RestoredFiles.Contains(manifest.IndexHtmlRelativePath))
                {
                    report.Warnings.Add("index.html 可能未完全还原；请用 index.html.gala11y.bak 手工恢复。");
                }

                return ForgeResult<RollbackReport>.Success(report);
            }

            return ForgeResult<RollbackReport>.Success(report);
        }
        catch (ForgePathException ex)
        {
            return Failure<RollbackReport>(ex.Error);
        }
        catch (Exception ex) when (IsIo(ex))
        {
            return Failure<RollbackReport>(
                ForgeErrorCodes.Io,
                $"TyranoScript 回滚失败：{ex.Message}",
                "检查游戏目录权限后重试。");
        }
    }

    private static TyranoManifest BuildManifest(
        GameContext context,
        string gameDirectory,
        string deploymentId,
        string pluginVersion,
        string shaBefore,
        string shaAfter,
        string baselineSha,
        string backupSha,
        string pluginSha,
        long pluginSize,
        List<string> warnings)
    {
        if (!string.Equals(baselineSha, shaBefore, StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add("本次 --force 重新部署沿用最初安装前的 index.html 备份作为回滚基线。");
        }

        return new TyranoManifest
        {
            SchemaVersion = 1,
            Kind = ManifestKind,
            DeploymentId = deploymentId,
            Family = "tyranoscript",
            GamePath = gameDirectory,
            WorkspacePath = context.WorkspaceRoot ?? string.Empty,
            CreatedAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            PluginName = PluginName,
            PluginVersion = pluginVersion,
            IndexHtmlRelativePath = IndexHtmlRelativePath,
            IndexHtmlShaBefore = baselineSha,
            IndexHtmlShaAfter = shaAfter,
            InjectedLine = InjectedLine,
            BackupRelativePath = BackupRelativePath,
            BackupSha256 = backupSha,
            NewFiles = new List<TyranoManifestFile>
            {
                new()
                {
                    RelativePath = PluginRelativePath,
                    Sha256 = pluginSha,
                    Size = pluginSize,
                },
            },
            RollbackHint = "verify --rollback 会还原 index.html、删除本插件与账本；重复回滚幂等。",
        };
    }

    private static TyranoManifest? LoadPreviousManifest(string manifestFull, List<string> warnings)
    {
        if (!File.Exists(manifestFull))
        {
            return null;
        }

        var loaded = LoadManifest(manifestFull);
        if (loaded.Ok)
        {
            return loaded.Value;
        }

        warnings.Add($"旧账本无法读取，--force 将按接管处理（不合并旧基线）：{loaded.Error?.Message}");
        return null;
    }

    private static string? ArchivePreviousManifest(string manifestFull, List<string> warnings)
    {
        // 只要旧账本存在就归档：--force 重新部署时旧账本不能静默丢弃，供审计追溯。
        if (!File.Exists(manifestFull))
        {
            return null;
        }

        try
        {
            var archived = UniqueArchivePath(manifestFull, 0);
            File.Move(manifestFull, archived);
            warnings.Add($"已归档旧账本：{archived}");
            return archived;
        }
        catch (Exception ex) when (IsIo(ex))
        {
            warnings.Add($"归档旧账本失败：{ex.Message}");
            return null;
        }
    }

    private static ForgeResult<bool> EnsureIndexBackup(
        string backupFull,
        byte[] originalBytes,
        string shaBefore,
        bool force,
        List<string> warnings)
    {
        if (File.Exists(backupFull))
        {
            var existingSha = FileHashes.Sha256File(backupFull);
            if (string.Equals(existingSha, shaBefore, StringComparison.OrdinalIgnoreCase))
            {
                return ForgeResult<bool>.Success(false);
            }

            if (!force)
            {
                return ForgeResult<bool>.Failure(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"已存在与当前 index.html 不一致的备份：{backupFull}",
                    "确认要归档旧备份并重建时加 --force。");
            }

            var archived = UniqueArchivePath(backupFull, 0);
            File.Move(backupFull, archived);
            warnings.Add($"已归档旧备份：{archived}");
        }

        WriteAtomic(backupFull, originalBytes);
        return ForgeResult<bool>.Success(true);
    }

    private static void RestoreAfterFailedInstall(
        string indexFull,
        string backupFull,
        string pluginFull,
        string? archivedPluginFull,
        bool pluginWritten,
        bool indexWritten,
        bool backupCreated,
        bool manifestWritten,
        List<string> warnings)
    {
        try
        {
            if ((indexWritten || backupCreated) && File.Exists(backupFull))
            {
                WriteAtomic(indexFull, File.ReadAllBytes(backupFull));
            }
        }
        catch (Exception ex) when (IsIo(ex))
        {
            warnings.Add($"安装失败后还原 index.html 失败：{ex.Message}，请用 {backupFull} 手工恢复。");
        }

        try
        {
            if (pluginWritten)
            {
                if (archivedPluginFull is not null && File.Exists(archivedPluginFull))
                {
                    File.Move(archivedPluginFull, pluginFull, overwrite: true);
                }
                else if (File.Exists(pluginFull))
                {
                    File.Delete(pluginFull);
                }
            }
        }
        catch (Exception ex) when (IsIo(ex))
        {
            warnings.Add($"安装失败后还原插件失败：{ex.Message}");
        }

        try
        {
            if (manifestWritten && File.Exists(Path.Combine(Path.GetDirectoryName(indexFull)!, ManifestDirectoryName, ManifestFileName)))
            {
                File.Delete(Path.Combine(Path.GetDirectoryName(indexFull)!, ManifestDirectoryName, ManifestFileName));
            }
        }
        catch (Exception ex) when (IsIo(ex))
        {
            warnings.Add($"安装失败后清理账本失败：{ex.Message}");
        }
    }

    private static ForgeResult<TyranoManifest> LoadManifest(string manifestFull)
    {
        string text;
        try
        {
            text = File.ReadAllText(manifestFull, new UTF8Encoding(false, true));
        }
        catch (DecoderFallbackException ex)
        {
            return ForgeResult<TyranoManifest>.Failure(
                ForgeErrorCodes.ArtifactInvalid,
                $"部署账本不是有效 UTF-8：{ex.Message}");
        }
        catch (Exception ex) when (IsIo(ex))
        {
            return ForgeResult<TyranoManifest>.Failure(
                ForgeErrorCodes.Io,
                $"读取 TyranoScript 部署账本失败：{ex.Message}");
        }

        TyranoManifest? manifest;
        try
        {
            manifest = ForgeJson.Deserialize<TyranoManifest>(text);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException)
        {
            return ForgeResult<TyranoManifest>.Failure(
                ForgeErrorCodes.ArtifactInvalid,
                $"部署账本 JSON 无效：{ex.Message}",
                "删除 .gala11y/install-manifest.json 后重新安装，或从备份恢复。");
        }

        if (manifest is null)
        {
            return ForgeResult<TyranoManifest>.Failure(
                ForgeErrorCodes.ArtifactInvalid,
                "部署账本为空。",
                "删除 .gala11y/install-manifest.json 后重新安装。");
        }

        if (!string.Equals(manifest.Kind, ManifestKind, StringComparison.Ordinal) ||
            !string.Equals(manifest.Family, "tyranoscript", StringComparison.OrdinalIgnoreCase))
        {
            return ForgeResult<TyranoManifest>.Failure(
                ForgeErrorCodes.ArtifactInvalid,
                $"部署账本类型不支持：kind={manifest.Kind}, family={manifest.Family}",
                "确认回滚的是 TyranoScript 安装账本。");
        }

        if (!IsHash(manifest.IndexHtmlShaBefore) ||
            !IsHash(manifest.IndexHtmlShaAfter) ||
            !IsHash(manifest.BackupSha256))
        {
            return ForgeResult<TyranoManifest>.Failure(
                ForgeErrorCodes.ArtifactInvalid,
                "部署账本缺少有效的 index.html SHA-256 字段。",
                "删除 .gala11y/install-manifest.json 后重新安装。");
        }

        if (manifest.NewFiles is null || manifest.NewFiles.Count == 0 ||
            FindNewFile(manifest, PluginRelativePath) is null)
        {
            return ForgeResult<TyranoManifest>.Failure(
                ForgeErrorCodes.ArtifactInvalid,
                "部署账本缺少新增文件列表或插件条目。",
                "删除 .gala11y/install-manifest.json 后重新安装。");
        }

        return ForgeResult<TyranoManifest>.Success(manifest);
    }

    private static TyranoManifestFile? FindNewFile(TyranoManifest manifest, string relativePath)
        => manifest.NewFiles?.FirstOrDefault(file =>
            string.Equals(file.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// R10-P1-01：账本缺失时扫描本工具在 TyranoScript 游戏里的残留（只读）。
    /// 返回存在的相对路径列表；空列表表示确实没有本工具残留。
    /// </summary>
    public static List<string> FindResiduals(string gameDirectory)
    {
        var residuals = new List<string>();
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return residuals;
        }

        if (TryResolve(gameDirectory, IndexHtmlRelativePath, out var indexFull, out _) &&
            File.Exists(indexFull) &&
            ContainsInjection(indexFull))
        {
            residuals.Add(IndexHtmlRelativePath);
        }

        if (TryResolve(gameDirectory, PluginRelativePath, out var pluginFull, out _) && File.Exists(pluginFull))
        {
            residuals.Add(PluginRelativePath);
        }

        if (TryResolve(gameDirectory, BackupRelativePath, out var backupFull, out _) && File.Exists(backupFull))
        {
            residuals.Add(BackupRelativePath);
        }

        return residuals;
    }

    /// <summary>index.html 是否含本工具的注入标记（只读）。</summary>
    public static bool ContainsInjection(string indexHtmlPath)
    {
        try
        {
            return InjectionMarkerRegex.IsMatch(File.ReadAllText(indexHtmlPath, Encoding.UTF8));
        }
        catch (Exception ex) when (IsIo(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// R10-P1-01：账本缺失但检测到残留时，--force 的接管回滚。
    /// 先用 index.html.gala11y.bak 还原 index.html（覆盖前另存当前文件），再删除本工具新增的插件文件；
    /// 缺少备份时明确拒绝，不做不可恢复的改写。
    /// </summary>
    public static ForgeResult<RollbackReport> TakeoverResiduals(GameContext context, RollbackOptions? options = null)
    {
        options ??= new RollbackOptions();
        string gameDirectory;
        try
        {
            gameDirectory = EnsureGameDirectory(context.GameDirectory);
        }
        catch (ForgePathException ex)
        {
            return Failure<RollbackReport>(ex.Error);
        }

        var report = new RollbackReport
        {
            GameDirectory = gameDirectory,
            WorkspaceRoot = context.WorkspaceRoot,
            ManifestPath = DefaultManifestPath(gameDirectory),
        };

        if (!TryResolve(gameDirectory, IndexHtmlRelativePath, out var indexFull, out var indexError))
        {
            return Failure<RollbackReport>(indexError!);
        }

        if (!TryResolve(gameDirectory, PluginRelativePath, out var pluginFull, out var pluginError))
        {
            return Failure<RollbackReport>(pluginError!);
        }

        if (!TryResolve(gameDirectory, BackupRelativePath, out var backupFull, out var backupError))
        {
            return Failure<RollbackReport>(backupError!);
        }

        var injection = File.Exists(indexFull) && ContainsInjection(indexFull);

        if (injection)
        {
            if (!File.Exists(backupFull))
            {
                return Failure<RollbackReport>(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"检测到 index.html 里的 GalA11y 注入，但缺少备份 {BackupRelativePath}，无法自动、安全地还原。",
                    "人工删除 index.html 中的 GalA11y_Tyrano 脚本行，或从你自己的备份恢复；确认后再运行 verify --rollback。");
            }

            var guardFull = indexFull + ".gala11y.before-force.bak";
            try
            {
                File.Copy(indexFull, guardFull, overwrite: true);
                File.Copy(backupFull, indexFull, overwrite: true);
                report.RestoredFiles.Add(IndexHtmlRelativePath);
            }
            catch (Exception ex) when (IsIo(ex))
            {
                return Failure<RollbackReport>(ForgeErrorCodes.Io, $"接管还原 index.html 失败：{ex.Message}", "关闭游戏/编辑器后重试。");
            }
        }
        else if (!File.Exists(indexFull) && File.Exists(backupFull))
        {
            try
            {
                File.Copy(backupFull, indexFull, overwrite: false);
                report.RestoredFiles.Add(IndexHtmlRelativePath);
            }
            catch (Exception ex) when (IsIo(ex))
            {
                return Failure<RollbackReport>(ForgeErrorCodes.Io, $"从残留备份恢复 index.html 失败：{ex.Message}");
            }
        }

        if (File.Exists(pluginFull))
        {
            try
            {
                File.Delete(pluginFull);
                report.DeletedFiles.Add(PluginRelativePath);
            }
            catch (Exception ex) when (IsIo(ex))
            {
                return Failure<RollbackReport>(ForgeErrorCodes.Io, $"删除插件文件失败：{ex.Message}");
            }
        }

        try
        {
            if (File.Exists(backupFull) && (injection || report.RestoredFiles.Contains(IndexHtmlRelativePath)))
            {
                File.Delete(backupFull);
                report.DeletedFiles.Add(BackupRelativePath);
            }

            var pluginDirectory = Path.GetDirectoryName(pluginFull);
            if (pluginDirectory is not null &&
                Directory.Exists(pluginDirectory) &&
                !Directory.EnumerateFileSystemEntries(pluginDirectory).Any())
            {
                Directory.Delete(pluginDirectory);
                report.CleanedDirectories.Add("data/others/gala11y");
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
            + (injection ? " 覆盖前的 index.html 已另存为 index.html.gala11y.before-force.bak。" : string.Empty));
        return ForgeResult<RollbackReport>.Success(report);
    }
    private static bool TryFindInjectionPoint(string text, out int position)
    {
        position = text.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        return position >= 0;
    }

    private static string InjectBeforeBodyClose(string text, string line)
    {
        var bodyIndex = text.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        if (bodyIndex < 0)
        {
            return text;
        }

        var eol = DetectEol(text);
        var lineStart = bodyIndex;
        var newlineIndex = text.LastIndexOf('\n', Math.Max(0, bodyIndex - 1));
        if (newlineIndex >= 0)
        {
            lineStart = newlineIndex + 1;
        }

        var between = text[lineStart..bodyIndex];
        if (between.Length > 0 && between.All(char.IsWhiteSpace))
        {
            return string.Concat(text[..lineStart], between, line, eol, text[lineStart..]);
        }

        return string.Concat(text[..bodyIndex], line, eol, text[bodyIndex..]);
    }

    private static string RemoveInjectionTags(string text)
    {
        // 先删带标记的完整注入块，再删旧版无标记的 script 标签，最后清掉孤立标记注释。
        var cleaned = InjectionBlockRegex.Replace(text, string.Empty);
        cleaned = InjectionTagRegex.Replace(cleaned, string.Empty);
        return InjectionStrayMarkerRegex.Replace(cleaned, string.Empty);
    }

    private static string DetectEol(string text)
        => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    private static bool HasUtf8Bom(byte[] bytes)
        => bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

    private static string DecodeUtf8(byte[] bytes, bool hasBom)
        => new UTF8Encoding(false, true).GetString(bytes, hasBom ? 3 : 0, hasBom ? bytes.Length - 3 : bytes.Length);

    private static byte[] EncodeUtf8(string text, bool withBom)
    {
        var body = new UTF8Encoding(false, true).GetBytes(text);
        if (!withBom)
        {
            return body;
        }

        var bytes = new byte[body.Length + 3];
        bytes[0] = 0xEF;
        bytes[1] = 0xBB;
        bytes[2] = 0xBF;
        Buffer.BlockCopy(body, 0, bytes, 3, body.Length);
        return bytes;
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

    private static string UniqueArchivePath(string path, int ordinal)
    {
        var directory = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        while (true)
        {
            var suffix = ordinal == 0
                ? string.Empty
                : "-" + ordinal.ToString(CultureInfo.InvariantCulture);
            var candidate = Path.Combine(
                directory,
                name + ".gala11y." + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) +
                suffix + ".bak" + extension);
            if (!File.Exists(candidate))
            {
                return candidate;
            }

            ordinal++;
        }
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
                "用 --game 指定 TyranoScript 游戏根目录（含 index.html 与 data/）。"));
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

    private static bool IsIo(Exception exception)
        => exception is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException;

    private static ForgeResult<T> Failure<T>(ForgeError error)
        => ForgeResult<T>.Failure(error);

    private static ForgeResult<T> Failure<T>(string code, string message, string? suggestion = null)
        => ForgeResult<T>.Failure(code, message, suggestion);
}

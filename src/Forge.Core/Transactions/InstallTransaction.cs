using System.Globalization;
using System.Text;
using System.Text.Json;
using GalA11yForge.Core.Abstractions;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Core.Transactions;

/// <summary>journal 写入抽象。默认实现是追加写 + 每行刷盘；测试可注入失败实现验证中止语义。</summary>
public interface IInstallTransactionJournal : IDisposable
{
    void Append(InstallTransactionJournalEvent journalEvent);
}

/// <summary>
/// 统一安装事务（Write-Ahead Log）。
///
/// 顺序不可颠倒：
/// 1) 校验计划 → 2) 复制安装前字节并校验哈希 → 3) txn.json 与 journal 落盘（Prepared）
/// → 4) 每个文件写前 journal "write-begin" → 5) 写后 journal "write-end" + 哈希
/// → 6) 账本保存后 journal "manifest" → 7) Commit（终态）。
///
/// 任何一步在写游戏目录之前失败都返回失败且不碰游戏文件；写入阶段崩溃则由
/// <see cref="InstallTransactionRecovery"/> 用 txn.json + backups 还原。
/// </summary>
public sealed class InstallTransaction : IDisposable
{
    private readonly ForgeWorkspace _workspace;
    private readonly InstallTransactionDocument _document;
    private readonly IInstallTransactionJournal _journal;
    private readonly FileStream _lock;
    private bool _disposed;

    private InstallTransaction(
        ForgeWorkspace workspace,
        InstallTransactionDocument document,
        IInstallTransactionJournal journal,
        FileStream lockStream)
    {
        _workspace = workspace;
        _document = document;
        _journal = journal;
        _lock = lockStream;
    }

    public InstallTransactionDocument Document => _document;

    public string TransactionId => _document.TransactionId;

    public string DirectoryPath => Path.Combine(InstallTransactionPaths.TransactionsRoot(_workspace.RootPath), _document.TransactionId);

    /// <summary>
    /// 开始事务。若同一游戏已有未完成事务，返回 E_TRANSACTION_OPEN，要求先恢复（绝不叠着写）。
    /// </summary>
    public static ForgeResult<InstallTransaction> Begin(
        ForgeWorkspace workspace,
        string gameDirectory,
        string engine,
        string deploymentId,
        string? manifestPath,
        IEnumerable<InstallTransactionEntry> entries,
        IFlowLogger? logger = null,
        IInstallTransactionJournal? journal = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        if (string.IsNullOrWhiteSpace(gameDirectory))
        {
            return ForgeResult<InstallTransaction>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid, "缺少游戏目录。", "用 --game 指定游戏目录。"));
        }

        string game;
        try
        {
            game = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ForgeResult<InstallTransaction>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid, $"游戏目录不合法：{ex.Message}", "用 --game 指定有效目录。"));
        }

        if (!System.IO.Directory.Exists(game))
        {
            return ForgeResult<InstallTransaction>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid, $"游戏目录不存在：{game}", "确认游戏已安装。"));
        }

        var planned = entries?.ToList() ?? new List<InstallTransactionEntry>();
        if (planned.Count == 0)
        {
            return ForgeResult<InstallTransaction>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArtifactInvalid, "安装事务没有任何文件操作。", "检查部署计划。"));
        }

        var validation = ValidateEntries(planned, game, out var normalized);
        if (validation is not null)
        {
            return ForgeResult<InstallTransaction>.Failure(validation);
        }

        var open = FindOpenForGame(workspace, game);
        if (open.Count > 0)
        {
            var existing = open[0];
            return ForgeResult<InstallTransaction>.Failure(ForgeError.Create(
                ForgeErrorCodes.TransactionOpen,
                $"该游戏有未完成的安装事务：{existing.TransactionId}（{existing.Engine}，状态 {existing.State}）。"
                + "上次安装可能中断；为避免叠加写入，本次拒绝继续。",
                "先运行 forge verify --rollback（无账本时会用事务日志恢复）或 forge auto --resume 完成恢复。",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["transactionId"] = existing.TransactionId,
                    ["transactionState"] = existing.State.ToString().ToLowerInvariant(),
                    ["gameDirectory"] = game,
                }));
        }

        var transactionId = SafeToken(deploymentId) + "-" + Guid.NewGuid().ToString("N")[..8];
        var directory = Path.Combine(InstallTransactionPaths.TransactionsRoot(workspace.RootPath), transactionId);
        FileStream? lockStream = null;
        IInstallTransactionJournal? journalWriter = null;
        try
        {
            PathSafety.EnsureWriteAllowed(workspace.RootPath, directory);
            System.IO.Directory.CreateDirectory(directory);
            lockStream = new FileStream(
                Path.Combine(directory, InstallTransactionPaths.LockFileName),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);

            var document = new InstallTransactionDocument
            {
                TransactionId = transactionId,
                DeploymentId = deploymentId,
                Engine = engine,
                GameDirectory = game,
                WorkspaceRoot = workspace.RootPath,
                ManifestPath = manifestPath,
                CreatedAt = Now(),
                UpdatedAt = Now(),
                State = InstallTransactionState.Preparing,
                Entries = new List<InstallTransactionEntry>(normalized),
            };

            // 先持久化“打算做什么”：即使下面备份阶段崩溃，也知道计划。
            SaveDocument(directory, document);

            // 复制安装前字节并校验哈希。任何一项失败都中止，不写游戏目录。
            var backupDirectory = Path.Combine(directory, InstallTransactionPaths.BackupDirectoryName);
            foreach (var entry in document.Entries)
            {
                if (!entry.ExistedBefore)
                {
                    entry.State = InstallTransactionEntryState.BackedUp;
                    continue;
                }

                var target = ResolveTarget(game, entry.RelativePath);
                if (!File.Exists(target))
                {
                    return Abort(directory, document, journalWriter, $"准备事务时目标文件已不存在：{entry.RelativePath}");
                }

                var actualBefore = ComputeFileSha256(target);
                if (!string.IsNullOrWhiteSpace(entry.Sha256Before)
                    && !string.Equals(actualBefore, entry.Sha256Before, StringComparison.OrdinalIgnoreCase))
                {
                    return Abort(directory, document, journalWriter,
                        $"准备事务时目标文件哈希变化：{entry.RelativePath}（计划 {ShortHash(entry.Sha256Before)}，实际 {ShortHash(actualBefore)}）");
                }

                entry.Sha256Before = actualBefore;
                entry.SizeBefore = new FileInfo(target).Length;
                var backupRelative = entry.RelativePath.Replace('\\', '/');
                var backupFull = Path.Combine(backupDirectory, backupRelative.Replace('/', Path.DirectorySeparatorChar));
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(backupFull)!);
                CopyDurable(target, backupFull);
                if (!string.Equals(ComputeFileSha256(backupFull), actualBefore, StringComparison.OrdinalIgnoreCase))
                {
                    return Abort(directory, document, journalWriter, $"备份后哈希不一致：{entry.RelativePath}");
                }

                entry.BackupRelativePath = backupRelative;
                entry.State = InstallTransactionEntryState.BackedUp;
            }

            document.State = InstallTransactionState.Prepared;
            document.UpdatedAt = Now();
            SaveDocument(directory, document);

            journalWriter = journal ?? new FileInstallTransactionJournal(
                Path.Combine(directory, InstallTransactionPaths.JournalFileName));
            journalWriter.Append(new InstallTransactionJournalEvent
            {
                Timestamp = Now(),
                Event = "prepared",
                Detail = $"entries={document.Entries.Count}; engine={engine}; deployment={deploymentId}",
            });

            logger?.Log(FlowLogLevel.Info, "transaction", "安装事务已准备（WAL 落盘）", new Dictionary<string, string>
            {
                ["transactionId"] = transactionId,
                ["entries"] = document.Entries.Count.ToString(CultureInfo.InvariantCulture),
                ["directory"] = directory,
            });

            return ForgeResult<InstallTransaction>.Success(new InstallTransaction(workspace, document, journalWriter, lockStream));
        }
        catch (ForgePathException ex)
        {
            return ForgeResult<InstallTransaction>.Failure(ex.Error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            journalWriter?.Dispose();
            lockStream?.Dispose();
            return ForgeResult<InstallTransaction>.Failure(ForgeError.Create(
                ForgeErrorCodes.Io,
                $"安装事务准备失败（尚未写游戏目录）：{ex.Message}",
                "检查工作区事务目录权限与磁盘空间后重试。"));
        }
    }

    /// <summary>写文件之前调用：先把“即将写 path”刷进 journal。失败会抛 IOException，部署器应在写之前中止。</summary>
    public void BeforeWrite(string relativePath)
    {
        EnsureActive();
        var entry = FindEntry(relativePath);
        entry.State = InstallTransactionEntryState.Writing;
        if (_document.State != InstallTransactionState.Applying)
        {
            _document.State = InstallTransactionState.Applying;
            SaveDocument(DirectoryPath, _document);
        }

        _journal.Append(Event("write-begin", relativePath));
    }

    /// <summary>写入并校验完成之后调用：journal 记录实际上盘哈希。哈希与计划不符时抛 IOException。</summary>
    public void AfterWrite(string relativePath, string? actualSha256 = null)
    {
        EnsureActive();
        var entry = FindEntry(relativePath);
        var target = ResolveTarget(_document.GameDirectory, relativePath);
        if (entry.Action == DeployFileAction.Remove)
        {
            if (File.Exists(target))
            {
                entry.LastError = $"事务记录删除完成，但目标文件仍存在：{relativePath}";
                throw new IOException(entry.LastError);
            }

            entry.State = InstallTransactionEntryState.Written;
            _journal.Append(Event("write-end", relativePath, actualSha256));
            return;
        }

        if (!File.Exists(target))
        {
            throw new IOException($"事务记录写入完成，但目标文件不存在：{relativePath}");
        }

        var actual = actualSha256 ?? ComputeFileSha256(target);
        if (!string.IsNullOrWhiteSpace(entry.Sha256After)
            && !string.Equals(actual, entry.Sha256After, StringComparison.OrdinalIgnoreCase))
        {
            entry.LastError = $"写入后哈希不一致：计划 {ShortHash(entry.Sha256After)}，实际 {ShortHash(actual)}";
            throw new IOException(entry.LastError);
        }

        entry.State = InstallTransactionEntryState.Written;
        _journal.Append(Event("write-end", relativePath, actual));
    }

    /// <summary>部署器完成写后校验时调用（可选，但建议）。</summary>
    public void MarkVerified(string relativePath)
    {
        EnsureActive();
        var entry = FindEntry(relativePath);
        entry.State = InstallTransactionEntryState.Verified;
        _journal.Append(Event("verified", relativePath));
    }

    /// <summary>账本已成功落盘后调用（仍未提交）。</summary>
    public void MarkManifestSaved(string manifestPath, string? manifestSha256)
    {
        EnsureActive();
        _document.ManifestPath = manifestPath;
        _document.ManifestSha256 = manifestSha256;
        SaveDocument(DirectoryPath, _document);
        _journal.Append(Event("manifest", detail: manifestPath));
    }

    /// <summary>成功终态。写结束后才允许出现。</summary>
    public ForgeResult<bool> Commit()
    {
        if (_disposed)
        {
            return ForgeResult<bool>.Failure(ForgeError.Create(
                ForgeErrorCodes.TransactionOpen, "安装事务已释放，不能提交。", "检查部署器生命周期。"));
        }

        try
        {
            _document.State = InstallTransactionState.Committed;
            _document.UpdatedAt = Now();
            SaveDocument(DirectoryPath, _document);
            _journal.Append(Event("commit", detail: _document.ManifestPath));
            TryDeleteDirectory(Path.Combine(DirectoryPath, InstallTransactionPaths.BackupDirectoryName));
            return ForgeResult<bool>.Success(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ForgeResult<bool>.Failure(ForgeError.Create(
                ForgeErrorCodes.Io,
                $"安装事务提交标记写入失败：{ex.Message}",
                "游戏文件已写入且账本可能已保存；不要重复安装，先运行 verify 检查。"));
        }
    }

    /// <summary>部署器已完整回滚（或根本没写）时调用。</summary>
    public void MarkRolledBack(string? reason = null)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _document.State = InstallTransactionState.RolledBack;
            _document.LastError = reason;
            _document.UpdatedAt = Now();
            SaveDocument(DirectoryPath, _document);
            _journal.Append(Event("rollback-end", detail: reason));
            TryDeleteDirectory(Path.Combine(DirectoryPath, InstallTransactionPaths.BackupDirectoryName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 回滚已由部署器完成；标记失败不应让调用方误判为游戏损坏。
        }
    }

    /// <summary>自动回滚不完整：保留备份与日志，等人工或恢复流程处理。</summary>
    public void MarkNeedsManual(string reason)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _document.State = InstallTransactionState.NeedsManual;
            _document.LastError = reason;
            _document.UpdatedAt = Now();
            SaveDocument(DirectoryPath, _document);
            _journal.Append(Event("needs-manual", detail: reason));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 保留现场；不影响错误返回。
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _journal.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }

        try
        {
            _lock.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }
    }

    /// <summary>列出某游戏所有未完成事务（state=Preparing/Prepared/Applying）。</summary>
    public static IReadOnlyList<InstallTransactionDocument> FindOpenForGame(ForgeWorkspace workspace, string gameDirectory)
    {
        var result = new List<InstallTransactionDocument>();
        var root = InstallTransactionPaths.TransactionsRoot(workspace.RootPath);
        if (!System.IO.Directory.Exists(root))
        {
            return result;
        }

        var fullGame = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));
        foreach (var directory in SafeEnumerateDirectories(root))
        {
            var document = TryLoadDocument(directory);
            if (document is null || !IsOpen(document))
            {
                continue;
            }

            if (string.Equals(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(document.GameDirectory)),
                    fullGame,
                    StringComparison.OrdinalIgnoreCase))
            {
                result.Add(document);
            }
        }

        return result;
    }

    /// <summary>列出全部未完成事务（跨游戏）；供 doctor/验收报告使用。</summary>
    public static IReadOnlyList<InstallTransactionDocument> FindAllOpen(ForgeWorkspace workspace)
    {
        var result = new List<InstallTransactionDocument>();
        var root = InstallTransactionPaths.TransactionsRoot(workspace.RootPath);
        if (!System.IO.Directory.Exists(root))
        {
            return result;
        }

        foreach (var directory in SafeEnumerateDirectories(root))
        {
            var document = TryLoadDocument(directory);
            if (document is not null && IsOpen(document))
            {
                result.Add(document);
            }
        }

        return result;
    }

    public static InstallTransactionDocument? TryLoadDocument(string transactionDirectory)
    {
        try
        {
            var path = Path.Combine(transactionDirectory, InstallTransactionPaths.DocumentFileName);
            if (!File.Exists(path))
            {
                return null;
            }

            return ForgeJson.Deserialize<InstallTransactionDocument>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static bool IsOpen(InstallTransactionDocument document)
        => document.State is InstallTransactionState.Preparing
            or InstallTransactionState.Prepared
            or InstallTransactionState.Applying;

    /// <summary>清理已完成/已恢复的旧事务目录，保留最近 keep 个。</summary>
    public static int Cleanup(ForgeWorkspace workspace, int keep = 20)
    {
        if (keep < 0)
        {
            keep = 0;
        }

        var root = InstallTransactionPaths.TransactionsRoot(workspace.RootPath);
        if (!System.IO.Directory.Exists(root))
        {
            return 0;
        }

        var terminal = new List<(string Directory, DateTime LastWrite)>();
        foreach (var directory in SafeEnumerateDirectories(root))
        {
            var document = TryLoadDocument(directory);
            if (document is null || IsOpen(document))
            {
                // 文档损坏的目录也不自动删：留给人工/doctor 看。
                continue;
            }

            terminal.Add((directory, System.IO.Directory.GetLastWriteTimeUtc(directory)));
        }

        var removed = 0;
        foreach (var item in terminal.OrderByDescending(value => value.LastWrite).Skip(keep))
        {
            if (TryDeleteDirectory(item.Directory))
            {
                removed++;
            }
        }

        return removed;
    }

    // ---------- 内部工具 ----------

    private static ForgeError? ValidateEntries(
        List<InstallTransactionEntry> entries,
        string gameDirectory,
        out List<InstallTransactionEntry> normalized)
    {
        normalized = new List<InstallTransactionEntry>(entries.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.RelativePath))
            {
                return ForgeError.Create(ForgeErrorCodes.ArtifactInvalid, "事务计划包含空路径。", "检查部署计划。");
            }

            string relative;
            try
            {
                relative = PathSafety.ValidateRelative(entry.RelativePath.Trim());
            }
            catch (ForgePathException ex)
            {
                return ex.Error;
            }

            if (!seen.Add(relative))
            {
                return ForgeError.Create(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"事务计划包含重复路径：{relative}",
                    "检查部署计划与调优配置。");
            }

            // 防御符号链接/联接点逃逸：目标必须真的在游戏目录下。
            var target = ResolveTarget(gameDirectory, relative);
            if (!PathSafety.IsUnder(gameDirectory, target))
            {
                return ForgeError.Create(
                    ForgeErrorCodes.PathUnsafe,
                    $"事务目标逃逸到游戏目录之外：{relative}",
                    "拒绝安装；检查游戏目录是否有异常链接。");
            }

            normalized.Add(new InstallTransactionEntry
            {
                RelativePath = relative.Replace('\\', '/'),
                Action = entry.Action,
                ExistedBefore = entry.ExistedBefore,
                Sha256Before = string.IsNullOrWhiteSpace(entry.Sha256Before) ? null : entry.Sha256Before!.ToLowerInvariant(),
                Sha256After = string.IsNullOrWhiteSpace(entry.Sha256After) ? null : entry.Sha256After!.ToLowerInvariant(),
                SizeBefore = entry.SizeBefore,
                SizeAfter = entry.SizeAfter,
            });
        }

        return null;
    }

    private static ForgeResult<InstallTransaction> Abort(
        string directory,
        InstallTransactionDocument document,
        IInstallTransactionJournal? journal,
        string reason)
    {
        document.State = InstallTransactionState.Aborted;
        document.LastError = reason;
        document.UpdatedAt = Now();
        try
        {
            SaveDocument(directory, document);
            journal?.Append(new InstallTransactionJournalEvent { Timestamp = Now(), Event = "aborted", Detail = reason });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            journal?.Dispose();
        }

        TryDeleteDirectory(Path.Combine(directory, InstallTransactionPaths.BackupDirectoryName));
        return ForgeResult<InstallTransaction>.Failure(ForgeError.Create(
            ForgeErrorCodes.TransactionOpen,
            $"安装事务未能开始（未写游戏目录）：{reason}",
            "检查磁盘空间/权限/游戏文件是否被改动后重试。"));
    }

    private static void SaveDocument(string directory, InstallTransactionDocument document)
    {
        var path = Path.Combine(directory, InstallTransactionPaths.DocumentFileName);
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        var bytes = Encoding.UTF8.GetBytes(ForgeJson.Serialize(document));
        using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }

        File.Move(tmp, path, overwrite: true);
    }

    private InstallTransactionJournalEvent Event(string name, string? relativePath = null, string? sha256 = null, string? detail = null)
        => new()
        {
            Timestamp = Now(),
            Event = name,
            RelativePath = relativePath,
            Sha256 = sha256,
            Detail = detail,
        };

    private InstallTransactionEntry FindEntry(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/');
        var entry = _document.Entries.FirstOrDefault(
            item => string.Equals(item.RelativePath, normalized, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            throw new IOException($"事务计划里没有该路径：{relativePath}");
        }

        return entry;
    }

    private void EnsureActive()
    {
        if (_disposed)
        {
            throw new IOException("安装事务已结束（释放后仍在写文件），拒绝继续。");
        }
    }

    private static string ResolveTarget(string gameDirectory, string relativePath)
    {
        var combined = Path.Combine(gameDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(combined));
    }

    private static string ComputeFileSha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static void CopyDurable(string source, string destination)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
        input.CopyTo(output, 81920);
        output.Flush(flushToDisk: true);
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string root)
    {
        try
        {
            return System.IO.Directory.EnumerateDirectories(root).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    internal static bool TryDeleteDirectory(string directory)
    {
        try
        {
            if (System.IO.Directory.Exists(directory))
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string Now() => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

    private static string ShortHash(string? sha)
        => string.IsNullOrWhiteSpace(sha) ? "?" : sha.Length > 12 ? sha[..12] + "…" : sha;

    private static string SafeToken(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            builder.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '-');
        }

        var token = builder.ToString().Trim('-', '.');
        if (token.Length == 0)
        {
            token = "txn";
        }

        return token[..Math.Min(48, token.Length)];
    }
}

/// <summary>默认 journal：追加写 JSONL，每行写后 Flush(true)。</summary>
public sealed class FileInstallTransactionJournal : IInstallTransactionJournal
{
    private readonly object _gate = new();
    private readonly FileStream _stream;

    public FileInstallTransactionJournal(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
    }

    public void Append(InstallTransactionJournalEvent journalEvent)
    {
        var bytes = Encoding.UTF8.GetBytes(ForgeJson.SerializeCompact(journalEvent) + "\n");
        lock (_gate)
        {
            _stream.Write(bytes, 0, bytes.Length);
            _stream.Flush(flushToDisk: true);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _stream.Dispose();
        }
    }
}

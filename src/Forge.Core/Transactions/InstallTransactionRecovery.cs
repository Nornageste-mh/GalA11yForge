using System.Globalization;
using System.Text;
using System.Text.Json;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Core.Transactions;

/// <summary>
/// 崩溃恢复：只用事务自己的 txn.json + journal.jsonl + backups/ 判断与还原，
/// 不依赖部署器账本是否落盘（半装窗口恰恰是账本还没写的时候）。
///
/// 保护用户改动：只有当目标文件与“安装后哈希”一致时才自动还原；
/// 如果用户在安装后又改过文件（哈希既非安装前也非安装后），标记冲突并停下，绝不覆盖。
/// </summary>
public static class InstallTransactionRecovery
{
    /// <summary>
    /// 测试注入：每恢复完一条调用一次；测试抛异常可模拟“恢复过程中再次崩溃”。
    /// 正常产品流程保持 null。恢复本身按哈希幂等，重跑会继续未完成的条目。
    /// </summary>
    internal static Action<int>? RecoveryStepHook { get; set; }

    /// <summary>恢复一个已知事务。</summary>
    public static ForgeResult<InstallTransactionRecoveryReport> Recover(
        ForgeWorkspace workspace,
        InstallTransactionDocument document)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(document);
        var directory = Path.Combine(
            InstallTransactionPaths.TransactionsRoot(workspace.RootPath),
            document.TransactionId);
        if (!Directory.Exists(directory))
        {
            return ForgeResult<InstallTransactionRecoveryReport>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArtifactMissing,
                $"找不到事务目录：{directory}",
                "事务可能已被清理；按工作区 backup/ 人工核对。"));
        }

        if (!InstallTransaction.IsOpen(document))
        {
            return ForgeResult<InstallTransactionRecoveryReport>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                $"事务 {document.TransactionId} 已是终态：{document.State}，无需恢复。",
                "用 forge verify 检查安装结果。"));
        }

        var game = Path.TrimEndingDirectorySeparator(Path.GetFullPath(document.GameDirectory));
        if (!Directory.Exists(game))
        {
            return ForgeResult<InstallTransactionRecoveryReport>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                $"事务记录的游戏目录已不存在：{game}",
                "确认游戏没有被卸载/移动后再恢复。"));
        }

        FileStream? lockStream = null;
        try
        {
            lockStream = new FileStream(
                Path.Combine(directory, InstallTransactionPaths.LockFileName),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ForgeResult<InstallTransactionRecoveryReport>.Failure(ForgeError.Create(
                ForgeErrorCodes.Io,
                $"事务 {document.TransactionId} 正在被另一个进程使用，拒绝恢复：{ex.Message}",
                "关闭其他 forge 进程后重试。"));
        }

        using var journal = new FileInstallTransactionJournal(
            Path.Combine(directory, InstallTransactionPaths.JournalFileName));
        var report = new InstallTransactionRecoveryReport
        {
            TransactionId = document.TransactionId,
            DeploymentId = document.DeploymentId,
            Engine = document.Engine,
            GameDirectory = game,
        };

        try
        {
            journal.Append(new InstallTransactionJournalEvent
            {
                Timestamp = Now(),
                Event = "recovery-begin",
                Detail = $"previousState={document.State}",
            });

            // 逆序恢复：后写的先撤。
            for (var index = document.Entries.Count - 1; index >= 0; index--)
            {
                RecoverEntry(game, directory, document.Entries[index], report, journal);
                RecoveryStepHook?.Invoke(index);
            }

            CleanupEmptyDirectories(game, document.Entries);

            document.State = report.ConflictCount == 0
                ? InstallTransactionState.Recovered
                : InstallTransactionState.NeedsManual;
            document.UpdatedAt = Now();
            document.LastError = report.ConflictCount == 0 ? null : $"{report.ConflictCount} 个文件恢复冲突";
            SaveDocument(directory, document);
            journal.Append(new InstallTransactionJournalEvent
            {
                Timestamp = Now(),
                Event = "recovery-end",
                Detail = $"restored={report.RestoredCount}; deleted={report.DeletedCount}; conflicts={report.ConflictCount}",
            });

            var reportPath = Path.Combine(directory, InstallTransactionPaths.RecoveryReportFileName);
            WriteReport(reportPath, report);
            report.ReportPath = reportPath;
            return ForgeResult<InstallTransactionRecoveryReport>.Success(report);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report.Messages.Add($"恢复中断：{ex.Message}");
            report.FinalState = InstallTransactionState.NeedsManual;
            return ForgeResult<InstallTransactionRecoveryReport>.Failure(ForgeError.Create(
                ForgeErrorCodes.Io,
                $"恢复中断（可重试，已恢复的项目不会重复处理）：{ex.Message}",
                "重新运行恢复命令；若持续失败，按事务目录 backups/ 人工恢复。",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["transactionId"] = document.TransactionId,
                    ["transactionDirectory"] = directory,
                }));
        }
        finally
        {
            lockStream.Dispose();
        }
    }

    /// <summary>恢复某游戏全部未完成事务（正常最多一个；多于一个说明历史异常，逐个处理）。</summary>
    public static ForgeResult<IReadOnlyList<InstallTransactionRecoveryReport>> RecoverForGame(
        ForgeWorkspace workspace,
        string gameDirectory)
    {
        var open = InstallTransaction.FindOpenForGame(workspace, gameDirectory);
        if (open.Count == 0)
        {
            return ForgeResult<IReadOnlyList<InstallTransactionRecoveryReport>>.Success(
                Array.Empty<InstallTransactionRecoveryReport>());
        }

        var reports = new List<InstallTransactionRecoveryReport>();
        foreach (var document in open)
        {
            var recovered = Recover(workspace, document);
            if (recovered.Ok && recovered.Value is not null)
            {
                reports.Add(recovered.Value);
                if (recovered.Value.FinalState == InstallTransactionState.NeedsManual)
                {
                    return ForgeResult<IReadOnlyList<InstallTransactionRecoveryReport>>.Failure(ForgeError.Create(
                        ForgeErrorCodes.RollbackConflict,
                        $"事务 {document.TransactionId} 恢复存在 {recovered.Value.ConflictCount} 个文件冲突，需要人工确认。",
                        "不要启动游戏；按报告与事务备份人工核对后处理。",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["transactionId"] = document.TransactionId,
                            ["recoveryReport"] = recovered.Value.ReportPath ?? string.Empty,
                            ["conflicts"] = string.Join(" | ", recovered.Value.ConflictFiles.Take(10)),
                        }));
                }
            }
            else
            {
                return ForgeResult<IReadOnlyList<InstallTransactionRecoveryReport>>.Failure(
                    recovered.Error ?? ForgeError.Create(
                        ForgeErrorCodes.Partial,
                        "事务恢复失败。",
                        "按事务目录 backups/ 人工恢复。"));
            }
        }

        return ForgeResult<IReadOnlyList<InstallTransactionRecoveryReport>>.Success(reports);
    }

    /// <summary>只检查不恢复：auto/install 预检用来提示“上次安装未完成”。</summary>
    public static IReadOnlyList<InstallTransactionDocument> DetectOpen(ForgeWorkspace workspace, string gameDirectory)
        => InstallTransaction.FindOpenForGame(workspace, gameDirectory);

    private static void RecoverEntry(
        string gameDirectory,
        string transactionDirectory,
        InstallTransactionEntry entry,
        InstallTransactionRecoveryReport report,
        IInstallTransactionJournal journal)
    {
        var target = ResolveTarget(gameDirectory, entry.RelativePath);
        var exists = File.Exists(target);
        var current = exists ? ComputeFileSha256(target) : null;

        // 安装前不存在的条目：只需要处理“本次新增/删除”的结果。
        if (!entry.ExistedBefore)
        {
            if (!exists)
            {
                report.UntouchedCount++;
                return;
            }

            if (entry.Action == DeployFileAction.Add
                && !string.IsNullOrWhiteSpace(entry.Sha256After)
                && string.Equals(current, entry.Sha256After, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(target);
                entry.State = InstallTransactionEntryState.Deleted;
                report.DeletedCount++;
                report.DeletedFiles.Add(entry.RelativePath);
                journal.Append(new InstallTransactionJournalEvent
                {
                    Timestamp = Now(),
                    Event = "delete",
                    RelativePath = entry.RelativePath,
                    Sha256 = current,
                });
                return;
            }

            Conflict(entry, report, journal, "新增文件在安装后被修改，拒绝删除");
            return;
        }

        if (entry.Action == DeployFileAction.Add)
        {
            if (!exists)
            {
                report.UntouchedCount++;
                return;
            }

            if (!string.IsNullOrWhiteSpace(entry.Sha256After)
                && string.Equals(current, entry.Sha256After, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(target);
                entry.State = InstallTransactionEntryState.Deleted;
                report.DeletedCount++;
                report.DeletedFiles.Add(entry.RelativePath);
                journal.Append(new InstallTransactionJournalEvent
                {
                    Timestamp = Now(),
                    Event = "delete",
                    RelativePath = entry.RelativePath,
                    Sha256 = current,
                });
                return;
            }

            Conflict(entry, report, journal, "新增文件在安装后被修改，拒绝删除");
            return;
        }

        // Replace / Remove：安装前存在，恢复目标是“安装前字节”。
        if (exists && string.Equals(current, entry.Sha256Before, StringComparison.OrdinalIgnoreCase))
        {
            report.UntouchedCount++;
            return;
        }

        if (string.IsNullOrWhiteSpace(entry.BackupRelativePath))
        {
            Conflict(entry, report, journal, "事务缺少该文件的安装前备份，无法安全还原");
            return;
        }

        var backup = Path.Combine(
            transactionDirectory,
            InstallTransactionPaths.BackupDirectoryName,
            entry.BackupRelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(backup))
        {
            Conflict(entry, report, journal, "事务备份文件已不存在");
            return;
        }

        var backupSha = ComputeFileSha256(backup);
        if (!string.IsNullOrWhiteSpace(entry.Sha256Before)
            && !string.Equals(backupSha, entry.Sha256Before, StringComparison.OrdinalIgnoreCase))
        {
            Conflict(entry, report, journal, "事务备份哈希与安装前记录不一致");
            return;
        }

        if (exists
            && !string.IsNullOrWhiteSpace(entry.Sha256After)
            && !string.Equals(current, entry.Sha256After, StringComparison.OrdinalIgnoreCase))
        {
            Conflict(entry, report, journal, "目标文件在安装后被修改（既非安装前也非安装后哈希），拒绝覆盖");
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        CopyDurable(backup, target);
        if (!string.Equals(ComputeFileSha256(target), entry.Sha256Before, StringComparison.OrdinalIgnoreCase))
        {
            Conflict(entry, report, journal, "还原后哈希校验失败");
            return;
        }

        entry.State = InstallTransactionEntryState.Restored;
        report.RestoredCount++;
        report.RestoredFiles.Add(entry.RelativePath);
        journal.Append(new InstallTransactionJournalEvent
        {
            Timestamp = Now(),
            Event = "restore",
            RelativePath = entry.RelativePath,
            Sha256 = entry.Sha256Before,
        });
    }

    private static void Conflict(
        InstallTransactionEntry entry,
        InstallTransactionRecoveryReport report,
        IInstallTransactionJournal journal,
        string message)
    {
        entry.State = InstallTransactionEntryState.Conflict;
        entry.LastError = message;
        report.ConflictCount++;
        report.ConflictFiles.Add(entry.RelativePath);
        report.Messages.Add($"{entry.RelativePath}：{message}");
        journal.Append(new InstallTransactionJournalEvent
        {
            Timestamp = Now(),
            Event = "conflict",
            RelativePath = entry.RelativePath,
            Detail = message,
        });
    }

    private static void CleanupEmptyDirectories(string gameDirectory, IReadOnlyList<InstallTransactionEntry> entries)
    {
        foreach (var entry in entries)
        {
            var target = ResolveTarget(gameDirectory, entry.RelativePath);
            var directory = Path.GetDirectoryName(target);
            while (!string.IsNullOrWhiteSpace(directory)
                   && !string.Equals(Path.TrimEndingDirectorySeparator(directory), gameDirectory, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    if (!Directory.Exists(directory) || Directory.EnumerateFileSystemEntries(directory).Any())
                    {
                        break;
                    }

                    Directory.Delete(directory);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    break;
                }

                directory = Path.GetDirectoryName(directory);
            }
        }
    }

    private static void WriteReport(string path, InstallTransactionRecoveryReport report)
    {
        report.FinalState = report.ConflictCount == 0
            ? InstallTransactionState.Recovered
            : InstallTransactionState.NeedsManual;
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllText(tmp, ForgeJson.Serialize(report), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tmp, path, overwrite: true);
    }

    private static string ResolveTarget(string gameDirectory, string relativePath)
        => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(
            gameDirectory,
            relativePath.Replace('/', Path.DirectorySeparatorChar))));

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

    private static string Now() => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
}

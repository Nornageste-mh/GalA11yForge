using GalA11yForge.Core.Models;

namespace GalA11yForge.Core.Transactions;

/// <summary>
/// 安装事务（WAL）状态。事务目录位于工作区 transactions/&lt;id&gt;/：
/// txn.json（意图与最终状态）+ journal.jsonl（逐步执行日志）+ backups/（安装前字节）。
/// </summary>
public enum InstallTransactionState
{
    /// <summary>正在校验计划、复制安装前备份；此时还不能写游戏目录。</summary>
    Preparing = 0,

    /// <summary>备份已就绪、WAL 已落盘；允许开始写游戏目录。</summary>
    Prepared = 1,

    /// <summary>已开始写文件。</summary>
    Applying = 2,

    /// <summary>全部写入、账本已提交；这是成功终态。</summary>
    Committed = 3,

    /// <summary>部署器失败后已完整回滚。</summary>
    RolledBack = 4,

    /// <summary>崩溃后由恢复流程还原成功。</summary>
    Recovered = 5,

    /// <summary>恢复遇到冲突（用户改过文件/备份缺失），需要人工处理。</summary>
    NeedsManual = 6,

    /// <summary>还没有写任何游戏文件就中止（例如备份校验失败）。</summary>
    Aborted = 7,
}

public enum InstallTransactionEntryState
{
    Planned = 0,
    BackedUp = 1,
    Writing = 2,
    Written = 3,
    Verified = 4,
    Restored = 5,
    Deleted = 6,
    Conflict = 7,
}

/// <summary>事务计划中的一条文件操作。动作语义与 DeployFileAction 一致。</summary>
public sealed class InstallTransactionEntry
{
    public string RelativePath { get; set; } = string.Empty;

    public DeployFileAction Action { get; set; } = DeployFileAction.Add;

    public bool ExistedBefore { get; set; }

    public string? Sha256Before { get; set; }

    public string? Sha256After { get; set; }

    public long SizeBefore { get; set; }

    public long SizeAfter { get; set; }

    /// <summary>事务目录内 backups/ 下的相对路径（'/' 分隔）。</summary>
    public string? BackupRelativePath { get; set; }

    public InstallTransactionEntryState State { get; set; } = InstallTransactionEntryState.Planned;

    public string? LastError { get; set; }
}

/// <summary>txn.json。恢复只依赖它与 journal.jsonl，不依赖部署器账本是否已写。</summary>
public sealed class InstallTransactionDocument
{
    public int SchemaVersion { get; set; } = 1;

    public string TransactionId { get; set; } = string.Empty;

    public string DeploymentId { get; set; } = string.Empty;

    public string Engine { get; set; } = string.Empty;

    public string GameDirectory { get; set; } = string.Empty;

    public string WorkspaceRoot { get; set; } = string.Empty;

    public string? ManifestPath { get; set; }

    public string? ManifestSha256 { get; set; }

    public string CreatedAt { get; set; } = string.Empty;

    public string UpdatedAt { get; set; } = string.Empty;

    public InstallTransactionState State { get; set; } = InstallTransactionState.Preparing;

    public List<InstallTransactionEntry> Entries { get; set; } = new();

    public List<string> Warnings { get; set; } = new();

    public string? LastError { get; set; }
}

/// <summary>journal.jsonl 的一行。只放路径/哈希/状态，不放游戏资源正文。</summary>
public sealed class InstallTransactionJournalEvent
{
    public string Timestamp { get; set; } = string.Empty;

    /// <summary>prepared / write-begin / write-end / verified / manifest / commit /
    /// rollback-begin / rollback-end / needs-manual / recovery-begin / restore / delete /
    /// conflict / recovery-end / aborted。</summary>
    public string Event { get; set; } = string.Empty;

    public string? RelativePath { get; set; }

    public string? Sha256 { get; set; }

    public string? Detail { get; set; }
}

/// <summary>一次崩溃恢复的结果；可直接进报告与 CLI JSON。</summary>
public sealed class InstallTransactionRecoveryReport
{
    public int SchemaVersion { get; set; } = 1;

    public string TransactionId { get; set; } = string.Empty;

    public string DeploymentId { get; set; } = string.Empty;

    public string Engine { get; set; } = string.Empty;

    public string GameDirectory { get; set; } = string.Empty;

    public InstallTransactionState FinalState { get; set; } = InstallTransactionState.NeedsManual;

    public bool Success => FinalState is InstallTransactionState.Recovered or InstallTransactionState.RolledBack;

    public int RestoredCount { get; set; }

    public int DeletedCount { get; set; }

    public int UntouchedCount { get; set; }

    public int ConflictCount { get; set; }

    public List<string> RestoredFiles { get; set; } = new();

    public List<string> DeletedFiles { get; set; } = new();

    public List<string> ConflictFiles { get; set; } = new();

    public List<string> Messages { get; set; } = new();

    public string? ReportPath { get; set; }
}

/// <summary>事务目录层的文件系统约定，恢复与测试共用。</summary>
public static class InstallTransactionPaths
{
    public const string DirectoryName = "transactions";
    public const string DocumentFileName = "txn.json";
    public const string JournalFileName = "journal.jsonl";
    public const string LockFileName = "active.lock";
    public const string BackupDirectoryName = "backups";
    public const string RecoveryReportFileName = "recovery.json";

    public static string TransactionsRoot(string workspaceRoot)
        => Path.Combine(Path.GetFullPath(workspaceRoot), DirectoryName);
}

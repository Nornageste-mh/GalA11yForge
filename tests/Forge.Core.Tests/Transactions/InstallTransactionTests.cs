using GalA11yForge.Core.Models;
using GalA11yForge.Core.Transactions;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Core.Tests.Transactions;

/// <summary>
/// 统一安装事务（WAL）测试：准备/写前日志/崩溃恢复/用户改动保护/幂等/清理。
/// 全部在临时目录模拟，不接触真实游戏；重点断言文件内容与 SHA-256，而不是只看返回值。
/// </summary>
public sealed class InstallTransactionTests
{
    private static readonly byte[] OriginalBytes = "original-content"u8.ToArray();
    private static readonly byte[] NewBytes = "patched-content"u8.ToArray();

    [Fact]
    public void Begin_PersistsPreparedJournalAndBackup()
    {
        using var fixture = new Fixture();
        fixture.WriteGameFile("game/script.rpy", OriginalBytes);

        var transaction = fixture.Begin(Entry("game/script.rpy", DeployFileAction.Replace, OriginalBytes, NewBytes));
        Assert.True(transaction.Ok, transaction.Error?.Message);
        using var handle = transaction.Value!;

        Assert.Equal(InstallTransactionState.Prepared, handle.Document.State);
        var directory = handle.DirectoryPath;
        Assert.True(File.Exists(Path.Combine(directory, InstallTransactionPaths.DocumentFileName)));
        Assert.True(File.Exists(Path.Combine(directory, InstallTransactionPaths.JournalFileName)));
        var backup = Path.Combine(directory, InstallTransactionPaths.BackupDirectoryName, "game", "script.rpy");
        Assert.True(File.Exists(backup));
        Assert.Equal(OriginalBytes, File.ReadAllBytes(backup));
        using (var stream = new FileStream(
                   Path.Combine(directory, InstallTransactionPaths.JournalFileName),
                   FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(stream))
        {
            Assert.Contains("prepared", reader.ReadToEnd());
        }
    }

    [Fact]
    public void Recover_CrashDuringRecovery_CanResumeAndFinish()
    {
        using var fixture = new Fixture();
        fixture.WriteGameFile("a.txt", OriginalBytes);
        fixture.WriteGameFile("b.txt", OriginalBytes);
        var begin = fixture.Begin(
            Entry("a.txt", DeployFileAction.Replace, OriginalBytes, NewBytes),
            Entry("b.txt", DeployFileAction.Replace, OriginalBytes, NewBytes));
        using var handle = begin.Value!;
        handle.BeforeWrite("a.txt");
        File.WriteAllBytes(fixture.GamePath("a.txt"), NewBytes);
        handle.AfterWrite("a.txt");
        handle.BeforeWrite("b.txt");
        File.WriteAllBytes(fixture.GamePath("b.txt"), NewBytes);
        handle.AfterWrite("b.txt");
        handle.Dispose();

        GalA11yForge.Core.Transactions.InstallTransactionRecovery.RecoveryStepHook = _ =>
            throw new IOException("模拟恢复中途崩溃");
        GalA11yForge.Core.Results.ForgeResult<GalA11yForge.Core.Transactions.InstallTransactionRecoveryReport> interrupted;
        try
        {
            interrupted = GalA11yForge.Core.Transactions.InstallTransactionRecovery.Recover(fixture.Workspace, handle.Document);
        }
        finally
        {
            GalA11yForge.Core.Transactions.InstallTransactionRecovery.RecoveryStepHook = null;
        }

        Assert.False(interrupted.Ok);
        Assert.Contains("恢复中断", interrupted.Error!.Message);

        // 恢复暂停后事务仍是 open；重跑应继续（已恢复的条目按哈希识别为 untouched）。
        Assert.NotEmpty(InstallTransaction.FindOpenForGame(fixture.Workspace, fixture.GameDirectory));
        var second = GalA11yForge.Core.Transactions.InstallTransactionRecovery.Recover(fixture.Workspace, handle.Document);

        Assert.True(second.Ok, second.Error?.Message);
        Assert.Equal(OriginalBytes, File.ReadAllBytes(fixture.GamePath("a.txt")));
        Assert.Equal(OriginalBytes, File.ReadAllBytes(fixture.GamePath("b.txt")));
        Assert.Empty(InstallTransaction.FindOpenForGame(fixture.Workspace, fixture.GameDirectory));
    }

    [Fact]
    public void Begin_SecondTransactionForSameGame_IsRejectedUntilRecovery()
    {
        using var fixture = new Fixture();
        fixture.WriteGameFile("a.txt", OriginalBytes);
        using var first = fixture.Begin(Entry("a.txt", DeployFileAction.Replace, OriginalBytes, NewBytes)).Value!;

        var second = fixture.Begin(Entry("a.txt", DeployFileAction.Replace, OriginalBytes, NewBytes));

        Assert.False(second.Ok);
        Assert.Equal("E_TRANSACTION_OPEN", second.Error!.Code);
        Assert.Contains("未完成的安装事务", second.Error.Message);
    }

    [Fact]
    public void BeforeWrite_JournalFailure_ThrowsBeforeTouchingGameFile()
    {
        using var fixture = new Fixture();
        fixture.WriteGameFile("a.txt", OriginalBytes);
        var journal = new FaultJournal(failOnAppendNumber: 2); // 1=prepared 成功，第 2 次（write-begin）失败
        var transaction = InstallTransaction.Begin(
            fixture.Workspace,
            fixture.GameDirectory,
            "unity_mono",
            "dep-test",
            fixture.ManifestPath,
            new[] { Entry("a.txt", DeployFileAction.Replace, OriginalBytes, NewBytes) },
            journal: journal);
        Assert.True(transaction.Ok, transaction.Error?.Message);
        using var handle = transaction.Value!;

        var thrown = Assert.Throws<IOException>(() => handle.BeforeWrite("a.txt"));

        Assert.Contains("模拟日志失败", thrown.Message);
        Assert.Equal(OriginalBytes, File.ReadAllBytes(fixture.GamePath("a.txt")));
    }

    [Fact]
    public void Recover_FirstFileWrittenThenCrash_RestoresOriginalHash()
    {
        using var fixture = new Fixture();
        fixture.WriteGameFile("a.txt", OriginalBytes);
        fixture.WriteGameFile("b.txt", OriginalBytes);

        var begin = fixture.Begin(
            Entry("a.txt", DeployFileAction.Replace, OriginalBytes, NewBytes),
            Entry("b.txt", DeployFileAction.Replace, OriginalBytes, NewBytes));
        using var handle = begin.Value!;

        // 模拟：写完 a 之后进程崩溃（没有 finally、没有 mark rolledback）。
        handle.BeforeWrite("a.txt");
        File.WriteAllBytes(fixture.GamePath("a.txt"), NewBytes);
        handle.AfterWrite("a.txt");
        handle.Dispose();

        Assert.Equal(NewBytes, File.ReadAllBytes(fixture.GamePath("a.txt")));
        Assert.Equal(OriginalBytes, File.ReadAllBytes(fixture.GamePath("b.txt")));

        var recovery = InstallTransactionRecovery.Recover(fixture.Workspace, handle.Document);

        Assert.True(recovery.Ok, recovery.Error?.Message);
        Assert.True(recovery.Value!.Success);
        Assert.Equal(1, recovery.Value.RestoredCount);
        Assert.Equal(OriginalBytes, File.ReadAllBytes(fixture.GamePath("a.txt")));
        Assert.Equal(OriginalBytes, File.ReadAllBytes(fixture.GamePath("b.txt")));
        Assert.Empty(InstallTransaction.FindOpenForGame(fixture.Workspace, fixture.GameDirectory));
    }

    [Fact]
    public void Recover_AddedFileWrittenThenCrash_DeletesIt()
    {
        using var fixture = new Fixture();
        var begin = fixture.Begin(Entry("new.txt", DeployFileAction.Add, null, NewBytes));
        using var handle = begin.Value!;
        handle.BeforeWrite("new.txt");
        File.WriteAllBytes(fixture.GamePath("new.txt"), NewBytes);
        handle.AfterWrite("new.txt");
        handle.Dispose();

        var recovery = InstallTransactionRecovery.Recover(fixture.Workspace, handle.Document);

        Assert.True(recovery.Ok);
        Assert.Equal(1, recovery.Value!.DeletedCount);
        Assert.False(File.Exists(fixture.GamePath("new.txt")));
    }

    [Fact]
    public void Recover_UserModifiedInstalledFile_ReportsConflictAndLeavesItAlone()
    {
        using var fixture = new Fixture();
        fixture.WriteGameFile("a.txt", OriginalBytes);
        var begin = fixture.Begin(Entry("a.txt", DeployFileAction.Replace, OriginalBytes, NewBytes));
        using var handle = begin.Value!;
        handle.BeforeWrite("a.txt");
        File.WriteAllBytes(fixture.GamePath("a.txt"), NewBytes);
        handle.AfterWrite("a.txt");
        handle.Dispose();

        // 用户在安装后自己改了文件。
        var userBytes = "user-edit-after-install"u8.ToArray();
        File.WriteAllBytes(fixture.GamePath("a.txt"), userBytes);

        var recovery = InstallTransactionRecovery.Recover(fixture.Workspace, handle.Document);

        Assert.True(recovery.Ok);
        Assert.Equal(InstallTransactionState.NeedsManual, recovery.Value!.FinalState);
        Assert.Equal(1, recovery.Value.ConflictCount);
        Assert.Equal(userBytes, File.ReadAllBytes(fixture.GamePath("a.txt")));
    }

    [Fact]
    public void Recover_CrashBeforeAnyWrite_LeavesFilesUntouched()
    {
        using var fixture = new Fixture();
        fixture.WriteGameFile("a.txt", OriginalBytes);
        var begin = fixture.Begin(Entry("a.txt", DeployFileAction.Replace, OriginalBytes, NewBytes));
        using var handle = begin.Value!;
        handle.BeforeWrite("a.txt"); // 日志已写，但文件还没写 = 崩溃窗口
        handle.Dispose();

        var recovery = InstallTransactionRecovery.Recover(fixture.Workspace, handle.Document);

        Assert.True(recovery.Ok);
        Assert.Equal(1, recovery.Value!.UntouchedCount);
        Assert.Equal(OriginalBytes, File.ReadAllBytes(fixture.GamePath("a.txt")));
    }

    [Fact]
    public void Recover_IsIdempotent()
    {
        using var fixture = new Fixture();
        fixture.WriteGameFile("a.txt", OriginalBytes);
        var begin = fixture.Begin(Entry("a.txt", DeployFileAction.Replace, OriginalBytes, NewBytes));
        using var handle = begin.Value!;
        handle.BeforeWrite("a.txt");
        File.WriteAllBytes(fixture.GamePath("a.txt"), NewBytes);
        handle.AfterWrite("a.txt");
        handle.Dispose();

        Assert.True(InstallTransactionRecovery.Recover(fixture.Workspace, handle.Document).Ok);
        var second = InstallTransactionRecovery.Recover(fixture.Workspace, handle.Document);

        Assert.False(second.Ok);
        Assert.Equal("E_ARG_INVALID", second.Error!.Code);
        Assert.Equal(OriginalBytes, File.ReadAllBytes(fixture.GamePath("a.txt")));
    }

    [Fact]
    public void Recover_MarksManifestOfUncommittedDeploymentRolledBack()
    {
        using var fixture = new Fixture();
        fixture.WriteGameFile("a.txt", OriginalBytes);
        var begin = fixture.Begin(Entry("a.txt", DeployFileAction.Replace, OriginalBytes, NewBytes));
        using var handle = begin.Value!;
        handle.BeforeWrite("a.txt");
        File.WriteAllBytes(fixture.GamePath("a.txt"), NewBytes);
        handle.AfterWrite("a.txt");
        handle.Dispose();

        // 部署器在 Commit 前把本次账本写到了主路径：账本描述的是已被恢复撤销的安装。
        Directory.CreateDirectory(Path.GetDirectoryName(fixture.ManifestPath)!);
        File.WriteAllText(
            fixture.ManifestPath,
            """{"deploymentId":"dep-test","rolledBack":false,"files":[{"relativePath":"a.txt"}]}""");

        var recovery = InstallTransactionRecovery.Recover(fixture.Workspace, handle.Document);

        Assert.True(recovery.Ok);
        Assert.Equal(InstallTransactionState.Recovered, recovery.Value!.FinalState);
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(fixture.ManifestPath));
        Assert.True(manifest.RootElement.GetProperty("rolledBack").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(manifest.RootElement.GetProperty("rolledBackAt").GetString()));
    }

    [Fact]
    public void Recover_LeavesManifestFromPreviousCommittedDeploymentUntouched()
    {
        using var fixture = new Fixture();
        fixture.WriteGameFile("a.txt", OriginalBytes);
        var begin = fixture.Begin(Entry("a.txt", DeployFileAction.Replace, OriginalBytes, NewBytes));
        using var handle = begin.Value!;
        handle.BeforeWrite("a.txt");
        File.WriteAllBytes(fixture.GamePath("a.txt"), NewBytes);
        handle.AfterWrite("a.txt");
        handle.Dispose();

        // 主路径上是上一次成功安装的账本（不同 deploymentId），恢复不能把它误标成回滚。
        Directory.CreateDirectory(Path.GetDirectoryName(fixture.ManifestPath)!);
        File.WriteAllText(
            fixture.ManifestPath,
            """{"deploymentId":"dep-previous","rolledBack":false,"files":[]}""");

        var recovery = InstallTransactionRecovery.Recover(fixture.Workspace, handle.Document);

        Assert.True(recovery.Ok);
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(fixture.ManifestPath));
        Assert.False(manifest.RootElement.GetProperty("rolledBack").GetBoolean());
    }

    [Fact]
    public void Begin_PlanHashMismatch_AbortsWithoutWriting()
    {
        using var fixture = new Fixture();
        fixture.WriteGameFile("a.txt", "changed-since-plan"u8.ToArray());

        var begin = fixture.Begin(Entry("a.txt", DeployFileAction.Replace, OriginalBytes, NewBytes));

        Assert.False(begin.Ok);
        Assert.Equal("E_TRANSACTION_OPEN", begin.Error!.Code);
        Assert.Equal("changed-since-plan"u8.ToArray(), File.ReadAllBytes(fixture.GamePath("a.txt")));
    }

    [Fact]
    public void Begin_RejectsPathTraversal()
    {
        using var fixture = new Fixture();
        var entry = new InstallTransactionEntry
        {
            RelativePath = "../escape.txt",
            Action = DeployFileAction.Add,
            Sha256After = "00",
        };

        var begin = InstallTransaction.Begin(
            fixture.Workspace, fixture.GameDirectory, "unity_mono", "dep-test", fixture.ManifestPath, new[] { entry });

        Assert.False(begin.Ok);
        Assert.Equal("E_PATH_UNSAFE", begin.Error!.Code);
    }

    [Fact]
    public void Commit_MarksTerminalAndCleanupKeepsRecent()
    {
        using var fixture = new Fixture();
        fixture.WriteGameFile("a.txt", OriginalBytes);
        for (var i = 0; i < 3; i++)
        {
            var begin = fixture.Begin(Entry("a.txt", DeployFileAction.Replace, OriginalBytes, OriginalBytes));
            using var handle = begin.Value!;
            handle.BeforeWrite("a.txt");
            handle.AfterWrite("a.txt");
            handle.MarkManifestSaved(fixture.ManifestPath, null);
            Assert.True(handle.Commit().Ok);
        }

        var removed = InstallTransaction.Cleanup(fixture.Workspace, keep: 1);

        Assert.Equal(2, removed);
        var root = InstallTransactionPaths.TransactionsRoot(fixture.Workspace.RootPath);
        Assert.Single(Directory.GetDirectories(root));
    }

    private static InstallTransactionEntry Entry(
        string relative,
        DeployFileAction action,
        byte[]? before,
        byte[]? after) => new()
    {
        RelativePath = relative,
        Action = action,
        ExistedBefore = action != DeployFileAction.Add,
        Sha256Before = before is null ? null : Sha256(before),
        Sha256After = after is null ? null : Sha256(after),
        SizeBefore = before?.LongLength ?? 0,
        SizeAfter = after?.LongLength ?? 0,
    };

    private static string Sha256(byte[] bytes)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed class FaultJournal : IInstallTransactionJournal
    {
        private readonly int _failOnAppendNumber;
        private int _appends;

        public FaultJournal(int failOnAppendNumber) => _failOnAppendNumber = failOnAppendNumber;

        public void Append(InstallTransactionJournalEvent journalEvent)
        {
            _appends++;
            if (_appends >= _failOnAppendNumber)
            {
                throw new IOException("模拟日志失败（磁盘只读/写满）");
            }
        }

        public void Dispose()
        {
        }
    }

    private sealed class Fixture : IDisposable
    {
        public Fixture()
        {
            Root = Path.Combine(Path.GetTempPath(), "forge-txn-tests", Guid.NewGuid().ToString("N"));
            GameDirectory = Path.Combine(Root, "game");
            WorkspaceRoot = Path.Combine(Root, "workspace");
            Directory.CreateDirectory(GameDirectory);
            Directory.CreateDirectory(WorkspaceRoot);
            Workspace = new ForgeWorkspace(WorkspaceRoot, GameDirectory);
            Workspace.EnsureCreated();
            ManifestPath = Path.Combine(Workspace.StageDirectory("slug", PipelineStage.Deploy), "install-manifest.json");
        }

        public string Root { get; }

        public string GameDirectory { get; }

        public string WorkspaceRoot { get; }

        public ForgeWorkspace Workspace { get; }

        public string ManifestPath { get; }

        public string GamePath(string relative)
            => System.IO.Path.Combine(GameDirectory, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));

        public void WriteGameFile(string relative, byte[] bytes)
        {
            var path = GamePath(relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }

        public GalA11yForge.Core.Results.ForgeResult<InstallTransaction> Begin(params InstallTransactionEntry[] entries)
            => InstallTransaction.Begin(
                Workspace,
                GameDirectory,
                "unity_mono",
                "dep-test",
                ManifestPath,
                entries);

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

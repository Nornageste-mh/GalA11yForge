using GalA11yForge.Core.Abstractions;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Transactions;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Build;

/// <summary>
/// 部署器与 Core 安装事务（WAL）之间的桥：部署器负责“计划/引擎特有写入”，
/// Core 负责“写前日志、备份、崩溃恢复、提交标记”。所有部署器共用同一套事务目录。
/// </summary>
public static class InstallTransactionBridge
{
    public static ForgeResult<InstallTransaction> Begin(
        ForgeWorkspace workspace,
        string gameDirectory,
        string engine,
        string deploymentId,
        string? manifestPath,
        IEnumerable<InstallTransactionEntry> entries,
        IFlowLogger? logger = null)
        => InstallTransaction.Begin(workspace, gameDirectory, engine, deploymentId, manifestPath, entries, logger);

    /// <summary>把部署器的统一操作模型映射为事务条目（Mono / Overlay / IL2CPP 共用）。</summary>
    public static List<InstallTransactionEntry> Entries(IEnumerable<DeploymentOperation> operations)
        => operations.Select(operation => new InstallTransactionEntry
        {
            RelativePath = operation.RelativePath,
            Action = operation.Action,
            ExistedBefore = operation.ExistedBefore,
            Sha256Before = operation.Sha256Before,
            Sha256After = operation.Sha256After,
            SizeBefore = operation.SizeBefore,
            SizeAfter = operation.SizeAfter,
        }).ToList();

    /// <summary>Overlay 计划映射。</summary>
    public static List<InstallTransactionEntry> Entries(IEnumerable<OverlayOperation> operations)
        => operations.Select(operation => new InstallTransactionEntry
        {
            RelativePath = operation.RelativePath,
            Action = operation.Action,
            ExistedBefore = operation.ExistedBefore,
            Sha256Before = operation.Sha256Before,
            Sha256After = operation.Sha256After,
        }).ToList();

    /// <summary>失败后的统一收尾：部署器回滚完整 → RolledBack；否则 NeedsManual 保留现场。</summary>
    public static void MarkAfterRollback(InstallTransaction? transaction, bool rollbackComplete, string reason)
    {
        if (transaction is null)
        {
            return;
        }

        if (rollbackComplete)
        {
            transaction.MarkRolledBack(reason);
        }
        else
        {
            transaction.MarkNeedsManual(reason);
        }
    }

    /// <summary>提交事务；失败时保留 NeedsManual，避免恢复流程误把成功安装当成半装回滚。</summary>
    public static ForgeError? Commit(InstallTransaction transaction, string manifestPath, string? manifestSha256)
    {
        try
        {
            transaction.MarkManifestSaved(manifestPath, manifestSha256);
            var committed = transaction.Commit();
            return committed.Ok ? null : committed.Error;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            transaction.MarkNeedsManual($"提交安装事务失败：{ex.Message}");
            return ForgeError.Create(
                ForgeErrorCodes.Io,
                $"安装已完成，但事务提交标记失败：{ex.Message}",
                "不要重复安装；先运行 forge verify 检查安装结果。");
        }
    }
}

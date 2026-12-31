using System.Text.Json;
using GalA11yForge.Core.Auto;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Transactions;
using GalA11yForge.Core.Tuning;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Core.Scanning;

/// <summary>扫描不会初始化工作区，某条历史缺失或损坏不应影响其他游戏。</summary>
internal static class ScanHistory
{
    public static ForgeWorkspace? OpenExisting(string root)
    {
        try
        {
            return Directory.Exists(root) ? new ForgeWorkspace(root) : null;
        }
        catch (ForgePathException)
        {
            return null;
        }
    }

    public static IEnumerable<string> DiscoverGames(ForgeWorkspace? workspace, CancellationToken cancellationToken)
    {
        if (workspace is null || !Directory.Exists(workspace.GamesRoot)) yield break;
        string[] directories;
        try
        {
            directories = Directory.GetDirectories(workspace.GamesRoot, "*", new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var dir in directories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Read<ProfileDocument>(Path.Combine(dir, "profile.json"))?.GamePath;
            if (!Directory.Exists(path)) path = Read<AutoRunState>(Path.Combine(dir, "auto", "state.json"))?.GamePath;
            if (Directory.Exists(path)) yield return path;
        }
    }

    // 一次扫描只枚举一次 WAL；不能为每个候选游戏重新读取所有事务文件。
    public static Dictionary<string, int> CountOpenTransactions(ForgeWorkspace? workspace, CancellationToken cancellationToken)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (workspace is null) return counts;
        foreach (var transaction in InstallTransaction.FindAllOpen(workspace))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(transaction.GameDirectory)) continue;
            var path = PathSafety.NormalizeRoot(transaction.GameDirectory);
            counts[path] = counts.GetValueOrDefault(path) + 1;
        }

        return counts;
    }

    public static void Populate(ForgeWorkspace? workspace, ScannedGame game)
    {
        if (workspace is null) return;
        string dir;
        try
        {
            dir = workspace.GameRoot(game.Slug);
        }
        catch (ForgePathException)
        {
            return;
        }

        game.HasTuning = File.Exists(Path.Combine(dir, TuningStore.FileName));
        game.HasPlan = File.Exists(Path.Combine(dir, PipelineStage.Plan.DirectoryName(), "plan.json"));
        game.HasAnalysis = File.Exists(Path.Combine(dir, PipelineStage.Analyze.DirectoryName(), "analysis.json"));
        var state = Read<AutoRunState>(Path.Combine(dir, "auto", "state.json"));
        if (state is null || !Directory.Exists(state.GamePath)
            || !string.Equals(PathSafety.NormalizeRoot(state.GamePath), game.GamePath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        game.LastAutoStatus = AutoReportWriter.StatusText(state.Status);
        game.LastAutoRunId = state.RunId;
        game.BlockingTodos = state.Todos?.Count(todo => todo?.Blocking == true) ?? 0;
        game.CanResume = state.Status is AutoRunStatus.NeedsHuman or AutoRunStatus.Failed or AutoRunStatus.Cancelled;
    }

    private static T? Read<T>(string path) where T : class
    {
        try
        {
            return File.Exists(path) ? ForgeJson.Deserialize<T>(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}

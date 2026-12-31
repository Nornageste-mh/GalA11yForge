using GalA11yForge.Core.Auto;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Core.Scanning;

/// <summary>只读库扫描。按显式目录、自定义库、Steam、工作区的顺序合并，保留最先发现的来源。</summary>
public sealed class GameLibraryScanner(
    IGameLibrarySource source,
    IGameInstallProbe probe,
    Func<string, AdapterFact?> findAdapter)
{
    public ScanResult Scan(ScanRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var workspaceRoot = string.IsNullOrWhiteSpace(request.WorkspacePath)
            ? ForgeWorkspace.DefaultRootPath
            : Path.GetFullPath(request.WorkspacePath);
        var workspace = ScanHistory.OpenExisting(workspaceRoot);
        var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<string>();
        var candidates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void AddGame(string? path, string origin)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(path))
            {
                candidates.TryAdd(PathSafety.NormalizeRoot(path), origin);
            }
        }

        void AddLibrary(string path, string origin)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(path)) return;
            var root = PathSafety.NormalizeRoot(path);
            if (!seenRoots.Add(root)) return;
            roots.Add(root);
            foreach (var game in source.EnumerateGames(root)) AddGame(game, origin);
        }

        AddGame(request.GamePath, "explicit");
        foreach (var raw in request.Roots ?? [])
        {
            foreach (var path in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                AddLibrary(path, "custom");
            }
        }

        if (request.IncludeSteam)
        {
            foreach (var path in source.DiscoverSteamRoots()) AddLibrary(path, "steam");
        }

        foreach (var path in ScanHistory.DiscoverGames(workspace, cancellationToken)) AddGame(path, "workspace");

        var transactions = ScanHistory.CountOpenTransactions(workspace, cancellationToken);
        var inspector = new GameInspector(source, probe, findAdapter);
        var games = new List<ScannedGame>(candidates.Count);
        var counts = ScanStatus.DisplayOrder.ToDictionary(status => status, _ => 0, StringComparer.Ordinal);
        foreach (var (path, origin) in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var game = inspector.Inspect(path, origin, workspace, transactions.GetValueOrDefault(path), cancellationToken);
            games.Add(game);
            counts[game.Status]++;
        }

        var sorted = games.OrderBy(g => Array.IndexOf(ScanStatus.DisplayOrder, g.Status))
            .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.GamePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new ScanResult(workspaceRoot, roots, counts, sorted);
    }
}

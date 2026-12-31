using GalA11yForge.Core.Auto;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Core.Scanning;

public sealed record ScanRequest(
    string? WorkspacePath = null,
    string? GamePath = null,
    IReadOnlyList<string>? Roots = null,
    bool IncludeSteam = true);

/// <summary>同时是 scan 命令的 data 契约；空库也返回全部状态的零计数。</summary>
public sealed record ScanResult(
    string Workspace,
    IReadOnlyList<string> RootsScanned,
    IReadOnlyDictionary<string, int> Counts,
    IReadOnlyList<ScannedGame> Games)
{
    public int Total => Games.Count;
}

public static class ScanStatus
{
    public const string Patched = "patched";
    public const string PartialInstall = "partial_install";
    public const string DirtyTransaction = "dirty_transaction";
    public const string ReadyForAuto = "ready_for_auto";
    public const string NeedsDependency = "needs_dependency";
    public const string PatchedExternal = "patched_external";
    public const string ManualAnalysis = "manual_analysis";
    public const string Blocked = "blocked";

    internal static readonly string[] DisplayOrder =
    [
        Patched, PartialInstall, DirtyTransaction, ReadyForAuto,
        NeedsDependency, PatchedExternal, ManualAnalysis, Blocked,
    ];
}

/// <summary>发现与引擎识别由 Detection 提供，Core 不反向引用具体库。</summary>
public interface IGameLibrarySource
{
    IEnumerable<string> DiscoverSteamRoots();
    IEnumerable<string> EnumerateGames(string root);
    EngineDetection Detect(string gameDirectory, CancellationToken cancellationToken);
}

/// <summary>只读探测。没有安装记录时返回 null；账本损坏不能当作可直接安装。</summary>
public interface IGameInstallProbe
{
    LoaderCheck CheckLoader(string gameDirectory);
    bool IsInteropReady(string gameDirectory);
    InstallCheck? CheckInstall(string gameDirectory, string engine, ForgeWorkspace? workspace, string slug);
}

public sealed record LoaderCheck(LoaderCompatibility Verdict, string? Reason = null);
public sealed record InstallCheck(bool Complete, string? Version = null, string? DeploymentId = null, int FileCount = 0);

public sealed class ScannedGame
{
    public string Name { get; set; } = string.Empty;

    public string Slug { get; set; } = string.Empty;

    public string GamePath { get; set; } = string.Empty;

    public string Source { get; set; } = string.Empty;

    public string Engine { get; set; } = "unknown";

    public string EngineDisplay { get; set; } = "未知引擎";

    public string? EngineVersion { get; set; }

    public int Bitness { get; set; }

    public double Confidence { get; set; }

    public string Status { get; set; } = ScanStatus.ManualAnalysis;

    public string StatusLabel { get; set; } = "需人工分析";

    public bool AdapterAvailable { get; set; }

    public string AdapterEvidence { get; set; } = "unknown";

    public string LoaderVerdict { get; set; } = "not_applicable";

    public string? LoaderReason { get; set; }

    public string? PatchVersion { get; set; }

    public string? DeploymentId { get; set; }

    public int InstalledFileCount { get; set; }

    public bool HasTuning { get; set; }

    public bool HasPlan { get; set; }

    public bool HasAnalysis { get; set; }

    public string? LastAutoStatus { get; set; }

    public string? LastAutoRunId { get; set; }

    public bool CanResume { get; set; }

    public int BlockingTodos { get; set; }

    public string RecommendedAction { get; set; } = "manual";

    public string Summary { get; set; } = string.Empty;

    public List<string> Evidence { get; set; } = new();
}

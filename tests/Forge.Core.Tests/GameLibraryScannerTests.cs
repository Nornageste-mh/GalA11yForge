using GalA11yForge.Core.Auto;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Scanning;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Transactions;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Core.Tests;

public sealed class GameLibraryScannerTests
{
    [Fact]
    public void MergeSources_PreservesFirstOrigin_AndDoesNotCreateWorkspace()
    {
        using var temp = new TempFolder();
        var root = temp.Sub("library");
        var game = temp.Sub("library/普通游戏");
        temp.Sub("library/other");
        var workspace = Path.Combine(temp.Root, "not-created");
        var fake = new FakeLibrary { SteamRoots = [root] };
        var result = fake.Scanner.Scan(new(workspace, game, [$"{root}; {root}"]));

        Assert.Equal(2, result.Total);
        Assert.Equal(root, Assert.Single(result.RootsScanned));
        Assert.Equal(1, fake.Enumerations);
        var entry = Assert.Single(result.Games, g => g.Source == "explicit");
        Assert.Equal(Path.GetFullPath(game), entry.GamePath);
        Assert.Equal(PathSafety.SlugFromGameDirectory(game + Path.DirectorySeparatorChar), entry.Slug);
        Assert.StartsWith("game-", entry.Slug);
        Assert.Contains(result.Games, g => g.Source == "custom");
        Assert.Equal(2, result.Counts[ScanStatus.ReadyForAuto]);
        Assert.Equal(8, result.Counts.Count);
        Assert.Equal(result.Total, result.Counts.Values.Sum());
        Assert.False(Directory.Exists(workspace));
        Assert.Empty(Directory.EnumerateFileSystemEntries(game));
    }

    [Fact]
    public void History_FallsBackFromCorruptProfile_AndDoesNotResumeAnotherGameWithSameName()
    {
        using var temp = new TempFolder();
        var game = temp.Sub("a/novel");
        var other = temp.Sub("b/novel");
        var workspace = temp.Sub("workspace");
        temp.File("workspace/games/novel/profile.json", "{");
        var state = new AutoRunState { GamePath = game, Status = AutoRunStatus.NeedsHuman, RunId = "run1" };
        temp.File("workspace/games/novel/auto/state.json", ForgeJson.Serialize(state));
        temp.File("workspace/games/other/auto/state.json", "null");
        var fake = new FakeLibrary();
        var result = fake.Scanner.Scan(new(workspace, other, IncludeSteam: false));
        Assert.Equal(0, fake.SteamQueries);
        var fromHistory = Assert.Single(result.Games, g => g.Source == "workspace");
        Assert.Equal("resume", fromHistory.RecommendedAction);
        Assert.Equal("run1", fromHistory.LastAutoRunId);
        Assert.False(Assert.Single(result.Games, g => g.GamePath == Path.GetFullPath(other)).CanResume);
    }

    [Fact]
    public void OpenTransaction_OverridesInstallAndBlockedLoader_ThenCommittedIsIgnored()
    {
        using var temp = new TempFolder();
        var game = temp.Sub("game");
        var workspace = temp.Sub("workspace");
        var txn = new InstallTransactionDocument { GameDirectory = game, State = InstallTransactionState.Applying };
        var path = temp.File("workspace/transactions/one/txn.json", ForgeJson.Serialize(txn));
        var fake = new FakeLibrary { Family = "unity_mono", Loader = LoaderCompatibility.Unsupported, Install = new(true) };
        var request = new ScanRequest(workspace, game, IncludeSteam: false);
        Assert.Equal(ScanStatus.DirtyTransaction, Assert.Single(fake.Scanner.Scan(request).Games).Status);
        txn.State = InstallTransactionState.Committed;
        File.WriteAllText(path, ForgeJson.Serialize(txn));
        Assert.Equal(ScanStatus.Patched, Assert.Single(fake.Scanner.Scan(request).Games).Status);
        fake.Install = new(false);
        Assert.Equal(ScanStatus.PartialInstall, Assert.Single(fake.Scanner.Scan(request).Games).Status);
        fake.Install = null;
        Assert.Equal(ScanStatus.Blocked, Assert.Single(fake.Scanner.Scan(request).Games).Status);
    }

    [Theory]
    [InlineData("unity_il2cpp", false, ScanStatus.NeedsDependency)]
    [InlineData("unity_il2cpp", true, ScanStatus.ReadyForAuto)]
    [InlineData("rpgmaker_mv_mz", true, ScanStatus.NeedsDependency)]
    [InlineData("unknown", true, ScanStatus.ManualAnalysis)]
    public void ClassifiesUsingAdapterAndPreflight(string family, bool interop, string status)
    {
        using var temp = new TempFolder();
        var fake = new FakeLibrary { Family = family, Interop = interop };
        var result = fake.Scanner.Scan(new(temp.Root, temp.Sub("game"), IncludeSteam: false));
        Assert.Equal(status, Assert.Single(result.Games).Status);
        Assert.Equal(1, result.Counts[status]);
    }

    [Fact]
    public void Cancellation_StopsBeforeDiscovery()
    {
        var fake = new FakeLibrary();
        Assert.Throws<OperationCanceledException>(() => fake.Scanner.Scan(new(), new CancellationToken(true)));
        Assert.Equal(0, fake.SteamQueries);
    }

    private sealed class FakeLibrary : IGameLibrarySource, IGameInstallProbe
    {
        public string Family { get; init; } = "renpy";
        public string[] SteamRoots { get; init; } = [];
        public int SteamQueries { get; private set; }
        public int Enumerations { get; private set; }
        public LoaderCompatibility Loader { get; init; } = LoaderCompatibility.Supported;
        public InstallCheck? Install { get; set; }
        public bool Interop { get; init; }
        public GameLibraryScanner Scanner => new(this, this, engine => engine == "unknown" ? null :
            new AdapterFact { EngineId = engine, RequiresIl2CppInterop = engine == "unity_il2cpp" });

        public IEnumerable<string> DiscoverSteamRoots()
        {
            SteamQueries++;
            return SteamRoots;
        }

        public IEnumerable<string> EnumerateGames(string root)
        {
            Enumerations++;
            return Directory.EnumerateDirectories(root);
        }

        public EngineDetection Detect(string gameDirectory, CancellationToken token) => new() { Family = Family };
        public LoaderCheck CheckLoader(string gameDirectory) => new(Loader);
        public bool IsInteropReady(string gameDirectory) => Interop;
        public InstallCheck? CheckInstall(string gameDirectory, string engine, ForgeWorkspace? workspace, string slug) => Install;
    }
}

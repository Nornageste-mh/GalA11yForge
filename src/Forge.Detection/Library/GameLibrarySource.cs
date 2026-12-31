using GalA11yForge.Core.Models;
using GalA11yForge.Core.Scanning;

namespace GalA11yForge.Detection.Library;

public sealed class GameLibrarySource : IGameLibrarySource
{
    private readonly EngineDetector _detector = new();

    public IEnumerable<string> DiscoverSteamRoots() => SteamLibraryLocator.DiscoverSteamCommonDirectories();

    public IEnumerable<string> EnumerateGames(string root) => SteamLibraryLocator.EnumerateCandidateGameDirectories(root);

    public EngineDetection Detect(string gameDirectory, CancellationToken cancellationToken)
    {
        var detection = _detector.Detect(gameDirectory, cancellationToken).Primary;
        // 与流水线使用相同的 id；尤其是 MV/MZ 同时命中时的 rm_mv_mz。
        detection.Family = EngineAliasMap.ToContractId(detection.Family);
        return detection;
    }
}

using GalA11yForge.Detection.Library;

namespace GalA11yForge.Detection.Tests;

public sealed class SteamLibraryLocatorTests
{
    [Fact]
    public void ParseLibraryFoldersVdf_ExtractsModernAndLegacyPaths_Deduplicated()
    {
        const string vdf = """
"libraryfolders"
{
    "0"
    {
        "path"      "C:\\Program Files (x86)\\Steam"
        "label"     ""
    }
    "1"
    {
        "path"      "F:\\Steam"
    }
    "2"     "D:\\SteamLibrary"
    "3"     "f:\\steam"
}
""";

        var paths = SteamLibraryLocator.ParseLibraryFoldersVdf(vdf);
        Assert.Equal(3, paths.Count);
        Assert.Contains(paths, p => p.EndsWith(@"Program Files (x86)\Steam", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(paths, p => string.Equals(p, @"F:\Steam", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(paths, p => string.Equals(p, @"D:\SteamLibrary", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ParseLibraryFoldersVdf_EmptyOrGarbage_ReturnsEmpty()
    {
        Assert.Empty(SteamLibraryLocator.ParseLibraryFoldersVdf(string.Empty));
        Assert.Empty(SteamLibraryLocator.ParseLibraryFoldersVdf("{ broken }"));
    }

    [Theory]
    [InlineData("Steamworks Shared", true)]
    [InlineData("Steam Controller Configs", true)]
    [InlineData("Proton 9.0", true)]
    [InlineData("SteamLinuxRuntime_sniper", true)]
    [InlineData("Doki Doki Literature Club", false)]
    [InlineData("妹控计划", false)]
    public void IsNonGameDirectory_FiltersUtilityFolders(string name, bool expected)
    {
        Assert.Equal(expected, SteamLibraryLocator.IsNonGameDirectory(name));
    }

    [Fact]
    public void EnumerateCandidateGameDirectories_SkipsUtilitiesAndReturnsSortedGames()
    {
        var temp = Path.Combine(Path.GetTempPath(), "gala11y-steamloc-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            Directory.CreateDirectory(Path.Combine(temp, "Steamworks Shared"));
            Directory.CreateDirectory(Path.Combine(temp, "Proton - Experimental"));
            Directory.CreateDirectory(Path.Combine(temp, "GameB"));
            Directory.CreateDirectory(Path.Combine(temp, "GameA"));

            var dirs = SteamLibraryLocator.EnumerateCandidateGameDirectories(temp);
            Assert.Equal(2, dirs.Count);
            Assert.EndsWith("GameA", dirs[0], StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("GameB", dirs[1], StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}

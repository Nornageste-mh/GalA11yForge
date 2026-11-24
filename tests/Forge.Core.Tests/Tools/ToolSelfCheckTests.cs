using System.Text.Json;
using GalA11yForge.Core.Tools;

namespace GalA11yForge.Core.Tests.Tools;

/// <summary>
/// 工具自检的护栏测试：它回答“工具明明装了/明明跑了，为什么没产出”，
/// 所以只读、不联网、不启动长进程，每条结论都要能落到 found/path/dotnet/metadata 这些具体项上。
/// </summary>
public sealed class ToolSelfCheckTests : IDisposable
{
    private readonly string _root;

    public ToolSelfCheckTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "gala11y-selfcheck-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 清理失败不影响测试结论。
        }
    }

    private const string ManifestJson = """
        {
          "schemaVersion": 1,
          "tools": [
            {
              "id": "alpha",
              "displayName": "Alpha",
              "kind": "discover-only",
              "version": "1.0.0",
              "purpose": "测试用",
              "license": "MIT",
              "installHint": "install alpha",
              "marker": "Alpha.exe",
              "executables": ["Alpha.exe"]
            },
            {
              "id": "il2cppdumper",
              "displayName": "Il2CppDumper",
              "kind": "auto-download",
              "version": "6.7.46",
              "purpose": "测试用",
              "license": "MIT",
              "source": "https://example.invalid/Il2CppDumper",
              "downloadUrl": "https://example.invalid/Il2CppDumper-net6-win-v6.7.46.zip",
              "estimatedSizeBytes": 1024,
              "marker": "Il2CppDumper.exe",
              "executables": ["Il2CppDumper.exe"]
            }
          ]
        }
        """;

    private static ToolManifestDocument Manifest() => ToolManifestLoader.Parse(ManifestJson);

    /// <summary>快速模式：不启动可执行文件、不算哈希、不碰游戏目录，测试里可重复。</summary>
    private static ToolSelfCheckOptions FastOptions(
        string? gamePath = null,
        string? outputDirectory = null,
        IReadOnlyDictionary<string, string?>? environment = null,
        IReadOnlyList<string>? pathDirectories = null) => new()
        {
            WorkspaceRoot = null,
            GamePath = gamePath,
            OutputDirectory = outputDirectory,
            Environment = environment,
            PathDirectories = pathDirectories,
            ProbeHash = false,
            ProbeExecutable = false,
            ProbeGameInputs = gamePath is not null,
        };

    private static ToolLocation Location(
        ToolManifestEntry entry,
        ToolStatus status,
        string? path,
        string? version = null) => new()
        {
            Id = entry.Id,
            DisplayName = entry.DisplayName,
            Kind = entry.Kind,
            Status = status,
            Path = path,
            Source = "test",
            Version = version ?? entry.Version,
            License = entry.License,
            Purpose = entry.Purpose,
        };

    private string CreateAlphaExecutable(string? directoryName = null)
    {
        var directory = directoryName is null ? _root : Path.Combine(_root, directoryName);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "Alpha.exe");
        File.WriteAllBytes(path, [0x4D, 0x5A, 0x00, 0x00]);
        return path;
    }

    [Fact]
    public void Check_ReadyTool_PassesWithoutErrors()
    {
        var manifest = Manifest();
        var entry = manifest.Get("alpha");
        var path = CreateAlphaExecutable();
        var location = Location(entry, ToolStatus.Ready, path);

        var report = ToolSelfCheck.Check(entry, location, FastOptions());

        Assert.True(report.Ok, report.Summary);
        Assert.True(report.Found);
        Assert.Equal("alpha", report.ToolId);
        Assert.Contains(report.Items, static item => item.Id == "found" && item.Ok);
        Assert.Contains(report.Items, static item => item.Id == "path" && item.Ok);
        Assert.Equal(0, report.ErrorCount);
        Assert.Contains("项通过", report.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_MissingAutoDownloadTool_ReportsError()
    {
        var manifest = Manifest();
        var entry = manifest.Get("il2cppdumper");
        var location = Location(entry, ToolStatus.NeedsDownload, path: null);
        // 不注入环境：dotnet 探测只用环境/PATH，不会误用机器上的 dotnet。
        var options = FastOptions(environment: new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase),
            pathDirectories: Array.Empty<string>());

        var report = ToolSelfCheck.Check(entry, location, options);

        Assert.False(report.Ok);
        Assert.False(report.Found);
        var found = Assert.Single(report.Items, static item => item.Id == "found");
        Assert.Equal(ToolSelfCheckSeverity.Error, found.Severity);
        Assert.False(string.IsNullOrWhiteSpace(found.Suggestion));
        Assert.True(report.ErrorCount >= 1, report.Summary);
        Assert.NotNull(report.FirstProblem);
        Assert.Contains("项错误", report.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_MissingDiscoverOnlyTool_IsWarningOnly()
    {
        var manifest = Manifest();
        var entry = manifest.Get("alpha");
        var location = Location(entry, ToolStatus.Missing, path: null);

        var report = ToolSelfCheck.Check(entry, location, FastOptions());

        Assert.True(report.Ok, report.Summary);
        var found = Assert.Single(report.Items, static item => item.Id == "found");
        Assert.Equal(ToolSelfCheckSeverity.Warning, found.Severity);
        Assert.Equal(1, report.WarningCount);
        Assert.Equal(0, report.ErrorCount);
    }

    [Fact]
    public void Check_PathWithChineseAndSpaces_WarnsAboutPathCharacters()
    {
        var manifest = Manifest();
        var entry = manifest.Get("alpha");
        var path = CreateAlphaExecutable("工具 目录");
        var location = Location(entry, ToolStatus.Ready, path);

        var report = ToolSelfCheck.Check(entry, location, FastOptions());

        Assert.True(report.Ok, report.Summary);
        var characters = Assert.Single(report.Items, static item => item.Id == "path-characters");
        Assert.Equal(ToolSelfCheckSeverity.Warning, characters.Severity);
        Assert.Contains("非 ASCII", characters.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_WithoutDotnet_Il2CppDumperReportsRuntimeError()
    {
        var manifest = Manifest();
        var entry = manifest.Get("il2cppdumper");
        var path = Path.Combine(_root, "Il2CppDumper.exe");
        File.WriteAllBytes(path, [0x4D, 0x5A]);
        var location = Location(entry, ToolStatus.Ready, path);
        var options = FastOptions(
            environment: new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase),
            pathDirectories: Array.Empty<string>());

        var report = ToolSelfCheck.Check(entry, location, options);

        Assert.False(report.Ok);
        var dotnet = Assert.Single(report.Items, static item => item.Id == "dotnet-runtime");
        Assert.Equal(ToolSelfCheckSeverity.Error, dotnet.Severity);
        Assert.False(dotnet.Ok);
        Assert.Contains("dotnet", dotnet.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Check_Il2CppGameWithBadMetadataMagic_ReportsError()
    {
        var manifest = Manifest();
        var entry = manifest.Get("il2cppdumper");
        var path = Path.Combine(_root, "Il2CppDumper.exe");
        File.WriteAllBytes(path, [0x4D, 0x5A]);
        var location = Location(entry, ToolStatus.Ready, path);

        var game = Path.Combine(_root, "Game");
        var metadataDirectory = Path.Combine(game, "Game_Data", "il2cpp_data", "Metadata");
        Directory.CreateDirectory(metadataDirectory);
        File.WriteAllBytes(Path.Combine(game, "GameAssembly.dll"), [0x4D, 0x5A, 0x00, 0x00]);
        using (var stream = File.Create(Path.Combine(metadataDirectory, "global-metadata.dat")))
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(0xDEADBEEF);
            writer.Write(29);
        }

        var report = ToolSelfCheck.Check(entry, location, FastOptions(gamePath: game, outputDirectory: Path.Combine(_root, "out")));

        var metadata = Assert.Single(report.Items, static item => item.Id == "il2cpp-metadata");
        Assert.Equal(ToolSelfCheckSeverity.Error, metadata.Severity);
        Assert.Contains("magic 不符", metadata.Message, StringComparison.Ordinal);
        Assert.False(report.Ok);
    }

    [Fact]
    public void Check_Il2CppMetadataWithExpectedMagic_Passes()
    {
        var manifest = Manifest();
        var entry = manifest.Get("il2cppdumper");
        var path = Path.Combine(_root, "Il2CppDumper.exe");
        File.WriteAllBytes(path, [0x4D, 0x5A]);
        var location = Location(entry, ToolStatus.Ready, path);

        var game = Path.Combine(_root, "Game2");
        var metadataDirectory = Path.Combine(game, "Game2_Data", "il2cpp_data", "Metadata");
        Directory.CreateDirectory(metadataDirectory);
        File.WriteAllBytes(Path.Combine(game, "GameAssembly.dll"), [0x4D, 0x5A, 0x00, 0x00]);
        using (var stream = File.Create(Path.Combine(metadataDirectory, "global-metadata.dat")))
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(0xFAB11BAF);
            writer.Write(31);
        }

        var report = ToolSelfCheck.Check(entry, location, FastOptions(gamePath: game, outputDirectory: Path.Combine(_root, "out2")));

        var metadata = Assert.Single(report.Items, static item => item.Id == "il2cpp-metadata");
        Assert.True(metadata.Ok, metadata.Message);
        Assert.Contains("31", metadata.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_Il2CppOutputDirectoryUnwritable_ReportsError()
    {
        var manifest = Manifest();
        var entry = manifest.Get("il2cppdumper");
        var path = Path.Combine(_root, "Il2CppDumper.exe");
        File.WriteAllBytes(path, [0x4D, 0x5A]);
        var location = Location(entry, ToolStatus.Ready, path);

        // 让“父目录”是一个文件：真实建目录必然失败，用来模拟输出目录不可写。
        var blocker = Path.Combine(_root, "blocker");
        File.WriteAllText(blocker, "not a directory");
        var report = ToolSelfCheck.Check(
            entry,
            location,
            FastOptions(outputDirectory: Path.Combine(blocker, "il2cpp-dump")));

        var output = Assert.Single(report.Items, static item => item.Id == "il2cpp-output-writable");
        Assert.Equal(ToolSelfCheckSeverity.Error, output.Severity);
        Assert.False(report.Ok);
    }

    [Fact]
    public void Report_ToDetailsAndJsonShape_AreStable()
    {
        var manifest = Manifest();
        var entry = manifest.Get("alpha");
        var location = Location(entry, ToolStatus.Ready, CreateAlphaExecutable());

        var report = ToolSelfCheck.Check(entry, location, FastOptions());

        var details = report.ToDetails();
        Assert.True(details.ContainsKey("selfCheck"));
        Assert.Equal("ok", details["selfCheckStatus"]);
        Assert.Equal("forge tools selfcheck alpha --json", $"forge tools selfcheck {report.ToolId} --json");

        var json = JsonSerializer.Serialize(report, GalA11yForge.Core.Serialization.ForgeJson.Compact);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal("alpha", root.GetProperty("toolId").GetString());
        Assert.True(root.GetProperty("ok").GetBoolean());
        Assert.Equal(report.Items.Count, root.GetProperty("items").GetArrayLength());
        var first = root.GetProperty("items")[0];
        Assert.False(string.IsNullOrWhiteSpace(first.GetProperty("id").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(first.GetProperty("title").GetString()));
        Assert.True(first.TryGetProperty("severity", out _));
        Assert.True(first.TryGetProperty("message", out _));
    }
}

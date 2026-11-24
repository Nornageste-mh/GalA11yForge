using GalA11yForge.Core.Tools;

namespace GalA11yForge.Core.Tests;

/// <summary>
/// 工具清单是唯一事实来源：这里既校验仓库里的真实清单，也用合成清单校验“坏清单必须报错”。
/// 不联网、不读 %LOCALAPPDATA%、不写仓库。
/// </summary>
public sealed class ToolsManifestTests
{
    private const string MinimalTool = """
        {"id":"alpha","displayName":"Alpha","kind":"discover-only","version":"1.0.0","purpose":"测试用","license":"MIT","installHint":"install alpha"}
        """;

    [Fact]
    public void RepositoryManifest_HasExpectedToolsAndKinds()
    {
        var document = ToolManifestLoader.Load(FindRepositoryManifest());

        Assert.Equal(ToolManifestLoader.SupportedSchemaVersion, document.SchemaVersion);
        Assert.Equal(8, document.Tools.Count);

        var byId = document.Tools.ToDictionary(static tool => tool.Id, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(ToolKind.Bundled, byId["bepinex5"].Kind);
        Assert.Equal(ToolKind.Bundled, byId["bepinex6"].Kind);
        Assert.Equal(ToolKind.Bundled, byId["framework"].Kind);
        Assert.Equal(ToolKind.AutoDownload, byId["ghidra"].Kind);
        Assert.Equal(ToolKind.DiscoverOnly, byId["dotnet"].Kind);
        Assert.Equal(ToolKind.DiscoverOnly, byId["jdk"].Kind);
        Assert.Equal(ToolKind.AutoDownload, byId["il2cppdumper"].Kind);
        Assert.Equal(ToolKind.AutoDownload, byId["melonloader"].Kind);

        Assert.Equal(ToolHashKind.Tree, byId["framework"].HashKind);
        Assert.Equal("5.4.23.5", byId["bepinex5"].Version);
        Assert.Equal("6.0.0-be.788", byId["bepinex6"].Version);
        Assert.Equal("12.2", byId["ghidra"].Version);
        Assert.Equal("6.7.46", byId["il2cppdumper"].Version);
        Assert.Equal("Il2CppDumper.exe", byId["il2cppdumper"].Marker);
        Assert.False(byId["il2cppdumper"].StripSingleRoot);
        Assert.Equal("d1117d66b9f8a130fd4933ae99f8eb9a0ecbbdb79d1fc494eb738ad910ff765a", byId["il2cppdumper"].Sha256);
        Assert.Equal("0.7.3", byId["melonloader"].Version);
        Assert.Equal("MelonLoader/net6/MelonLoader.dll", byId["melonloader"].Marker);
        Assert.False(byId["melonloader"].StripSingleRoot);
        Assert.Equal(20155622, byId["melonloader"].SizeBytes);
        Assert.False(string.IsNullOrWhiteSpace(byId["ghidra"].Source));
        Assert.False(string.IsNullOrWhiteSpace(byId["ghidra"].DownloadUrl));
        Assert.True(byId["ghidra"].SizeBytes > 0);

        Assert.All(document.Tools, tool =>
        {
            Assert.False(string.IsNullOrWhiteSpace(tool.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(tool.Purpose));
            Assert.False(string.IsNullOrWhiteSpace(tool.License));
            Assert.False(string.IsNullOrWhiteSpace(tool.Version));
            Assert.NotEqual("latest", tool.Version, StringComparer.OrdinalIgnoreCase);
            if (tool.Sha256 is not null)
            {
                Assert.True(ToolHashing.LooksLikeSha256(tool.Sha256), $"{tool.Id} 的 sha256 不是 64 位十六进制");
            }
        });
    }

    [Fact]
    public void RepositoryManifest_FrameworkTreeHashMatchesDisk()
    {
        var document = ToolManifestLoader.Load(FindRepositoryManifest());
        var entry = document.Get("framework");
        var directory = document.ResolvePath(entry);
        if (!Directory.Exists(directory))
        {
            // 工作副本可以在没有 Framework/ 的情况下运行测试；本地仓库里它应当存在。
            return;
        }

        Assert.Equal(entry.Sha256, ToolHashing.ComputeTreeSha256(directory));
        Assert.Equal(entry.SizeBytes, ToolHashing.ComputeSize(directory));
    }

    [Fact]
    public void RepositoryManifest_BundledArchivesMatchWhenPresent()
    {
        var document = ToolManifestLoader.Load(FindRepositoryManifest());
        foreach (var id in new[] { "bepinex5", "bepinex6" })
        {
            var entry = document.Get(id);
            var path = document.ResolvePath(entry);
            if (!File.Exists(path))
            {
                // .gitignore 忽略了 tools/bepinex*/*.zip：干净克隆里没有 zip，只要清单本身自洽即可。
                continue;
            }

            Assert.Equal(entry.SizeBytes, new FileInfo(path).Length);
            Assert.Equal(entry.Sha256, ToolHashing.ComputeFileSha256(path));
        }
    }

    [Fact]
    public void Parse_AcceptsMinimalDiscoverOnlyTool()
    {
        var document = ToolManifestLoader.Parse($$"""{"schemaVersion":1,"tools":[{{MinimalTool}}]}""");

        Assert.Single(document.Tools);
        Assert.Equal("alpha", document.Tools[0].Id);
        Assert.Equal(ToolKind.DiscoverOnly, document.Tools[0].Kind);
    }

    [Fact]
    public void Parse_RejectsUnknownFields()
    {
        var json = $$"""{"schemaVersion":1,"surprise":true,"tools":[{{MinimalTool}}]}""";

        var error = Assert.Throws<ToolManifestException>(() => ToolManifestLoader.Parse(json));
        Assert.Contains("解析失败", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_RejectsDuplicateIds()
    {
        var second = MinimalTool.Replace("\"Alpha\"", "\"Alpha 2\"", StringComparison.Ordinal);
        var json = $$"""{"schemaVersion":1,"tools":[{{MinimalTool}},{{second}}]}""";

        var error = Assert.Throws<ToolManifestException>(() => ToolManifestLoader.Parse(json));
        Assert.Contains("id 重复", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_RejectsBundledWithoutSha256()
    {
        var bundled = """
            {"id":"beta","displayName":"Beta","kind":"bundled","version":"1.0.0","purpose":"p","license":"MIT","path":"beta.zip","sizeBytes":3}
            """;
        var json = $$"""{"schemaVersion":1,"tools":[{{bundled}}]}""";

        var error = Assert.Throws<ToolManifestException>(() => ToolManifestLoader.Parse(json));
        Assert.Contains("sha256", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_RejectsLatestVersion()
    {
        var latest = MinimalTool.Replace("\"1.0.0\"", "\"latest\"", StringComparison.Ordinal);
        var json = $$"""{"schemaVersion":1,"tools":[{{latest}}]}""";

        var error = Assert.Throws<ToolManifestException>(() => ToolManifestLoader.Parse(json));
        Assert.Contains("latest", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryFindDefault_FindsManifestBesideTestOutput()
    {
        Assert.True(ToolManifestLoader.TryFindDefault(out var path), "从测试输出目录向上应能找到仓库根 tools/tools-manifest.json");
        Assert.True(File.Exists(path));
        Assert.EndsWith(ToolManifestLoader.FileName, path, StringComparison.OrdinalIgnoreCase);
    }

    private static string FindRepositoryManifest()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 12 && current is not null; depth++)
        {
            var candidate = Path.Combine(current.FullName, "tools", ToolManifestLoader.FileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new InvalidOperationException($"从 {AppContext.BaseDirectory} 向上找不到 tools/{ToolManifestLoader.FileName}");
    }
}

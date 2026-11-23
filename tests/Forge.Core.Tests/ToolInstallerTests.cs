using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using GalA11yForge.Core.Tools;

namespace GalA11yForge.Core.Tests;

/// <summary>
/// 安装流程：本地 zip（--from）/ 明确的网络来源（--yes）/ sha256 校验 / 失败清临时文件 /
/// 越界条目拒绝 / discover-only 不许安装 / 随包工具只校验不复制。
/// 全部用临时目录与合成清单，不联网、不碰真实大文件。
/// </summary>
public sealed class ToolInstallerTests
{
    [Fact]
    public async Task Install_LocalZip_ExtractsVerifiesAndCachesOnSecondRun()
    {
        using var temp = new TempFolder();
        var zip = CreateZip(temp.Root, "alpha.zip", ("alpha/bin/alpha.exe", "fake"));
        var sha = ToolHashing.ComputeFileSha256(zip);
        var manifest = WriteManifest(temp.Root, AutoJson("alpha", sha, new FileInfo(zip).Length, marker: "bin/alpha.exe"));
        var cache = new ToolCache(Path.Combine(temp.Root, "cache"));

        var result = await ToolInstaller.InstallAsync(new ToolInstallRequest
        {
            Manifest = manifest,
            Id = "alpha",
            Cache = cache,
            Source = zip,
        });

        Assert.Equal(ToolStatus.Ready, result.Status);
        Assert.True(result.Changed);
        Assert.NotNull(result.Path);
        Assert.True(File.Exists(Path.Combine(result.Path!, "bin", "alpha.exe")));
        Assert.Contains("已安装到缓存", result.Message);
        Assert.True(cache.FindBest("alpha", "1.0.0")!.Intact);

        var second = await ToolInstaller.InstallAsync(new ToolInstallRequest
        {
            Manifest = manifest,
            Id = "alpha",
            Cache = cache,
            Source = zip,
        });

        Assert.False(second.Changed);
        Assert.Contains("缓存里已有", second.Message);
    }

    [Fact]
    public async Task Install_NetworkSourceWithoutYes_IsRefusedBeforeAnyDownload()
    {
        using var temp = new TempFolder();
        var zip = CreateZip(temp.Root, "alpha.zip", ("alpha/bin/alpha.exe", "fake"));
        var manifest = WriteManifest(
            temp.Root,
            AutoJson("alpha", ToolHashing.ComputeFileSha256(zip), new FileInfo(zip).Length, downloadUrl: "https://example.invalid/alpha.zip"));
        var cache = new ToolCache(Path.Combine(temp.Root, "cache"));

        var error = await Assert.ThrowsAsync<ToolInstallException>(() => ToolInstaller.InstallAsync(new ToolInstallRequest
        {
            Manifest = manifest,
            Id = "alpha",
            Cache = cache,
        }));

        Assert.Equal(ToolInstallException.DefaultCode, error.Code);
        Assert.Contains("需要联网", error.Message);
        Assert.Contains("--yes", error.Suggestion);
        Assert.Empty(cache.List());
    }

    [Fact]
    public async Task Install_WithExplicitYes_DownloadsThroughProvidedHandler()
    {
        using var temp = new TempFolder();
        var zip = CreateZip(temp.Root, "alpha.zip", ("alpha/bin/alpha.exe", "fake"));
        var bytes = await File.ReadAllBytesAsync(zip);
        var manifest = WriteManifest(
            temp.Root,
            AutoJson("alpha", ToolHashing.ComputeFileSha256(zip), bytes.Length, downloadUrl: "https://example.invalid/alpha.zip"));
        var cache = new ToolCache(Path.Combine(temp.Root, "cache"));
        var handler = new StubHandler(bytes);
        var factoryCalls = 0;

        var result = await ToolInstaller.InstallAsync(new ToolInstallRequest
        {
            Manifest = manifest,
            Id = "alpha",
            Cache = cache,
            AllowDownload = true,
            HttpClientFactory = () =>
            {
                factoryCalls++;
                return new HttpClient(handler);
            },
        });

        Assert.Equal(1, factoryCalls);
        Assert.Equal(1, handler.Requests);
        Assert.Equal("https://example.invalid/alpha.zip", handler.LastUri!.ToString());
        Assert.Equal(ToolStatus.Ready, result.Status);
        Assert.True(File.Exists(Path.Combine(result.Path!, "bin", "alpha.exe")));
    }

    [Fact]
    public async Task Install_ShaMismatch_FailsAndLeavesNoCacheEntryOrTempDirectory()
    {
        using var temp = new TempFolder();
        var zip = CreateZip(temp.Root, "alpha.zip", ("alpha/bin/alpha.exe", "fake"));
        var manifest = WriteManifest(
            temp.Root,
            AutoJson("alpha", new string('f', 64), new FileInfo(zip).Length, marker: "bin/alpha.exe"));
        var cache = new ToolCache(Path.Combine(temp.Root, "cache"));

        var error = await Assert.ThrowsAsync<ToolInstallException>(() => ToolInstaller.InstallAsync(new ToolInstallRequest
        {
            Manifest = manifest,
            Id = "alpha",
            Cache = cache,
            Source = zip,
        }));

        Assert.Contains("sha256 校验失败", error.Message);
        Assert.Empty(cache.List());
        Assert.False(Directory.Exists(cache.TempRoot) && Directory.EnumerateDirectories(cache.TempRoot).Any());
    }

    [Fact]
    public async Task Install_ZipWithEscapingEntry_IsRejected()
    {
        using var temp = new TempFolder();
        var zip = CreateZip(temp.Root, "evil.zip", ("../evil.txt", "boom"));
        var manifest = WriteManifest(
            temp.Root,
            AutoJson("alpha", ToolHashing.ComputeFileSha256(zip), new FileInfo(zip).Length, marker: null, singleRoot: false));
        var cache = new ToolCache(Path.Combine(temp.Root, "cache"));

        var error = await Assert.ThrowsAsync<ToolInstallException>(() => ToolInstaller.InstallAsync(new ToolInstallRequest
        {
            Manifest = manifest,
            Id = "alpha",
            Cache = cache,
            Source = zip,
        }));

        Assert.Contains("越界", error.Message);
        Assert.Empty(cache.List());
        Assert.False(File.Exists(Path.Combine(temp.Root, "evil.txt")));
    }

    [Fact]
    public async Task Install_DiscoverOnlyTool_ThrowsDedicatedCode()
    {
        using var temp = new TempFolder();
        var manifest = WriteManifest(
            temp.Root,
            """{"id":"jdk","displayName":"JDK","kind":"discover-only","version":"21","purpose":"测试","license":"GPL-2.0","installHint":"winget install EclipseAdoptium.Temurin.21.JDK"}""");
        var cache = new ToolCache(Path.Combine(temp.Root, "cache"));

        var error = await Assert.ThrowsAsync<ToolInstallException>(() => ToolInstaller.InstallAsync(new ToolInstallRequest
        {
            Manifest = manifest,
            Id = "jdk",
            Cache = cache,
        }));

        Assert.Equal(ToolInstallException.DiscoverOnlyCode, error.Code);
        Assert.Contains("只发现", error.Message);
    }

    [Fact]
    public async Task Install_BundledTool_VerifiesHashWithoutCopyingIntoCache()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(Path.Combine(temp.Root, "assets"));
        var zip = CreateZip(Path.Combine(temp.Root, "assets"), "alpha.zip", ("alpha/bin/alpha.exe", "fake"));
        var manifest = WriteManifest(
            temp.Root,
            $$"""{"id":"alpha","displayName":"Alpha","kind":"bundled","version":"1.0.0","purpose":"测试","license":"MIT","path":"assets/alpha.zip","sizeBytes":{{new FileInfo(zip).Length}},"sha256":"{{ToolHashing.ComputeFileSha256(zip)}}"}""");
        var cache = new ToolCache(Path.Combine(temp.Root, "cache"));

        var result = await ToolInstaller.InstallAsync(new ToolInstallRequest
        {
            Manifest = manifest,
            Id = "alpha",
            Cache = cache,
        });

        Assert.Equal(ToolStatus.Ready, result.Status);
        Assert.False(result.Changed);
        Assert.Contains("校验通过", result.Message);
        Assert.Contains("不进缓存", result.Message);
        Assert.Empty(cache.List());
    }

    [Fact]
    public async Task Install_BundledTool_FallsBackToExtraCandidatesWhenManifestPathMissing()
    {
        using var temp = new TempFolder();
        var assets = Directory.CreateDirectory(Path.Combine(temp.Root, "app", "bepinex")).FullName;
        var zip = CreateZip(assets, "alpha.zip", ("alpha/bin/alpha.exe", "fake"));
        var manifest = WriteManifest(
            temp.Root,
            $$"""{"id":"alpha","displayName":"Alpha","kind":"bundled","version":"1.0.0","purpose":"测试","license":"MIT","path":"bepinex/alpha.zip","sizeBytes":{{new FileInfo(zip).Length}},"sha256":"{{ToolHashing.ComputeFileSha256(zip)}}"}""");
        var cache = new ToolCache(Path.Combine(temp.Root, "cache"));

        // 发布包布局：清单在 tools/、资产在 app/bepinex/；清单 path 只相对清单目录写，安装器靠额外候选兜底。
        var result = await ToolInstaller.InstallAsync(new ToolInstallRequest
        {
            Manifest = manifest,
            Id = "alpha",
            Cache = cache,
            ExtraCandidates = new[] { zip },
        });

        Assert.Equal(ToolStatus.Ready, result.Status);
        Assert.Equal(Path.GetFullPath(zip), Path.GetFullPath(result.Path!));
        Assert.Contains("校验通过", result.Message);
        Assert.Empty(cache.List());
    }

    [Fact]
    public async Task Install_MissingLocalSource_ReportsExplicitly()
    {
        using var temp = new TempFolder();
        var manifest = WriteManifest(
            temp.Root,
            AutoJson("alpha", new string('a', 64), 100, marker: "bin/alpha.exe"));
        var cache = new ToolCache(Path.Combine(temp.Root, "cache"));

        var error = await Assert.ThrowsAsync<ToolInstallException>(() => ToolInstaller.InstallAsync(new ToolInstallRequest
        {
            Manifest = manifest,
            Id = "alpha",
            Cache = cache,
            Source = Path.Combine(temp.Root, "missing.zip"),
        }));

        Assert.Contains("离线来源不存在", error.Message);
    }

    [Fact]
    public async Task Install_DryRun_PlansWithoutTouchingDisk()
    {
        using var temp = new TempFolder();
        var zip = CreateZip(temp.Root, "alpha.zip", ("alpha/bin/alpha.exe", "fake"));
        var manifest = WriteManifest(
            temp.Root,
            AutoJson("alpha", ToolHashing.ComputeFileSha256(zip), new FileInfo(zip).Length, marker: "bin/alpha.exe"));
        var cache = new ToolCache(Path.Combine(temp.Root, "cache"));

        var result = await ToolInstaller.InstallAsync(new ToolInstallRequest
        {
            Manifest = manifest,
            Id = "alpha",
            Cache = cache,
            Source = zip,
            DryRun = true,
        });

        Assert.False(result.Changed);
        Assert.Empty(cache.List());
        Assert.False(Directory.Exists(Path.Combine(cache.Root, "alpha")));
    }

    private static ToolManifestDocument WriteManifest(string root, string toolJson)
    {
        var path = Path.Combine(root, "tools-manifest.json");
        File.WriteAllText(path, $$"""{"schemaVersion":1,"tools":[{{toolJson}}]}""");
        return ToolManifestLoader.Load(path);
    }

    private static string AutoJson(
        string id,
        string sha256,
        long sizeBytes,
        string? downloadUrl = null,
        string? marker = "bin/alpha.exe",
        bool singleRoot = true)
    {
        var parts = new List<string>
        {
            $"\"id\":{JsonSerializer.Serialize(id)}",
            "\"displayName\":\"Alpha\"",
            "\"kind\":\"auto-download\"",
            "\"version\":\"1.0.0\"",
            "\"purpose\":\"测试用工具\"",
            "\"license\":\"MIT\"",
            "\"source\":\"https://example.invalid/releases\"",
            $"\"sizeBytes\":{sizeBytes}",
            $"\"sha256\":{JsonSerializer.Serialize(sha256)}",
            "\"archive\":\"zip\"",
        };
        if (downloadUrl is not null)
        {
            parts.Add($"\"downloadUrl\":{JsonSerializer.Serialize(downloadUrl)}");
        }

        if (marker is not null)
        {
            parts.Add($"\"marker\":{JsonSerializer.Serialize(marker)}");
        }

        if (!singleRoot)
        {
            parts.Add("\"stripSingleRoot\":false");
        }

        return "{" + string.Join(',', parts) + "}";
    }

    private static string CreateZip(string root, string name, params (string Name, string Content)[] entries)
    {
        var path = Path.Combine(root, name);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entryName, content) in entries)
        {
            var entry = archive.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }

        return path;
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly byte[] _payload;

        public StubHandler(byte[] payload) => _payload = payload;

        public int Requests { get; private set; }

        public Uri? LastUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            LastUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_payload) });
        }
    }
}

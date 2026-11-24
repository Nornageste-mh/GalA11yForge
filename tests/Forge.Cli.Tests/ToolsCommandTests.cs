using System.IO.Compression;
using System.Text.Json;
using GalA11yForge.Core.Tools;

namespace GalA11yForge.Cli.Tests;

/// <summary>
/// <c>forge tools list|install|prune</c> 与 doctor「工具」段：合成清单、临时缓存、本地 zip，
/// 不联网、不碰真实大文件；install 默认必须离线可验证。
/// </summary>
public sealed class ToolsCommandTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "forge-cli-tests", Guid.NewGuid().ToString("N"));

    public ToolsCommandTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task ToolsList_Json_ResolvesManifestAndShowsOfflineInstallCommand()
    {
        var manifest = WriteManifest(AutoJson("alpha", Sha("alpha"), 1234));

        var result = await RunAsync(
            "tools", "list", "--json",
            "--manifest", manifest,
            "--cache-root", Path.Combine(_root, "cache"),
            "--workspace", Path.Combine(_root, "ws"));

        Assert.Equal(0, result.ExitCode);
        using var document = JsonDocument.Parse(result.Stdout);
        var root = document.RootElement;
        Assert.True(root.GetProperty("ok").GetBoolean());
        Assert.Equal("tools", root.GetProperty("command").GetString());
        Assert.Equal("list", root.GetProperty("subcommand").GetString());
        Assert.Equal(1, root.GetProperty("total").GetInt32());
        Assert.Equal(0, root.GetProperty("found").GetInt32());
        var tool = root.GetProperty("tools")[0];
        Assert.Equal("alpha", tool.GetProperty("id").GetString());
        Assert.Equal("auto-download", tool.GetProperty("kind").GetString());
        Assert.Equal("needs-download", tool.GetProperty("status").GetString());
        Assert.Contains("forge tools install alpha --from", tool.GetProperty("installCommand").GetString());
    }

    [Fact]
    public async Task ToolsInstall_FromLocalZip_WritesWorkspaceReference()
    {
        var zip = CreateZip("alpha.zip", ("alpha/bin/alpha.exe", "fake"));
        var manifest = WriteManifest(AutoJson("alpha", zip, marker: "bin/alpha.exe"));
        var workspace = Path.Combine(_root, "ws");

        var result = await RunAsync(
            "tools", "install", "alpha", "--json",
            "--from", zip,
            "--manifest", manifest,
            "--cache-root", Path.Combine(_root, "cache"),
            "--workspace", workspace);

        Assert.Equal(0, result.ExitCode);
        using var document = JsonDocument.Parse(result.Stdout);
        Assert.True(document.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("ready", document.RootElement.GetProperty("tool").GetProperty("status").GetString());
        Assert.False(string.IsNullOrWhiteSpace(document.RootElement.GetProperty("referencePath").GetString()));

        using var references = JsonDocument.Parse(File.ReadAllText(Path.Combine(workspace, "tools.json")));
        Assert.Equal("alpha", references.RootElement.GetProperty("tools")[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task ToolsInstall_NetworkSourceWithoutYes_FailsWithCopyableSuggestion()
    {
        var zip = CreateZip("alpha.zip", ("alpha/bin/alpha.exe", "fake"));
        var manifest = WriteManifest(AutoJson("alpha", zip, marker: "bin/alpha.exe", downloadUrl: "https://example.invalid/alpha.zip"));
        var cacheRoot = Path.Combine(_root, "cache");

        var result = await RunAsync(
            "tools", "install", "alpha", "--json",
            "--manifest", manifest,
            "--cache-root", cacheRoot,
            "--workspace", Path.Combine(_root, "ws"));

        Assert.Equal(3, result.ExitCode);
        using var document = JsonDocument.Parse(result.Stdout);
        Assert.False(document.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("E_TOOL_INSTALL", document.RootElement.GetProperty("code").GetString());
        Assert.Contains("需要联网", document.RootElement.GetProperty("message").GetString());
        Assert.Contains("--yes", document.RootElement.GetProperty("suggestion").GetString());
        Assert.False(Directory.Exists(Path.Combine(cacheRoot, "alpha")));
    }

    [Fact]
    public async Task ToolsPrune_ReportsByDefault_DeletesOnlyWithApply()
    {
        var alphaZip = CreateZip("alpha.zip", ("alpha/bin/alpha.exe", "a"));
        var betaZip = CreateZip("beta.zip", ("beta/bin/beta.exe", "b"));
        var manifest = WriteManifest(
            AutoJson("alpha", alphaZip, marker: "bin/alpha.exe"),
            AutoJson("beta", betaZip, marker: "bin/beta.exe"));
        var cacheRoot = Path.Combine(_root, "cache");
        var installWorkspace = Path.Combine(_root, "install-ws");
        var emptyWorkspace = Path.Combine(_root, "empty-ws");
        Directory.CreateDirectory(emptyWorkspace);

        Assert.Equal(0, (await RunAsync(
            "tools", "install", "alpha", "--json", "--from", alphaZip,
            "--manifest", manifest, "--cache-root", cacheRoot, "--workspace", installWorkspace)).ExitCode);
        Assert.Equal(0, (await RunAsync(
            "tools", "install", "beta", "--json", "--from", betaZip,
            "--manifest", manifest, "--cache-root", cacheRoot, "--workspace", installWorkspace)).ExitCode);
        Assert.Equal(2, new ToolCache(cacheRoot).List().Count);

        var report = await RunAsync(
            "tools", "prune", "--json",
            "--manifest", manifest,
            "--cache-root", cacheRoot,
            "--workspace", emptyWorkspace);

        Assert.Equal(0, report.ExitCode);
        using (var document = JsonDocument.Parse(report.Stdout))
        {
            var root = document.RootElement;
            Assert.False(root.GetProperty("applied").GetBoolean());
            Assert.Equal(2, root.GetProperty("deleteCount").GetInt32());
            Assert.Equal(JsonValueKind.Null, root.GetProperty("result").ValueKind);
            var actions = root.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("action").GetString()).ToArray();
            Assert.Equal(2, actions.Count(action => action == "delete"));
        }

        Assert.Equal(2, new ToolCache(cacheRoot).List().Count);

        var applied = await RunAsync(
            "tools", "prune", "--json", "--apply",
            "--manifest", manifest,
            "--cache-root", cacheRoot,
            "--workspace", emptyWorkspace);

        Assert.Equal(0, applied.ExitCode);
        using (var document = JsonDocument.Parse(applied.Stdout))
        {
            var root = document.RootElement;
            Assert.True(root.GetProperty("applied").GetBoolean());
            Assert.Equal(2, root.GetProperty("result").GetProperty("deletedEntries").GetInt32());
        }

        Assert.Empty(new ToolCache(cacheRoot).List());
        Assert.True(File.Exists(Path.Combine(installWorkspace, "tools.json")));
    }

    [Fact]
    public async Task Doctor_IncludesToolsSectionWithPathsOrInstallCommands()
    {
        var zip = CreateZip("alpha.zip", ("alpha/bin/alpha.exe", "fake"));
        var manifest = WriteManifest(AutoJson("alpha", zip, marker: "bin/alpha.exe"));

        var result = await RunAsync(
            "doctor", "--json",
            "--manifest", manifest,
            "--cache-root", Path.Combine(_root, "cache"),
            "--workspace", Path.Combine(_root, "ws"));

        using var document = JsonDocument.Parse(result.Stdout);
        var check = document.RootElement.GetProperty("data").GetProperty("checks")
            .EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == "工具");
        Assert.True(check.GetProperty("optional").GetBoolean());
        Assert.Contains("Alpha", check.GetProperty("detail").GetString());
        Assert.Contains("forge tools install alpha", check.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task ToolsInstall_UnknownId_ReturnsArgumentErrorNotInternalError()
    {
        var manifest = WriteManifest(AutoJson("alpha", Sha("alpha"), 1234));

        var result = await RunAsync(
            "tools", "install", "nope", "--json",
            "--manifest", manifest,
            "--cache-root", Path.Combine(_root, "cache"),
            "--workspace", Path.Combine(_root, "ws"));

        Assert.Equal(2, result.ExitCode);
        using var document = JsonDocument.Parse(result.Stdout);
        Assert.False(document.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("E_TOOL_MANIFEST", document.RootElement.GetProperty("code").GetString());
        Assert.Contains("没有 id 为 nope 的工具", document.RootElement.GetProperty("message").GetString());
        Assert.Contains("forge tools list", document.RootElement.GetProperty("suggestion").GetString());
    }

    [Fact]
    public async Task Install_WithRollback_IsRejectedAndPointsAtVerify()
    {
        var result = await RunAsync(
            "install", "--game", _root, "--rollback", "--json");

        Assert.Equal(2, result.ExitCode);
        using var document = JsonDocument.Parse(result.Stdout);
        Assert.False(document.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("E_ARG_INVALID", document.RootElement.GetProperty("code").GetString());
        Assert.Contains("--rollback 只能和 verify 一起用", document.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task ToolsPrune_Apply_CleansTempDirectoryEvenWhenNoVersionToDelete()
    {
        var manifest = WriteManifest(AutoJson("alpha", Sha("alpha"), 1234));
        var cacheRoot = Path.Combine(_root, "cache-prune-temp");
        var cache = new ToolCache(cacheRoot);
        var temp = Path.Combine(cache.Root, ToolCache.TempDirectoryName, "a");
        Directory.CreateDirectory(temp);
        File.WriteAllText(Path.Combine(temp, "junk.bin"), "junk");
        var workspace = Path.Combine(_root, "ws-prune-temp");
        Directory.CreateDirectory(workspace);

        var applied = await RunAsync(
            "tools", "prune", "--json", "--apply",
            "--manifest", manifest,
            "--cache-root", cacheRoot,
            "--workspace", workspace);

        Assert.Equal(0, applied.ExitCode);
        using var document = JsonDocument.Parse(applied.Stdout);
        Assert.Equal(1, document.RootElement.GetProperty("result").GetProperty("deletedTempDirectories").GetInt32());
        Assert.False(Directory.Exists(temp));
    }

    [Fact]
    public async Task ToolsInstall_BundledWithFrom_ReturnsArgumentError()
    {
        var manifest = WriteManifest(
            $$"""{"id":"bepinex5","displayName":"BepInEx 5","kind":"bundled","version":"5.4.23.5","purpose":"p","license":"LGPL-2.1","path":"assets/bepinex5.zip","sizeBytes":1,"sha256":"{{Sha("x")}}"}""");
        var from = Path.Combine(_root, "whatever.zip");
        File.WriteAllText(from, "not a zip");

        var result = await RunAsync(
            "tools", "install", "bepinex5", "--json", "--from", from,
            "--manifest", manifest,
            "--cache-root", Path.Combine(_root, "cache-b"),
            "--workspace", Path.Combine(_root, "ws-b"));

        Assert.Equal(2, result.ExitCode);
        using var document = JsonDocument.Parse(result.Stdout);
        Assert.Equal("E_ARG_INVALID", document.RootElement.GetProperty("code").GetString());
        Assert.Contains("随包工具", document.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Doctor_IncludesToolSelfCheckSection()
    {
        var manifest = WriteManifest(AutoJson("alpha", Sha("alpha"), 1234));

        var result = await RunAsync(
            "doctor", "--json",
            "--manifest", manifest,
            "--cache-root", Path.Combine(_root, "cache"),
            "--workspace", Path.Combine(_root, "ws"));

        using var document = JsonDocument.Parse(result.Stdout);
        var check = document.RootElement.GetProperty("data").GetProperty("checks")
            .EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == "工具自检");
        Assert.True(check.GetProperty("optional").GetBoolean());
        Assert.False(check.GetProperty("passed").GetBoolean());
        Assert.Contains("selfcheck", check.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task ToolsSelfcheck_Json_ReturnsStructuredChecks()
    {
        var manifest = WriteManifest(
            """{"id":"alpha","displayName":"Alpha","kind":"discover-only","version":"1.0.0","purpose":"测试用","license":"MIT","installHint":"install alpha","marker":"Alpha.exe","executables":["Alpha.exe"]}""");
        var toolDirectory = Path.Combine(_root, "tool-alpha");
        Directory.CreateDirectory(toolDirectory);
        File.WriteAllBytes(Path.Combine(toolDirectory, "Alpha.exe"), [0x4D, 0x5A, 0x00, 0x00]);

        var result = await RunAsync(
            "tools", "selfcheck", "--json",
            "--manifest", manifest,
            "--cache-root", Path.Combine(_root, "cache"),
            "--workspace", Path.Combine(_root, "ws"),
            "--option", "tool.alpha.path=" + toolDirectory);

        Assert.Equal(0, result.ExitCode);
        using var document = JsonDocument.Parse(result.Stdout);
        var root = document.RootElement;
        Assert.True(root.GetProperty("ok").GetBoolean());
        Assert.Equal("tools", root.GetProperty("command").GetString());
        Assert.Equal("selfcheck", root.GetProperty("subcommand").GetString());
        var data = root.GetProperty("data");
        Assert.Equal(1, data.GetProperty("total").GetInt32());
        var firstReport = data.GetProperty("reports")[0];
        Assert.Equal("alpha", firstReport.GetProperty("toolId").GetString());
        Assert.True(firstReport.GetProperty("found").GetBoolean());
        Assert.True(firstReport.GetProperty("ok").GetBoolean(), data.GetProperty("checks").GetRawText());
        var checks = data.GetProperty("checks").EnumerateArray().ToArray();
        Assert.NotEmpty(checks);
        Assert.Contains(checks, item => item.GetProperty("id").GetString() == "found");
        foreach (var check in checks)
        {
            Assert.False(string.IsNullOrWhiteSpace(check.GetProperty("toolId").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(check.GetProperty("id").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(check.GetProperty("title").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(check.GetProperty("message").GetString()));
            Assert.Contains(check.GetProperty("severity").GetString(), new[] { "info", "warning", "error" });
        }
    }

    [Fact]
    public async Task ToolsSelfcheck_UnknownId_ReturnsManifestError()
    {
        var manifest = WriteManifest(AutoJson("alpha", Sha("alpha"), 1234));

        var result = await RunAsync(
            "tools", "selfcheck", "nope", "--json",
            "--manifest", manifest,
            "--cache-root", Path.Combine(_root, "cache"),
            "--workspace", Path.Combine(_root, "ws"));

        Assert.Equal(2, result.ExitCode);
        using var document = JsonDocument.Parse(result.Stdout);
        Assert.False(document.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("E_TOOL_MANIFEST", document.RootElement.GetProperty("code").GetString());
        Assert.Contains("没有 id 为 nope 的工具", document.RootElement.GetProperty("message").GetString());
        Assert.Contains("forge tools list", document.RootElement.GetProperty("suggestion").GetString());
    }

    [Fact]
    public async Task ToolsSelfcheck_MissingAutoDownloadTool_ReturnsDependencyMissing()
    {
        var manifest = WriteManifest(AutoJson("alpha", Sha("alpha"), 1234));

        var result = await RunAsync(
            "tools", "selfcheck", "--json",
            "--manifest", manifest,
            "--cache-root", Path.Combine(_root, "cache"),
            "--workspace", Path.Combine(_root, "ws"));

        Assert.Equal(3, result.ExitCode);
        using var document = JsonDocument.Parse(result.Stdout);
        Assert.False(document.RootElement.GetProperty("ok").GetBoolean());
        var data = document.RootElement.GetProperty("data");
        Assert.True(data.GetProperty("errors").GetInt32() >= 1);
        Assert.Contains(
            data.GetProperty("checks").EnumerateArray(),
            item => item.GetProperty("severity").GetString() == "error");
    }

    [Fact]
    public async Task ToolsInstallFailure_IncludesSelfCheckDetails()
    {
        var zip = CreateZip("alpha.zip", ("alpha/bin/alpha.exe", "fake"));
        var correct = ToolHashing.ComputeFileSha256(zip);
        var manifest = WriteManifest(
            AutoJson("alpha", zip, marker: "bin/alpha.exe").Replace(correct, Sha("wrong"), StringComparison.Ordinal));

        var result = await RunAsync(
            "tools", "install", "alpha", "--json",
            "--from", zip,
            "--manifest", manifest,
            "--cache-root", Path.Combine(_root, "cache"),
            "--workspace", Path.Combine(_root, "ws"));

        Assert.Equal(3, result.ExitCode);
        using var document = JsonDocument.Parse(result.Stdout);
        var root = document.RootElement;
        Assert.False(root.GetProperty("ok").GetBoolean());
        var details = root.GetProperty("details");
        Assert.False(string.IsNullOrWhiteSpace(details.GetProperty("selfCheck").GetString()));
        Assert.Contains("forge tools selfcheck alpha", details.GetProperty("selfCheckCommand").GetString());
        Assert.Contains("forge tools selfcheck alpha", root.GetProperty("suggestion").GetString());
    }

    private async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = await CliApplication.RunAsync(args, stdout, stderr, CancellationToken.None);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    private string WriteManifest(params string[] toolsJson)
    {
        var path = Path.Combine(_root, "tools-manifest.json");
        File.WriteAllText(path, $$"""{"schemaVersion":1,"tools":[{{string.Join(',', toolsJson)}}]}""");
        return path;
    }

    private string CreateZip(string name, params (string Name, string Content)[] entries)
    {
        var path = Path.Combine(_root, name);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entryName, content) in entries)
        {
            var entry = archive.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }

        return path;
    }

    private static string Sha(string seed)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(seed)))
            .ToLowerInvariant();

    private static string AutoJson(
        string id,
        string zipOrSha,
        long sizeBytes = 16,
        string? marker = null,
        string? downloadUrl = null)
    {
        var sha = File.Exists(zipOrSha) ? ToolHashing.ComputeFileSha256(zipOrSha) : zipOrSha;
        if (File.Exists(zipOrSha))
        {
            sizeBytes = new FileInfo(zipOrSha).Length;
        }

        var parts = new List<string>
        {
            $"\"id\":{JsonSerializer.Serialize(id)}",
            $"\"displayName\":\"{char.ToUpperInvariant(id[0])}{id[1..]}\"",
            "\"kind\":\"auto-download\"",
            "\"version\":\"1.0.0\"",
            "\"purpose\":\"测试用工具\"",
            "\"license\":\"MIT\"",
            "\"source\":\"https://example.invalid/releases\"",
            $"\"sizeBytes\":{sizeBytes}",
            $"\"sha256\":{JsonSerializer.Serialize(sha)}",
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

        return "{" + string.Join(',', parts) + "}";
    }
}

using GalA11yForge.Core.Tools;

namespace GalA11yForge.Core.Tests;

/// <summary>
/// 发现顺序是产品的硬约定：显式 → 随包 → 额外候选 → 缓存 → 用户配置 → 环境变量 → 注册表
/// → 常见目录 → PATH。这里用临时目录与注入的注册表 reader 验证，不联网、不读真实注册表。
/// </summary>
public sealed class ToolResolverTests
{
    [Fact]
    public void ExplicitPath_WinsOverEverything()
    {
        using var temp = new TempFolder();
        var explicitRoot = CreateToolDirectory(temp, "explicit");
        var envRoot = CreateToolDirectory(temp, "env");
        var manifest = WriteManifest(temp, AutoTool(environmentVariable: "TOOL_HOME"));
        var context = new ToolResolutionContext
        {
            Manifest = manifest,
            ExplicitPaths = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["tool"] = explicitRoot },
            Environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["TOOL_HOME"] = envRoot },
            ProbeRegistry = false,
        };

        var location = ToolResolver.Resolve(context, manifest.Get("tool"));

        Assert.Equal(ToolStatus.Ready, location.Status);
        Assert.Equal("显式指定", location.Source);
        Assert.Equal(Path.GetFullPath(explicitRoot), location.Path);
    }

    [Fact]
    public void UserConfig_BeatsEnvironment()
    {
        using var temp = new TempFolder();
        var userRoot = CreateToolDirectory(temp, "user");
        var envRoot = CreateToolDirectory(temp, "env");
        var manifest = WriteManifest(temp, AutoTool(environmentVariable: "TOOL_HOME"));
        var context = new ToolResolutionContext
        {
            Manifest = manifest,
            UserConfiguredPaths = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["tool"] = userRoot },
            Environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["TOOL_HOME"] = envRoot },
            ProbeRegistry = false,
        };

        var location = ToolResolver.Resolve(context, manifest.Get("tool"));

        Assert.Equal("用户配置 tools.json", location.Source);
        Assert.Equal(Path.GetFullPath(userRoot), location.Path);
    }

    [Fact]
    public void EnvironmentVariable_BeatsProbeAndPath()
    {
        using var temp = new TempFolder();
        var envRoot = CreateToolDirectory(temp, "env");
        var probeParent = Path.Combine(temp.Root, "probes");
        Directory.CreateDirectory(probeParent);
        var manifest = WriteManifest(temp, AutoTool(environmentVariable: "TOOL_HOME", probe: "%TESTROOT%/probes/probe_*", executable: "tool.exe"));
        var pathRoot = CreateToolDirectory(temp, "path", marker: "tool.exe");
        var context = new ToolResolutionContext
        {
            Manifest = manifest,
            Environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["TOOL_HOME"] = envRoot,
                ["TESTROOT"] = temp.Root,
            },
            PathDirectories = new[] { pathRoot },
            ProbeRegistry = false,
        };

        var location = ToolResolver.Resolve(context, manifest.Get("tool"));

        Assert.Equal("环境变量 TOOL_HOME", location.Source);
        Assert.Equal(Path.GetFullPath(envRoot), location.Path);
    }

    [Fact]
    public void Registry_IsSkippedWhenReaderReturnsNull_AndUsedWhenItReads()
    {
        using var temp = new TempFolder();
        var registryRoot = CreateToolDirectory(temp, "registry");
        var manifest = WriteManifest(temp, AutoTool(registryKey: "HKLM\\\\SOFTWARE\\\\Fake"));
        var calls = new List<string>();

        var withValue = new ToolResolutionContext
        {
            Manifest = manifest,
            ProbeRegistry = true,
            RegistryReader = (key, value) =>
            {
                calls.Add($"{key}|{value}");
                return registryRoot;
            },
        };

        var found = ToolResolver.Resolve(withValue, manifest.Get("tool"));
        Assert.Equal(ToolStatus.Ready, found.Status);
        Assert.StartsWith("注册表 HKLM", found.Source, StringComparison.Ordinal);
        Assert.Equal("HKLM\\SOFTWARE\\Fake|InstallLocation", Assert.Single(calls));

        var withoutValue = new ToolResolutionContext
        {
            Manifest = manifest,
            ProbeRegistry = true,
            RegistryReader = static (_, _) => null,
        };
        var missing = ToolResolver.Resolve(withoutValue, manifest.Get("tool"));
        Assert.Equal(ToolStatus.NeedsDownload, missing.Status);
        Assert.Contains(missing.Probes, probe => probe.Contains("注册表", StringComparison.Ordinal));
    }

    [Fact]
    public void ProbeDirectory_Wildcard_PicksHighestOrdinalCandidate()
    {
        using var temp = new TempFolder();
        var parent = Path.Combine(temp.Root, "ghidra_dirs");
        Directory.CreateDirectory(parent);
        CreateToolDirectory(temp, Path.Combine("ghidra_dirs", "ghidra_1"));
        CreateToolDirectory(temp, Path.Combine("ghidra_dirs", "ghidra_2"));
        var manifest = WriteManifest(temp, AutoTool(probe: "%TESTROOT%/ghidra_dirs/ghidra_*"));
        var context = new ToolResolutionContext
        {
            Manifest = manifest,
            Environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["TESTROOT"] = temp.Root },
            ProbeRegistry = false,
        };

        var location = ToolResolver.Resolve(context, manifest.Get("tool"));

        Assert.Equal(ToolStatus.Ready, location.Status);
        Assert.EndsWith("ghidra_2", location.Path, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("常见目录", location.Source, StringComparison.Ordinal);
    }

    [Fact]
    public void Path_Executable_IsFound()
    {
        using var temp = new TempFolder();
        var pathRoot = Path.Combine(temp.Root, "path");
        Directory.CreateDirectory(pathRoot);
        File.WriteAllText(Path.Combine(pathRoot, "tool.exe"), "fake");
        var manifest = WriteManifest(temp, AutoTool(marker: null, executable: "tool.exe"));
        var context = new ToolResolutionContext
        {
            Manifest = manifest,
            PathDirectories = new[] { pathRoot },
            ProbeRegistry = false,
        };

        var location = ToolResolver.Resolve(context, manifest.Get("tool"));

        Assert.Equal(ToolStatus.Ready, location.Status);
        Assert.Equal("PATH tool.exe", location.Source);
    }

    [Fact]
    public void MissingAutoDownload_ReportsNeedsDownloadWithOneCopyableCommand()
    {
        using var temp = new TempFolder();
        var manifest = WriteManifest(temp, AutoTool());
        var context = new ToolResolutionContext { Manifest = manifest, ProbeRegistry = false };

        var location = ToolResolver.Resolve(context, manifest.Get("tool"));

        Assert.Equal(ToolStatus.NeedsDownload, location.Status);
        Assert.False(location.Found);
        Assert.Equal("需下载", location.StatusText);
        Assert.Contains("forge tools install tool --yes", location.InstallCommand, StringComparison.Ordinal);
        Assert.Contains("未安装", location.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingAutoDownloadWithoutUrl_SuggestsOfflineFrom()
    {
        using var temp = new TempFolder();
        var manifest = WriteManifest(temp, AutoTool(downloadUrl: null));
        var context = new ToolResolutionContext { Manifest = manifest, ProbeRegistry = false };

        var location = ToolResolver.Resolve(context, manifest.Get("tool"));

        Assert.Equal(ToolStatus.NeedsDownload, location.Status);
        Assert.Contains("--from", location.InstallCommand, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingDiscoverOnly_ShowsInstallHint()
    {
        using var temp = new TempFolder();
        var manifest = WriteManifest(temp, """
            {"id":"gamma","displayName":"Gamma","kind":"discover-only","version":"3.0.0","purpose":"p","license":"MIT","installHint":"winget install Example.Gamma"}
            """);
        var context = new ToolResolutionContext { Manifest = manifest, ProbeRegistry = false };

        var location = ToolResolver.Resolve(context, manifest.Get("gamma"));

        Assert.Equal(ToolStatus.Missing, location.Status);
        Assert.Contains("winget install Example.Gamma", location.Detail, StringComparison.Ordinal);
        Assert.Equal("winget install Example.Gamma", location.InstallCommand);
    }

    [Fact]
    public void VersionFile_IsReadIntoVersion()
    {
        using var temp = new TempFolder();
        var root = CreateToolDirectory(temp, "env");
        File.WriteAllText(Path.Combine(root, "release"), "JAVA_VERSION=\"21.0.12\"\r\n");
        var manifest = WriteManifest(temp, AutoTool(environmentVariable: "TOOL_HOME", versionFile: "release", versionLinePrefix: "JAVA_VERSION="));
        var context = new ToolResolutionContext
        {
            Manifest = manifest,
            Environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["TOOL_HOME"] = root },
            ProbeRegistry = false,
        };

        var location = ToolResolver.Resolve(context, manifest.Get("tool"));

        Assert.Equal("21.0.12", location.Version);
        Assert.Contains("21.0.12", location.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingBundled_ReportsVerificationCommand()
    {
        using var temp = new TempFolder();
        var manifest = WriteManifest(temp, """
            {"id":"beta","displayName":"Beta","kind":"bundled","version":"2.0.0","purpose":"p","license":"MIT","path":"missing.zip","sizeBytes":3,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}
            """);
        var context = new ToolResolutionContext { Manifest = manifest, ProbeRegistry = false };

        var location = ToolResolver.Resolve(context, manifest.Get("beta"));

        Assert.Equal(ToolStatus.Missing, location.Status);
        Assert.Equal("forge tools install beta", location.InstallCommand);
        Assert.Contains("不在随包", location.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ExpandEnvironment_KeepsUnknownVariablesLiteral()
    {
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["KNOWN"] = "yes" };

        Assert.Equal("yes/x", ToolResolutionContext.ExpandEnvironment("%KNOWN%/x", environment));
        Assert.Equal("%UNKNOWN%/x", ToolResolutionContext.ExpandEnvironment("%UNKNOWN%/x", environment));
    }

    [Fact]
    public void SplitPath_DropsEmptyEntries()
    {
        var directories = ToolResolutionContext.SplitPath("C:\\one;; \"C:\\two\" ;");

        Assert.Equal(new[] { "C:\\one", "C:\\two" }, directories);
    }

    private static string CreateToolDirectory(TempFolder temp, string relative, string marker = "bin/tool.exe")
    {
        var root = Path.Combine(temp.Root, relative);
        var markerPath = Path.Combine(root, marker);
        Directory.CreateDirectory(Path.GetDirectoryName(markerPath)!);
        File.WriteAllText(markerPath, "fake");
        return root;
    }

    private static ToolManifestDocument WriteManifest(TempFolder temp, string toolsJson)
    {
        var directory = Path.Combine(temp.Root, "manifest");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, ToolManifestLoader.FileName);
        File.WriteAllText(path, $$"""{"schemaVersion":1,"tools":[{{toolsJson}}]}""");
        return ToolManifestLoader.Load(path);
    }

    private static string AutoTool(
        string? downloadUrl = "https://example.invalid/tool.zip",
        string? marker = "bin/tool.exe",
        string? environmentVariable = null,
        string? probe = null,
        string? executable = null,
        string? registryKey = null,
        string? versionFile = null,
        string? versionLinePrefix = null)
    {
        var properties = new List<string>
        {
            "\"id\":\"tool\"",
            "\"displayName\":\"Tool\"",
            "\"kind\":\"auto-download\"",
            "\"version\":\"1.0.0\"",
            "\"purpose\":\"purpose\"",
            "\"license\":\"MIT\"",
            "\"source\":\"https://example.invalid/tool\"",
            "\"estimatedSizeBytes\":1",
        };

        if (downloadUrl is not null)
        {
            properties.Add($"\"downloadUrl\":\"{downloadUrl}\"");
        }

        if (marker is not null)
        {
            properties.Add($"\"marker\":\"{marker}\"");
        }

        if (environmentVariable is not null)
        {
            properties.Add($"\"environmentVariables\":[\"{environmentVariable}\"]");
        }

        if (probe is not null)
        {
            properties.Add($"\"probeDirectories\":[\"{probe}\"]");
        }

        if (executable is not null)
        {
            properties.Add($"\"executables\":[\"{executable}\"]");
        }

        if (registryKey is not null)
        {
            properties.Add($"\"registryKeys\":[\"{registryKey}\"]");
        }

        if (versionFile is not null)
        {
            properties.Add($"\"versionFile\":\"{versionFile}\"");
        }

        if (versionLinePrefix is not null)
        {
            properties.Add($"\"versionLinePrefix\":\"{versionLinePrefix}\"");
        }

        return "{" + string.Join(",", properties) + "}";
    }
}

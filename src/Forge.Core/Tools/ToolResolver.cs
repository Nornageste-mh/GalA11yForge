using System.Globalization;
using System.Text;
using Microsoft.Win32;

namespace GalA11yForge.Core.Tools;

public enum ToolStatus
{
    Ready = 0,
    Missing = 1,
    NeedsDownload = 2,
}

/// <summary>一个工具在“这台机器上现在到底能不能用”的结论。</summary>
public sealed record ToolLocation
{
    public required string Id { get; init; }

    public required string DisplayName { get; init; }

    public ToolKind Kind { get; init; }

    public ToolStatus Status { get; init; }

    /// <summary>就绪时是工具根目录（或可执行文件）；缺失时为 null。</summary>
    public string? Path { get; init; }

    /// <summary>发现来源（随包 app/tools、缓存、用户配置、环境变量、注册表、常见目录、PATH……）。</summary>
    public string Source { get; init; } = string.Empty;

    public string? Version { get; init; }

    public long SizeBytes { get; init; }

    public bool SizeIsEstimated { get; init; }

    public string License { get; init; } = string.Empty;

    public string Purpose { get; init; } = string.Empty;

    /// <summary>缺失时给用户抄的一条命令/一行说明；就绪时为 null。</summary>
    public string? InstallCommand { get; init; }

    public string Detail { get; init; } = string.Empty;

    /// <summary>试过哪些位置（排错用）。</summary>
    public IReadOnlyList<string> Probes { get; init; } = Array.Empty<string>();

    public bool Found => Status == ToolStatus.Ready;

    public string StatusText => Status switch
    {
        ToolStatus.Ready => "已就绪",
        ToolStatus.NeedsDownload => "需下载",
        _ => "缺失",
    };

    public string SizeLabel => SizeIsEstimated
        ? $"约 {ToolHashing.FormatSize(SizeBytes)}"
        : ToolHashing.FormatSize(SizeBytes);
}

/// <summary>
/// 发现顺序（硬性）：随包 app/tools → 缓存 → 用户配置 tools.json → 环境变量
/// → 注册表 InstallLocation（读不到就跳过）→ 常见目录 → PATH。
/// 显式 --option tool.&lt;id&gt;.path 最优先；额外候选（如工作区里的旧包）紧跟随包路径之后。
/// 不联网、不写盘、不启动进程。
/// </summary>
public sealed class ToolResolutionContext
{
    public static readonly IReadOnlyDictionary<string, string?> EmptyEnvironment =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> EmptyCandidates =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

    public required ToolManifestDocument Manifest { get; init; }

    public string? CacheRoot { get; init; }

    public IReadOnlyDictionary<string, string?> Environment { get; init; } = EmptyEnvironment;

    /// <summary>--option tool.&lt;id&gt;.path 之类的显式指定。</summary>
    public IReadOnlyDictionary<string, string?> ExplicitPaths { get; init; } = EmptyEnvironment;

    public IReadOnlyDictionary<string, string?> UserConfiguredPaths { get; init; } = EmptyEnvironment;

    /// <summary>调用方额外知道的候选位置（例如工作区里的 BepInEx、GhidraLocator 的结果）。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> ExtraCandidates { get; init; } = EmptyCandidates;

    /// <summary>测试注入；为 null 时走真实注册表（仅 Windows，读不到就跳过）。</summary>
    public Func<string, string?, string?>? RegistryReader { get; init; }

    public IReadOnlyList<string> PathDirectories { get; init; } = Array.Empty<string>();

    public bool ProbeRegistry { get; init; } = true;

    public static IReadOnlyDictionary<string, string?> ReadProcessEnvironment()
    {
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key)
            {
                environment[key] = entry.Value as string;
            }
        }

        return environment;
    }

    public static IReadOnlyList<string> ReadProcessPathDirectories()
        => SplitPath(System.Environment.GetEnvironmentVariable("PATH"));

    public static IReadOnlyList<string> SplitPath(string? pathValue)
    {
        if (string.IsNullOrWhiteSpace(pathValue))
        {
            return Array.Empty<string>();
        }

        return pathValue
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(static directory => directory.Length > 0)
            .Select(static directory => directory.Trim('"'))
            .Where(static directory => directory.Length > 0)
            .ToArray();
    }

    /// <summary>读 HKLM/HKCU\...\InstallLocation；键不存在或值读不到返回 null（由调用方跳过）。</summary>
    public static string? ReadRegistryInstallLocation(string keyPath, string? valueName)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(keyPath))
        {
            return null;
        }

        var name = string.IsNullOrWhiteSpace(valueName) ? "InstallLocation" : valueName!;
        var normalized = keyPath.Trim();
        var separator = normalized.IndexOf('\\');
        if (separator <= 0)
        {
            return null;
        }

        var hiveText = normalized[..separator].Trim();
        var subKey = normalized[(separator + 1)..].Trim();
        if (subKey.Length == 0)
        {
            return null;
        }

        RegistryHive hive;
        switch (hiveText.ToUpperInvariant())
        {
            case "HKLM":
            case "HKEY_LOCAL_MACHINE":
                hive = RegistryHive.LocalMachine;
                break;
            case "HKCU":
            case "HKEY_CURRENT_USER":
                hive = RegistryHive.CurrentUser;
                break;
            case "HKCR":
            case "HKEY_CLASSES_ROOT":
                hive = RegistryHive.ClassesRoot;
                break;
            case "HKU":
            case "HKEY_USERS":
                hive = RegistryHive.Users;
                break;
            default:
                return null;
        }

        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var key = baseKey.OpenSubKey(subKey);
                if (key is null)
                {
                    continue;
                }

                if (key.GetValue(name) is string text && !string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }

                // JavaSoft 这类键把每个版本放在子键里（JDK\21.0.12\JavaHome），
                // 值本身不在父键上：再看一层，仍然读不到就跳过。
                string[] children;
                try
                {
                    children = key.GetSubKeyNames();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    children = Array.Empty<string>();
                }

                Array.Sort(children, static (left, right) => string.CompareOrdinal(right, left));
                foreach (var child in children)
                {
                    try
                    {
                        using var childKey = key.OpenSubKey(child);
                        if (childKey?.GetValue(name) is string childText && !string.IsNullOrWhiteSpace(childText))
                        {
                            return childText;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    {
                        // 某个版本子键读不了就试下一个。
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException or System.Security.SecurityException)
            {
                // 读不到就跳过：注册表只是发现顺序里的一环，不是必要条件。
            }
        }

        return null;
    }

    /// <summary>把 %VAR% 换成注入的环境变量值；查不到就保留原样（不猜）。</summary>
    public static string ExpandEnvironment(string value, IReadOnlyDictionary<string, string?> environment)
    {
        if (string.IsNullOrEmpty(value) || !value.Contains('%'))
        {
            return value;
        }

        var builder = new StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] != '%')
            {
                builder.Append(value[index]);
                continue;
            }

            var end = value.IndexOf('%', index + 1);
            if (end < 0)
            {
                builder.Append(value, index, value.Length - index);
                break;
            }

            var name = value[(index + 1)..end];
            if (name.Length > 0
                && environment.TryGetValue(name, out var replacement)
                && !string.IsNullOrWhiteSpace(replacement))
            {
                builder.Append(replacement);
            }
            else
            {
                builder.Append(value, index, end - index + 1);
            }

            index = end;
        }

        return builder.ToString();
    }
}

public static class ToolResolver
{
    /// <summary>--option 里显式指定工具根目录的键：tool.&lt;id&gt;.path。</summary>
    public static string ExplicitPathKey(string id) => $"tool.{id}.path";

    public static IReadOnlyList<ToolLocation> ResolveAll(ToolResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cache = string.IsNullOrWhiteSpace(context.CacheRoot) ? null : new ToolCache(context.CacheRoot!);
        return context.Manifest.Tools
            .Select(entry => Resolve(context, entry, cache))
            .ToArray();
    }

    public static ToolLocation Resolve(
        ToolResolutionContext context,
        ToolManifestEntry entry,
        ToolCache? cache = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(entry);
        var probes = new List<string>();

        // 0) 显式指定最优先（用户当场说“就用这个”）。
        if (context.ExplicitPaths.TryGetValue(entry.Id, out var explicitPath)
            && TryAcceptDirectory(entry, explicitPath, "显式指定", probes, out var explicitRoot))
        {
            return Ready(context, entry, explicitRoot!, "显式指定", probes);
        }

        if (context.ExplicitPaths.TryGetValue(entry.Id, out var explicitRaw)
            && TryAcceptFile(entry, explicitRaw, "显式指定", probes, out var explicitFile))
        {
            return Ready(context, entry, explicitFile!, "显式指定", probes);
        }

        // 1) 随包 app/tools（发布包里带的 zip 或目录）。
        if (entry.Kind == ToolKind.Bundled)
        {
            var bundledPath = entry.Kind == ToolKind.Bundled ? entry.Path : null;
            if (!string.IsNullOrWhiteSpace(bundledPath))
            {
                string? resolved = null;
                try
                {
                    resolved = Path.GetFullPath(context.Manifest.ResolvePath(entry));
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
                {
                    probes.Add($"随包路径无效：{bundledPath}");
                }

                if (resolved is not null && TryAcceptBundled(entry, resolved, probes, out var accepted))
                {
                    return Ready(context, entry, accepted!, "随包 app/tools", probes);
                }
            }
        }

        // 2) 用户配置 tools.json。
        if (context.UserConfiguredPaths.TryGetValue(entry.Id, out var configuredPath)
            && TryAcceptDirectory(entry, configuredPath, "用户配置 tools.json", probes, out var configuredRoot))
        {
            return Ready(context, entry, configuredRoot!, "用户配置 tools.json", probes);
        }

        // 3) 环境变量。
        foreach (var variable in entry.EnvironmentVariables)
        {
            if (!context.Environment.TryGetValue(variable, out var value) || string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            var expanded = ToolResolutionContext.ExpandEnvironment(value.Trim(), context.Environment);
            if (TryAcceptDirectory(entry, expanded, $"环境变量 {variable}", probes, out var envRoot))
            {
                return Ready(context, entry, envRoot!, $"环境变量 {variable}", probes);
            }

            if (TryAcceptFile(entry, expanded, $"环境变量 {variable}", probes, out var envFile))
            {
                return Ready(context, entry, envFile!, $"环境变量 {variable}", probes);
            }
        }

        // 4) 注册表 InstallLocation（读不到就跳过，不算失败）。
        if (context.ProbeRegistry)
        {
            foreach (var key in entry.RegistryKeys)
            {
                string? value;
                try
                {
                    // 注入 reader 时只用它（测试/沙箱不碰真实注册表）；否则读真实注册表，读不到就跳过。
                    value = context.RegistryReader is not null
                        ? context.RegistryReader.Invoke(key, entry.RegistryValueName)
                        : ToolResolutionContext.ReadRegistryInstallLocation(key, entry.RegistryValueName);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException or System.Security.SecurityException)
                {
                    value = null;
                }

                if (string.IsNullOrWhiteSpace(value))
                {
                    probes.Add($"注册表 {key}：读不到 {entry.RegistryValueName}，跳过");
                    continue;
                }

                if (TryAcceptDirectory(entry, value, $"注册表 {key}", probes, out var registryRoot))
                {
                    return Ready(context, entry, registryRoot!, $"注册表 {key}", probes);
                }
            }
        }

        // 5) 常见目录（支持 %VAR% 与末段通配 *）。
        foreach (var pattern in entry.ProbeDirectories)
        {
            var expanded = ToolResolutionContext.ExpandEnvironment(pattern, context.Environment);
            var candidates = ExpandProbeCandidates(expanded);
            if (candidates.Count == 0)
            {
                if (!expanded.Contains('*'))
                {
                    probes.Add($"常见目录不存在：{expanded}");
                }

                continue;
            }

            foreach (var candidate in candidates)
            {
                if (TryAcceptDirectory(entry, candidate, "常见目录", probes, out var probeRoot))
                {
                    return Ready(context, entry, probeRoot!, $"常见目录 {expanded}", probes);
                }
            }
        }

        // 6) PATH（按可执行文件名找）。
        foreach (var executable in entry.Executables)
        {
            foreach (var directory in context.PathDirectories)
            {
                var candidate = Path.Combine(directory, executable);
                if (File.Exists(candidate))
                {
                    return Ready(context, entry, candidate, $"PATH {executable}", probes);
                }
            }
        }

        // 7) 调用方给出的额外候选（工作区/程序目录里已有的同款工具）。
        if (context.ExtraCandidates.TryGetValue(entry.Id, out var extras))
        {
            foreach (var candidate in extras)
            {
                if (TryAcceptDirectory(entry, candidate, "工作区/程序目录", probes, out var accepted))
                {
                    return Ready(context, entry, accepted!, "工作区/程序目录", probes);
                }

                if (TryAcceptFile(entry, candidate, "工作区/程序目录", probes, out var acceptedFile))
                {
                    return Ready(context, entry, acceptedFile!, "工作区/程序目录", probes);
                }
            }
        }

        // 8) 缓存（下载/解压后真正安装好的那一份）。
        if (cache is not null)
        {
            var cached = cache.FindBest(entry.Id, entry.Version, entry.Sha256);
            if (cached is { Intact: true })
            {
                return Ready(context, entry, cached.ToolPath, "缓存", probes, cachedVersion: cached.Version);
            }
        }

        // 9) 没找到：区分“该下载”和“该自己装”。
        return Missing(context, entry, probes);
    }

    /// <summary>把探测模式（%ProgramFiles%\ghidra_*）展开成候选目录；不支持中间段通配。</summary>
    public static IReadOnlyList<string> ExpandProbeCandidates(string pattern)
    {
        var normalized = pattern.Trim().Trim('"');
        if (normalized.Length == 0)
        {
            return Array.Empty<string>();
        }

        if (!normalized.Contains('*'))
        {
            return new[] { normalized };
        }

        var parent = Path.GetDirectoryName(normalized);
        var mask = Path.GetFileName(normalized);
        if (string.IsNullOrEmpty(parent) || mask.Length == 0 || !Directory.Exists(parent))
        {
            return Array.Empty<string>();
        }

        try
        {
            return Directory.EnumerateDirectories(parent, mask)
                .OrderByDescending(static directory => directory, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    private static ToolLocation Ready(
        ToolResolutionContext context,
        ToolManifestEntry entry,
        string path,
        string source,
        List<string> probes,
        string? cachedVersion = null)
    {
        var normalized = NormalizePath(path) ?? path;
        var version = !string.IsNullOrWhiteSpace(cachedVersion)
            ? cachedVersion
            : ReadVersion(entry, normalized) ?? entry.Version;
        var detail = $"已找到 {entry.DisplayName} {version}（{normalized}，来源 {source}）。用途：{entry.Purpose}";
        return new ToolLocation
        {
            Id = entry.Id,
            DisplayName = entry.DisplayName,
            Kind = entry.Kind,
            Status = ToolStatus.Ready,
            Path = normalized,
            Source = source,
            Version = version,
            SizeBytes = entry.DisplaySizeBytes,
            SizeIsEstimated = entry.SizeIsEstimated,
            License = entry.License,
            Purpose = entry.Purpose,
            Detail = detail,
            Probes = probes.ToArray(),
        };
    }

    private static ToolLocation Missing(ToolResolutionContext context, ToolManifestEntry entry, List<string> probes)
    {
        if (entry.Kind == ToolKind.AutoDownload)
        {
            var size = entry.SizeIsEstimated
                ? $"约 {ToolHashing.FormatSize(entry.DisplaySizeBytes)}"
                : ToolHashing.FormatSize(entry.DisplaySizeBytes);
            var command = string.IsNullOrWhiteSpace(entry.DownloadUrl)
                ? $"forge tools install {entry.Id} --from <zip>"
                : $"forge tools install {entry.Id} --yes";
            return new ToolLocation
            {
                Id = entry.Id,
                DisplayName = entry.DisplayName,
                Kind = entry.Kind,
                Status = ToolStatus.NeedsDownload,
                SizeBytes = entry.DisplaySizeBytes,
                SizeIsEstimated = entry.SizeIsEstimated,
                License = entry.License,
                Purpose = entry.Purpose,
                InstallCommand = command,
                Detail = $"{entry.DisplayName} {entry.Version} 未安装（{size}，许可 {entry.License}，来源 {entry.Source}）。"
                    + $"安装：{command}（联网需加 --yes；离线用 --from 指定官方 zip）。",
                Probes = probes.ToArray(),
            };
        }

        var hint = string.IsNullOrWhiteSpace(entry.InstallHint) ? "请自行安装。" : entry.InstallHint!;
        var missingDetail = entry.Kind == ToolKind.Bundled
            ? $"{entry.DisplayName} 不在随包 tools 目录里（清单路径 {entry.Path}）。重新获取发布包后运行 forge tools install {entry.Id} 校验。"
            : $"{entry.DisplayName} 未找到（本工具只发现、不下载）。安装：{hint}";
        return new ToolLocation
        {
            Id = entry.Id,
            DisplayName = entry.DisplayName,
            Kind = entry.Kind,
            Status = ToolStatus.Missing,
            SizeBytes = entry.DisplaySizeBytes,
            SizeIsEstimated = entry.SizeIsEstimated,
            License = entry.License,
            Purpose = entry.Purpose,
            InstallCommand = entry.Kind == ToolKind.Bundled ? $"forge tools install {entry.Id}" : hint,
            Detail = missingDetail,
            Probes = probes.ToArray(),
        };
    }

    private static bool TryAcceptBundled(ToolManifestEntry entry, string candidate, List<string> probes, out string? accepted)
    {
        accepted = null;
        if (!string.IsNullOrWhiteSpace(entry.Marker))
        {
            return TryAcceptDirectory(entry, candidate, "随包", probes, out accepted);
        }

        if (entry.HashKind == ToolHashKind.Tree || Directory.Exists(candidate))
        {
            if (Directory.Exists(candidate))
            {
                accepted = NormalizePath(candidate);
                return true;
            }

            probes.Add($"随包目录不存在：{candidate}");
            return false;
        }

        if (File.Exists(candidate))
        {
            accepted = NormalizePath(candidate);
            return true;
        }

        probes.Add($"随包文件不存在：{candidate}");
        return false;
    }

    private static bool TryAcceptDirectory(
        ToolManifestEntry entry,
        string? candidate,
        string source,
        List<string> probes,
        out string? accepted)
    {
        accepted = null;
        var normalized = NormalizePath(candidate);
        if (normalized is null)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                probes.Add($"{source}：路径无效（{candidate}）");
            }

            return false;
        }

        if (!Directory.Exists(normalized))
        {
            if (File.Exists(normalized))
            {
                return false;
            }

            probes.Add($"{source}：目录不存在（{normalized}）");
            return false;
        }

        if (!string.IsNullOrWhiteSpace(entry.Marker))
        {
            var markerPath = Path.Combine(normalized, entry.Marker);
            if (!File.Exists(markerPath))
            {
                probes.Add($"{source}：{normalized} 缺少标记文件 {entry.Marker}，跳过");
                return false;
            }
        }

        accepted = normalized;
        return true;
    }

    private static bool TryAcceptFile(
        ToolManifestEntry entry,
        string? candidate,
        string source,
        List<string> probes,
        out string? accepted)
    {
        accepted = null;
        var normalized = NormalizePath(candidate);
        if (normalized is null || !File.Exists(normalized))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(entry.Marker))
        {
            var markerName = Path.GetFileName(entry.Marker.Replace('\\', '/'));
            if (!string.Equals(Path.GetFileName(normalized), markerName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        accepted = normalized;
        return true;
    }

    private static string? NormalizePath(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return null;
        }

        var trimmed = candidate.Trim().Trim('"').Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>读版本：优先版本文件（Ghidra application.properties），其次版本目录（JDK）。</summary>
    private static string? ReadVersion(ToolManifestEntry entry, string path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(entry.VersionFile) && Directory.Exists(path))
            {
                var versionFilePath = Path.Combine(path, entry.VersionFile);
                if (File.Exists(versionFilePath))
                {
                    var prefix = entry.VersionLinePrefix ?? string.Empty;
                    foreach (var line in File.ReadLines(versionFilePath))
                    {
                        var trimmed = line.Trim();
                        if (prefix.Length > 0
                            && !trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var value = prefix.Length > 0
                            ? trimmed[prefix.Length..].Trim().Trim('"')
                            : trimmed;
                        if (value.Length > 0)
                        {
                            return value;
                        }
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(entry.VersionDirectory) && Directory.Exists(path))
            {
                var versionDirectory = Path.Combine(path, entry.VersionDirectory);
                if (Directory.Exists(versionDirectory))
                {
                    var best = Directory.EnumerateDirectories(versionDirectory)
                        .Select(Path.GetFileName)
                        .Where(static name => !string.IsNullOrEmpty(name))
                        .Select(static name => name!)
                        .Select(name => (Name: name, Parsed: TryParseVersion(name)))
                        .Where(static pair => pair.Parsed is not null)
                        .OrderByDescending(static pair => pair.Parsed)
                        .Select(static pair => pair.Name)
                        .FirstOrDefault();
                    if (best is not null)
                    {
                        return best;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    private static Version? TryParseVersion(string name)
    {
        var core = name.Split('-', 2)[0];
        return Version.TryParse(core, out var parsed) ? parsed : null;
    }
}

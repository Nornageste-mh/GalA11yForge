using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace GalA11yForge.Core.Tools;

/// <summary>
/// 自检项的严重度。<see cref="Info"/> 只说明情况（包括“跳过”），
/// <see cref="Warning"/> 是可能导致失败但不必然失败的疑点，<see cref="Error"/> 是确定会挡住工具使用的点。
/// </summary>
public enum ToolSelfCheckSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
}

/// <summary>
/// 一条工具自检结果。<see cref="Ok"/> 为 false 时 <see cref="Severity"/> 一定不是 <see cref="ToolSelfCheckSeverity.Info"/>；
/// <see cref="Suggestion"/> 是给模型/用户的可执行下一步（可为空）。
/// </summary>
public sealed record ToolSelfCheckItem
{
    /// <summary>稳定 id（CLI --json 与自动化判断依赖它，不要随意改）。</summary>
    public required string Id { get; init; }

    /// <summary>中文标题（人读）。</summary>
    public required string Title { get; init; }

    public bool Ok { get; init; }

    public ToolSelfCheckSeverity Severity { get; init; }

    public required string Message { get; init; }

    public string? Suggestion { get; init; }

    /// <summary>结构化细节（路径、退出码、版本号等）；JSON 输出会原样带出。</summary>
    public IReadOnlyDictionary<string, string>? Details { get; init; }

    public string SeverityText => Severity switch
    {
        ToolSelfCheckSeverity.Error => "错误",
        ToolSelfCheckSeverity.Warning => "警告",
        _ => "提示",
    };

    public string StatusText => Ok ? "通过" : SeverityText;

    public static ToolSelfCheckItem Pass(
        string id,
        string title,
        string message,
        string? suggestion = null,
        IReadOnlyDictionary<string, string>? details = null)
        => new()
        {
            Id = id,
            Title = title,
            Ok = true,
            Severity = ToolSelfCheckSeverity.Info,
            Message = message,
            Suggestion = suggestion,
            Details = details,
        };

    public static ToolSelfCheckItem Warn(
        string id,
        string title,
        string message,
        string? suggestion = null,
        IReadOnlyDictionary<string, string>? details = null)
        => new()
        {
            Id = id,
            Title = title,
            Ok = false,
            Severity = ToolSelfCheckSeverity.Warning,
            Message = message,
            Suggestion = suggestion,
            Details = details,
        };

    public static ToolSelfCheckItem Fail(
        string id,
        string title,
        string message,
        string? suggestion = null,
        IReadOnlyDictionary<string, string>? details = null)
        => new()
        {
            Id = id,
            Title = title,
            Ok = false,
            Severity = ToolSelfCheckSeverity.Error,
            Message = message,
            Suggestion = suggestion,
            Details = details,
        };
}

/// <summary>一个工具的自检报告。可整体序列化为 JSON，也可用 <see cref="ToDetails"/> 塞进 <c>ForgeError.Details</c>。</summary>
public sealed record ToolSelfCheckReport
{
    public required string ToolId { get; init; }

    public required string DisplayName { get; init; }

    /// <summary>工具类别文本：bundled / auto-download / discover-only。</summary>
    public string Kind { get; init; } = string.Empty;

    public string? Path { get; init; }

    public string? Version { get; init; }

    public bool Found { get; init; }

    public IReadOnlyList<ToolSelfCheckItem> Items { get; init; } = Array.Empty<ToolSelfCheckItem>();

    public int PassedCount => Items.Count(static item => item.Ok);

    public int WarningCount => Items.Count(static item => !item.Ok && item.Severity == ToolSelfCheckSeverity.Warning);

    public int ErrorCount => Items.Count(static item => !item.Ok && item.Severity == ToolSelfCheckSeverity.Error);

    /// <summary>没有 Error 就算通过（Warning 只是疑点，不阻断）。</summary>
    public bool Ok => ErrorCount == 0;

    public string Summary =>
        $"自检：{PassedCount} 项通过、{WarningCount} 项警告、{ErrorCount} 项错误。";

    public ToolSelfCheckItem? FirstProblem => Items.FirstOrDefault(static item => !item.Ok);

    public string? FirstSuggestion => Items
        .FirstOrDefault(static item => !item.Ok && !string.IsNullOrWhiteSpace(item.Suggestion))
        ?.Suggestion;

    /// <summary>
    /// 给 <c>ForgeError.Details</c> 用的键值：summary/status/firstProblem/suggestion。
    /// 自动自检失败时写进错误详情，模型和人都能直接看到“哪一项不通过、下一步干什么”。
    /// </summary>
    public IReadOnlyDictionary<string, string> ToDetails()
    {
        var details = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["selfCheck"] = Summary,
            ["selfCheckStatus"] = Ok ? "ok" : ErrorCount > 0 ? "error" : "warning",
        };

        if (FirstProblem is { } problem)
        {
            details["selfCheckFirstProblem"] = $"{problem.Title}：{problem.Message}";
        }

        if (FirstSuggestion is { Length: > 0 } suggestion)
        {
            details["selfCheckSuggestion"] = suggestion;
        }

        return details;
    }
}

/// <summary>
/// 自检输入。默认取当前进程的环境变量/PATH；测试或调用方可以注入
/// <see cref="Environment"/> / <see cref="PathDirectories"/> / <see cref="ExplicitPaths"/> 做“没有 dotnet”等场景。
/// </summary>
public sealed record ToolSelfCheckOptions
{
    public static ToolSelfCheckOptions Default { get; } = new();

    public string? WorkspaceRoot { get; init; }

    /// <summary>游戏根目录（只读探测 GameAssembly.dll / global-metadata.dat）。</summary>
    public string? GamePath { get; init; }

    /// <summary>预期的 dump 输出目录（只读检查可写性与已有产物）。</summary>
    public string? OutputDirectory { get; init; }

    public string? CacheRoot { get; init; }

    /// <summary>为空时读取当前进程环境变量。</summary>
    public IReadOnlyDictionary<string, string?>? Environment { get; init; }

    /// <summary>为空时读取当前进程 PATH。</summary>
    public IReadOnlyList<string>? PathDirectories { get; init; }

    /// <summary>显式路径（按工具 id 或 tool.&lt;id&gt;.path 键）。</summary>
    public IReadOnlyDictionary<string, string?>? ExplicitPaths { get; init; }

    /// <summary>额外候选目录（按工具 id），例如工作区 tools/re/&lt;id&gt;。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? ExtraCandidates { get; init; }

    /// <summary>是否按清单 sha256 校验文件/目录哈希（doctor 快速模式会关掉）。</summary>
    public bool ProbeHash { get; init; } = true;

    /// <summary>是否尝试启动可执行文件（--version，短超时；不作为硬失败）。</summary>
    public bool ProbeExecutable { get; init; } = true;

    /// <summary>是否探测游戏输入文件与 global-metadata 头部。</summary>
    public bool ProbeGameInputs { get; init; } = true;

    public int ExecutableTimeoutMilliseconds { get; init; } = 3000;

    public int RuntimeProbeTimeoutMilliseconds { get; init; } = 2500;
}

/// <summary>
/// 工具自检：回答“工具明明装了/明明跑了，为什么没产出”这类问题。
/// <para>
/// 检查是只读的（唯一例外是往目标目录写一个随即删除的探针文件来验证可写性），
/// 不会下载、不会安装、不会改环境变量；每条结果都带中文说明和可执行建议。
/// </para>
/// </summary>
public static class ToolSelfCheck
{
    /// <summary>自动 dump 依赖的 dumper 工具 id（与 tools-manifest.json 一致）。</summary>
    public const string Il2CppDumperId = "il2cppdumper";

    private const uint GlobalMetadataMagic = 0xFAB11BAF;

    private const int MinimumDotnetMajor = 6;

    private const int PeHeaderScanBytes = 8192;

    private const long MarkerScanBytes = 8L * 1024 * 1024;

    /// <summary>对单个已解析的工具做自检。</summary>
    public static ToolSelfCheckReport Check(
        ToolManifestEntry entry,
        ToolLocation location,
        ToolSelfCheckOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(location);
        options ??= ToolSelfCheckOptions.Default;

        var items = new List<ToolSelfCheckItem>();
        var found = location.Found && !string.IsNullOrWhiteSpace(location.Path);
        var path = found ? location.Path : null;
        var isIl2CppDumper = string.Equals(entry.Id, Il2CppDumperId, StringComparison.OrdinalIgnoreCase);

        AddFoundItem(items, entry, location, path);
        if (path is null)
        {
            if (isIl2CppDumper)
            {
                AddDotnetItems(items, entry, options);
                AddGameInputItems(items, options);
                AddOutputDirectoryItem(items, options);
                AddDumpArtifactItem(items, options);
            }

            return BuildReport(entry, location, found: false, path: null, items);
        }

        AddPathItems(items, path);
        AddVersionItem(items, entry, location, path);
        AddHashItem(items, entry, path, options);
        AddWritableItem(items, entry, path);
        AddExecutableItem(items, entry, path, options);

        if (isIl2CppDumper)
        {
            AddDotnetItems(items, entry, options);
            AddIl2CppFormatItem(items, entry, path);
            AddIl2CppRenameItem(items, entry, path);
            AddGameInputItems(items, options);
            AddOutputDirectoryItem(items, options);
            AddDumpArtifactItem(items, options);
        }

        return BuildReport(entry, location, found: true, path, items);
    }

    /// <summary>校验清单里的全部工具。</summary>
    public static IReadOnlyList<ToolSelfCheckReport> CheckAll(
        ToolManifestDocument manifest,
        ToolResolutionContext context,
        ToolSelfCheckOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(context);
        var cache = new ToolCache(context.CacheRoot ?? ToolCache.DefaultRootPath);
        return manifest.Tools
            .Select(entry => Check(entry, ToolResolver.Resolve(context, entry, cache), options))
            .ToArray();
    }

    /// <summary>校验清单里的指定工具；id 不存在抛 <see cref="ToolManifestException"/>。</summary>
    public static ToolSelfCheckReport CheckTool(
        string toolId,
        ToolManifestDocument manifest,
        ToolResolutionContext context,
        ToolSelfCheckOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(context);
        var entry = manifest.Find(toolId)
            ?? throw new ToolManifestException(
                $"工具清单里没有 id 为 {toolId} 的工具。",
                "运行 forge tools list 查看可用 id。");
        var cache = new ToolCache(context.CacheRoot ?? ToolCache.DefaultRootPath);
        return Check(entry, ToolResolver.Resolve(context, entry, cache), options);
    }

    /// <summary>
    /// 不依赖调用方已加载清单的便捷入口（适配器自动自检用）：
    /// 找默认清单 → 解析工具 → 自检。清单不可用/工具不存在时返回 null，绝不抛异常打断主流程。
    /// </summary>
    public static ToolSelfCheckReport? TryCheckStandalone(string toolId, ToolSelfCheckOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(toolId))
        {
            return null;
        }

        options ??= ToolSelfCheckOptions.Default;
        try
        {
            if (!ToolManifestLoader.TryFindDefault(out var manifestPath))
            {
                return null;
            }

            var manifest = ToolManifestLoader.Load(manifestPath);
            var entry = manifest.Find(toolId);
            if (entry is null)
            {
                return null;
            }

            var context = BuildStandaloneContext(manifest, options);
            var location = ToolResolver.Resolve(context, entry);
            return Check(entry, location, options);
        }
        catch (Exception ex) when (ex is ToolManifestException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or InvalidOperationException
                                       or ArgumentException)
        {
            // 自检是辅助手段，不能因为清单/文件系统异常把主流程（analyze/dump）打断。
            return null;
        }
    }

    private static ToolSelfCheckReport BuildReport(
        ToolManifestEntry entry,
        ToolLocation location,
        bool found,
        string? path,
        IReadOnlyList<ToolSelfCheckItem> items)
    {
        // 报告头部的版本优先用实际读到的版本（例如目录里的 3.2.1），
        // 而不是清单期望的 6.7.46；两者不一致时 version 检查项会单独给警告。
        string? actualVersion = null;
        foreach (var item in items)
        {
            if (item.Id == "version"
                && item.Details is not null
                && item.Details.TryGetValue("actual", out var value)
                && !string.IsNullOrWhiteSpace(value))
            {
                actualVersion = value;
                break;
            }
        }

        return new ToolSelfCheckReport
        {
            ToolId = entry.Id,
            DisplayName = entry.DisplayName,
            Kind = KindText(entry.Kind),
            Path = path,
            Version = actualVersion ?? location.Version,
            Found = found,
            Items = items,
        };
    }

    private static ToolResolutionContext BuildStandaloneContext(ToolManifestDocument manifest, ToolSelfCheckOptions options)
    {
        var explicitPaths = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (options.ExplicitPaths is not null)
        {
            foreach (var (key, value) in options.ExplicitPaths)
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                explicitPaths[NormalizeExplicitKey(key)] = value;
            }
        }

        IReadOnlyDictionary<string, string?> userPaths;
        try
        {
            userPaths = ToolUserConfig.Load().Paths;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            userPaths = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        }

        var extraCandidates = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in manifest.Tools)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(options.WorkspaceRoot))
            {
                candidates.Add(Path.Combine(options.WorkspaceRoot, "tools", "re", entry.Id));
                candidates.Add(Path.Combine(options.WorkspaceRoot, "re", entry.Id));
            }

            candidates.Add(Path.Combine(AppContext.BaseDirectory, "tools", "re", entry.Id));
            var processDirectory = Path.GetDirectoryName(Environment.ProcessPath);
            if (!string.IsNullOrWhiteSpace(processDirectory))
            {
                candidates.Add(Path.Combine(processDirectory!, "tools", "re", entry.Id));
            }

            if (options.ExtraCandidates is not null && options.ExtraCandidates.TryGetValue(entry.Id, out var extra))
            {
                candidates.AddRange(extra);
            }

            if (candidates.Count > 0)
            {
                extraCandidates[entry.Id] = candidates;
            }
        }

        return new ToolResolutionContext
        {
            Manifest = manifest,
            CacheRoot = options.CacheRoot,
            Environment = options.Environment ?? ToolResolutionContext.ReadProcessEnvironment(),
            ExplicitPaths = explicitPaths,
            UserConfiguredPaths = userPaths,
            ExtraCandidates = extraCandidates,
            PathDirectories = options.PathDirectories ?? ToolResolutionContext.ReadProcessPathDirectories(),
            ProbeRegistry = options.Environment is null,
        };
    }

    private static string NormalizeExplicitKey(string key)
    {
        const string prefix = "tool.";
        const string suffix = ".path";
        return key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
               && key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
               && key.Length > prefix.Length + suffix.Length
            ? key[prefix.Length..^suffix.Length]
            : key;
    }

    private static void AddFoundItem(
        List<ToolSelfCheckItem> items,
        ToolManifestEntry entry,
        ToolLocation location,
        string? path)
    {
        var details = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["kind"] = KindText(entry.Kind),
            ["status"] = location.StatusText,
            ["source"] = location.Source,
        };
        if (location.Probes.Count > 0)
        {
            details["probes"] = string.Join("；", location.Probes.Take(12));
        }

        if (path is not null)
        {
            items.Add(ToolSelfCheckItem.Pass(
                "found",
                "工具发现",
                $"已发现 {entry.DisplayName}：{path}（来源：{SourceText(location.Source)}）。",
                details: details));
            return;
        }

        var hint = FirstNonEmpty(
            location.InstallCommand,
            entry.InstallHint,
            entry.Kind == ToolKind.AutoDownload
                ? $"forge tools install {entry.Id} --yes"
                : $"forge tools install {entry.Id}");
        var message = $"{entry.DisplayName} 未找到（{location.StatusText}）。"
                      + (string.IsNullOrWhiteSpace(location.Detail) ? string.Empty : " " + location.Detail);
        if (entry.Kind == ToolKind.DiscoverOnly)
        {
            items.Add(ToolSelfCheckItem.Warn("found", "工具发现", message, hint, details));
        }
        else
        {
            items.Add(ToolSelfCheckItem.Fail("found", "工具发现", message, hint, details));
        }
    }

    private static void AddPathItems(List<ToolSelfCheckItem> items, string path)
    {
        var isDirectory = Directory.Exists(path);
        var isFile = File.Exists(path);
        if (!isDirectory && !isFile)
        {
            items.Add(ToolSelfCheckItem.Fail(
                "path",
                "路径",
                $"解析出的路径已不存在：{path}。",
                "文件可能被移动/删除或被杀毒软件隔离；重新运行 forge tools install <id> --force，或用 --option tool.<id>.path=<路径> 指定。"));
            return;
        }

        var pathDetails = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["path"] = path,
            ["type"] = isDirectory ? "directory" : "file",
        };
        items.Add(ToolSelfCheckItem.Pass(
            "path",
            "路径",
            $"路径存在：{path}（{(isDirectory ? "目录" : "文件")}）。",
            details: pathDetails));

        var hasNonAscii = path.Any(static ch => ch > 127);
        var hasSpace = path.Contains(' ');
        if (hasNonAscii || hasSpace)
        {
            var reasons = new List<string>();
            if (hasNonAscii)
            {
                reasons.Add("非 ASCII 字符（中文/全角符号等）");
            }

            if (hasSpace)
            {
                reasons.Add("空格");
            }

            items.Add(ToolSelfCheckItem.Warn(
                "path-characters",
                "路径字符",
                $"路径含{string.Join("、", reasons)}，个别工具/DLL 注入/脚本传参会在这类路径上失败。",
                "把工具移到纯 ASCII、无空格的路径（例如 <工作区>\\tools\\re\\il2cppdumper），并重新解析。",
                pathDetails));
        }
        else
        {
            items.Add(ToolSelfCheckItem.Pass("path-characters", "路径字符", "路径只含 ASCII 字符且不含空格。"));
        }

        if (path.Length > 259)
        {
            items.Add(ToolSelfCheckItem.Fail(
                "path-length",
                "路径长度",
                $"路径过长（{path.Length} 字符），超过 Windows 常见 260 字符限制，可能无法创建/读取文件。",
                "把工具/工作区移到更短的路径，或启用 Windows 长路径支持。"));
        }
        else if (path.Length > 240)
        {
            items.Add(ToolSelfCheckItem.Warn(
                "path-length",
                "路径长度",
                $"路径偏长（{path.Length} 字符，超过 240），部分工具会因 260 字符限制失败。",
                "尽量把工具放在较短的路径下。"));
        }
        else
        {
            items.Add(ToolSelfCheckItem.Pass("path-length", "路径长度", $"路径长度 {path.Length} 字符，未超过 240。"));
        }
    }

    private static void AddVersionItem(
        List<ToolSelfCheckItem> items,
        ToolManifestEntry entry,
        ToolLocation location,
        string path)
    {
        var executable = ResolveExecutable(entry, path, out _);
        var fileVersion = TryReadFileVersion(executable);
        var actual = FirstNonEmpty(fileVersion, location.Version);
        var expected = entry.Version;
        if (actual is null)
        {
            items.Add(ToolSelfCheckItem.Pass("version", "版本", $"未能读取版本（清单期望 {expected}）。"));
            return;
        }

        if (VersionsEquivalent(actual, expected))
        {
            items.Add(ToolSelfCheckItem.Pass("version", "版本", $"版本 {actual} 与清单 {expected} 一致。"));
            return;
        }

        items.Add(ToolSelfCheckItem.Warn(
            "version",
            "版本",
            $"版本 {actual} 与清单期望 {expected} 不一致。",
            $"重新安装清单对应版本（forge tools install {entry.Id} --force），或把清单 version 改成实际版本。",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["expected"] = expected,
                ["actual"] = actual,
            }));
    }

    private static void AddHashItem(
        List<ToolSelfCheckItem> items,
        ToolManifestEntry entry,
        string path,
        ToolSelfCheckOptions options)
    {
        if (!options.ProbeHash)
        {
            items.Add(ToolSelfCheckItem.Pass("hash", "哈希校验", "已跳过哈希校验（快速自检）。"));
            return;
        }

        if (string.IsNullOrWhiteSpace(entry.Sha256))
        {
            var message = "清单没有固定 sha256，无法校验文件完整性。";
            if (entry.Kind == ToolKind.AutoDownload && !string.IsNullOrWhiteSpace(entry.DownloadUrl))
            {
                items.Add(ToolSelfCheckItem.Warn(
                    "hash",
                    "哈希校验",
                    message,
                    "这是需要下载的工具：建议下载后把实际 sha256 写回清单，后续安装就能校验。",
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["hashKind"] = HashKindText(entry.HashKind) }));
            }
            else
            {
                items.Add(ToolSelfCheckItem.Pass("hash", "哈希校验", message));
            }

            return;
        }

        var expected = entry.Sha256.Trim();
        string actual;
        try
        {
            if (Directory.Exists(path))
            {
                if (entry.HashKind != ToolHashKind.Tree)
                {
                    items.Add(ToolSelfCheckItem.Warn(
                        "hash",
                        "哈希校验",
                        "清单声明 hashKind=file，但发现的是目录，无法按文件校验。",
                        "把清单 hashKind 改成 tree（目录树哈希），或改为指向单个文件。"));
                    return;
                }

                actual = ToolHashing.ComputeTreeSha256(path);
            }
            else if (File.Exists(path))
            {
                actual = ToolHashing.ComputeFileSha256(path);
            }
            else
            {
                items.Add(ToolSelfCheckItem.Warn("hash", "哈希校验", $"路径不存在，无法计算哈希：{path}。"));
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            items.Add(ToolSelfCheckItem.Warn(
                "hash",
                "哈希校验",
                $"无法读取文件计算 sha256：{ex.Message}",
                "确认文件没有被其他进程占用、路径可读。"));
            return;
        }

        if (string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            items.Add(ToolSelfCheckItem.Pass(
                "hash",
                "哈希校验",
                $"sha256 与清单一致（{ShortHash(actual)}…）。",
                details: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["sha256"] = actual,
                    ["hashKind"] = HashKindText(entry.HashKind),
                }));
            return;
        }

        items.Add(ToolSelfCheckItem.Fail(
            "hash",
            "哈希校验",
            $"sha256 不一致：清单期望 {ShortHash(expected)}…，实际 {ShortHash(actual)}…。",
            $"文件被改动或下载不完整；重新安装：forge tools install {entry.Id} --force（若确认是官方新版本，更新清单 sha256/sizeBytes）。",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["expected"] = expected,
                ["actual"] = actual,
                ["hashKind"] = HashKindText(entry.HashKind),
            }));
    }

    private static void AddWritableItem(List<ToolSelfCheckItem> items, ToolManifestEntry entry, string path)
    {
        var details = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["path"] = path };
        if (Directory.Exists(path))
        {
            if (TryProbeWritableDirectory(path, out var error))
            {
                items.Add(ToolSelfCheckItem.Pass("writable", "写入权限", "目录可写。", details: details));
            }
            else if (entry.Kind == ToolKind.DiscoverOnly)
            {
                items.Add(ToolSelfCheckItem.Pass(
                    "writable",
                    "写入权限",
                    $"目录只读（{error}）；discover-only 工具只需要读取，不影响使用。",
                    details: details));
            }
            else
            {
                items.Add(ToolSelfCheckItem.Warn(
                    "writable",
                    "写入权限",
                    $"目录不可写：{error}",
                    "后续安装/更新可能失败；换到可写目录（--cache-root 或用 --option tool.<id>.path 指向别处）。",
                    details));
            }

            return;
        }

        if (!File.Exists(path))
        {
            items.Add(ToolSelfCheckItem.Warn("writable", "写入权限", $"路径不存在，无法检查写入权限：{path}。"));
            return;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            items.Add(ToolSelfCheckItem.Pass("writable", "写入权限", "文件可读写。", details: details));
        }
        catch (UnauthorizedAccessException)
        {
            items.Add(ToolSelfCheckItem.Pass(
                "writable",
                "写入权限",
                "文件只读（只读位置不影响运行；安装/更新时需要写权限）。",
                details: details));
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException)
        {
            items.Add(ToolSelfCheckItem.Warn(
                "writable",
                "写入权限",
                $"无法以读写方式打开文件：{ex.Message}",
                "确认没有其他进程占用该文件。",
                details));
        }
    }

    private static void AddExecutableItem(
        List<ToolSelfCheckItem> items,
        ToolManifestEntry entry,
        string path,
        ToolSelfCheckOptions options)
    {
        var executable = ResolveExecutable(entry, path, out var reason);
        if (executable is null)
        {
            if (entry.Executables.Count == 0)
            {
                items.Add(ToolSelfCheckItem.Pass("executable", "可执行启动", "清单没有声明可执行文件（库/运行时包），跳过启动探测。"));
                return;
            }

            items.Add(ToolSelfCheckItem.Warn(
                "executable",
                "可执行启动",
                $"在 {path} 下没有找到清单声明的可执行文件（{string.Join("、", entry.Executables)}）。",
                "安装可能不完整：重新解压/安装整个包，不要只挑 exe。",
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["expected"] = string.Join("、", entry.Executables),
                    ["probe"] = reason,
                }));
            return;
        }

        if (!IsRunnableExecutable(executable))
        {
            items.Add(ToolSelfCheckItem.Pass(
                "executable",
                "可执行启动",
                $"入口 {Path.GetFileName(executable)} 不是可直接启动的可执行文件（{Path.GetExtension(executable)}），跳过启动探测。"));
            return;
        }

        if (!options.ProbeExecutable)
        {
            items.Add(ToolSelfCheckItem.Pass("executable", "可执行启动", "已跳过可执行启动探测（快速自检）。"));
            return;
        }

        const string probeArgument = "--version";
        var probe = ProbeProcess(executable, probeArgument, options.ExecutableTimeoutMilliseconds);
        var probeDetails = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["executable"] = executable,
            ["argument"] = probeArgument,
            ["exitCode"] = probe.ExitCode.ToString(CultureInfo.InvariantCulture),
            ["elapsedMs"] = probe.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture),
        };
        var outputTail = FirstLine(probe.StandardError) ?? FirstLine(probe.StandardOutput);
        if (!probe.Started)
        {
            items.Add(ToolSelfCheckItem.Warn(
                "executable",
                "可执行启动",
                $"无法启动 {Path.GetFileName(executable)}：{probe.Error}",
                "确认文件完整、没有被安全软件拦截；若路径含中文/空格，先移到纯 ASCII 路径再试。",
                probeDetails));
            return;
        }

        if (probe.TimedOut)
        {
            items.Add(ToolSelfCheckItem.Warn(
                "executable",
                "可执行启动",
                $"{Path.GetFileName(executable)} {probeArgument} 在 {options.ExecutableTimeoutMilliseconds}ms 内未退出（可能等待输入或弹窗），已终止。",
                "这不是硬失败：手动运行它确认行为；若它需要参数，forge 会传入固定参数运行。",
                probeDetails));
            return;
        }

        if (probe.ExitCode == 0)
        {
            items.Add(ToolSelfCheckItem.Pass(
                "executable",
                "可执行启动",
                $"{Path.GetFileName(executable)} 可正常启动（{probeArgument}，退出码 0，{probe.ElapsedMilliseconds}ms）。",
                details: probeDetails));
            return;
        }

        if (outputTail is not null)
        {
            probeDetails["output"] = Trim(outputTail, 300);
        }

        items.Add(ToolSelfCheckItem.Pass(
            "executable",
            "可执行启动",
            $"{Path.GetFileName(executable)} 能启动，{probeArgument} 退出码 {probe.ExitCode}（许多工具的 --version 本就不返回 0；不作为失败）"
            + (outputTail is null ? "。" : $"：{Trim(outputTail, 200)}"),
            suggestion: outputTail is not null && outputTail.Contains(".NET", StringComparison.OrdinalIgnoreCase)
                ? "输出提示缺少 .NET 运行时：安装 .NET 6/8 运行时，或确认 forge 运行时会设 DOTNET_ROLL_FORWARD=LatestMajor。"
                : null,
            details: probeDetails));
    }

    private static void AddDotnetItems(
        List<ToolSelfCheckItem> items,
        ToolManifestEntry entry,
        ToolSelfCheckOptions options)
    {
        var environment = options.Environment ?? ToolResolutionContext.ReadProcessEnvironment();
        var pathDirectories = options.PathDirectories ?? ToolResolutionContext.ReadProcessPathDirectories();
        var dotnet = FindDotnet(environment, pathDirectories);
        var details = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (dotnet is null)
        {
            items.Add(ToolSelfCheckItem.Fail(
                "dotnet-runtime",
                "dotnet 运行时",
                $"没有找到 dotnet.exe（PATH、DOTNET_ROOT、ProgramFiles\\dotnet 都没有）。{entry.DisplayName} 是 .NET 程序，缺运行时会启动失败或没有产出。",
                "安装 .NET 6 或 .NET 8 运行时（winget install Microsoft.DotNet.Runtime.8），安装后重开终端；或改用自带运行时的 dumper 版本。",
                details));
        }
        else
        {
            details["dotnet"] = dotnet;
            var probe = ProbeProcess(dotnet, "--list-runtimes", options.RuntimeProbeTimeoutMilliseconds);
            if (!probe.Started)
            {
                items.Add(ToolSelfCheckItem.Warn(
                    "dotnet-runtime",
                    "dotnet 运行时",
                    $"dotnet 存在（{dotnet}），但无法运行：{probe.Error}",
                    "重装 .NET 运行时；或确认该 dotnet.exe 没有被破坏。",
                    details));
            }
            else if (probe.TimedOut)
            {
                items.Add(ToolSelfCheckItem.Warn(
                    "dotnet-runtime",
                    "dotnet 运行时",
                    $"dotnet --list-runtimes 在 {options.RuntimeProbeTimeoutMilliseconds}ms 内未返回。",
                    "手动运行 dotnet --list-runtimes 检查运行时安装是否损坏。",
                    details));
            }
            else
            {
                var majors = ParseDotnetRuntimes(probe.StandardOutput);
                details["runtimeMajors"] = string.Join("、", majors);
                if (probe.ExitCode != 0 || majors.Count == 0)
                {
                    items.Add(ToolSelfCheckItem.Warn(
                        "dotnet-runtime",
                        "dotnet 运行时",
                        $"dotnet 存在（{dotnet}），但没读到已安装的 .NET 运行时（退出码 {probe.ExitCode}）。",
                        "安装 .NET 6/8 运行时：winget install Microsoft.DotNet.Runtime.8。",
                        details));
                }
                else if (majors.Any(static major => major >= MinimumDotnetMajor))
                {
                    items.Add(ToolSelfCheckItem.Pass(
                        "dotnet-runtime",
                        "dotnet 运行时",
                        $"dotnet 运行时正常（{dotnet}；Microsoft.NETCore.App 主版本：{string.Join("、", majors)}）。",
                        details: details));
                }
                else
                {
                    items.Add(ToolSelfCheckItem.Warn(
                        "dotnet-runtime",
                        "dotnet 运行时",
                        $"只检测到 .NET {string.Join("、", majors)} 运行时；Il2CppDumper 6.7.46 目标 .NET 6，低版本运行时无法前滚。",
                        "安装 .NET 6 或 .NET 8 运行时（forge 运行时会设 DOTNET_ROLL_FORWARD=LatestMajor 允许 6→8 前滚）。",
                        details));
                }
            }
        }

        var rollForward = FirstNonEmpty(GetEnvironmentValue(environment, "DOTNET_ROLL_FORWARD"));
        if (rollForward is null)
        {
            items.Add(ToolSelfCheckItem.Pass(
                "dotnet-roll-forward",
                "运行时前滚",
                "未设置 DOTNET_ROLL_FORWARD；forge 启动 Il2CppDumper 时会临时设为 LatestMajor（只影响子进程），手动运行则需要自己设。"));
        }
        else if (string.Equals(rollForward, "LatestMajor", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(rollForward, "Major", StringComparison.OrdinalIgnoreCase))
        {
            items.Add(ToolSelfCheckItem.Pass(
                "dotnet-roll-forward",
                "运行时前滚",
                $"DOTNET_ROLL_FORWARD={rollForward}，允许 .NET 6 程序在更高版本运行时上启动。"));
        }
        else
        {
            items.Add(ToolSelfCheckItem.Warn(
                "dotnet-roll-forward",
                "运行时前滚",
                $"当前环境变量 DOTNET_ROLL_FORWARD={rollForward}，可能阻止 .NET 6 的 Il2CppDumper 在更高版本运行时上启动"
                + "（这正是“运行了却没生成 dump”的常见原因）。",
                $"删除或改为 LatestMajor：setx DOTNET_ROLL_FORWARD LatestMajor；forge 运行时会覆盖为 LatestMajor，手动运行则需要这个值。",
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["DOTNET_ROLL_FORWARD"] = rollForward }));
        }
    }

    private static void AddIl2CppFormatItem(List<ToolSelfCheckItem> items, ToolManifestEntry entry, string path)
    {
        var executable = ResolveExecutable(entry, path, out _);
        if (executable is null || !IsRunnableExecutable(executable))
        {
            items.Add(ToolSelfCheckItem.Pass("il2cpp-format", "程序格式", "没有可直接检查的 dumper 可执行文件，跳过 .NET 格式判定。"));
            return;
        }

        var inspection = InspectPortableExecutable(executable);
        var details = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["executable"] = executable,
            ["validPe"] = inspection.IsValidPe ? "true" : "false",
            ["managed"] = inspection.IsManaged ? "true" : "false",
            ["netHost"] = inspection.IsNetHost ? "true" : "false",
            ["singleFile"] = inspection.IsSingleFileBundle ? "true" : "false",
        };
        if (!inspection.IsValidPe)
        {
            items.Add(ToolSelfCheckItem.Warn(
                "il2cpp-format",
                "程序格式",
                $"不是有效的 Windows PE 文件（{inspection.Error}）：文件可能损坏、下载不完整，或被改名成 .exe 的文本/脚本。",
                "重新下载官方 Il2CppDumper-net6-win 压缩包并整个解压；或用 --option il2cpp.dumperPath 指向真实 exe。",
                details));
            return;
        }

        string formatText;
        if (inspection.IsManaged)
        {
            formatText = "框架依赖（托管程序集）：需要同目录依赖 dll 与 .NET 运行时";
        }
        else if (inspection.IsSingleFileBundle)
        {
            formatText = "单文件打包（single-file bundle）：依赖已内置，仍需要 .NET 运行时（6.7.46 目标 .NET 6）";
        }
        else if (inspection.IsNetHost)
        {
            formatText = "框架依赖 apphost：需要同目录 runtimeconfig.json/dll 与 .NET 运行时";
        }
        else
        {
            formatText = "原生 PE 可执行（不依赖 .NET，或已自带运行时）";
        }

        var needsRuntimeConfig = inspection.IsManaged || (inspection.IsNetHost && !inspection.IsSingleFileBundle);
        if (!needsRuntimeConfig)
        {
            items.Add(ToolSelfCheckItem.Pass("il2cpp-format", "程序格式", $"已判定：{formatText}。", details: details));
            return;
        }

        var runtimeConfig = Path.ChangeExtension(executable, ".runtimeconfig.json");
        details["runtimeConfig"] = runtimeConfig;
        if (!File.Exists(runtimeConfig))
        {
            items.Add(ToolSelfCheckItem.Warn(
                "il2cpp-format",
                "程序格式",
                $"识别为{formatText}，但旁边缺少 {Path.GetFileName(runtimeConfig)}。",
                "压缩包可能解压不完整：整个 zip 一起解压到同一目录（不要只挑 exe）。",
                details));
            return;
        }

        items.Add(ToolSelfCheckItem.Pass("il2cpp-format", "程序格式", $"已判定：{formatText}。", details: details));
    }

    private static void AddIl2CppRenameItem(List<ToolSelfCheckItem> items, ToolManifestEntry entry, string path)
    {
        var executable = ResolveExecutable(entry, path, out _);
        if (executable is null || !File.Exists(executable))
        {
            items.Add(ToolSelfCheckItem.Pass("il2cpp-rename", "文件身份", "没有可检查的 dumper 文件，跳过改名/替换检测。"));
            return;
        }

        var expectedName = FirstNonEmpty(entry.Marker, entry.Executables.FirstOrDefault());
        var actualName = Path.GetFileName(executable);
        var productName = TryReadProductName(executable);
        var details = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["file"] = executable,
            ["fileName"] = actualName,
        };
        if (expectedName is not null)
        {
            details["expectedFileName"] = Path.GetFileName(expectedName);
        }

        if (productName is not null)
        {
            details["productName"] = productName;
        }

        if (expectedName is not null && !string.Equals(actualName, Path.GetFileName(expectedName), StringComparison.OrdinalIgnoreCase))
        {
            items.Add(ToolSelfCheckItem.Warn(
                "il2cpp-rename",
                "文件身份",
                $"文件名 {actualName} 与清单期望 {Path.GetFileName(expectedName)} 不一致（可能被改名/替换），自动查找与后续流程可能失配。",
                $"改回 {Path.GetFileName(expectedName)}，或用 --option re.il2cppdumper.path=<实际 exe 路径> 显式指定。",
                details));
            return;
        }

        if (productName is not null
            && !productName.Contains("Il2CppDumper", StringComparison.OrdinalIgnoreCase)
            && !productName.Contains(entry.DisplayName, StringComparison.OrdinalIgnoreCase))
        {
            items.Add(ToolSelfCheckItem.Warn(
                "il2cpp-rename",
                "文件身份",
                $"文件版本信息显示为“{productName}”，不像 {entry.DisplayName}，可能拿错了 exe。",
                "确认路径指向真正的 Il2CppDumper.exe；必要时重新解压官方压缩包。",
                details));
            return;
        }

        items.Add(ToolSelfCheckItem.Pass(
            "il2cpp-rename",
            "文件身份",
            $"文件名/版本信息正常（{actualName}{(productName is null ? string.Empty : "，" + productName)}）。",
            details: details));
    }

    private static void AddGameInputItems(List<ToolSelfCheckItem> items, ToolSelfCheckOptions options)
    {
        if (!options.ProbeGameInputs)
        {
            items.Add(ToolSelfCheckItem.Pass("il2cpp-game-inputs", "游戏输入文件", "已关闭游戏输入探测（快速自检）。"));
            items.Add(ToolSelfCheckItem.Pass("il2cpp-metadata", "metadata 头部", "已关闭 metadata 头部校验（快速自检）。"));
            return;
        }

        string? gameDirectory = null;
        var sourceText = string.Empty;
        if (!string.IsNullOrWhiteSpace(options.GamePath) && Directory.Exists(options.GamePath))
        {
            gameDirectory = options.GamePath;
            sourceText = $"--game 指定的目录（{gameDirectory}）";
        }
        else if (!string.IsNullOrWhiteSpace(options.WorkspaceRoot) && Directory.Exists(options.WorkspaceRoot))
        {
            var gamesRoot = Path.Combine(options.WorkspaceRoot, "games");
            if (Directory.Exists(gamesRoot))
            {
                gameDirectory = FindInTree(gamesRoot, "GameAssembly.dll", 3);
                if (gameDirectory is not null)
                {
                    gameDirectory = Path.GetDirectoryName(gameDirectory);
                    sourceText = $"工作区 games 目录（{gameDirectory}）";
                }
            }
        }

        if (gameDirectory is null)
        {
            items.Add(ToolSelfCheckItem.Pass(
                "il2cpp-game-inputs",
                "游戏输入文件",
                "没有提供可用的游戏目录（--game），跳过 GameAssembly.dll / global-metadata.dat 探测。"));
            items.Add(ToolSelfCheckItem.Pass("il2cpp-metadata", "metadata 头部", "没有可用游戏目录，跳过 global-metadata.dat 头部校验。"));
            return;
        }

        var gameAssembly = FindInTree(gameDirectory, "GameAssembly.dll", 1);
        var metadata = FindInTree(gameDirectory, "global-metadata.dat", 4);
        var details = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["gameDirectory"] = gameDirectory!,
            ["source"] = sourceText,
        };
        if (gameAssembly is not null)
        {
            details["gameAssembly"] = gameAssembly;
        }

        if (metadata is not null)
        {
            details["metadata"] = metadata;
        }

        if (gameAssembly is null || metadata is null)
        {
            var missing = new List<string>();
            if (gameAssembly is null)
            {
                missing.Add("GameAssembly.dll");
            }

            if (metadata is null)
            {
                missing.Add("global-metadata.dat");
            }

            var message = $"{sourceText}里没有找到 {string.Join("、", missing)}。";
            if (gameAssembly is null && metadata is null)
            {
                items.Add(ToolSelfCheckItem.Fail(
                    "il2cpp-game-inputs",
                    "游戏输入文件",
                    message + " 该目录可能不是 IL2CPP 游戏根目录。",
                    "确认 --game 指向包含 <游戏>.exe 与 GameAssembly.dll 的那一层目录（不是 exe 所在子目录）。",
                    details));
            }
            else
            {
                items.Add(ToolSelfCheckItem.Warn(
                    "il2cpp-game-inputs",
                    "游戏输入文件",
                    message + " 自动 dump 需要两者同时存在。",
                    "确认游戏完整（Steam 校验文件），或改用 --option il2cpp.dumpPath / BepInEx interop。",
                    details));
            }
        }
        else
        {
            var assemblyDetails = new Dictionary<string, string>(details);
            if (TryReadPeMagic(gameAssembly!, out var isMz, out var peError))
            {
                assemblyDetails["mz"] = isMz ? "true" : "false";
                if (isMz)
                {
                    items.Add(ToolSelfCheckItem.Pass(
                        "il2cpp-game-inputs",
                        "游戏输入文件",
                        $"已找到 GameAssembly.dll 与 global-metadata.dat（{gameDirectory}）。",
                        details: assemblyDetails));
                }
                else
                {
                    items.Add(ToolSelfCheckItem.Warn(
                        "il2cpp-game-inputs",
                        "游戏输入文件",
                        "GameAssembly.dll 存在但不是有效的 PE（MZ 头不对），可能文件损坏。",
                        "用 Steam“验证游戏文件完整性”后重试。",
                        assemblyDetails));
                }
            }
            else
            {
                items.Add(ToolSelfCheckItem.Warn(
                    "il2cpp-game-inputs",
                    "游戏输入文件",
                    $"GameAssembly.dll 无法读取：{peError}",
                    "确认文件没有被占用/锁定。",
                    assemblyDetails));
            }
        }

        if (metadata is null)
        {
            items.Add(ToolSelfCheckItem.Warn(
                "il2cpp-metadata",
                "metadata 头部",
                "没有找到 global-metadata.dat，无法读取 metadata 版本。",
                "确认 --game 目录正确；如果游戏用了加密/特殊打包，自动 dump 可能不适用。",
                details));
            return;
        }

        try
        {
            var header = new byte[8];
            int read;
            using (var stream = new FileStream(metadata, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                read = stream.Read(header, 0, header.Length);
            }

            if (read < 8)
            {
                items.Add(ToolSelfCheckItem.Fail(
                    "il2cpp-metadata",
                    "metadata 头部",
                    $"global-metadata.dat 太小（{read} 字节），不是有效的 metadata 文件。",
                    "确认文件没有被截断/替换。",
                    details));
                return;
            }

            var magic = BitConverter.ToUInt32(header, 0);
            var metadataVersion = BitConverter.ToInt32(header, 4);
            details["magic"] = "0x" + magic.ToString("X8", CultureInfo.InvariantCulture);
            details["metadataVersion"] = metadataVersion.ToString(CultureInfo.InvariantCulture);
            if (magic != GlobalMetadataMagic)
            {
                items.Add(ToolSelfCheckItem.Fail(
                    "il2cpp-metadata",
                    "metadata 头部",
                    $"global-metadata.dat magic 不符（0x{magic:X8}，期望 0x{GlobalMetadataMagic:X8}），可能拿错文件或该游戏不是标准 IL2CPP。",
                    "确认 --game 指向正确游戏；本产品不会修改游戏目录。",
                    details));
                return;
            }

            items.Add(ToolSelfCheckItem.Pass(
                "il2cpp-metadata",
                "metadata 头部",
                $"global-metadata.dat magic 正常，metadata 版本 {metadataVersion}。",
                details: details));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            items.Add(ToolSelfCheckItem.Warn(
                "il2cpp-metadata",
                "metadata 头部",
                $"无法读取 global-metadata.dat：{ex.Message}",
                "确认文件可读、没有被安全软件锁定。",
                details));
        }
    }

    private static void AddOutputDirectoryItem(List<ToolSelfCheckItem> items, ToolSelfCheckOptions options)
    {
        var output = options.OutputDirectory;
        if (string.IsNullOrWhiteSpace(output))
        {
            items.Add(ToolSelfCheckItem.Pass(
                "il2cpp-output-writable",
                "输出目录",
                "没有指定 dump 输出目录，跳过写入探测（运行时默认写到 <工作区>\\games\\<slug>\\il2cpp-dump）。"));
            return;
        }

        if (Directory.Exists(output))
        {
            if (TryProbeWritableDirectory(output, out var error))
            {
                items.Add(ToolSelfCheckItem.Pass("il2cpp-output-writable", "输出目录", $"输出目录可写：{output}。"));
            }
            else
            {
                items.Add(ToolSelfCheckItem.Fail(
                    "il2cpp-output-writable",
                    "输出目录",
                    $"输出目录不可写：{output}（{error}）。",
                    "换一个可写的工作区：--workspace <目录>；或运行 forge doctor 检查工作区权限。"));
            }

            return;
        }

        var parent = Path.GetDirectoryName(output);
        while (!string.IsNullOrWhiteSpace(parent) && !Directory.Exists(parent))
        {
            if (File.Exists(parent))
            {
                // 例如 --out 指向了某个文件下面；运行时 CreateDirectory 一定失败，提前点明。
                items.Add(ToolSelfCheckItem.Fail(
                    "il2cpp-output-writable",
                    "输出目录",
                    $"输出目录的父路径是文件，无法创建目录：{parent}（输出目录 {output}）。",
                    "换一个可写的工作区：--workspace <目录>；或把 --out 指到目录而不是文件。"));
                return;
            }

            var next = Path.GetDirectoryName(parent);
            if (string.Equals(next, parent, StringComparison.OrdinalIgnoreCase))
            {
                parent = null;
                break;
            }

            parent = next;
        }

        if (string.IsNullOrWhiteSpace(parent))
        {
            items.Add(ToolSelfCheckItem.Fail(
                "il2cpp-output-writable",
                "输出目录",
                $"输出目录不存在，且找不到可创建的父目录：{output}。",
                "换一个可写的工作区：--workspace <目录>。"));
            return;
        }

        if (TryProbeWritableDirectory(parent, out var parentError))
        {
            items.Add(ToolSelfCheckItem.Pass(
                "il2cpp-output-writable",
                "输出目录",
                $"输出目录尚不存在，父目录可写，运行时会自动创建：{output}。"));
        }
        else
        {
            items.Add(ToolSelfCheckItem.Fail(
                "il2cpp-output-writable",
                "输出目录",
                $"输出目录不存在，父目录不可写：{parent}（{parentError}）。",
                "换一个可写的工作区：--workspace <目录>。"));
        }
    }

    private static void AddDumpArtifactItem(List<ToolSelfCheckItem> items, ToolSelfCheckOptions options)
    {
        var output = options.OutputDirectory;
        if (string.IsNullOrWhiteSpace(output) || !Directory.Exists(output))
        {
            items.Add(ToolSelfCheckItem.Pass("il2cpp-dump-artifact", "dump 产物", "输出目录还不存在，暂无 dump.cs 可检查（首次运行会生成）。"));
            return;
        }

        var dumpPath = FindInTree(output, "dump.cs", 2);
        if (dumpPath is null)
        {
            items.Add(ToolSelfCheckItem.Pass(
                "il2cpp-dump-artifact",
                "dump 产物",
                $"输出目录里还没有 dump.cs：{output}（这通常说明 dumper 没有成功产出，或还没运行过）。",
                "运行一次 analyze 触发自动 dump；若仍然没有，看自检里的 found/dotnet-runtime/可执行启动/输出目录等项。"));
            return;
        }

        long size;
        try
        {
            size = new FileInfo(dumpPath).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            items.Add(ToolSelfCheckItem.Warn("il2cpp-dump-artifact", "dump 产物", $"发现 dump.cs 但无法读取大小：{ex.Message}"));
            return;
        }

        var details = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["dump"] = dumpPath,
            ["sizeBytes"] = size.ToString(CultureInfo.InvariantCulture),
        };
        if (size < 100 * 1024)
        {
            items.Add(ToolSelfCheckItem.Warn(
                "il2cpp-dump-artifact",
                "dump 产物",
                $"dump.cs 太小（{size} 字节），不像完整产物。",
                "确认 Il2CppDumper 与游戏版本匹配；必要时人工跑一次看日志。",
                details));
            return;
        }

        items.Add(ToolSelfCheckItem.Pass(
            "il2cpp-dump-artifact",
            "dump 产物",
            $"已有可用的 dump.cs（{ToolHashing.FormatSize(size)}）：{dumpPath}。",
            details: details));
    }

    private static IReadOnlyDictionary<string, string>? TryGetGameDetails(string gameDirectory)
        => string.IsNullOrWhiteSpace(gameDirectory)
            ? null
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["gameDirectory"] = gameDirectory };

    private static string? ResolveExecutable(ToolManifestEntry entry, string path, out string reason)
    {
        reason = string.Empty;
        if (File.Exists(path))
        {
            return path;
        }

        if (!Directory.Exists(path))
        {
            reason = "路径不存在";
            return null;
        }

        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(entry.Marker))
        {
            candidates.Add(entry.Marker!);
        }

        foreach (var executable in entry.Executables)
        {
            if (!string.IsNullOrWhiteSpace(executable))
            {
                candidates.Add(executable);
            }
        }

        foreach (var candidate in candidates)
        {
            try
            {
                var full = Path.GetFullPath(Path.Combine(path, candidate));
                if (File.Exists(full))
                {
                    return full;
                }

                var name = Path.GetFileName(candidate);
                if (name.Length > 0)
                {
                    var byName = Directory
                        .EnumerateFiles(path, name, SearchOption.TopDirectoryOnly)
                        .FirstOrDefault();
                    if (byName is not null)
                    {
                        return byName;
                    }
                }
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                reason = ex.Message;
            }
        }

        reason = candidates.Count == 0
            ? "清单没有声明 marker/executables"
            : "已尝试：" + string.Join("、", candidates);
        return null;
    }

    private static bool IsRunnableExecutable(string path)
    {
        var extension = Path.GetExtension(path);
        return OperatingSystem.IsWindows()
            ? extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)
              || extension.Equals(".com", StringComparison.OrdinalIgnoreCase)
            : extension.Length == 0;
    }

    private static string? TryReadFileVersion(string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            return null;
        }

        try
        {
            var version = FileVersionInfo.GetVersionInfo(executable);
            return FirstNonEmpty(version.FileVersion, version.ProductVersion);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? TryReadProductName(string executable)
    {
        try
        {
            var version = FileVersionInfo.GetVersionInfo(executable);
            return FirstNonEmpty(version.ProductName, version.FileDescription);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed record ProcessProbeResult(
        bool Started,
        bool TimedOut,
        int ExitCode,
        long ElapsedMilliseconds,
        string StandardOutput,
        string StandardError,
        string? Error);

    private static ProcessProbeResult ProbeProcess(string fileName, string argument, int timeoutMilliseconds)
    {
        var stopwatch = Stopwatch.StartNew();
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            WorkingDirectory = Path.GetDirectoryName(fileName) ?? AppContext.BaseDirectory,
        };
        startInfo.ArgumentList.Add(argument);

        Process? process = null;
        try
        {
            process = Process.Start(startInfo);
            if (process is null)
            {
                stopwatch.Stop();
                return new ProcessProbeResult(false, false, -1, stopwatch.ElapsedMilliseconds, string.Empty, string.Empty, "进程未能启动。");
            }

            try
            {
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // 关闭 stdin 只用于避免个别工具等待输入；失败不影响判定。
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            var timeout = Math.Max(200, timeoutMilliseconds);
            if (!process.WaitForExit(timeout))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // 进程可能已自行退出；忽略。
                }

                stopwatch.Stop();
                return new ProcessProbeResult(
                    true,
                    true,
                    -1,
                    stopwatch.ElapsedMilliseconds,
                    CompletedText(stdoutTask),
                    CompletedText(stderrTask),
                    null);
            }

            stopwatch.Stop();
            return new ProcessProbeResult(
                true,
                false,
                process.ExitCode,
                stopwatch.ElapsedMilliseconds,
                CompletedText(stdoutTask),
                CompletedText(stderrTask),
                null);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
                                       or InvalidOperationException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or PlatformNotSupportedException)
        {
            stopwatch.Stop();
            return new ProcessProbeResult(false, false, -1, stopwatch.ElapsedMilliseconds, string.Empty, string.Empty, ex.Message);
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static string CompletedText(Task<string> task)
    {
        try
        {
            return task.Wait(1000) ? task.Result : string.Empty;
        }
        catch (AggregateException)
        {
            return string.Empty;
        }
    }

    private sealed record PeInspection(
        bool IsValidPe,
        bool IsManaged,
        bool IsNetHost,
        bool IsSingleFileBundle,
        string? Error);

    private static PeInspection InspectPortableExecutable(string filePath)
    {
        try
        {
            var head = new byte[PeHeaderScanBytes];
            int read;
            using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                read = stream.Read(head, 0, head.Length);
            }

            if (read < 0x40 || head[0] != (byte)'M' || head[1] != (byte)'Z')
            {
                return new PeInspection(false, false, false, false, "不是 MZ 开头的 Windows PE");
            }

            var peOffset = BitConverter.ToInt32(head, 0x3C);
            if (peOffset <= 0 || peOffset + 24 > read)
            {
                return new PeInspection(false, false, false, false, "PE 头偏移无效");
            }

            if (head[peOffset] != (byte)'P'
                || head[peOffset + 1] != (byte)'E'
                || head[peOffset + 2] != 0
                || head[peOffset + 3] != 0)
            {
                return new PeInspection(false, false, false, false, "PE 签名无效");
            }

            var optionalSize = BitConverter.ToUInt16(head, peOffset + 20);
            var optionalStart = peOffset + 24;
            if (optionalSize == 0 || optionalStart + optionalSize > read)
            {
                return new PeInspection(false, false, false, false, "可选头不完整");
            }

            var magic = BitConverter.ToUInt16(head, optionalStart);
            var isManaged = false;
            if (magic is 0x10B or 0x20B)
            {
                var dataDirectories = optionalStart + (magic == 0x20B ? 112 : 96);
                if (dataDirectories + 15 * 8 <= read)
                {
                    var clrRva = BitConverter.ToUInt32(head, dataDirectories + 14 * 8);
                    var clrSize = BitConverter.ToUInt32(head, dataDirectories + 14 * 8 + 4);
                    isManaged = clrRva != 0 && clrSize != 0;
                }
            }

            var isNetHost = !isManaged
                            && (ContainsAsciiMarker(filePath, "hostfxr", MarkerScanBytes)
                                || ContainsAsciiMarker(filePath, "hostpolicy", MarkerScanBytes));
            var isSingleFileBundle = isNetHost
                                     && (ContainsAsciiMarker(filePath, ".deps.json", MarkerScanBytes)
                                         || ContainsAsciiMarker(filePath, ".runtimeconfig.json", MarkerScanBytes));
            return new PeInspection(true, isManaged, isNetHost, isSingleFileBundle, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new PeInspection(false, false, false, false, ex.Message);
        }
    }

    private static bool TryReadPeMagic(string filePath, out bool isMz, out string? error)
    {
        isMz = false;
        error = null;
        try
        {
            var head = new byte[2];
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var read = stream.Read(head, 0, 2);
            if (read < 2)
            {
                error = "文件太小";
                return false;
            }

            isMz = head[0] == (byte)'M' && head[1] == (byte)'Z';
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool ContainsAsciiMarker(string filePath, string marker, long maxBytes)
    {
        var markerBytes = Encoding.ASCII.GetBytes(marker);
        if (markerBytes.Length == 0)
        {
            return false;
        }

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buffer = new byte[64 * 1024];
            var carry = new byte[Math.Max(1, markerBytes.Length - 1)];
            var carryCount = 0;
            long total = 0;
            while (total < maxBytes)
            {
                var read = stream.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                {
                    break;
                }

                total += read;
                var combined = new byte[carryCount + read];
                Array.Copy(carry, 0, combined, 0, carryCount);
                Array.Copy(buffer, 0, combined, carryCount, read);
                if (combined.AsSpan().IndexOf(markerBytes) >= 0)
                {
                    return true;
                }

                var keep = Math.Min(carry.Length, combined.Length);
                Array.Copy(combined, combined.Length - keep, carry, 0, keep);
                carryCount = keep;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }

        return false;
    }

    private static string? FindInTree(string root, string fileName, int maxDepth)
    {
        if (!Directory.Exists(root))
        {
            return null;
        }

        try
        {
            var direct = Path.Combine(root, fileName);
            if (File.Exists(direct))
            {
                return direct;
            }

            var byPattern = Directory.EnumerateFiles(root, fileName, SearchOption.TopDirectoryOnly).FirstOrDefault();
            if (byPattern is not null)
            {
                return byPattern;
            }

            if (maxDepth <= 0)
            {
                return null;
            }

            foreach (var child in Directory.EnumerateDirectories(root))
            {
                var found = FindInTree(child, fileName, maxDepth - 1);
                if (found is not null)
                {
                    return found;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }

        return null;
    }

    private static bool TryProbeWritableDirectory(string directory, out string? error)
    {
        error = null;
        var probe = Path.Combine(directory, ".forge-selfcheck-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(
                       probe,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       16,
                       FileOptions.DeleteOnClose))
            {
                stream.WriteByte(0x46);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            error = ex.Message;
            try
            {
                if (File.Exists(probe))
                {
                    File.Delete(probe);
                }
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                // 探针文件清不掉不影响结论。
            }

            return false;
        }
    }

    private static string? FindDotnet(
        IReadOnlyDictionary<string, string?> environment,
        IReadOnlyList<string> pathDirectories)
    {
        var executableName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        foreach (var key in new[] { "DOTNET_ROOT", "DOTNET_ROOT(x86)" })
        {
            var root = GetEnvironmentValue(environment, key);
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            var candidate = TryCombine(root!, executableName);
            if (candidate is not null)
            {
                return candidate;
            }
        }

        foreach (var directory in pathDirectories)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                continue;
            }

            var candidate = TryCombine(directory.Trim().Trim('"'), executableName);
            if (candidate is not null)
            {
                return candidate;
            }
        }

        foreach (var key in new[] { "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432" })
        {
            var programFiles = GetEnvironmentValue(environment, key);
            if (string.IsNullOrWhiteSpace(programFiles))
            {
                continue;
            }

            var candidate = TryCombine(Path.Combine(programFiles!, "dotnet"), executableName);
            if (candidate is not null)
            {
                return candidate;
            }
        }

        return null;
    }

    private static string? TryCombine(string directory, string fileName)
    {
        try
        {
            var candidate = Path.Combine(directory, fileName);
            return File.Exists(candidate) ? candidate : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static IReadOnlyList<int> ParseDotnetRuntimes(string output)
    {
        var majors = new SortedSet<int>();
        foreach (var line in output.Split('\n'))
        {
            var text = line.Trim();
            const string prefix = "Microsoft.NETCore.App ";
            if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var rest = text[prefix.Length..].Trim();
            var versionText = rest.Split(' ', '\t')[0];
            if (Version.TryParse(versionText, out var version))
            {
                majors.Add(version.Major);
            }
        }

        return majors.ToArray();
    }

    private static string? GetEnvironmentValue(IReadOnlyDictionary<string, string?> environment, string key)
        => environment.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

    private static string KindText(ToolKind kind) => kind switch
    {
        ToolKind.Bundled => "bundled",
        ToolKind.AutoDownload => "auto-download",
        _ => "discover-only",
    };

    private static string HashKindText(ToolHashKind hashKind)
        => hashKind == ToolHashKind.Tree ? "tree" : "file";

    private static string SourceText(string? source)
        => string.IsNullOrWhiteSpace(source) ? "未知来源" : source!;

    private static bool VersionsEquivalent(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        return string.Equals(NormalizeVersion(left!), NormalizeVersion(right!), StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeVersion(string value)
    {
        var text = value.Trim();
        return text.Length > 1 && (text[0] == 'v' || text[0] == 'V') ? text[1..] : text;
    }

    private static string ShortHash(string hash) => hash.Length <= 12 ? hash : hash[..12];

    private static string Trim(string value, int maxLength)
    {
        var text = value.Trim();
        return text.Length <= maxLength ? text : text[..maxLength] + "…";
    }

    private static string? FirstLine(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        foreach (var line in value.Split('\n'))
        {
            var text = line.Trim();
            if (text.Length > 0)
            {
                return text;
            }
        }

        return null;
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    private static bool IsWritableProbeTarget(string? path)
        => !string.IsNullOrWhiteSpace(path) && (Directory.Exists(path) || File.Exists(path));
}

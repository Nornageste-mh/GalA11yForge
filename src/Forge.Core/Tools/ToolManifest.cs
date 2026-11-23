using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace GalA11yForge.Core.Tools;

/// <summary>
/// 受管工具的类型：
/// <list type="bullet">
/// <item><c>bundled</c>：随发布包分发（只校验，不从网络下载，也不复制进缓存）。</item>
/// <item><c>autoDownload</c>：用户显式执行 <c>forge tools install</c> 时才下载；产品绝不后台自动联网。</item>
/// <item><c>discoverOnly</c>：只发现本机安装（.NET SDK、JDK 这类用户自装工具），不下载、不代装。</item>
/// </list>
/// </summary>
public enum ToolKind
{
    Bundled = 0,
    AutoDownload = 1,
    DiscoverOnly = 2,
}

/// <summary>
/// 哈希口径。<c>File</c> 对单个文件求 sha256；<c>Tree</c> 对整棵目录求规范化 sha256
/// （算法见 <see cref="ToolHashing.ComputeTreeSha256"/>，目录型随包资产如 Framework 用它）。
/// </summary>
public enum ToolHashKind
{
    File = 0,
    Tree = 1,
}

/// <summary>
/// 一个受管工具的静态描述。清单是唯一事实来源：版本号、大小、sha256、下载地址、
/// 许可证、发现位置都写在 tools/tools-manifest.json，代码里不写死。
/// </summary>
public sealed class ToolManifestEntry
{
    /// <summary>稳定 id（小写字母开头，只含小写字母/数字/连字符），用作命令参数与缓存目录名。</summary>
    public string Id { get; init; } = string.Empty;

    public string DisplayName { get; init; } = string.Empty;

    public ToolKind Kind { get; init; }

    /// <summary>钉死的版本号；绝不写 "latest"。</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>一句话用途，tools list / doctor 直接显示。</summary>
    public string Purpose { get; init; } = string.Empty;

    /// <summary>许可证（必须随工具一起显示，便于用户判断能否随包分发）。</summary>
    public string License { get; init; } = string.Empty;

    public string? LicenseUrl { get; init; }

    /// <summary>人类可读的来源页（GitHub Releases / 官网）。</summary>
    public string? Source { get; init; }

    /// <summary>
    /// 直链。为空表示“清单只指路，不自动下载”，此时 install 必须用 --from 指定本地 zip。
    /// 也允许写本地路径（相对清单目录），便于离线测试与内网镜像。
    /// </summary>
    public string? DownloadUrl { get; init; }

    /// <summary>bundled 工具的资产路径，相对清单所在目录（允许 ../Framework 这种仓库布局）。</summary>
    public string? Path { get; init; }

    /// <summary>已核实的确切大小（字节）。</summary>
    public long? SizeBytes { get; init; }

    /// <summary>无法离线核实时的估计大小（字节）；显示时标“约”。</summary>
    public long? EstimatedSizeBytes { get; init; }

    public string? Sha256 { get; init; }

    public ToolHashKind HashKind { get; init; } = ToolHashKind.File;

    /// <summary>目录候选项里必须存在的相对文件，例如 ghidra 的 support/analyzeHeadless.bat。</summary>
    public string? Marker { get; init; }

    /// <summary>压缩格式，目前只支持 "zip"；为空表示资产是单文件。</summary>
    public string? Archive { get; init; }

    /// <summary>解压后若只有一个顶层目录，是否把它当作工具根目录（Ghidra 的 zip 就是这样）。</summary>
    public bool StripSingleRoot { get; init; } = true;

    /// <summary>发现用的环境变量，按清单顺序尝试。</summary>
    public IReadOnlyList<string> EnvironmentVariables { get; init; } = Array.Empty<string>();

    /// <summary>发现用的注册表键（HKLM\... / HKCU\...），读取 InstallLocation（或 RegistryValueName）。</summary>
    public IReadOnlyList<string> RegistryKeys { get; init; } = Array.Empty<string>();

    /// <summary>注册表里存安装目录的值名，默认 InstallLocation；Java 系是 JavaHome。</summary>
    public string RegistryValueName { get; init; } = "InstallLocation";

    /// <summary>常见目录，支持 %VAR% 与末段通配符，例如 %ProgramFiles%\ghidra_*。</summary>
    public IReadOnlyList<string> ProbeDirectories { get; init; } = Array.Empty<string>();

    /// <summary>PATH 里的可执行文件名（含 .exe），例如 dotnet.exe / java.exe。</summary>
    public IReadOnlyList<string> Executables { get; init; } = Array.Empty<string>();

    /// <summary>版本文件（相对工具目录），例如 Ghidra/application.properties、release。</summary>
    public string? VersionFile { get; init; }

    /// <summary>版本文件里的行前缀，例如 "application.version="；值会去掉引号与空白。</summary>
    public string? VersionLinePrefix { get; init; }

    /// <summary>版本目录（相对工具目录），取其下最大的版本号目录名，例如 .NET 的 "sdk"。</summary>
    public string? VersionDirectory { get; init; }

    /// <summary>发现不到时给用户的可复制安装命令或获取方式（discover-only 必填）。</summary>
    public string? InstallHint { get; init; }

    /// <summary>补充说明（许可归属、放置位置等），只显示给人看。</summary>
    public string? Notes { get; init; }

    /// <summary>显示用大小：优先确切值，其次估计值。</summary>
    public long DisplaySizeBytes => SizeBytes ?? EstimatedSizeBytes ?? 0;

    /// <summary>大小是否为估计值（显示时加“约”）。</summary>
    public bool SizeIsEstimated => SizeBytes is null && EstimatedSizeBytes is not null;
}

/// <summary>
/// 工具清单文档。加载后 <see cref="SourcePath"/> 记录清单自身路径，
/// 相对路径（bundled 的 path、downloadUrl 的本地路径）都以它所在目录为基准。
/// </summary>
public sealed class ToolManifestDocument
{
    public int SchemaVersion { get; init; } = ToolManifestLoader.SupportedSchemaVersion;

    public string? Updated { get; init; }

    public string? Description { get; init; }

    public IReadOnlyList<ToolManifestEntry> Tools { get; init; } = Array.Empty<ToolManifestEntry>();

    /// <summary>清单文件路径；由加载器填充，不来自 JSON。</summary>
    [JsonIgnore]
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>清单所在目录；相对 path 的基准。</summary>
    [JsonIgnore]
    public string SourceDirectory
    {
        get
        {
            if (string.IsNullOrEmpty(SourcePath))
            {
                return Directory.GetCurrentDirectory();
            }

            var full = Path.GetFullPath(SourcePath);
            return Path.GetDirectoryName(full) ?? Directory.GetCurrentDirectory();
        }
    }

    public ToolManifestEntry? Find(string? id)
        => string.IsNullOrWhiteSpace(id)
            ? null
            : Tools.FirstOrDefault(entry => string.Equals(entry.Id, id, StringComparison.OrdinalIgnoreCase));

    public ToolManifestEntry Get(string id)
        => Find(id) ?? throw new ToolManifestException(
            $"工具清单里没有 id 为 {id} 的工具。",
            "运行 forge tools list 查看可用 id。");

    /// <summary>把 bundled 的 path 解析成绝对路径（相对的基准是清单所在目录）。</summary>
    public string ResolvePath(ToolManifestEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Path))
        {
            throw new ToolManifestException(
                $"工具 {entry.Id} 的清单条目没有 path。",
                "bundled 工具必须在清单里写 path；这是清单缺陷，不是环境问题。");
        }

        return ResolvePath(entry.Path!);
    }

    /// <summary>把相对清单目录的路径解析成绝对路径；环境变量会展开。</summary>
    public string ResolvePath(string relative)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relative);
        var expanded = Environment.ExpandEnvironmentVariables(relative);
        return Path.GetFullPath(Path.IsPathRooted(expanded)
            ? expanded
            : Path.Combine(SourceDirectory, expanded));
    }
}

/// <summary>
/// 清单本身的问题（文件缺失、JSON 字段写错、清单条目不自洽）。
/// CLI 把它转成 E_TOOL_MANIFEST + 退出码 3，绝不静默用空清单继续。
/// </summary>
public sealed class ToolManifestException : Exception
{
    public const string DefaultCode = "E_TOOL_MANIFEST";

    public ToolManifestException(string message, string? suggestion = null, Exception? inner = null)
        : base(message, inner)
    {
        Suggestion = suggestion;
    }

    public string Code => DefaultCode;

    public string? Suggestion { get; }
}

/// <summary>工具清单的加载与校验。只读文件，不写盘、不联网。</summary>
public static class ToolManifestLoader
{
    public const string FileName = "tools-manifest.json";

    /// <summary>覆盖清单路径的环境变量（发布包排查/内网镜像用）。</summary>
    public const string EnvironmentVariable = "FORGE_TOOLS_MANIFEST";

    public const int SupportedSchemaVersion = 1;

    private static readonly Regex IdPattern = new("^[a-z][a-z0-9-]*$", RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    public static ToolManifestDocument Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path));
        if (!File.Exists(full))
        {
            throw new ToolManifestException(
                $"找不到工具清单：{full}",
                "发布包应自带 tools/tools-manifest.json；从源码运行时可加 --manifest <路径> 指定。");
        }

        string json;
        try
        {
            json = File.ReadAllText(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ToolManifestException($"读不了工具清单：{full}（{ex.Message}）", "检查文件权限后重试。", ex);
        }

        return Parse(json, full);
    }

    public static ToolManifestDocument Parse(string json, string? sourcePath = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        ToolManifestDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<ToolManifestDocument>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new ToolManifestException(
                $"工具清单解析失败：{ex.Message}",
                "常见原因是字段名拼错、kind 写了 bundled/auto-download/discover-only 之外的值，或多了清单不认识的字段。",
                ex);
        }

        if (document is null)
        {
            throw new ToolManifestException("工具清单是空的（JSON 为 null）。", "清单必须包含 schemaVersion 与 tools 数组。");
        }

        if (!string.IsNullOrWhiteSpace(sourcePath))
        {
            document.SourcePath = Path.GetFullPath(sourcePath);
        }

        Validate(document);
        return document;
    }

    /// <summary>
    /// 找默认清单：先看环境变量，再看程序目录的 tools/，然后从程序目录逐级向上找
    /// （源码运行时 bin/Release/net8.0 → 仓库根 tools/tools-manifest.json）。
    /// </summary>
    public static bool TryFindDefault(out string path)
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            var candidate = Path.GetFullPath(Environment.ExpandEnvironmentVariables(fromEnvironment));
            if (File.Exists(candidate))
            {
                path = candidate;
                return true;
            }
        }

        foreach (var directory in CandidateDirectories())
        {
            var candidate = Path.Combine(directory, "tools", FileName);
            if (File.Exists(candidate))
            {
                path = Path.GetFullPath(candidate);
                return true;
            }
        }

        path = string.Empty;
        return false;
    }

    private static IEnumerable<string> CandidateDirectories()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var baseDirectory = AppContext.BaseDirectory;
        if (!string.IsNullOrWhiteSpace(baseDirectory) && seen.Add(baseDirectory))
        {
            yield return baseDirectory;
        }

        var current = new DirectoryInfo(baseDirectory);
        for (var depth = 0; depth < 8 && current is not null; depth++)
        {
            if (seen.Add(current.FullName))
            {
                yield return current.FullName;
            }

            current = current.Parent;
        }
    }

    private static void Validate(ToolManifestDocument document)
    {
        var problems = new List<string>();
        if (document.SchemaVersion != SupportedSchemaVersion)
        {
            problems.Add($"schemaVersion 必须是 {SupportedSchemaVersion}（当前 {document.SchemaVersion}）");
        }

        if (document.Tools.Count == 0)
        {
            problems.Add("tools 不能为空");
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in document.Tools)
        {
            var id = entry.Id ?? string.Empty;
            if (!IdPattern.IsMatch(id))
            {
                problems.Add($"id 不合法：'{id}'（小写字母开头，只含小写字母/数字/连字符）");
            }
            else if (!ids.Add(id))
            {
                problems.Add($"id 重复：{id}");
            }

            if (string.IsNullOrWhiteSpace(entry.DisplayName))
            {
                problems.Add($"{id}: displayName 不能为空");
            }

            if (string.IsNullOrWhiteSpace(entry.Purpose))
            {
                problems.Add($"{id}: purpose 不能为空（tools list 要显示用途）");
            }

            if (string.IsNullOrWhiteSpace(entry.License))
            {
                problems.Add($"{id}: license 不能为空（许可必须随工具显示）");
            }

            if (string.IsNullOrWhiteSpace(entry.Version))
            {
                problems.Add($"{id}: version 不能为空（版本必须钉死，不能写 latest）");
            }
            else if (entry.Version.Contains("latest", StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"{id}: version 不能是 latest；下载地址与版本都要钉死");
            }

            if (entry.Sha256 is not null && !ToolHashing.LooksLikeSha256(entry.Sha256))
            {
                problems.Add($"{id}: sha256 必须是 64 位十六进制");
            }

            switch (entry.Kind)
            {
                case ToolKind.Bundled:
                    if (string.IsNullOrWhiteSpace(entry.Path))
                    {
                        problems.Add($"{id}: bundled 工具必须有 path");
                    }

                    if (entry.Sha256 is null)
                    {
                        problems.Add($"{id}: bundled 工具必须有 sha256（安装时校验，防止包被替换）");
                    }

                    if (entry.SizeBytes is null)
                    {
                        problems.Add($"{id}: bundled 工具必须有 sizeBytes");
                    }

                    break;
                case ToolKind.AutoDownload:
                    if (string.IsNullOrWhiteSpace(entry.Source))
                    {
                        problems.Add($"{id}: auto-download 工具必须有 source（官方来源页 URL）");
                    }

                    if (entry.SizeBytes is null && entry.EstimatedSizeBytes is null)
                    {
                        problems.Add($"{id}: auto-download 工具必须有 sizeBytes 或 estimatedSizeBytes");
                    }

                    if (entry.Archive is not null && !string.Equals(entry.Archive, "zip", StringComparison.OrdinalIgnoreCase))
                    {
                        problems.Add($"{id}: archive 目前只支持 zip（当前 {entry.Archive}）");
                    }

                    break;
                case ToolKind.DiscoverOnly:
                    if (string.IsNullOrWhiteSpace(entry.InstallHint))
                    {
                        problems.Add($"{id}: discover-only 工具必须有 installHint（doctor 要给出可复制的安装命令）");
                    }

                    break;
                default:
                    problems.Add($"{id}: 未知 kind {entry.Kind}");
                    break;
            }
        }

        if (problems.Count > 0)
        {
            throw new ToolManifestException(
                "工具清单有问题：" + string.Join("；", problems),
                "按 docs/iteration/26-tool-bundle-plan.md 的字段约定修正 tools/tools-manifest.json。");
        }
    }
}

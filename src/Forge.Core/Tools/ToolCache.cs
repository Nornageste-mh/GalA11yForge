using System.Text.Json;
using System.Text.Json.Serialization;

namespace GalA11yForge.Core.Tools;

/// <summary>
/// 缓存里的一条工具记录。<see cref="ToolPath"/> 是真正可用的工具根（解压后的目录或单文件），
/// <see cref="EntryDirectory"/> 是内容寻址目录（&lt;cacheRoot&gt;/&lt;id&gt;/&lt;version&gt;/&lt;sha256 前 12 位&gt;）。
/// 同一 sha256 只保留一份，工作区只记录引用，不复制。
/// </summary>
public sealed record ToolCacheEntry
{
    public required string Id { get; init; }

    public required string Version { get; init; }

    public required string Sha256 { get; init; }

    public long SizeBytes { get; init; }

    public long ArchiveBytes { get; init; }

    public ToolKind Kind { get; init; }

    public required string ToolPath { get; init; }

    public required string EntryDirectory { get; init; }

    public string? SourceUri { get; init; }

    public DateTimeOffset InstalledAtUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>true 表示 payload 是解压目录；false 表示单文件。</summary>
    public bool Extracted { get; init; }

    /// <summary>工具本体还在不在（缓存被手工删过时为 false，prune 会据此清理）。</summary>
    [JsonIgnore]
    public bool Intact => Extracted ? Directory.Exists(ToolPath) : File.Exists(ToolPath);

    [JsonIgnore]
    public long ActualBytes => ToolHashing.ComputeSize(ToolPath);

    [JsonIgnore]
    public string SizeLabel => ToolHashing.FormatSize(SizeBytes > 0 ? SizeBytes : ActualBytes);
}

/// <summary>
/// 工具缓存（默认 %LOCALAPPDATA%\GalA11yForge\cache\tools，可 --cache-root 覆盖）。
/// 只负责读写缓存目录；不联网、不删除未被要求删除的东西。
/// </summary>
public sealed class ToolCache
{
    public const string MetadataFileName = "tool.json";

    public const string PayloadDirectoryName = "payload";

    public const string TempDirectoryName = ".tmp";

    private const int MetadataSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    private readonly List<string> _warnings = new();

    public ToolCache(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(Environment.ExpandEnvironmentVariables(root));
    }

    public string Root { get; }

    /// <summary>默认缓存根：%LOCALAPPDATA%\GalA11yForge\cache\tools（用户可 --cache-root 覆盖）。</summary>
    public static string DefaultRootPath
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GalA11yForge",
            "cache",
            "tools");

    /// <summary>读取过程中发现的问题（元数据损坏、payload 越界等）；调用方必须显示，不能静默。</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    public string TempRoot => Path.Combine(Root, TempDirectoryName);

    /// <summary>sha256 前 12 位，缓存目录名。</summary>
    public static string ShaPrefix(string sha256)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256);
        var normalized = sha256.Trim().ToLowerInvariant();
        return normalized.Length <= 12 ? normalized : normalized[..12];
    }

    public string EntryDirectory(string id, string version, string sha256)
        => Path.Combine(Root, id, version, ShaPrefix(sha256));

    /// <summary>
    /// 找一个可用条目：给了 sha256 就按内容寻址；否则按版本；再否则取最近安装的。
    /// 只返回 payload 还在的条目。
    /// </summary>
    public ToolCacheEntry? FindBest(string id, string? version = null, string? sha256 = null)
    {
        if (!Directory.Exists(Root))
        {
            return null;
        }

        var normalizedSha = string.IsNullOrWhiteSpace(sha256) ? null : sha256.Trim().ToLowerInvariant();
        var candidates = EnumerateForId(id)
            .Where(static entry => entry.Intact)
            .ToList();
        if (candidates.Count == 0)
        {
            return null;
        }

        if (normalizedSha is not null)
        {
            return candidates
                .Where(entry => string.Equals(entry.Sha256, normalizedSha, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(static entry => entry.InstalledAtUtc)
                .FirstOrDefault();
        }

        if (!string.IsNullOrWhiteSpace(version))
        {
            var byVersion = candidates
                .Where(entry => string.Equals(entry.Version, version, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(static entry => entry.InstalledAtUtc)
                .FirstOrDefault();
            if (byVersion is not null)
            {
                return byVersion;
            }
        }

        return candidates.OrderByDescending(static entry => entry.InstalledAtUtc).FirstOrDefault();
    }

    /// <summary>同一 sha256 是否已经有一份（跨 id 去重）。</summary>
    public ToolCacheEntry? FindBySha256(string sha256)
    {
        if (!ToolHashing.LooksLikeSha256(sha256))
        {
            return null;
        }

        var normalized = sha256.ToLowerInvariant();
        return List()
            .Where(entry => entry.Intact && string.Equals(entry.Sha256, normalized, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(static entry => entry.InstalledAtUtc)
            .FirstOrDefault();
    }

    /// <summary>列出缓存里的全部条目（含 payload 已丢失的，prune 需要它们）。</summary>
    public IReadOnlyList<ToolCacheEntry> List()
    {
        var entries = new List<ToolCacheEntry>();
        if (!Directory.Exists(Root))
        {
            return entries;
        }

        foreach (var idDirectory in SafeEnumerateDirectories(Root))
        {
            if (string.Equals(Path.GetFileName(idDirectory), TempDirectoryName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var versionDirectory in SafeEnumerateDirectories(idDirectory))
            {
                foreach (var entryDirectory in SafeEnumerateDirectories(versionDirectory))
                {
                    var entry = ReadEntry(entryDirectory);
                    if (entry is not null)
                    {
                        entries.Add(entry);
                    }
                }
            }
        }

        entries.Sort(static (left, right) =>
        {
            var compare = string.Compare(left.Id, right.Id, StringComparison.OrdinalIgnoreCase);
            if (compare != 0)
            {
                return compare;
            }

            compare = string.Compare(left.Version, right.Version, StringComparison.OrdinalIgnoreCase);
            return compare != 0
                ? compare
                : string.Compare(left.Sha256, right.Sha256, StringComparison.OrdinalIgnoreCase);
        });
        return entries;
    }

    public ToolCacheEntry? ReadEntry(string entryDirectory)
    {
        var metadataPath = Path.Combine(entryDirectory, MetadataFileName);
        if (!File.Exists(metadataPath))
        {
            return null;
        }

        ToolCacheMetadata? metadata;
        try
        {
            metadata = JsonSerializer.Deserialize<ToolCacheMetadata>(File.ReadAllText(metadataPath), JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _warnings.Add($"缓存元数据读不了：{metadataPath}（{ex.Message}）");
            return null;
        }

        if (metadata is null
            || string.IsNullOrWhiteSpace(metadata.Id)
            || string.IsNullOrWhiteSpace(metadata.Version)
            || string.IsNullOrWhiteSpace(metadata.Sha256)
            || string.IsNullOrWhiteSpace(metadata.Payload))
        {
            _warnings.Add($"缓存元数据缺字段（id/version/sha256/payload）：{metadataPath}");
            return null;
        }

        var toolPath = Path.GetFullPath(Path.Combine(entryDirectory, metadata.Payload));
        if (!IsUnder(Path.GetFullPath(entryDirectory), toolPath))
        {
            _warnings.Add($"缓存元数据里的 payload 跳出条目目录（已忽略）：{metadataPath}");
            return null;
        }

        return new ToolCacheEntry
        {
            Id = metadata.Id,
            Version = metadata.Version,
            Sha256 = metadata.Sha256.ToLowerInvariant(),
            SizeBytes = metadata.SizeBytes,
            ArchiveBytes = metadata.ArchiveBytes,
            Kind = metadata.Kind,
            ToolPath = toolPath,
            EntryDirectory = Path.GetFullPath(entryDirectory),
            SourceUri = metadata.SourceUri,
            InstalledAtUtc = metadata.InstalledAtUtc,
            Extracted = metadata.Extracted,
        };
    }

    /// <summary>
    /// 把已落到最终 payload 位置的条目写入元数据（先写 .tmp 再改名，避免半截 JSON）。
    /// <paramref name="payloadRelativePath"/> 相对条目目录，统一用 '/'。
    /// </summary>
    public ToolCacheEntry WriteEntry(
        string id,
        string version,
        string sha256,
        long sizeBytes,
        long archiveBytes,
        ToolKind kind,
        string payloadRelativePath,
        string? sourceUri,
        bool extracted,
        DateTimeOffset? installedAtUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadRelativePath);
        var entryDirectory = EntryDirectory(id, version, sha256);
        Directory.CreateDirectory(entryDirectory);
        var installedAt = installedAtUtc ?? DateTimeOffset.UtcNow;
        var metadata = new ToolCacheMetadata
        {
            SchemaVersion = MetadataSchemaVersion,
            Id = id,
            Version = version,
            Sha256 = sha256.ToLowerInvariant(),
            SizeBytes = sizeBytes,
            ArchiveBytes = archiveBytes,
            Kind = kind,
            Payload = payloadRelativePath.Replace('\\', '/'),
            SourceUri = sourceUri,
            InstalledAtUtc = installedAt,
            Extracted = extracted,
        };

        var metadataPath = Path.Combine(entryDirectory, MetadataFileName);
        var temporaryPath = metadataPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(metadata, JsonOptions));
        File.Move(temporaryPath, metadataPath, overwrite: true);

        return new ToolCacheEntry
        {
            Id = id,
            Version = version,
            Sha256 = metadata.Sha256,
            SizeBytes = sizeBytes,
            ArchiveBytes = archiveBytes,
            Kind = kind,
            ToolPath = Path.GetFullPath(Path.Combine(entryDirectory, metadata.Payload)),
            EntryDirectory = Path.GetFullPath(entryDirectory),
            SourceUri = sourceUri,
            InstalledAtUtc = installedAt,
            Extracted = extracted,
        };
    }

    /// <summary>建一个临时目录（下载/解压都先落这里，失败时整体删掉）。</summary>
    public string CreateTempDirectory(string label)
    {
        var safeLabel = string.IsNullOrWhiteSpace(label) ? "tool" : label;
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            safeLabel = safeLabel.Replace(invalid, '_');
        }

        var directory = Path.Combine(TempRoot, $"{safeLabel}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    public IReadOnlyList<string> ListTempDirectories()
        => Directory.Exists(TempRoot) ? SafeEnumerateDirectories(TempRoot) : Array.Empty<string>();

    /// <summary>清掉失败残留的临时目录；返回 (删除个数, 释放字节数)。</summary>
    public (int Deleted, long Bytes) CleanTemp()
    {
        var deleted = 0;
        var bytes = 0L;
        foreach (var directory in ListTempDirectories())
        {
            try
            {
                bytes += ToolHashing.ComputeSize(directory);
                Directory.Delete(directory, recursive: true);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _warnings.Add($"临时目录删不掉：{directory}（{ex.Message}）");
            }
        }

        return (deleted, bytes);
    }

    private IEnumerable<ToolCacheEntry> EnumerateForId(string id)
    {
        var idDirectory = Path.Combine(Root, id);
        if (!Directory.Exists(idDirectory))
        {
            yield break;
        }

        foreach (var versionDirectory in SafeEnumerateDirectories(idDirectory))
        {
            foreach (var entryDirectory in SafeEnumerateDirectories(versionDirectory))
            {
                var entry = ReadEntry(entryDirectory);
                if (entry is not null)
                {
                    yield return entry;
                }
            }
        }
    }

    private static IReadOnlyList<string> SafeEnumerateDirectories(string directory)
    {
        try
        {
            return Directory.EnumerateDirectories(directory).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    private static bool IsUnder(string root, string path)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var normalizedPath = Path.GetFullPath(path);
        if (string.Equals(normalizedRoot, normalizedPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return normalizedPath.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>缓存元数据的落盘格式（tool.json）。字段名改动要配 schemaVersion。</summary>
    private sealed class ToolCacheMetadata
    {
        public int SchemaVersion { get; set; } = MetadataSchemaVersion;

        public string Id { get; set; } = string.Empty;

        public string Version { get; set; } = string.Empty;

        public string Sha256 { get; set; } = string.Empty;

        public long SizeBytes { get; set; }

        public long ArchiveBytes { get; set; }

        public ToolKind Kind { get; set; }

        /// <summary>工具本体相对条目目录的路径，例如 payload 或 payload/ghidra_12.1.4_PUBLIC。</summary>
        public string Payload { get; set; } = string.Empty;

        public string? SourceUri { get; set; }

        public DateTimeOffset InstalledAtUtc { get; set; }

        public bool Extracted { get; set; }
    }
}

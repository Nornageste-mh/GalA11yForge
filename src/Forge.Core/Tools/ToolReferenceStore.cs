using System.Text.Json;
using System.Text.Json.Serialization;

namespace GalA11yForge.Core.Tools;

/// <summary>工作区里对某个缓存工具的一条引用：只记 id + sha256 + cachePath，不复制工具本体。</summary>
public sealed record ToolReference(
    string ConfigPath,
    string? Id,
    string? Sha256,
    string? CachePath,
    string? Version);

/// <summary>
/// 读工作区的工具引用（&lt;workspace&gt;/tools.json 与 &lt;workspace&gt;/games/*&#47;tools.json）。
/// 引用文件损坏只警告、不抛错——prune 宁可保守也不能因为读不懂就删东西。
/// </summary>
public sealed class ToolReferenceIndex
{
    private readonly List<string> _warnings = new();

    private readonly List<ToolReference> _references;

    private ToolReferenceIndex(List<ToolReference> references)
    {
        _references = references;
    }

    public IReadOnlyList<ToolReference> References => _references;

    public IReadOnlyList<string> Warnings => _warnings;

    public static ToolReferenceIndex Load(string workspaceRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        var root = Path.GetFullPath(Environment.ExpandEnvironmentVariables(workspaceRoot));
        var files = new List<string>();
        var rootFile = Path.Combine(root, ToolUserConfig.FileName);
        if (File.Exists(rootFile))
        {
            files.Add(rootFile);
        }

        var gamesDirectory = Path.Combine(root, "games");
        if (Directory.Exists(gamesDirectory))
        {
            try
            {
                files.AddRange(Directory.EnumerateDirectories(gamesDirectory)
                    .Select(directory => Path.Combine(directory, ToolUserConfig.FileName))
                    .Where(File.Exists));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 工作区读不了就当没有引用；prune 会因此全报告为“未被引用”，但 --apply 前会再确认。
            }
        }

        var references = new List<ToolReference>();
        var index = new ToolReferenceIndex(references);
        foreach (var file in files)
        {
            index.ReadFile(file);
        }

        return index;
    }

    /// <summary>缓存条目是否被某个工作区引用（sha 优先；只有 id 的引用保守地视为引用）。</summary>
    public bool IsReferenced(ToolCacheEntry entry)
    {
        foreach (var reference in References)
        {
            if (!string.IsNullOrWhiteSpace(reference.Sha256)
                && ToolHashing.LooksLikeSha256(reference.Sha256)
                && string.Equals(reference.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(reference.CachePath)
                && MatchesPath(reference.CachePath!, entry))
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(reference.Sha256)
                && string.IsNullOrWhiteSpace(reference.CachePath)
                && !string.IsNullOrWhiteSpace(reference.Id)
                && string.Equals(reference.Id, entry.Id, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesPath(string cachePath, ToolCacheEntry entry)
    {
        string normalized;
        try
        {
            normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(
                Environment.ExpandEnvironmentVariables(cachePath)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        var entryDirectory = Path.TrimEndingDirectorySeparator(entry.EntryDirectory);
        var toolPath = Path.TrimEndingDirectorySeparator(entry.ToolPath);
        if (string.Equals(normalized, entryDirectory, StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, toolPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return normalized.StartsWith(entryDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private void ReadFile(string path)
    {
        Document? document;
        try
        {
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            };
            document = JsonSerializer.Deserialize<Document>(File.ReadAllText(path), options);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _warnings.Add($"工具引用文件读不了（已忽略）：{path}（{ex.Message}）");
            return;
        }

        if (document?.Tools is null)
        {
            _warnings.Add($"工具引用文件没有 tools 字段（已忽略）：{path}");
            return;
        }

        foreach (var item in document.Tools)
        {
            if (item is null)
            {
                continue;
            }

            var id = string.IsNullOrWhiteSpace(item.ToolId) ? item.Id : item.ToolId;
            if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(item.Sha256) && string.IsNullOrWhiteSpace(item.CachePath))
            {
                _warnings.Add($"工具引用缺 id/sha256/cachePath（已忽略）：{path}");
                continue;
            }

            _references.Add(new ToolReference(
                path,
                string.IsNullOrWhiteSpace(id) ? null : id!.Trim(),
                string.IsNullOrWhiteSpace(item.Sha256) ? null : item.Sha256!.Trim().ToLowerInvariant(),
                string.IsNullOrWhiteSpace(item.CachePath) ? null : item.CachePath!.Trim(),
                string.IsNullOrWhiteSpace(item.Version) ? null : item.Version!.Trim()));
        }
    }

    private sealed class Document
    {
        public int SchemaVersion { get; set; } = 1;

        public List<ReferenceItem?>? Tools { get; set; }
    }

    private sealed class ReferenceItem
    {
        public string? Id { get; set; }

        public string? ToolId { get; set; }

        public string? Version { get; set; }

        public string? Sha256 { get; set; }

        public string? CachePath { get; set; }
    }
}

/// <summary>
/// 把“工作区引用了某个工具”写进 &lt;workspace&gt;/tools.json：只记 id + sha256 + cachePath，
/// 工具本体永远留在缓存里，工作区不复制。同 id 的旧引用会被新记录替换。
/// </summary>
public static class ToolReferenceWriter
{
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions WriteOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    /// <summary>记录一条引用；返回写入的文件路径。已有文件读不懂时抛错而不是覆盖（不能悄悄丢引用）。</summary>
    public static string Record(
        string workspaceRoot,
        string id,
        string? sha256,
        string? cachePath,
        string? version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var root = Path.GetFullPath(Environment.ExpandEnvironmentVariables(workspaceRoot));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, ToolUserConfig.FileName);
        var items = ReadExisting(path);
        items.RemoveAll(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
        items.Add(new Item
        {
            Id = id.Trim(),
            Version = string.IsNullOrWhiteSpace(version) ? null : version!.Trim(),
            Sha256 = string.IsNullOrWhiteSpace(sha256) ? null : sha256!.Trim().ToLowerInvariant(),
            CachePath = string.IsNullOrWhiteSpace(cachePath) ? null : cachePath!.Trim(),
        });

        var document = new WriteDocument { SchemaVersion = SchemaVersion, Tools = items };
        File.WriteAllText(path, JsonSerializer.Serialize(document, WriteOptions) + Environment.NewLine);
        return path;
    }

    private static List<Item> ReadExisting(string path)
    {
        if (!File.Exists(path))
        {
            return new List<Item>();
        }

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"工作区工具引用文件读不了：{path}（{ex.Message}）", ex);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return new List<Item>();
        }

        ReadDocument? document;
        try
        {
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            };
            document = JsonSerializer.Deserialize<ReadDocument>(text, options);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                $"工作区工具引用文件解析失败，未覆盖：{path}（{ex.Message}）。",
                ex);
        }

        var items = new List<Item>();
        foreach (var item in document?.Tools ?? new List<ReadItem?>())
        {
            if (item is null)
            {
                continue;
            }

            var itemId = string.IsNullOrWhiteSpace(item.ToolId) ? item.Id : item.ToolId;
            if (string.IsNullOrWhiteSpace(itemId))
            {
                continue;
            }

            items.Add(new Item
            {
                Id = itemId!.Trim(),
                Version = item.Version,
                Sha256 = item.Sha256,
                CachePath = item.CachePath,
            });
        }

        return items;
    }

    private sealed class WriteDocument
    {
        public int SchemaVersion { get; set; } = 1;

        public List<Item> Tools { get; set; } = new();
    }

    private sealed class Item
    {
        public string Id { get; set; } = string.Empty;

        public string? Version { get; set; }

        public string? Sha256 { get; set; }

        public string? CachePath { get; set; }
    }

    private sealed class ReadDocument
    {
        public int SchemaVersion { get; set; } = 1;

        public List<ReadItem?>? Tools { get; set; }
    }

    private sealed class ReadItem
    {
        public string? Id { get; set; }

        public string? ToolId { get; set; }

        public string? Version { get; set; }

        public string? Sha256 { get; set; }

        public string? CachePath { get; set; }
    }
}

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace GalA11yForge.Gui.Core;

/// <summary>工具类型：随包内置 / 可联网下载 / 只做探测（不下载）。</summary>
public enum ToolKind
{
    Bundled = 0,
    AutoDownload = 1,
    DiscoverOnly = 2,

    /// <summary>CLI 以后加了新类型：界面照原样显示，不崩。</summary>
    Unknown = 9,
}

/// <summary>工具在这台机器上的就绪状态。</summary>
public enum ToolReadiness
{
    Ready = 0,

    /// <summary>可下载但还没安装（<c>needs-download</c>）。</summary>
    NeedsDownload = 1,

    /// <summary>找不到（<c>missing</c>）。</summary>
    Missing = 2,

    /// <summary>找到了但版本不对；CLI 老版本不直接输出，从 detail 文案推断，也兼容以后新增的 status。</summary>
    VersionMismatch = 3,

    Unknown = 9,
}

/// <summary>
/// 工具清单里的一行。字段来自 <c>forge tools list --json</c> 的 <c>tools[]</c>，
/// 但全部容错：CLI 以后增删字段、把中文写成 \uXXXX 转义，界面都不应该崩。
/// </summary>
public sealed record ToolEntry
{
    public required string Id { get; init; }

    public string DisplayName { get; init; } = string.Empty;

    /// <summary>原始 kind 文本（bundled / auto-download / discover-only），排错用。</summary>
    public string KindRaw { get; init; } = string.Empty;

    public ToolKind Kind { get; init; } = ToolKind.Unknown;

    /// <summary>原始 status 文本（ready / needs-download / missing 或未来新增值）。</summary>
    public string StatusRaw { get; init; } = string.Empty;

    public ToolReadiness Readiness { get; init; } = ToolReadiness.Unknown;

    /// <summary>给人看的状态：优先用 CLI 的 statusText（中文 已就绪/需下载/缺失），没有就按枚举翻译。</summary>
    public string StatusText { get; init; } = string.Empty;

    public string? Version { get; init; }

    public string? Path { get; init; }

    public string? Source { get; init; }

    public long SizeBytes { get; init; }

    /// <summary>CLI 给的「32.7 MB」这类可读大小；没有就用 <see cref="ToolSizeFormatter"/> 格式化。</summary>
    public string? SizeLabel { get; init; }

    public string? License { get; init; }

    public string? Purpose { get; init; }

    public string? InstallCommand { get; init; }

    public string? Detail { get; init; }

    /// <summary>CLI 试过的探测位置（排错用，可能为空）。</summary>
    public IReadOnlyList<string> Probes { get; init; } = Array.Empty<string>();

    /// <summary>界面上显示的名字：DisplayName 为空时退回 id。</summary>
    public string Title => string.IsNullOrWhiteSpace(DisplayName) ? Id : DisplayName;

    public string KindLabel => Kind switch
    {
        ToolKind.Bundled => "随包",
        ToolKind.AutoDownload => "可下载",
        ToolKind.DiscoverOnly => "仅探测",
        _ => string.IsNullOrWhiteSpace(KindRaw) ? "未知" : KindRaw,
    };

    public string DisplayVersion => string.IsNullOrWhiteSpace(Version) ? "—" : Version!;

    public string DisplayPath => string.IsNullOrWhiteSpace(Path) ? "—" : Path!;

    public string DisplaySize => !string.IsNullOrWhiteSpace(SizeLabel)
        ? SizeLabel!
        : ToolSizeFormatter.Format(SizeBytes);

    /// <summary>「安装/下载」按钮对该工具是否有意义：仅探测类不下载。</summary>
    public bool CanInstall => Kind is ToolKind.Bundled or ToolKind.AutoDownload;

    /// <summary>供读屏朗读的一行详情（选中行按回车时显示）。</summary>
    public string Describe()
    {
        var builder = new StringBuilder();
        builder.Append(Title).Append("（").Append(Id).Append("，").Append(KindLabel).Append("，").Append(StatusText).AppendLine("）");
        builder.Append("版本：").AppendLine(DisplayVersion);
        builder.Append("路径：").AppendLine(DisplayPath);
        builder.Append("缓存占用：").AppendLine(DisplaySize);
        if (!string.IsNullOrWhiteSpace(Version) && !string.IsNullOrWhiteSpace(Source))
        {
            builder.Append("来源：").AppendLine(Source);
        }

        if (!string.IsNullOrWhiteSpace(License))
        {
            builder.Append("许可：").AppendLine(License);
        }

        if (!string.IsNullOrWhiteSpace(Purpose))
        {
            builder.Append("用途：").AppendLine(Purpose);
        }

        if (!string.IsNullOrWhiteSpace(Detail))
        {
            builder.Append("说明：").AppendLine(Detail);
        }

        if (!string.IsNullOrWhiteSpace(InstallCommand))
        {
            builder.Append("安装：").AppendLine(InstallCommand);
        }

        return builder.ToString().TrimEnd();
    }
}

/// <summary><c>forge tools list --json</c> 解析出来的整张清单。</summary>
public sealed record ToolInventory
{
    public bool Ok { get; init; }

    /// <summary>解析/命令失败的说明；Ok 为 true 时为 null。</summary>
    public string? Error { get; init; }

    public string? ManifestPath { get; init; }

    public string? CacheRoot { get; init; }

    public string? Workspace { get; init; }

    public int? Total { get; init; }

    public int? Found { get; init; }

    public IReadOnlyList<ToolEntry> Tools { get; init; } = Array.Empty<ToolEntry>();

    public int ReadyCount => Tools.Count(tool => tool.Readiness == ToolReadiness.Ready);

    public int NeedsDownloadCount => Tools.Count(tool => tool.Readiness == ToolReadiness.NeedsDownload);

    public int MissingCount => Tools.Count(tool => tool.Readiness == ToolReadiness.Missing);

    public int VersionMismatchCount => Tools.Count(tool => tool.Readiness == ToolReadiness.VersionMismatch);

    public int NotReadyCount => Tools.Count(tool => tool.Readiness != ToolReadiness.Ready);

    public bool HasTools => Tools.Count > 0;

    /// <summary>状态行用的一句话：共几个、几个就绪、几个要处理、缓存目录在哪。</summary>
    public string SummaryText
    {
        get
        {
            if (!Ok)
            {
                return string.IsNullOrWhiteSpace(Error) ? "工具清单读取失败。" : $"工具清单读取失败：{Error}";
            }

            if (Tools.Count == 0)
            {
                return "工具清单是空的：清单文件里没有工具，或 forge.exe 版本太旧。";
            }

            var builder = new StringBuilder($"共 {Tools.Count} 个工具：{ReadyCount} 个就绪");
            if (NeedsDownloadCount > 0)
            {
                builder.Append($"，{NeedsDownloadCount} 个需下载");
            }

            if (MissingCount > 0)
            {
                builder.Append($"，{MissingCount} 个缺失");
            }

            if (VersionMismatchCount > 0)
            {
                builder.Append($"，{VersionMismatchCount} 个版本不符");
            }

            if (NotReadyCount > 0)
            {
                builder.Append("；选中未就绪项后可按「安装/下载选中项」");
            }

            if (!string.IsNullOrWhiteSpace(CacheRoot))
            {
                builder.Append($"。缓存目录：{CacheRoot}");
            }

            return builder.Append('。').ToString();
        }
    }

    public static ToolInventory Empty(string error) => new() { Ok = false, Error = error };
}

/// <summary>解析结果；成功时 <see cref="Inventory"/> 非空，失败时 <see cref="Error"/> 是给用户看的话。</summary>
public sealed class ToolInventoryParseResult
{
    public ToolInventory? Inventory { get; init; }

    public string? Error { get; init; }

    public bool Succeeded => Inventory is not null;

    public static ToolInventoryParseResult Ok(ToolInventory inventory) => new() { Inventory = inventory };

    public static ToolInventoryParseResult Fail(string error) => new() { Error = error };
}

/// <summary>
/// 解析 <c>forge tools list --json</c>。真实 CLI 0.2.89 把 <c>tools</c> 放在**顶层**；
/// 需求方描述的信封形状是 <c>data.tools</c>。两种都认，另外也认 data 直接就是数组的写法，
/// 这样以后 CLI 调整信封时 GUI 不用跟着改。
/// </summary>
public static class ToolInventoryParser
{
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static ToolInventoryParseResult Parse(string? stdout)
    {
        var parsed = ForgeEnvelopeParser.Parse(stdout);
        if (!parsed.Succeeded || parsed.Envelope is null)
        {
            return ToolInventoryParseResult.Fail(parsed.Error ?? "命令行没有返回可读的 JSON。");
        }

        var envelope = parsed.Envelope;
        if (!envelope.Ok)
        {
            var message = string.IsNullOrWhiteSpace(envelope.Message) ? "forge.exe 报告工具清单读取失败。" : envelope.Message!;
            if (!string.IsNullOrWhiteSpace(envelope.Suggestion))
            {
                message += " 建议：" + envelope.Suggestion;
            }

            return ToolInventoryParseResult.Fail(message);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(parsed.JsonLine!, DocumentOptions);
        }
        catch (JsonException ex)
        {
            return ToolInventoryParseResult.Fail($"工具清单 JSON 解析失败：{ex.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ToolInventoryParseResult.Fail("工具清单不是 JSON 对象，无法解析。");
            }

            if (!TryFindToolsArray(root, out var toolsElement))
            {
                return ToolInventoryParseResult.Fail("JSON 里没有 tools 数组（forge.exe 版本可能太旧）。");
            }

            var tools = new List<ToolEntry>();
            foreach (var item in toolsElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var entry = ParseTool(item);
                if (entry is not null)
                {
                    tools.Add(entry);
                }
            }

            return ToolInventoryParseResult.Ok(new ToolInventory
            {
                Ok = true,
                ManifestPath = ReadString(root, "manifest"),
                CacheRoot = ReadString(root, "cacheRoot"),
                Workspace = ReadString(root, "workspace"),
                Total = ReadInt32(root, "total"),
                Found = ReadInt32(root, "found"),
                Tools = tools,
            });
        }
    }

    private static bool TryFindToolsArray(JsonElement root, out JsonElement tools)
    {
        if (TryFindProperty(root, "tools", out tools) && tools.ValueKind == JsonValueKind.Array)
        {
            return true;
        }

        if (TryFindProperty(root, "data", out var data))
        {
            if (data.ValueKind == JsonValueKind.Array)
            {
                tools = data;
                return true;
            }

            if (data.ValueKind == JsonValueKind.Object
                && TryFindProperty(data, "tools", out tools)
                && tools.ValueKind == JsonValueKind.Array)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>解析单条工具；id 都没有的条目跳过（返回 null），避免界面上出现按不了的空行。</summary>
    private static ToolEntry? ParseTool(JsonElement item)
    {
        var id = ReadString(item, "id");
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var kindRaw = ReadString(item, "kind") ?? string.Empty;
        var statusRaw = ReadString(item, "status") ?? string.Empty;
        var detail = ReadString(item, "detail");
        var sizeBytes = ReadInt64(item, "sizeBytes");
        var sizeLabel = ReadString(item, "sizeLabel");
        var statusText = ReadString(item, "statusText");
        var readiness = ToolVocabulary.ReadinessFrom(statusRaw, detail);

        return new ToolEntry
        {
            Id = id!,
            DisplayName = ReadString(item, "displayName") ?? string.Empty,
            KindRaw = kindRaw,
            Kind = ToolVocabulary.KindFrom(kindRaw),
            StatusRaw = statusRaw,
            Readiness = readiness,
            StatusText = string.IsNullOrWhiteSpace(statusText) ? ToolVocabulary.StatusTextOf(readiness) : statusText!,
            Version = ReadString(item, "version"),
            Path = ReadString(item, "path"),
            Source = ReadString(item, "source"),
            SizeBytes = sizeBytes,
            SizeLabel = sizeLabel,
            License = ReadString(item, "license"),
            Purpose = ReadString(item, "purpose"),
            InstallCommand = ReadString(item, "installCommand"),
            Detail = detail,
            Probes = ReadStringArray(item, "probes"),
        };
    }

    private static bool TryFindProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static string? ReadString(JsonElement element, string name)
    {
        if (!TryFindProperty(element, name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }

    private static long ReadInt64(JsonElement element, string name)
    {
        if (!TryFindProperty(element, name, out var value))
        {
            return 0;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var number) => number,
            JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => number,
            _ => 0,
        };
    }

    private static int? ReadInt32(JsonElement element, string name)
    {
        if (!TryFindProperty(element, name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => number,
            _ => null,
        };
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement element, string name)
    {
        if (!TryFindProperty(element, name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        var values = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var text = item.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    values.Add(text!);
                }
            }
        }

        return values;
    }
}

/// <summary>原始 kind/status 文本与界面枚举之间的翻译（单独抽出来方便单测）。</summary>
public static class ToolVocabulary
{
    public static ToolKind KindFrom(string? raw)
    {
        var value = Normalize(raw);
        return value switch
        {
            "bundled" or "随包" or "内置" => ToolKind.Bundled,
            "auto-download" or "autodownload" or "download" or "可下载" or "需下载" => ToolKind.AutoDownload,
            "discover-only" or "discoveronly" or "discover" or "仅探测" or "只在系统里查" => ToolKind.DiscoverOnly,
            _ => ToolKind.Unknown,
        };
    }

    public static ToolReadiness ReadinessFrom(string? statusRaw, string? detail = null)
    {
        var value = Normalize(statusRaw);
        switch (value)
        {
            case "ready":
            case "ok":
            case "已就绪":
            case "就绪":
                return ToolReadiness.Ready;
            case "needs-download":
            case "needsdownload":
            case "download":
            case "需下载":
            case "需要下载":
                return ToolReadiness.NeedsDownload;
            case "missing":
            case "not-found":
            case "缺失":
                // 老版本 CLI 不输出 version-mismatch，只在 detail 里说「版本不符」：
                // 这种「文件在、但版本对不上」应当显示成版本不符而不是缺失。
                return HasVersionMismatchHint(detail) ? ToolReadiness.VersionMismatch : ToolReadiness.Missing;
            case "version-mismatch":
            case "versionmismatch":
            case "mismatch":
            case "版本不符":
            case "版本不匹配":
                return ToolReadiness.VersionMismatch;
        }

        // 老版本 CLI 不输出 version-mismatch，只在 detail 里说明「版本不符」。
        if (HasVersionMismatchHint(detail))
        {
            return ToolReadiness.VersionMismatch;
        }

        return ToolReadiness.Unknown;
    }

    private static bool HasVersionMismatchHint(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            return false;
        }

        var text = detail!;
        return text.Contains("版本不符", StringComparison.Ordinal)
            || text.Contains("版本不匹配", StringComparison.Ordinal)
            || (text.Contains("版本", StringComparison.Ordinal) && text.Contains("不匹配", StringComparison.Ordinal));
    }

    public static string StatusTextOf(ToolReadiness readiness) => readiness switch
    {
        ToolReadiness.Ready => "已就绪",
        ToolReadiness.NeedsDownload => "需下载",
        ToolReadiness.Missing => "缺失",
        ToolReadiness.VersionMismatch => "版本不符",
        _ => "未知",
    };

    private static string Normalize(string? raw)
        => string.IsNullOrWhiteSpace(raw) ? string.Empty : raw!.Trim().ToLowerInvariant();
}

/// <summary>把字节数格式化成「624.1 KB」「32.7 MB」这类读屏友好的文字（不引入新依赖）。</summary>
public static class ToolSizeFormatter
{
    private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB" };

    public static string Format(long bytes)
    {
        if (bytes <= 0)
        {
            return "0 B";
        }

        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes} B"
            : value.ToString("0.#", CultureInfo.InvariantCulture) + " " + Units[unit];
    }
}

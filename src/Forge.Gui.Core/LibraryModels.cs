using System.Text;
using System.Text.Json;

namespace GalA11yForge.Gui.Core;

/// <summary>游戏库扫描返回的一条游戏记录（来自 forge scan --json）。</summary>
public sealed record GameLibraryEntry(
    string Name,
    string Slug,
    string GamePath,
    string Source,
    string Engine,
    string EngineDisplay,
    string? EngineVersion,
    int Bitness,
    double Confidence,
    string Status,
    string StatusLabel,
    bool AdapterAvailable,
    string AdapterEvidence,
    string LoaderVerdict,
    string? LoaderReason,
    string? PatchVersion,
    string? DeploymentId,
    int InstalledFileCount,
    bool HasTuning,
    bool HasPlan,
    bool HasAnalysis,
    string? LastAutoStatus,
    string? LastAutoRunId,
    bool CanResume,
    int BlockingTodos,
    string RecommendedAction,
    string Summary,
    IReadOnlyList<string> Evidence)
{
    public string EngineWithVersion
        => string.IsNullOrWhiteSpace(EngineVersion) ? EngineDisplay : $"{EngineDisplay} {EngineVersion}";

    public string BitnessText
        => Bitness is 32 or 64 ? $"{Bitness} 位" : "未知";

    public string HistoryTag
    {
        get
        {
            var parts = new List<string>();
            if (HasTuning)
            {
                parts.Add("有微调");
            }

            if (CanResume)
            {
                parts.Add("可续跑");
            }
            else if (!string.IsNullOrWhiteSpace(LastAutoStatus))
            {
                parts.Add(LastAutoStatus);
            }

            if (BlockingTodos > 0)
            {
                parts.Add($"阻断 {BlockingTodos}");
            }

            return parts.Count == 0 ? "—" : string.Join(" / ", parts);
        }
    }

    public bool IsPatched => string.Equals(Status, "patched", StringComparison.OrdinalIgnoreCase);

    public bool IsPartialOrDirty => string.Equals(Status, "partial_install", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(Status, "dirty_transaction", StringComparison.OrdinalIgnoreCase);

    public bool IsBlocked => string.Equals(Status, "blocked", StringComparison.OrdinalIgnoreCase);

    public bool CanAutoPatch => !IsBlocked
                                && (AdapterAvailable || CanResume || IsPatched);

    public bool CanRollback => IsPatched || IsPartialOrDirty;

    /// <summary>供详情面板与读屏朗读的完整中文摘要。</summary>
    public string Describe()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"游戏：{Name}（{StatusLabel}）");
        sb.AppendLine($"引擎：{EngineWithVersion} · {BitnessText} · 识别置信度 {Confidence:P0}");
        sb.AppendLine($"目录：{GamePath}");
        sb.AppendLine($"说明：{Summary}");
        if (!string.IsNullOrWhiteSpace(PatchVersion) || InstalledFileCount > 0)
        {
            sb.AppendLine($"已安装补丁：版本 {PatchVersion ?? "未知"} · 文件数 {InstalledFileCount} · 事务 {DeploymentId ?? "未知"}");
        }

        if (!string.IsNullOrWhiteSpace(LoaderReason))
        {
            sb.AppendLine($"加载器预检：{LoaderVerdict} — {LoaderReason}");
        }

        if (!string.IsNullOrWhiteSpace(LastAutoStatus))
        {
            sb.AppendLine($"上次一键流水线：{LastAutoStatus}" + (BlockingTodos > 0 ? $"（阻断待办 {BlockingTodos} 条）" : string.Empty));
        }

        if (HasTuning || HasPlan || HasAnalysis)
        {
            var flags = new List<string>();
            if (HasAnalysis)
            {
                flags.Add("已分析");
            }

            if (HasPlan)
            {
                flags.Add("已有方案");
            }

            if (HasTuning)
            {
                flags.Add("已配置自定义微调");
            }

            sb.AppendLine("工作区状态：" + string.Join(" / ", flags));
        }

        if (Evidence.Count > 0)
        {
            sb.AppendLine("关键证据：" + string.Join("；", Evidence.Take(4)));
        }

        return sb.ToString().TrimEnd();
    }
}

public sealed record GameLibrarySnapshot(
    string Workspace,
    IReadOnlyList<string> RootsScanned,
    IReadOnlyList<GameLibraryEntry> Games,
    string SummaryText);

public sealed record GameLibraryParseResult(bool Succeeded, GameLibrarySnapshot? Snapshot, string? Error)
{
    public static GameLibraryParseResult Success(GameLibrarySnapshot snapshot) => new(true, snapshot, null);

    public static GameLibraryParseResult Failure(string error) => new(false, null, error);
}

/// <summary>游戏库状态筛选器。</summary>
public enum LibraryStatusFilter
{
    All = 0,
    ReadyForAuto = 1,
    Patched = 2,
    Attention = 3,
    PatchedExternal = 4,
    ManualOrBlocked = 5,
}

public static class GameLibraryFilter
{
    public static IReadOnlyList<GameLibraryEntry> Apply(
        IReadOnlyList<GameLibraryEntry> games,
        LibraryStatusFilter statusFilter,
        string? keyword)
    {
        if (games.Count == 0)
        {
            return Array.Empty<GameLibraryEntry>();
        }

        var query = string.IsNullOrWhiteSpace(keyword) ? null : keyword.Trim();
        var filtered = new List<GameLibraryEntry>(games.Count);
        foreach (var g in games)
        {
            if (!MatchesStatus(g, statusFilter))
            {
                continue;
            }

            if (query is not null
                && !g.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !g.EngineDisplay.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !g.Engine.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !g.StatusLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !g.GamePath.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            filtered.Add(g);
        }

        return filtered;
    }

    private static bool MatchesStatus(GameLibraryEntry g, LibraryStatusFilter filter) => filter switch
    {
        LibraryStatusFilter.All => true,
        LibraryStatusFilter.ReadyForAuto => string.Equals(g.Status, "ready_for_auto", StringComparison.OrdinalIgnoreCase),
        LibraryStatusFilter.Patched => string.Equals(g.Status, "patched", StringComparison.OrdinalIgnoreCase),
        LibraryStatusFilter.Attention => string.Equals(g.Status, "needs_dependency", StringComparison.OrdinalIgnoreCase)
                                         || string.Equals(g.Status, "partial_install", StringComparison.OrdinalIgnoreCase)
                                         || string.Equals(g.Status, "dirty_transaction", StringComparison.OrdinalIgnoreCase),
        LibraryStatusFilter.PatchedExternal => string.Equals(g.Status, "patched_external", StringComparison.OrdinalIgnoreCase),
        LibraryStatusFilter.ManualOrBlocked => string.Equals(g.Status, "manual_analysis", StringComparison.OrdinalIgnoreCase)
                                               || string.Equals(g.Status, "blocked", StringComparison.OrdinalIgnoreCase),
        _ => true,
    };
}

/// <summary>解析 forge scan --json 输出。</summary>
public static class GameLibraryParser
{
    public static GameLibraryParseResult Parse(string? stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return GameLibraryParseResult.Failure("扫描输出为空。");
        }

        try
        {
            using var doc = JsonDocument.Parse(stdout.Trim());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return GameLibraryParseResult.Failure("扫描返回不是 JSON 对象。");
            }

            if (root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.False)
            {
                var errMsg = ReadString(root, "message") ?? "扫描失败。";
                return GameLibraryParseResult.Failure(errMsg);
            }

            var summary = ReadString(root, "message") ?? string.Empty;
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                return GameLibraryParseResult.Failure("扫描结果缺少 data 字段。");
            }

            var workspace = ReadString(data, "workspace") ?? string.Empty;
            var roots = ReadStringList(data, "rootsScanned");
            var games = new List<GameLibraryEntry>();

            if (data.TryGetProperty("games", out var gamesEl) && gamesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in gamesEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    games.Add(new GameLibraryEntry(
                        Name: ReadString(item, "name") ?? string.Empty,
                        Slug: ReadString(item, "slug") ?? string.Empty,
                        GamePath: ReadString(item, "gamePath") ?? string.Empty,
                        Source: ReadString(item, "source") ?? string.Empty,
                        Engine: ReadString(item, "engine") ?? "unknown",
                        EngineDisplay: ReadString(item, "engineDisplay") ?? "未知引擎",
                        EngineVersion: ReadString(item, "engineVersion"),
                        Bitness: ReadInt(item, "bitness"),
                        Confidence: ReadDouble(item, "confidence"),
                        Status: ReadString(item, "status") ?? "manual_analysis",
                        StatusLabel: ReadString(item, "statusLabel") ?? "需人工分析",
                        AdapterAvailable: ReadBool(item, "adapterAvailable"),
                        AdapterEvidence: ReadString(item, "adapterEvidence") ?? "none",
                        LoaderVerdict: ReadString(item, "loaderVerdict") ?? "not_applicable",
                        LoaderReason: ReadString(item, "loaderReason"),
                        PatchVersion: ReadString(item, "patchVersion"),
                        DeploymentId: ReadString(item, "deploymentId"),
                        InstalledFileCount: ReadInt(item, "installedFileCount"),
                        HasTuning: ReadBool(item, "hasTuning"),
                        HasPlan: ReadBool(item, "hasPlan"),
                        HasAnalysis: ReadBool(item, "hasAnalysis"),
                        LastAutoStatus: ReadString(item, "lastAutoStatus"),
                        LastAutoRunId: ReadString(item, "lastAutoRunId"),
                        CanResume: ReadBool(item, "canResume"),
                        BlockingTodos: ReadInt(item, "blockingTodos"),
                        RecommendedAction: ReadString(item, "recommendedAction") ?? "manual",
                        Summary: ReadString(item, "summary") ?? string.Empty,
                        Evidence: ReadStringList(item, "evidence")));
                }
            }

            if (string.IsNullOrWhiteSpace(summary))
            {
                summary = $"共扫描到 {games.Count} 个游戏。";
            }

            return GameLibraryParseResult.Success(new GameLibrarySnapshot(workspace, roots, games, summary));
        }
        catch (JsonException ex)
        {
            return GameLibraryParseResult.Failure("无法解析扫描 JSON：" + ex.Message);
        }
    }

    private static string? ReadString(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static bool ReadBool(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.True;

    private static int ReadInt(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v) ? v : 0;

    private static double ReadDouble(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var v) ? v : 0.0;

    private static List<string> ReadStringList(JsonElement obj, string name)
    {
        var list = new List<string>();
        if (obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in el.EnumerateArray())
            {
                if (child.ValueKind == JsonValueKind.String && child.GetString() is { } s)
                {
                    list.Add(s);
                }
            }
        }

        return list;
    }
}

/// <summary>拼装 scan / tuning CLI 参数，确保命令文本可读、路径转义正确。</summary>
public static class LibraryCommandPlanner
{
    public static ToolCommand Scan(string? workspace, IReadOnlyList<string>? extraRoots = null, string? singleGame = null, bool noSteam = false)
    {
        var args = new List<string> { "scan", "--json" };
        if (!string.IsNullOrWhiteSpace(workspace))
        {
            args.Add("--workspace");
            args.Add(workspace.Trim());
        }

        if (extraRoots is not null)
        {
            foreach (var root in extraRoots)
            {
                if (!string.IsNullOrWhiteSpace(root))
                {
                    args.Add("--root");
                    args.Add(root.Trim());
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(singleGame))
        {
            args.Add("--game");
            args.Add(singleGame.Trim());
        }

        if (noSteam)
        {
            args.Add("--no-steam");
        }

        return new ToolCommand { CommandLine = ToolCommandPlanner.ForgeFileName, Arguments = args };
    }

    public static ToolCommand TuningShow(string gamePath, string? workspace)
    {
        var args = new List<string> { "tuning", "show", "--game", gamePath.Trim(), "--json" };
        if (!string.IsNullOrWhiteSpace(workspace))
        {
            args.Add("--workspace");
            args.Add(workspace.Trim());
        }

        return new ToolCommand { CommandLine = ToolCommandPlanner.ForgeFileName, Arguments = args };
    }

    public static ToolCommand TuningApply(string gamePath, string? workspace, string jsonFilePath)
    {
        var args = new List<string> { "tuning", "apply", "--game", gamePath.Trim(), "--from", jsonFilePath.Trim(), "--json" };
        if (!string.IsNullOrWhiteSpace(workspace))
        {
            args.Add("--workspace");
            args.Add(workspace.Trim());
        }

        return new ToolCommand { CommandLine = ToolCommandPlanner.ForgeFileName, Arguments = args };
    }

    public static ToolCommand TuningReset(string gamePath, string? workspace)
    {
        var args = new List<string> { "tuning", "reset", "--game", gamePath.Trim(), "--json" };
        if (!string.IsNullOrWhiteSpace(workspace))
        {
            args.Add("--workspace");
            args.Add(workspace.Trim());
        }

        return new ToolCommand { CommandLine = ToolCommandPlanner.ForgeFileName, Arguments = args };
    }
}

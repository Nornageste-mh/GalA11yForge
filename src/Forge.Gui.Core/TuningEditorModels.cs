using System.Text.Json;
using System.Text.Json.Nodes;

namespace GalA11yForge.Gui.Core;

public sealed record TuningPatchPointItem(
    string Id,
    string Kind,
    string Target,
    string Description,
    double Confidence,
    string? CandidateId,
    bool Enabled,
    bool IsMain)
{
    public string DisplayText
        => $"{(IsMain ? "[主] " : string.Empty)}{Id} · {Target}（{Confidence:P0}）";
}

public sealed record TuningCandidateItem(
    string Id,
    string Kind,
    string Source,
    double Score,
    IReadOnlyList<string> Evidence)
{
    public string DisplayText => $"[{Score:F0}] {Id} ({Kind}) {Source}";
}

public sealed record TuningCustomHookItem(
    string Target,
    string Signature,
    string? Note);

public sealed record TuningSnapshot(
    string Slug,
    string GamePath,
    string TuningPath,
    bool Exists,
    bool HasPlan,
    bool HasAnalysis,
    string? MainPointId,
    string? MainTarget,
    int? MaxHooks,
    bool AllowMissingHook,
    IReadOnlyList<string> DropPoints,
    IReadOnlyList<TuningCustomHookItem> CustomHooks,
    IReadOnlyList<string> ExtraReferences,
    IReadOnlyList<TuningPatchPointItem> PatchPoints,
    IReadOnlyList<TuningCandidateItem> Candidates,
    string Message);

public sealed record TuningParseResult(bool Succeeded, TuningSnapshot? Snapshot, string? Error)
{
    public static TuningParseResult Success(TuningSnapshot snapshot) => new(true, snapshot, null);

    public static TuningParseResult Failure(string error) => new(false, null, error);
}

/// <summary>解析 forge tuning show --json 并把编辑器状态序列化为标准 tuning.json（schemaVersion=1）。</summary>
public static class TuningEditorCodec
{
    public static TuningParseResult ParseShowOutput(string? stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return TuningParseResult.Failure("tuning show 输出为空。");
        }

        try
        {
            using var doc = JsonDocument.Parse(stdout.Trim());
            var root = doc.RootElement;
            if (root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.False)
            {
                return TuningParseResult.Failure(ReadString(root, "message") ?? "读取微调配置失败。");
            }

            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                return TuningParseResult.Failure("tuning show 响应缺少 data 字段。");
            }

            var message = ReadString(root, "message") ?? string.Empty;
            var slug = ReadString(data, "slug") ?? string.Empty;
            var game = ReadString(data, "game") ?? string.Empty;
            var tuningPath = ReadString(data, "tuningPath") ?? string.Empty;
            var exists = ReadBool(data, "exists");
            var hasPlan = ReadBool(data, "hasPlan");
            var hasAnalysis = ReadBool(data, "hasAnalysis");

            string? mainPointId = null;
            string? mainTarget = null;
            int? maxHooks = null;
            var allowMissingHook = false;
            var dropPoints = new List<string>();
            var customHooks = new List<TuningCustomHookItem>();
            var extraReferences = new List<string>();

            if (data.TryGetProperty("tuning", out var tuningEl) && tuningEl.ValueKind == JsonValueKind.Object)
            {
                if (tuningEl.TryGetProperty("mainHook", out var mainEl) && mainEl.ValueKind == JsonValueKind.Object)
                {
                    mainPointId = ReadString(mainEl, "pointId");
                    mainTarget = ReadString(mainEl, "target");
                }

                if (tuningEl.TryGetProperty("maxHooks", out var maxEl) && maxEl.ValueKind == JsonValueKind.Number && maxEl.TryGetInt32(out var mh))
                {
                    maxHooks = mh;
                }

                allowMissingHook = ReadBool(tuningEl, "allowMissingHook");
                dropPoints.AddRange(ReadStringList(tuningEl, "dropPoints"));
                extraReferences.AddRange(ReadStringList(tuningEl, "extraReferences"));

                if (tuningEl.TryGetProperty("addHooks", out var addEl) && addEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var h in addEl.EnumerateArray())
                    {
                        if (h.ValueKind != JsonValueKind.Object)
                        {
                            continue;
                        }

                        var target = ReadString(h, "target") ?? string.Empty;
                        var sig = ReadString(h, "signature") ?? string.Empty;
                        var note = ReadString(h, "note");
                        if (target.Length > 0)
                        {
                            customHooks.Add(new TuningCustomHookItem(target, sig, note));
                        }
                    }
                }
            }

            var patchPoints = new List<TuningPatchPointItem>();
            if (data.TryGetProperty("patchPoints", out var ptsEl) && ptsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in ptsEl.EnumerateArray())
                {
                    if (p.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    patchPoints.Add(new TuningPatchPointItem(
                        Id: ReadString(p, "id") ?? string.Empty,
                        Kind: ReadString(p, "kind") ?? string.Empty,
                        Target: ReadString(p, "target") ?? string.Empty,
                        Description: ReadString(p, "description") ?? string.Empty,
                        Confidence: ReadDouble(p, "confidence"),
                        CandidateId: ReadString(p, "candidateId"),
                        Enabled: ReadBool(p, "enabled"),
                        IsMain: ReadBool(p, "isMain")));
                }
            }

            var candidates = new List<TuningCandidateItem>();
            if (data.TryGetProperty("candidates", out var candEl) && candEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in candEl.EnumerateArray())
                {
                    if (c.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    candidates.Add(new TuningCandidateItem(
                        Id: ReadString(c, "id") ?? string.Empty,
                        Kind: ReadString(c, "kind") ?? string.Empty,
                        Source: ReadString(c, "source") ?? string.Empty,
                        Score: ReadDouble(c, "score"),
                        Evidence: ReadStringList(c, "evidence")));
                }
            }

            return TuningParseResult.Success(new TuningSnapshot(
                slug,
                game,
                tuningPath,
                exists,
                hasPlan,
                hasAnalysis,
                mainPointId,
                mainTarget,
                maxHooks,
                allowMissingHook,
                dropPoints,
                customHooks,
                extraReferences,
                patchPoints,
                candidates,
                message));
        }
        catch (JsonException ex)
        {
            return TuningParseResult.Failure("无法解析 tuning JSON：" + ex.Message);
        }
    }

    /// <summary>从编辑器结果构造合法的 tuning.json 文本（schemaVersion=1）。</summary>
    public static string BuildTuningJson(
        string? mainPointId,
        IReadOnlyList<string> dropPoints,
        IReadOnlyList<TuningCustomHookItem> addHooks,
        int? maxHooks,
        bool allowMissingHook,
        IReadOnlyList<string>? extraReferences = null)
    {
        var root = new JsonObject
        {
            ["schemaVersion"] = 1,
        };

        if (!string.IsNullOrWhiteSpace(mainPointId))
        {
            root["mainHook"] = new JsonObject { ["pointId"] = mainPointId.Trim() };
        }

        if (dropPoints.Count > 0)
        {
            var arr = new JsonArray();
            foreach (var id in dropPoints.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                arr.Add(id.Trim());
            }

            if (arr.Count > 0)
            {
                root["dropPoints"] = arr;
            }
        }

        if (addHooks.Count > 0)
        {
            var arr = new JsonArray();
            foreach (var h in addHooks)
            {
                if (string.IsNullOrWhiteSpace(h.Target))
                {
                    continue;
                }

                var obj = new JsonObject
                {
                    ["target"] = h.Target.Trim(),
                    ["signature"] = string.IsNullOrWhiteSpace(h.Signature) ? string.Empty : h.Signature.Trim(),
                };
                if (!string.IsNullOrWhiteSpace(h.Note))
                {
                    obj["note"] = h.Note.Trim();
                }

                arr.Add(obj);
            }

            if (arr.Count > 0)
            {
                root["addHooks"] = arr;
            }
        }

        if (maxHooks is int mh)
        {
            root["maxHooks"] = Math.Clamp(mh, 1, 32);
        }

        if (allowMissingHook)
        {
            root["allowMissingHook"] = true;
        }

        if (extraReferences is not null && extraReferences.Count > 0)
        {
            var arr = new JsonArray();
            foreach (var r in extraReferences.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                arr.Add(r.Trim());
            }

            if (arr.Count > 0)
            {
                root["extraReferences"] = arr;
            }
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            root.WriteTo(writer);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string? ReadString(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static bool ReadBool(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.True;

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

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Core.Generation;

/// <summary>
/// plan 指纹：对“影响生成结果”的字段做规范化 JSON 后取 SHA256（小写 hex）。
/// 同一 plan 在任何进程/机器上得到同一指纹；只改生成工程里的代码不会改变它，
/// 改 tuning/profile 导致 plan 内容变化时指纹变化（--reuse 据此报 E_GENERATE_STALE）。
/// 规范化规则：补丁点/生成物/风险按 Id 或路径排序，浮点置信度保留 4 位小数，
/// 不包含游戏路径、顶层置信度等不影响生成产物的字段。
/// </summary>
public static class PlanFingerprint
{
    private static readonly JsonSerializerOptions CanonicalJson = CreateCanonicalOptions();

    public static string Compute(PatchPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var patchPoints = (plan.PatchPoints ?? new List<PatchPoint>())
            .Where(p => p is not null)
            .Select(p => new CanonicalPatchPoint
            {
                Id = p.Id ?? string.Empty,
                Kind = p.Kind,
                Target = p.Target ?? string.Empty,
                CandidateId = p.CandidateId,
                Confidence = RoundConfidence(p.Confidence),
                Description = p.Description ?? string.Empty,
                IsPrimary = p.IsPrimary,
            })
            .OrderBy(p => p.Id, StringComparer.Ordinal)
            .ThenBy(p => p.Target, StringComparer.Ordinal)
            .ToList();

        var artifacts = (plan.Artifacts ?? new List<GeneratedArtifact>())
            .Where(a => a is not null)
            .Select(a => new CanonicalArtifact
            {
                RelativePath = a.RelativePath ?? string.Empty,
                Description = a.Description,
            })
            .OrderBy(a => a.RelativePath, StringComparer.Ordinal)
            .ThenBy(a => a.Description ?? string.Empty, StringComparer.Ordinal)
            .ToList();

        var todos = (plan.ManualTodo ?? new List<ManualTodoItem>())
            .Where(t => t is not null)
            .ToList();

        var canonical = new CanonicalPlan
        {
            SchemaVersion = plan.SchemaVersion,
            GameSlug = plan.GameSlug,
            Route = plan.Route,
            Target = new CanonicalTarget
            {
                Engine = plan.Target?.Engine ?? "unknown",
                EngineVersion = plan.Target?.EngineVersion,
                Bitness = plan.Target?.Bitness ?? 0,
            },
            PatchPoints = patchPoints,
            Artifacts = artifacts,
            ManualTodo = new CanonicalManualTodo
            {
                Count = todos.Count,
                Blocking = todos.Count(t => t.Blocking),
                Items = todos
                    .OrderBy(t => t.Id, StringComparer.Ordinal)
                    .Select(t => new CanonicalManualTodoItem
                    {
                        Id = t.Id ?? string.Empty,
                        Title = t.Title ?? string.Empty,
                        Note = t.Detail,
                        Blocking = t.Blocking,
                    })
                    .ToList(),
            },
            Risks = (plan.Risks ?? new List<RiskItem>())
                .Where(r => r is not null)
                .OrderBy(r => r.Id, StringComparer.Ordinal)
                .Select(r => new CanonicalRisk
                {
                    Id = r.Id ?? string.Empty,
                    Severity = r.Severity,
                })
                .ToList(),
        };

        var json = JsonSerializer.Serialize(canonical, CanonicalJson);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    private static double RoundConfidence(double value)
        => double.IsFinite(value) ? Math.Round(value, 4, MidpointRounding.AwayFromZero) : 0d;

    private static JsonSerializerOptions CreateCanonicalOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
        return options;
    }

    private sealed class CanonicalPlan
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; set; }

        [JsonPropertyName("gameSlug")]
        public string? GameSlug { get; set; }

        [JsonPropertyName("route")]
        public PlanRoute Route { get; set; }

        [JsonPropertyName("target")]
        public CanonicalTarget Target { get; set; } = new();

        [JsonPropertyName("patchPoints")]
        public List<CanonicalPatchPoint> PatchPoints { get; set; } = new();

        [JsonPropertyName("artifacts")]
        public List<CanonicalArtifact> Artifacts { get; set; } = new();

        [JsonPropertyName("manualTodo")]
        public CanonicalManualTodo ManualTodo { get; set; } = new();

        [JsonPropertyName("risks")]
        public List<CanonicalRisk> Risks { get; set; } = new();
    }

    private sealed class CanonicalTarget
    {
        [JsonPropertyName("engine")]
        public string Engine { get; set; } = "unknown";

        [JsonPropertyName("engineVersion")]
        public string? EngineVersion { get; set; }

        [JsonPropertyName("bitness")]
        public int Bitness { get; set; }
    }

    private sealed class CanonicalPatchPoint
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("kind")]
        public PatchPointKind Kind { get; set; }

        [JsonPropertyName("target")]
        public string Target { get; set; } = string.Empty;

        [JsonPropertyName("candidateId")]
        public string? CandidateId { get; set; }

        [JsonPropertyName("confidence")]
        public double Confidence { get; set; }

        [JsonPropertyName("description")]
        public string Description { get; set; } = string.Empty;

        [JsonPropertyName("isPrimary")]
        public bool IsPrimary { get; set; }
    }

    private sealed class CanonicalArtifact
    {
        [JsonPropertyName("relativePath")]
        public string RelativePath { get; set; } = string.Empty;

        [JsonPropertyName("description")]
        public string? Description { get; set; }
    }

    private sealed class CanonicalManualTodo
    {
        [JsonPropertyName("count")]
        public int Count { get; set; }

        [JsonPropertyName("blocking")]
        public int Blocking { get; set; }

        [JsonPropertyName("items")]
        public List<CanonicalManualTodoItem> Items { get; set; } = new();
    }

    private sealed class CanonicalManualTodoItem
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("title")]
        public string Title { get; set; } = string.Empty;

        [JsonPropertyName("note")]
        public string? Note { get; set; }

        [JsonPropertyName("blocking")]
        public bool Blocking { get; set; }
    }

    private sealed class CanonicalRisk
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("severity")]
        public RiskSeverity Severity { get; set; }
    }
}

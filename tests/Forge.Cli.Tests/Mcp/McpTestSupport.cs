using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using GalA11yForge.Cli.Mcp;

namespace GalA11yForge.Cli.Tests.Mcp;

/// <summary>MCP 测试共用的临时工作区、合成工作区文件与端口工具。</summary>
internal static class McpTestSupport
{
    public const string DefaultSlug = "demo-game";

    private static readonly JsonSerializerOptions Indented = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
    };

    public static string NewRoot(string label) =>
        Path.Combine(Path.GetTempPath(), "forge-mcp-tests", $"{label}-{Guid.NewGuid():N}");

    public static void Cleanup(string root)
    {
        try
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响测试结论。
        }
    }

    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    public static McpServerOptions Options(string workspace, string? game = null, string? token = null) => new()
    {
        Port = FreePort(),
        WorkspacePath = workspace,
        GamePath = game,
        Token = token,
    };

    public static JsonObject Args(string workspace, string? slug = DefaultSlug, string? game = null)
    {
        var arguments = new JsonObject { ["workspace"] = workspace };
        if (slug is not null)
        {
            arguments["slug"] = slug;
        }

        if (game is not null)
        {
            arguments["game"] = game;
        }

        return arguments;
    }

    public static string SlugDirectory(string workspace, string slug) => Path.Combine(workspace, "games", slug);

    /// <summary>写一套合成的 analysis.json / a11y-brief.{md,json} / plan.json（置信度 0.92、0.81、0.70）。</summary>
    public static void SeedWorkspace(string workspace, string slug = DefaultSlug, string? game = null)
    {
        var analyzeDir = Path.Combine(SlugDirectory(workspace, slug), "01-analyze");
        var planDir = Path.Combine(SlugDirectory(workspace, slug), "02-decide");
        Directory.CreateDirectory(analyzeDir);
        Directory.CreateDirectory(planDir);

        var analysis = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["gamePath"] = game,
            ["detection"] = new JsonObject
            {
                ["engine"] = "unity-mono",
                ["version"] = "2021.3.14",
                ["bitness"] = "x64",
                ["confidence"] = 0.9,
            },
            ["candidates"] = new JsonArray
            {
                Candidate("cand-001", "Dialogue", "Game.Main:Show", 92, "high", "0.92", 7),
                Candidate("cand-002", "Dialogue", "Game.Sub:Show", 81, "high", "0.81", 3),
                Candidate("cand-003", "Choice", "Game.Choice:Show", 70, "medium", "0.70", 1),
            },
            ["risks"] = new JsonArray(),
            ["unverified"] = new JsonArray(),
        };
        WriteJson(Path.Combine(analyzeDir, "analysis.json"), analysis);

        var brief = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["generatedFrom"] = "01-analyze/analysis.json",
            ["engine"] = new JsonObject
            {
                ["family"] = "unity-mono",
                ["version"] = "2021.3.14",
                ["bitness"] = "x64",
                ["confidence"] = 0.9,
            },
            ["summary"] = new JsonObject
            {
                ["textCandidates"] = 3,
                ["high"] = 2,
                ["medium"] = 1,
                ["low"] = 0,
            },
            ["textCandidates"] = new JsonArray
            {
                BriefCandidate("cand-001", "dialogue", "Game.Main:Show", 92, "0.92", "high", 7),
                BriefCandidate("cand-002", "dialogue", "Game.Sub:Show", 81, "0.81", "high", 3),
                BriefCandidate("cand-003", "choice", "Game.Choice:Show", 70, "0.70", "medium", 1),
            },
            ["controlSurface"] = new JsonObject(),
            ["nextSteps"] = new JsonArray(),
        };
        WriteJson(Path.Combine(analyzeDir, "a11y-brief.json"), brief);
        File.WriteAllText(
            Path.Combine(analyzeDir, "a11y-brief.md"),
            "# GalA11yForge 分析简报\n\nA11Y-BRIEF-TEST 正文候选 3 个。\n",
            new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var plan = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["gameSlug"] = slug,
            ["route"] = "Automatic",
            ["target"] = new JsonObject
            {
                ["engine"] = "unity-mono",
                ["engineVersion"] = "2021.3.14",
                ["bitness"] = "x64",
            },
            ["confidence"] = 0.92,
            ["patchPoints"] = new JsonArray
            {
                PatchPoint("hook-001", "Game.Main:Show", "cand-001", 0.92, "正文主出口", true),
                PatchPoint("hook-002", "Game.Sub:Show", "cand-002", 0.81, "第二候选出口", false),
                PatchPoint("hook-003", "Game.Choice:Show", "cand-003", 0.70, "选择分支出口", false),
            },
            ["artifacts"] = new JsonArray(),
            ["risks"] = new JsonArray(),
            ["manualTodo"] = new JsonArray(),
        };
        WriteJson(Path.Combine(planDir, "plan.json"), plan);
    }

    public static void WriteJson(string path, JsonNode node)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, node.ToJsonString(Indented), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static JsonObject Candidate(string id, string kind, string source, double score, string tier, string confidence, int callers) => new()
    {
        ["id"] = id,
        ["kind"] = kind,
        ["source"] = source,
        ["score"] = score,
        ["evidence"] = new JsonArray
        {
            $"签名：System.Void {source}(System.String)",
            $"程序集内调用者 {callers} 个",
            $"tier={tier}; confidence={confidence}",
        },
    };

    private static JsonObject BriefCandidate(string id, string kind, string source, double score, string confidence, string tier, int callers) => new()
    {
        ["id"] = id,
        ["kind"] = kind,
        ["source"] = source,
        ["score"] = score,
        ["confidence"] = confidence,
        ["tier"] = tier,
        ["callers"] = callers,
        ["signature"] = $"System.Void {source}(System.String)",
        ["note"] = "合成测试候选",
    };

    private static JsonObject PatchPoint(string id, string target, string candidateId, double confidence, string description, bool isPrimary) => new()
    {
        ["id"] = id,
        ["kind"] = "Hook",
        ["target"] = target,
        ["candidateId"] = candidateId,
        ["confidence"] = confidence,
        ["description"] = $"{description}。完整签名（Cecil）：System.Void {target}(System.String)",
        ["isPrimary"] = isPrimary,
    };
}

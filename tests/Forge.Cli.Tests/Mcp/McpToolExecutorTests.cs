using System.Text.Json.Nodes;
using GalA11yForge.Cli.Mcp;

namespace GalA11yForge.Cli.Tests.Mcp;

/// <summary>工具执行器：tuning 写盘/备份/diff、候选排序过滤、brief、run 链式与错误路径。</summary>
public sealed class McpToolExecutorTests : IDisposable
{
    private readonly string _root = McpTestSupport.NewRoot("executor");
    private readonly McpServerOptions _options;
    private readonly McpToolExecutor _executor;

    public McpToolExecutorTests()
    {
        McpTestSupport.SeedWorkspace(_root);
        _options = McpTestSupport.Options(_root);
        _executor = new McpToolExecutor(_options);
    }

    public void Dispose() => McpTestSupport.Cleanup(_root);

    private string TuningPath => Path.Combine(McpTestSupport.SlugDirectory(_root, McpTestSupport.DefaultSlug), "tuning.json");

    private Task<McpToolResult> InvokeAsync(string tool, JsonObject arguments) =>
        _executor.InvokeAsync(tool, arguments, CancellationToken.None);

    private static JsonObject AsObject(JsonNode? node) => node!.AsObject();

    private static JsonArray AsArray(JsonNode? node) => node!.AsArray();

    [Fact]
    public async Task Override_WritesTuningFile_AndCreatesBackupOnSecondWrite()
    {
        var first = await InvokeAsync("forge_override", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
            ["mainHook"] = "hook-002",
        });

        Assert.False(first.IsError);
        Assert.True((bool)first.Payload["changed"]!);
        Assert.True((bool)first.Payload["applied"]!);
        Assert.True((bool)first.Payload["created"]!);
        Assert.Equal("hook-002", (string?)first.Payload["after"]!["mainHook"]!["pointId"]);
        Assert.True(File.Exists(TuningPath));

        var written = JsonNode.Parse(File.ReadAllText(TuningPath))!.AsObject();
        Assert.Equal("hook-002", (string?)written["mainHook"]!["pointId"]);
        Assert.Equal(1, (int?)written["schemaVersion"]);

        var second = await InvokeAsync("forge_override", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
            ["mainHook"] = new JsonObject { ["pointId"] = "hook-003" },
        });

        Assert.False(second.IsError);
        Assert.False((bool)second.Payload["created"]!);
        var backup = (string?)second.Payload["backup"];
        Assert.False(string.IsNullOrWhiteSpace(backup));
        Assert.True(File.Exists(backup));
        Assert.Contains("hook-003", (string?)second.Payload["after"]!["mainHook"]!["pointId"]);

        var backups = Directory.GetFiles(Path.GetDirectoryName(TuningPath)!, "tuning.json.bak-*");
        Assert.Single(backups);
    }

    [Fact]
    public async Task Override_DryRun_ComputesDiffWithoutWriting()
    {
        var result = await InvokeAsync("forge_override", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
            ["dryRun"] = true,
            ["mainHook"] = "hook-002",
        });

        Assert.False(result.IsError);
        Assert.True((bool)result.Payload["changed"]!);
        Assert.False((bool)result.Payload["applied"]!);
        Assert.False(File.Exists(TuningPath));
        var diff = AsObject(result.Payload["diff"]);
        Assert.True((bool)diff["changed"]!);
        Assert.Equal("hook-002", (string?)diff["mainHook"]!["after"]!["pointId"]);
    }

    [Fact]
    public async Task Override_RejectsCorruptExistingFile()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(TuningPath)!);
        File.WriteAllText(TuningPath, "{ 这不是 JSON");

        var result = await InvokeAsync("forge_override", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
            ["mainHook"] = "hook-002",
        });

        Assert.True(result.IsError);
        Assert.Equal("E_PROFILE_INVALID", (string?)result.Payload["code"]);
        Assert.Equal("{ 这不是 JSON", File.ReadAllText(TuningPath));
    }

    [Fact]
    public async Task Override_RejectsInvalidMode()
    {
        var result = await InvokeAsync("forge_override", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
            ["mode"] = "bad-mode",
            ["mainHook"] = "hook-002",
        });

        Assert.True(result.IsError);
        Assert.Equal("E_ARG_INVALID", (string?)result.Payload["code"]);
        Assert.Contains("merge", (string?)result.Payload["message"]);
    }

    [Fact]
    public async Task Override_RejectsUnknownArgument()
    {
        var result = await InvokeAsync("forge_override", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
            ["nope"] = 1,
        });

        Assert.True(result.IsError);
        Assert.Equal("E_ARG_INVALID", (string?)result.Payload["code"]);
        Assert.Contains("nope", (string?)result.Payload["message"]);
    }

    [Fact]
    public async Task Override_RejectsRelativeWorkspaceAndParentTraversal()
    {
        var relative = await InvokeAsync("forge_override", new JsonObject
        {
            ["workspace"] = "relative-workspace",
            ["slug"] = McpTestSupport.DefaultSlug,
            ["mainHook"] = "hook-002",
        });
        Assert.True(relative.IsError);
        Assert.Equal("E_ARG_INVALID", (string?)relative.Payload["code"]);

        var traversal = await InvokeAsync("forge_override", new JsonObject
        {
            ["workspace"] = Path.Combine(_root, "..", "escape-workspace"),
            ["slug"] = McpTestSupport.DefaultSlug,
            ["mainHook"] = "hook-002",
        });
        Assert.True(traversal.IsError);
        Assert.Equal("E_ARG_INVALID", (string?)traversal.Payload["code"]);
        Assert.False(File.Exists(TuningPath));
    }

    [Fact]
    public async Task Override_StrictMode_RejectsUnknownPointIdWithoutWriting()
    {
        var result = await InvokeAsync("forge_override", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
            ["strict"] = true,
            ["mainHook"] = "hook-999",
        });

        Assert.True(result.IsError);
        Assert.Equal("E_PROFILE_INVALID", (string?)result.Payload["code"]);
        Assert.Contains("W_MAINHOOK_UNKNOWN", (string?)result.Payload["suggestion"]);
        Assert.False(File.Exists(TuningPath));
    }

    [Fact]
    public async Task Override_MergesAddHooksAndDropPoints()
    {
        var result = await InvokeAsync("forge_override", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
            ["addHooks"] = new JsonArray
            {
                new JsonObject
                {
                    ["target"] = "Game.Extra:Show",
                    ["signature"] = "System.Void Game.Extra:Show(System.String)",
                    ["description"] = "手工补的钩子",
                },
            },
            ["dropPoints"] = new JsonArray { "hook-003" },
            ["disabledPoints"] = new JsonArray { "hook-002" },
        });

        Assert.False(result.IsError);
        var after = AsObject(result.Payload["after"]);
        var hooks = AsArray(after["addHooks"]);
        Assert.Single(hooks);
        Assert.Equal("Game.Extra:Show", (string?)hooks[0]!["target"]);
        var drops = AsArray(after["dropPoints"]).Select(node => (string)node!).ToList();
        Assert.Contains("hook-003", drops);
        Assert.Contains("hook-002", drops);
        var warnings = AsObject(result.Payload["warnings"]);
        Assert.True((int)warnings["count"]! > 0);
        Assert.Contains(
            AsArray(warnings["items"]).Select(item => (string?)item!["code"]),
            code => code == "W_DISABLED_POINTS_MERGED");
    }

    [Fact]
    public async Task Override_ReplaceMode_ReplacesAddHooksAndExtraOverridesFields()
    {
        await InvokeAsync("forge_override", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
            ["addHooks"] = new JsonArray
            {
                new JsonObject
                {
                    ["target"] = "Game.First:Show",
                    ["signature"] = "System.Void Game.First:Show(System.String)",
                },
            },
        });

        var result = await InvokeAsync("forge_override", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
            ["mode"] = "replace",
            ["addHooks"] = new JsonArray
            {
                new JsonObject
                {
                    ["target"] = "Game.Second:Show",
                    ["signature"] = "System.Void Game.Second:Show(System.String)",
                },
            },
            ["extra"] = new JsonObject
            {
                ["mainHook"] = new JsonObject { ["target"] = "Game.Main:Show" },
                ["customNote"] = "模型自定义字段",
            },
        });

        Assert.False(result.IsError);
        var after = AsObject(result.Payload["after"]);
        var hooks = AsArray(after["addHooks"]);
        Assert.Single(hooks);
        Assert.Equal("Game.Second:Show", (string?)hooks[0]!["target"]);
        Assert.Equal("Game.Main:Show", (string?)after["mainHook"]!["target"]);
        Assert.Equal("模型自定义字段", (string?)after["customNote"]);
    }

    [Fact]
    public async Task Override_DoesNotLeaveTemporaryFiles()
    {
        await InvokeAsync("forge_override", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
            ["mainHook"] = "hook-002",
        });

        var leftovers = Directory.GetFiles(Path.GetDirectoryName(TuningPath)!, ".tuning.json.tmp-*");
        Assert.Empty(leftovers);
    }

    [Fact]
    public async Task Candidates_ReturnsTextAndPatchPointsSortedByConfidence()
    {
        var result = await InvokeAsync("forge_candidates", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
        });

        Assert.False(result.IsError);
        var payload = result.Payload;
        Assert.Equal(3, (int)payload["counts"]!["textCandidates"]!);
        Assert.Equal(3, (int)payload["counts"]!["patchPoints"]!);
        Assert.Equal(6, (int)payload["counts"]!["returned"]!);
        Assert.Equal("hook-001", (string?)payload["defaults"]!["planPrimaryPointId"]);
        Assert.Equal("cand-001", (string?)payload["defaults"]!["highestConfidenceCandidateId"]);

        var items = AsArray(payload["items"]);
        Assert.Equal(6, items.Count);
        var confidences = items.Select(item => (double)item!["confidence"]!).ToList();
        Assert.Equal(confidences.OrderByDescending(value => value), confidences);

        var second = items.Single(item => (string?)item!["id"] == "cand-002")!;
        Assert.Equal("hook-002", (string?)second["planPointId"]);
        Assert.False((bool)second["isPrimary"]!);
        Assert.Equal("Game.Sub:Show", (string?)second["target"]);
    }

    [Fact]
    public async Task Candidates_FiltersByMinConfidenceAndKind()
    {
        var byConfidence = await InvokeAsync("forge_candidates", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
            ["minConfidence"] = 0.85,
        });
        var confidentItems = AsArray(byConfidence.Payload["items"]);
        Assert.Equal(2, confidentItems.Count);
        Assert.All(confidentItems, item => Assert.True((double)item!["confidence"]! >= 0.85));

        var byKind = await InvokeAsync("forge_candidates", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
            ["kind"] = "choice",
        });
        var choiceItems = AsArray(byKind.Payload["items"]);
        Assert.Single(choiceItems);
        Assert.Equal("cand-003", (string?)choiceItems[0]!["id"]);
    }

    [Fact]
    public async Task Brief_ReturnsMarkdownAndJson()
    {
        var result = await InvokeAsync("forge_brief", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
        });

        Assert.False(result.IsError);
        Assert.Contains("A11Y-BRIEF-TEST", (string?)result.Payload["markdown"]);
        Assert.True((bool)result.Payload["exists"]!["markdown"]!);
        Assert.True((bool)result.Payload["exists"]!["json"]!);
        Assert.Equal(3, AsArray(result.Payload["brief"]!["textCandidates"]).Count);
    }

    [Fact]
    public async Task Brief_MissingArtifacts_StillReturnsOkWithMissingHints()
    {
        Directory.Delete(McpTestSupport.SlugDirectory(_root, McpTestSupport.DefaultSlug), recursive: true);

        var result = await InvokeAsync("forge_brief", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
        });

        Assert.False(result.IsError);
        Assert.False((bool)result.Payload["exists"]!["markdown"]!);
        Assert.Equal(2, AsArray(result.Payload["missing"]).Count);
        Assert.True(AsArray(result.Payload["nextSteps"]).Count > 0);
    }

    [Fact]
    public async Task Brief_RejectsUnknownFormat()
    {
        var result = await InvokeAsync("forge_brief", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
            ["format"] = "html",
        });

        Assert.True(result.IsError);
        Assert.Equal("E_ARG_INVALID", (string?)result.Payload["code"]);
    }

    [Fact]
    public async Task TuningGet_ReflectsOverriddenMainHook()
    {
        var before = await InvokeAsync("forge_tuning_get", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
        });
        Assert.False(before.IsError);
        Assert.False((bool)before.Payload["exists"]!);
        Assert.NotNull(before.Payload["example"]);
        Assert.Equal(3, (int)before.Payload["plan"]!["patchPointCount"]!);

        await InvokeAsync("forge_override", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
            ["mainHook"] = "hook-002",
        });

        var after = await InvokeAsync("forge_tuning_get", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
        });
        Assert.True((bool)after.Payload["exists"]!);
        Assert.True((bool)after.Payload["validation"]!["ok"]!);
        Assert.Equal("hook-002", (string?)after.Payload["mainHook"]!["pointId"]);
        Assert.Equal("hook-001", (string?)after.Payload["plan"]!["primaryPointId"]);
    }

    [Fact]
    public async Task Run_ExecutesStepsChain()
    {
        var result = await InvokeAsync("forge_run", new JsonObject
        {
            ["workspace"] = _root,
            ["steps"] = new JsonArray
            {
                new JsonObject { ["tool"] = "forge_candidates" },
                new JsonObject { ["tool"] = "forge_tuning_get" },
            },
        });

        Assert.False(result.IsError);
        var payload = result.Payload;
        Assert.Equal("completed", (string?)payload["status"]);
        Assert.True((bool)payload["ok"]!);
        Assert.Equal(2, (int)payload["executed"]!);
        Assert.Equal(2, AsArray(payload["steps"]).Count);
        Assert.Equal("forge_candidates", (string?)AsArray(payload["steps"])[0]!["tool"]);
    }

    [Fact]
    public async Task Run_StopOnError_StopsAfterFailingStep()
    {
        var result = await InvokeAsync("forge_run", new JsonObject
        {
            ["workspace"] = _root,
            ["stopOnError"] = true,
            ["steps"] = new JsonArray
            {
                new JsonObject { ["tool"] = "forge_override", ["arguments"] = new JsonObject { ["mode"] = "bad" } },
                new JsonObject { ["tool"] = "forge_candidates" },
            },
        });

        Assert.True(result.IsError);
        var payload = result.Payload;
        Assert.Equal("failed", (string?)payload["status"]);
        Assert.Equal(1, (int)payload["executed"]!);
        Assert.Single(AsArray(payload["steps"]));
        Assert.Equal(0, (int)payload["failedStep"]!);
        Assert.False((bool)AsArray(payload["steps"])[0]!["ok"]!);
    }

    [Fact]
    public async Task Run_ContinuesAfterFailure_WhenStopOnErrorDisabled()
    {
        var result = await InvokeAsync("forge_run", new JsonObject
        {
            ["workspace"] = _root,
            ["stopOnError"] = false,
            ["steps"] = new JsonArray
            {
                new JsonObject { ["tool"] = "forge_override", ["arguments"] = new JsonObject { ["mode"] = "bad" } },
                new JsonObject { ["tool"] = "forge_candidates" },
            },
        });

        var payload = result.Payload;
        Assert.Equal("completed", (string?)payload["status"]);
        Assert.Equal(2, (int)payload["executed"]!);
        Assert.False((bool)AsArray(payload["steps"])[0]!["ok"]!);
        Assert.True((bool)AsArray(payload["steps"])[1]!["ok"]!);
    }

    [Fact]
    public async Task Run_RejectsNestedRunAndUnknownStepTools()
    {
        var nested = await InvokeAsync("forge_run", new JsonObject
        {
            ["workspace"] = _root,
            ["steps"] = new JsonArray { new JsonObject { ["tool"] = "forge_run" } },
        });
        Assert.True(nested.IsError);
        Assert.Equal("E_ARG_INVALID", (string?)nested.Payload["code"]);

        var unknown = await InvokeAsync("forge_run", new JsonObject
        {
            ["workspace"] = _root,
            ["steps"] = new JsonArray { new JsonObject { ["tool"] = "forge_not_real" } },
        });
        Assert.True(unknown.IsError);
        Assert.Equal("E_ARG_INVALID", (string?)unknown.Payload["code"]);
        Assert.Contains("forge_not_real", (string?)unknown.Payload["message"]);
    }

    [Fact]
    public async Task Run_RejectsEmptyStepsAndOutOfRangeTimeout()
    {
        var empty = await InvokeAsync("forge_run", new JsonObject
        {
            ["workspace"] = _root,
            ["steps"] = new JsonArray(),
        });
        Assert.True(empty.IsError);
        Assert.Equal("E_ARG_INVALID", (string?)empty.Payload["code"]);

        var timeout = await InvokeAsync("forge_run", new JsonObject
        {
            ["workspace"] = _root,
            ["timeoutSeconds"] = 0,
            ["steps"] = new JsonArray { new JsonObject { ["tool"] = "forge_candidates" } },
        });
        Assert.True(timeout.IsError);
        Assert.Equal("E_ARG_INVALID", (string?)timeout.Payload["code"]);
    }

    [Fact]
    public async Task UnknownTool_ReturnsIsErrorPayload()
    {
        var result = await _executor.InvokeAsync("forge_not_a_tool", new JsonObject(), CancellationToken.None);

        Assert.True(result.IsError);
        Assert.Equal("E_ARG_INVALID", (string?)result.Payload["code"]);
        Assert.Contains("forge_override", (string?)result.Payload["suggestion"]);
    }

    [Fact]
    public async Task Recon_ReportsSectionsEvenWithoutGame()
    {
        var result = await InvokeAsync("forge_recon", new JsonObject
        {
            ["workspace"] = _root,
            ["slug"] = McpTestSupport.DefaultSlug,
        });

        Assert.False(result.IsError);
        var sections = AsObject(result.Payload["sections"]);
        Assert.True((bool)sections["detection"]!["skipped"]!);
        Assert.True(sections["workspace"]!.AsObject().ContainsKey("games"));
    }
}

using System.Text.Json.Nodes;
using GalA11yForge.Cli.Mcp;

namespace GalA11yForge.Cli.Tests.Mcp;

/// <summary>tools/list：20 个工具齐全，inputSchema 是严谨的 JSON Schema。</summary>
public sealed class McpToolCatalogTests
{
    private static readonly string[] ExpectedNames =
    {
        "forge_detect", "forge_analyze", "forge_plan", "forge_generate", "forge_build", "forge_install",
        "forge_verify", "forge_rollback", "forge_diagnose", "forge_doctor", "forge_run", "forge_brief",
        "forge_candidates", "forge_tuning_get", "forge_override", "forge_tools_list", "forge_tools_selfcheck",
        "forge_recon", "forge_clarify", "forge_clarify_answer", "forge_auto", "forge_scan",
    };

    [Fact]
    public void Catalog_Has20UniqueToolsInStableOrder()
    {
        Assert.Equal(McpToolCatalog.ExpectedToolCount, McpToolCatalog.Tools.Count);
        Assert.Equal(ExpectedNames, McpToolCatalog.Names);
        Assert.Equal(McpToolCatalog.Names.Count, McpToolCatalog.Names.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Catalog_Find_IsCaseInsensitive_AndRejectsUnknown()
    {
        Assert.NotNull(McpToolCatalog.Find("forge_override"));
        Assert.NotNull(McpToolCatalog.Find("FORGE_OVERRIDE"));
        Assert.Null(McpToolCatalog.Find("forge_not_a_tool"));
        Assert.Null(McpToolCatalog.Find(null));
        Assert.Null(McpToolCatalog.Find(""));
    }

    [Fact]
    public void EveryTool_HasRigorousObjectSchema()
    {
        foreach (var tool in McpToolCatalog.Tools)
        {
            Assert.StartsWith("forge_", tool.Name, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(tool.Title));
            Assert.False(string.IsNullOrWhiteSpace(tool.Description));

            var schema = tool.InputSchema;
            Assert.Equal("object", (string?)schema["type"]);
            var properties = schema["properties"]!.AsObject();
            Assert.True(properties.Count > 0, $"{tool.Name} 需要至少一个参数（最少 workspace/game）");
            Assert.False((bool)schema["additionalProperties"]!);

            if (schema["required"] is JsonArray required)
            {
                foreach (var item in required)
                {
                    Assert.True(properties.ContainsKey((string)item!), $"{tool.Name} 的 required 参数 {item} 不在 properties 里");
                }
            }

            foreach (var (name, property) in properties)
            {
                Assert.False(string.IsNullOrWhiteSpace(name));
                Assert.True(property is JsonObject, $"{tool.Name}.{name} 的 schema 必须是对象");
                var propertySchema = property!.AsObject();
                Assert.True(
                    propertySchema.ContainsKey("type") || propertySchema.ContainsKey("anyOf"),
                    $"{tool.Name}.{name} 缺少 type 或 anyOf");
            }
        }
    }

    [Fact]
    public void PipelineTools_ExposeAbsolutePathDocsAndTimeout()
    {
        foreach (var name in new[] { "forge_detect", "forge_analyze", "forge_plan", "forge_override" })
        {
            var tool = McpToolCatalog.Find(name)!;
            var properties = tool.InputSchema["properties"]!.AsObject();
            Assert.True(properties.ContainsKey("workspace"));
            Assert.True(properties.ContainsKey("game"));
            Assert.True(properties.ContainsKey("timeoutSeconds"));
            Assert.Contains("绝对路径", (string?)properties["workspace"]!["description"]);
        }

        var overrideTool = McpToolCatalog.Find("forge_override")!;
        var overrideProps = overrideTool.InputSchema["properties"]!.AsObject();
        Assert.True(overrideProps.ContainsKey("mainHook"));
        Assert.True(overrideProps.ContainsKey("addHooks"));
        Assert.True(overrideProps.ContainsKey("dropPoints"));
        Assert.True(overrideProps.ContainsKey("disabledPoints"));
        Assert.True(overrideProps.ContainsKey("allowMissingHook"));
        Assert.True(overrideProps.ContainsKey("extra"));
        var mainHookSchema = overrideProps["mainHook"]!.AsObject();
        var anyOf = mainHookSchema["anyOf"]!.AsArray();
        Assert.Equal(2, anyOf.Count);
        Assert.Contains(anyOf, variant => (string?)variant!["type"] == "string");
        Assert.Contains(anyOf, variant => (string?)variant!["type"] == "object");
    }

    [Fact]
    public void RunTool_ConstrainsStepsAndAllowsOnlyKnownStepTools()
    {
        var run = McpToolCatalog.Find("forge_run")!;
        var schema = run.InputSchema;
        Assert.Equal("steps", (string?)schema["required"]![0]);
        var steps = schema["properties"]!["steps"]!;
        Assert.Equal("array", (string?)steps["type"]);
        Assert.Equal(1, (int)steps["minItems"]!);
        Assert.Equal(32, (int)steps["maxItems"]!);
        var stepTool = steps["items"]!["properties"]!["tool"]!;
        Assert.NotNull(stepTool["enum"]);
        var allowed = stepTool["enum"]!.AsArray().Select(item => (string)item!).ToList();
        Assert.Equal(McpToolCatalog.StepToolNames.Length, allowed.Count);
        Assert.DoesNotContain("forge_run", allowed);
        Assert.Contains("forge_override", allowed);

        Assert.Contains("stopOnError", schema["properties"]!.AsObject().Select(pair => pair.Key));
    }

    [Fact]
    public void Catalog_ListJson_RoundTripsThroughToolsListShape()
    {
        var json = McpToolCatalog.BuildListJson();
        Assert.Equal(McpToolCatalog.ExpectedToolCount, json.Count);
        Assert.All(json, node => Assert.Equal("object", (string?)node!["inputSchema"]!["type"]));
    }
}

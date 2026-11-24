using System.Text.Json.Nodes;
using GalA11yForge.Cli.Mcp;

namespace GalA11yForge.Cli.Tests.Mcp;

/// <summary>JSON-RPC 2.0 协议层：initialize / ping / tools/list / tools/call / 非法请求。</summary>
public sealed class McpProtocolTests : IDisposable
{
    private readonly string _root = McpTestSupport.NewRoot("protocol");
    private readonly McpServerOptions _options;

    public McpProtocolTests()
    {
        McpTestSupport.SeedWorkspace(_root);
        _options = McpTestSupport.Options(_root);
    }

    public void Dispose() => McpTestSupport.Cleanup(_root);

    [Fact]
    public async Task Initialize_EchoesSupportedVersions()
    {
        foreach (var version in new[] { McpProtocol.Version20250326, McpProtocol.Version20250618 })
        {
            var (status, body) = await SendAsync(
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"__VERSION__"}}""".Replace("__VERSION__", version, StringComparison.Ordinal));

            Assert.Equal(200, status);
            var result = body!["result"]!;
            Assert.Equal(version, (string?)result["protocolVersion"]);
            Assert.Equal(McpProtocol.ServerName, (string?)result["serverInfo"]!["name"]);
            Assert.False((bool)result["capabilities"]!["tools"]!["listChanged"]!);
            Assert.False(string.IsNullOrWhiteSpace((string?)result["instructions"]));
        }
    }

    [Fact]
    public async Task Initialize_UnknownVersion_FallsBackToLatest()
    {
        var (status, body) = await SendAsync(
            """{"jsonrpc":"2.0","id":7,"method":"initialize","params":{"protocolVersion":"1999-01-01"}}""");

        Assert.Equal(200, status);
        Assert.Equal(McpProtocol.LatestVersion, (string?)body!["result"]!["protocolVersion"]);
    }

    [Fact]
    public async Task Initialized_Notification_Returns202WithoutBody()
    {
        var (status, body) = await SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        Assert.Equal(202, status);
        Assert.Null(body);
    }

    [Fact]
    public async Task Ping_ReturnsEmptyObject()
    {
        var (status, body) = await SendAsync("""{"jsonrpc":"2.0","id":2,"method":"ping"}""");

        Assert.Equal(200, status);
        Assert.NotNull(body!["result"]);
        Assert.Empty(body["result"]!.AsObject());
    }

    [Fact]
    public async Task ToolsList_ReturnsAllToolsWithSchema()
    {
        var (status, body) = await SendAsync("""{"jsonrpc":"2.0","id":3,"method":"tools/list"}""");

        Assert.Equal(200, status);
        var tools = body!["result"]!["tools"]!.AsArray();
        Assert.Equal(McpToolCatalog.ExpectedToolCount, tools.Count);
        Assert.All(tools, tool => Assert.False(string.IsNullOrWhiteSpace((string?)tool!["name"])));
    }

    [Fact]
    public async Task UnknownMethod_ReturnsMethodNotFound()
    {
        var (status, body) = await SendAsync("""{"jsonrpc":"2.0","id":4,"method":"no/such/method"}""");

        Assert.Equal(200, status);
        Assert.Equal(-32601, (int)body!["error"]!["code"]!);
        Assert.Equal(4, (int)body["id"]!);
    }

    [Fact]
    public async Task InvalidJson_ReturnsHttp400WithParseError()
    {
        var handler = new McpJsonRpcHandler(_options);
        var response = await handler.HandleAsync("{not json", CancellationToken.None);

        Assert.Equal(400, response.StatusCode);
        var body = JsonNode.Parse(response.Body!)!.AsObject();
        Assert.Equal(-32700, (int)body["error"]!["code"]!);
    }

    [Fact]
    public async Task BatchRequest_RejectedAsInvalidRequest()
    {
        var (status, body) = await SendAsync("""[{"jsonrpc":"2.0","id":1,"method":"ping"}]""");
        Assert.Equal(400, status);
        Assert.Equal(-32600, (int)body!["error"]!["code"]!);
    }

    [Fact]
    public async Task WrongJsonRpcVersion_Rejected()
    {
        var (status, body) = await SendAsync("""{"jsonrpc":"1.0","id":5,"method":"ping"}""");
        Assert.Equal(400, status);
        Assert.Equal(-32600, (int)body!["error"]!["code"]!);
    }

    [Fact]
    public async Task ToolsCall_UnknownTool_ReturnsInvalidParamsWithAvailableTools()
    {
        var (status, body) = await SendAsync(
            """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"forge_nope","arguments":{}}}""");

        Assert.Equal(200, status);
        Assert.Equal(-32602, (int)body!["error"]!["code"]!);
        var available = body["error"]!["data"]!["availableTools"]!.AsArray();
        Assert.Equal(McpToolCatalog.ExpectedToolCount, available.Count);
    }

    [Fact]
    public async Task ToolsCall_MissingName_ReturnsInvalidParams()
    {
        var (status, body) = await SendAsync("""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{}}""");
        Assert.Equal(200, status);
        Assert.Equal(-32602, (int)body!["error"]!["code"]!);
    }

    [Fact]
    public async Task ToolsCall_ArgumentsMustBeObject()
    {
        var (status, body) = await SendAsync(
            """{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"forge_brief","arguments":[]}}""");
        Assert.Equal(200, status);
        Assert.Equal(-32602, (int)body!["error"]!["code"]!);
    }

    [Fact]
    public async Task ToolsCall_ReturnsTextContentAndStructuredContentForLatestProtocol()
    {
        await SendAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""");
        var arguments = McpTestSupport.Args(_root).ToJsonString();
        var request = "{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"tools/call\",\"params\":{\"name\":\"forge_tuning_get\",\"arguments\":"
                      + arguments + "}}";
        var (status, body) = await SendAsync(request);

        Assert.Equal(200, status);
        var result = body!["result"]!;
        Assert.False((bool)result["isError"]!);
        var content = result["content"]!.AsArray();
        Assert.Single(content);
        Assert.Equal("text", (string?)content[0]!["type"]);
        Assert.NotNull(result["structuredContent"]);
    }

    private async Task<(int Status, JsonObject? Body)> SendAsync(string json)
    {
        var handler = new McpJsonRpcHandler(_options);
        var response = await handler.HandleAsync(json, CancellationToken.None);
        var body = response.Body is null ? null : JsonNode.Parse(response.Body)!.AsObject();
        return (response.StatusCode, body);
    }
}

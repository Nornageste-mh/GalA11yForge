using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using GalA11yForge.Cli.Mcp;

namespace GalA11yForge.Cli.Tests.Mcp;

/// <summary>真实 HttpListener 端到端：/health、/mcp 的 initialize/tools/list、鉴权、404/405。</summary>
public sealed class McpHttpTests
{
    private static StringContent JsonContent(string json) => new(json, Encoding.UTF8, "application/json");

    private static async Task<JsonObject> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return JsonNode.Parse(text)!.AsObject();
    }

    private static string InitializeRequest() =>
        """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""";

    /// <summary>启动监听并跑接受循环（RunAsync 是主循环，单独 Start 只绑定端口）。</summary>
    private static async Task<(McpServer Server, Task Loop)> StartServerAsync(McpServerOptions options)
    {
        var server = new McpServer(options);
        server.Start();
        var loop = server.RunAsync(CancellationToken.None);
        await Task.Yield();
        return (server, loop);
    }

    private static async Task StopServerAsync(McpServer server, Task loop)
    {
        server.Stop();
        try
        {
            await loop.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception)
        {
            // 停止时的取消/套接字关闭异常不影响断言。
        }

        await server.DisposeAsync();
    }

    private static HttpClient ClientFor(McpServerOptions options) =>
        new() { BaseAddress = new Uri(options.BaseUrl), Timeout = TimeSpan.FromSeconds(30) };

    [Fact]
    public async Task Health_ReportsOkWorkspaceAndServerIdentity()
    {
        var root = McpTestSupport.NewRoot("http-health");
        McpServer? server = null;
        Task? loop = null;
        try
        {
            McpTestSupport.SeedWorkspace(root);
            var options = McpTestSupport.Options(root);
            (server, loop) = await StartServerAsync(options);
            Assert.True(server.IsStarted);
            Assert.True(server.IsListening);

            using var client = ClientFor(options);
            var response = await client.GetAsync("health");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);

            Assert.True((bool)body["ok"]!);
            Assert.Equal("gala11y-forge", (string?)body["server"]);
            Assert.Equal(McpToolCatalog.ExpectedToolCount, (int)body["tools"]!);
            Assert.Equal(root, (string?)body["workspace"]);
            Assert.Equal(McpProtocol.LatestVersion, (string?)body["protocol"]);
        }
        finally
        {
            if (server is not null && loop is not null)
            {
                await StopServerAsync(server, loop);
            }

            McpTestSupport.Cleanup(root);
        }
    }

    [Fact]
    public async Task Mcp_InitializeAndToolsList_OverHttp()
    {
        var root = McpTestSupport.NewRoot("http-mcp");
        McpServer? server = null;
        Task? loop = null;
        try
        {
            McpTestSupport.SeedWorkspace(root);
            var options = McpTestSupport.Options(root);
            (server, loop) = await StartServerAsync(options);

            using var client = ClientFor(options);
            var initialize = await client.PostAsync("mcp", JsonContent(InitializeRequest()));
            Assert.Equal(HttpStatusCode.OK, initialize.StatusCode);
            var initializeBody = await ReadJsonAsync(initialize);
            Assert.Equal(McpProtocol.LatestVersion, (string?)initializeBody["result"]!["protocolVersion"]);
            Assert.Equal("gala11y-forge", (string?)initializeBody["result"]!["serverInfo"]!["name"]);

            var tools = await client.PostAsync("mcp", JsonContent("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}"""));
            Assert.Equal(HttpStatusCode.OK, tools.StatusCode);
            var toolsBody = await ReadJsonAsync(tools);
            Assert.Equal(McpToolCatalog.ExpectedToolCount, toolsBody["result"]!["tools"]!.AsArray().Count);
        }
        finally
        {
            if (server is not null && loop is not null)
            {
                await StopServerAsync(server, loop);
            }

            McpTestSupport.Cleanup(root);
        }
    }

    [Fact]
    public async Task Mcp_WithToken_RequiresBearerAuthorization()
    {
        var root = McpTestSupport.NewRoot("http-token");
        McpServer? server = null;
        Task? loop = null;
        try
        {
            McpTestSupport.SeedWorkspace(root);
            var options = McpTestSupport.Options(root, token: "s3cret");
            (server, loop) = await StartServerAsync(options);

            using var client = ClientFor(options);
            var unauthenticated = await client.PostAsync("mcp", JsonContent(InitializeRequest()));
            Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
            Assert.Contains("Bearer", unauthenticated.Headers.WwwAuthenticate.ToString());

            var wrong = new HttpRequestMessage(HttpMethod.Post, "mcp") { Content = JsonContent(InitializeRequest()) };
            wrong.Headers.TryAddWithoutValidation("Authorization", "Bearer wrong-token");
            var wrongResponse = await client.SendAsync(wrong);
            Assert.Equal(HttpStatusCode.Unauthorized, wrongResponse.StatusCode);

            var authorized = new HttpRequestMessage(HttpMethod.Post, "mcp") { Content = JsonContent(InitializeRequest()) };
            authorized.Headers.TryAddWithoutValidation("Authorization", "Bearer s3cret");
            var authorizedResponse = await client.SendAsync(authorized);
            Assert.Equal(HttpStatusCode.OK, authorizedResponse.StatusCode);

            // /health 不需要鉴权，GUI 用它做探针。
            var health = await client.GetAsync("health");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        }
        finally
        {
            if (server is not null && loop is not null)
            {
                await StopServerAsync(server, loop);
            }

            McpTestSupport.Cleanup(root);
        }
    }

    [Fact]
    public async Task UnknownPath_Returns404Json()
    {
        var root = McpTestSupport.NewRoot("http-404");
        McpServer? server = null;
        Task? loop = null;
        try
        {
            var options = McpTestSupport.Options(root);
            (server, loop) = await StartServerAsync(options);

            using var client = ClientFor(options);
            var response = await client.GetAsync("nope");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.False((bool)body["ok"]!);
            Assert.Equal("not_found", (string?)body["error"]);
        }
        finally
        {
            if (server is not null && loop is not null)
            {
                await StopServerAsync(server, loop);
            }

            McpTestSupport.Cleanup(root);
        }
    }

    [Fact]
    public async Task WrongMethodOnMcp_Returns405()
    {
        var root = McpTestSupport.NewRoot("http-405");
        McpServer? server = null;
        Task? loop = null;
        try
        {
            var options = McpTestSupport.Options(root);
            (server, loop) = await StartServerAsync(options);

            using var client = ClientFor(options);
            var response = await client.GetAsync("mcp");
            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal("method_not_allowed", (string?)body["error"]);
        }
        finally
        {
            if (server is not null && loop is not null)
            {
                await StopServerAsync(server, loop);
            }

            McpTestSupport.Cleanup(root);
        }
    }

    [Fact]
    public async Task BuildHealthJson_ContainsGuiProbeFields()
    {
        var root = McpTestSupport.NewRoot("http-json");
        McpServer? server = null;
        Task? loop = null;
        try
        {
            var options = McpTestSupport.Options(root);
            (server, loop) = await StartServerAsync(options);

            var health = server.BuildHealthJson();
            Assert.True((bool)health["ok"]!);
            Assert.Equal("gala11y-forge", (string?)health["server"]);
            Assert.Equal($"http://127.0.0.1:{options.Port}/mcp", (string?)health["endpoint"]);
            Assert.NotNull(health["protocols"]);
            Assert.Contains(
                health["protocols"]!.AsArray().Select(node => (string?)node),
                protocol => protocol == McpProtocol.Version20250326);
        }
        finally
        {
            if (server is not null && loop is not null)
            {
                await StopServerAsync(server, loop);
            }

            McpTestSupport.Cleanup(root);
        }
    }
}

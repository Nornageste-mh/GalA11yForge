using System.Text.Json;
using GalA11yForge.Gui.Core;

namespace Forge.Gui.Tests;

/// <summary>
/// 0.2.90：AI 接口（MCP）区的纯逻辑 —— 端点/启动参数/客户端配置 JSON/健康状态判定/降级判定。
/// 网络与进程由 GUI 层负责，这里只测「拿到事实之后怎么显示」。
/// </summary>
public sealed class McpTests
{
    [Fact]
    public void Endpoint_UrlAndHealthUrlAreLoopbackOnly()
    {
        Assert.Equal("127.0.0.1", McpEndpoint.DefaultHost);
        Assert.Equal(30705, McpEndpoint.DefaultPort);
        Assert.Equal("http://127.0.0.1:30705/mcp", McpEndpoint.Url());
        Assert.Equal("http://127.0.0.1:30705/health", McpEndpoint.HealthUrl());
        Assert.Equal("http://127.0.0.1:30705/mcp", McpEndpoint.DescribeEndpoint());
    }

    [Fact]
    public void ServeArguments_IncludePortAndOptionalWorkspace()
    {
        Assert.Equal(new[] { "serve", "--port", "30705" }, McpEndpoint.BuildServeArguments());
        Assert.Equal(
            new[] { "serve", "--port", "30705", "--workspace", "C:\\ws" },
            McpEndpoint.BuildServeArguments("  C:\\ws  "));
        Assert.Equal("forge serve --port 30705", McpEndpoint.DescribeServeCommand());
        Assert.Equal("forge serve --port 30705 --workspace C:\\ws", McpEndpoint.DescribeServeCommand("C:\\ws"));
        // 带空格的路径要加引号，复制给用户看才不会被截断。
        Assert.Contains("\"C:\\my ws\"", McpEndpoint.DescribeServeCommand("C:\\my ws"));
    }

    [Fact]
    public void PortHandling_RejectsIllegalValues()
    {
        Assert.Equal(30705, McpEndpoint.NormalizePort(0));
        Assert.Equal(30705, McpEndpoint.NormalizePort(70000));
        Assert.Equal(40123, McpEndpoint.NormalizePort(40123));

        Assert.Equal(30705, McpEndpoint.ParsePort(null));
        Assert.Equal(30705, McpEndpoint.ParsePort("abc"));
        Assert.Equal(30705, McpEndpoint.ParsePort("70000"));
        Assert.Equal(40123, McpEndpoint.ParsePort(" 40123 "));
        Assert.Equal("http://127.0.0.1:40123/mcp", McpEndpoint.Url(40123));
    }

    [Fact]
    public void ConfigJson_MatchesMcpServersShape()
    {
        var json = McpEndpoint.BuildConfigJson(indented: false);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var server = root.GetProperty("mcpServers").GetProperty("gala11y-forge");
        Assert.Equal("http://127.0.0.1:30705/mcp", server.GetProperty("url").GetString());

        // 缩进版只影响排版，不改变内容。
        using var indented = JsonDocument.Parse(McpEndpoint.BuildConfigJson());
        Assert.Equal(
            "http://127.0.0.1:30705/mcp",
            indented.RootElement.GetProperty("mcpServers").GetProperty("gala11y-forge").GetProperty("url").GetString());
    }

    [Fact]
    public void Evaluate_HealthyProbeMeansConnected()
    {
        var probe = McpProbeResult.Ok(200, """{"ok":true,"service":"gala11y-forge"}""", TimeSpan.FromMilliseconds(42));

        var health = McpHealthEvaluator.Evaluate(processRunning: true, probe);

        Assert.Equal(McpHealthStatus.Connected, health.Status);
        Assert.True(health.IsHealthy);
        Assert.Equal("已连接", health.StatusText);
        Assert.Contains("http://127.0.0.1:30705/mcp", health.Text);
        Assert.Contains("42 毫秒", health.Text);
    }

    [Fact]
    public void Evaluate_HealthyProbeWithoutLocalProcess_StillConnected()
    {
        var probe = McpProbeResult.Ok(200, """{"ok":true}""", TimeSpan.FromMilliseconds(5));

        var health = McpHealthEvaluator.Evaluate(processRunning: false, probe);

        Assert.Equal(McpHealthStatus.Connected, health.Status);
        Assert.Contains("其它进程", health.Detail);
    }

    [Fact]
    public void Evaluate_ProcessRunningButPortSilent_IsStarting()
    {
        Assert.Equal(McpHealthStatus.Starting, McpHealthEvaluator.Evaluate(processRunning: true).Status);
        Assert.Equal(
            McpHealthStatus.Starting,
            McpHealthEvaluator.Evaluate(processRunning: true, McpProbeResult.Refused("connection refused")).Status);
        Assert.Equal(
            McpHealthStatus.Starting,
            McpHealthEvaluator.Evaluate(processRunning: true, McpProbeResult.Ok(200, """{"ok":false}""")).Status);
    }

    [Fact]
    public void Evaluate_ProcessRunningButHealthErrors_IsUnreachable()
    {
        var httpError = McpHealthEvaluator.Evaluate(processRunning: true, McpProbeResult.HttpError(500, "boom"));
        Assert.Equal(McpHealthStatus.Unreachable, httpError.Status);
        Assert.Contains("HTTP 500", httpError.Detail);

        var timeout = McpHealthEvaluator.Evaluate(processRunning: true, McpProbeResult.Timeout("timeout"));
        Assert.Equal(McpHealthStatus.Unreachable, timeout.Status);
    }

    [Fact]
    public void Evaluate_NoProcessButPortAnswers_IsPortConflict()
    {
        var health = McpHealthEvaluator.Evaluate(processRunning: false, McpProbeResult.HttpError(404, "other app"));

        Assert.Equal(McpHealthStatus.PortConflict, health.Status);
        Assert.Contains("30705", health.Detail);
    }

    [Fact]
    public void Evaluate_NoProcessRefused_IsNotStarted()
    {
        var health = McpHealthEvaluator.Evaluate(processRunning: false, McpProbeResult.Refused("refused"));

        Assert.Equal(McpHealthStatus.NotStarted, health.Status);
        Assert.Equal("未启动", health.StatusText);
        Assert.False(health.IsHealthy);
    }

    [Fact]
    public void Evaluate_OldCliWithoutServe_DegradesToComponentMissing()
    {
        // 旧 CLI 的实际 stderr：错误 [E_ARG_INVALID]：未知命令：serve。
        var oldCliError = "错误 [E_ARG_INVALID]：未知命令：serve。 可用命令：detect analyze plan generate build install verify report doctor diagnose tools。";

        var health = McpHealthEvaluator.Evaluate(processRunning: false, probe: null, serveStartError: oldCliError);

        Assert.Equal(McpHealthStatus.CommandMissing, health.Status);
        Assert.Equal(ToolFeedback.ServeUnavailableHint, health.Detail);
        Assert.Contains("0.2.90", health.Text);

        Assert.True(McpHealthEvaluator.LooksLikeMissingServeCommand(oldCliError));
        Assert.True(McpHealthEvaluator.LooksLikeMissingServeCommand("E_ARG_INVALID: 未知参数：--port"));
        Assert.False(McpHealthEvaluator.LooksLikeMissingServeCommand("工作区不可写"));
        Assert.False(McpHealthEvaluator.LooksLikeMissingServeCommand(null));
    }

    [Fact]
    public void Evaluate_OtherStartupFailure_IsLaunchFailed()
    {
        var health = McpHealthEvaluator.Evaluate(
            processRunning: false,
            probe: null,
            serveStartError: "工作区不可写，启动失败。");

        Assert.Equal(McpHealthStatus.LaunchFailed, health.Status);
        Assert.Contains("工作区不可写", health.Detail);
        Assert.Contains("启动失败", health.StatusText);
    }

    [Fact]
    public void Evaluate_ServeStartupPortConflict_IsPortConflict()
    {
        // 新 CLI 的 serve 端口被占用时的实际错误：端口可能被占用：换一个端口，例如 forge serve --port 30706。
        var health = McpHealthEvaluator.Evaluate(
            processRunning: false,
            probe: null,
            serveStartError: "端口可能被占用：换一个端口，例如 forge serve --port 30706。");

        Assert.Equal(McpHealthStatus.PortConflict, health.Status);
        Assert.Contains("30705", health.Detail);

        Assert.True(McpHealthEvaluator.LooksLikePortConflict("System.Net.Sockets.SocketException: Address already in use"));
        Assert.False(McpHealthEvaluator.LooksLikePortConflict("工作区不可写"));
        Assert.False(McpHealthEvaluator.LooksLikePortConflict(null));
    }
}

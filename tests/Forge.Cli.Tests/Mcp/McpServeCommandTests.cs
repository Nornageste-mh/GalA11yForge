using System.Text.Json.Nodes;
using GalA11yForge.Cli.Mcp;

namespace GalA11yForge.Cli.Tests.Mcp;

/// <summary>serve 命令接线：参数解析、默认端口、跨命令选项校验、启动前路径校验与帮助文本。</summary>
public sealed class McpServeCommandTests
{
    [Fact]
    public void Parse_Serve_HasServeCommandAndNoExplicitPort()
    {
        var parsed = CommandLineParser.Parse(new[] { "serve" });

        Assert.Null(parsed.Error);
        Assert.NotNull(parsed.Options);
        Assert.Equal(CliCommand.Serve, parsed.Options!.Command);
        Assert.Null(parsed.Options.ServePort);
        Assert.Null(parsed.Options.ServeToken);
        Assert.Equal(30705, McpServerCommand.DefaultPort);
    }

    [Fact]
    public void Parse_Serve_ParsesPortTokenAndJson()
    {
        var parsed = CommandLineParser.Parse(new[] { "serve", "--port", "32001", "--token", "abc123", "--json" });

        Assert.Null(parsed.Error);
        Assert.Equal(32001, parsed.Options!.ServePort);
        Assert.Equal("abc123", parsed.Options.ServeToken);
        Assert.True(parsed.Options.Json);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("70000")]
    [InlineData("-1")]
    [InlineData("abc")]
    public void Parse_Serve_RejectsInvalidPort(string port)
    {
        var parsed = CommandLineParser.Parse(new[] { "serve", "--port", port });

        Assert.NotNull(parsed.Error);
        Assert.Contains("1–65535", parsed.Error!.Message);
    }

    [Fact]
    public void Parse_Serve_UsesEqualsSyntaxForPort()
    {
        var parsed = CommandLineParser.Parse(new[] { "serve", "--port=30706" });

        Assert.Null(parsed.Error);
        Assert.Equal(30706, parsed.Options!.ServePort);
    }

    [Fact]
    public async Task NonServeCommand_WithPort_ReturnsArgumentError()
    {
        var (exitCode, stdout, _) = await RunAsync(new[] { "detect", "--port", "1", "--json" });

        Assert.Equal(2, exitCode);
        var envelope = LastJsonLine(stdout);
        Assert.False((bool)envelope["ok"]!);
        Assert.Equal("E_ARG_INVALID", (string?)envelope["code"]);
        Assert.Equal("detect", (string?)envelope["command"]);
    }

    [Fact]
    public async Task Serve_RelativeWorkspace_FailsBeforeStartingServer()
    {
        var (exitCode, stdout, _) = await RunAsync(new[] { "serve", "--workspace", "relative-workspace", "--json" });

        Assert.Equal(2, exitCode);
        var envelope = LastJsonLine(stdout);
        Assert.False((bool)envelope["ok"]!);
        Assert.Equal("serve", (string?)envelope["command"]);
        Assert.Equal("E_ARG_INVALID", (string?)envelope["code"]);
    }

    [Fact]
    public async Task Serve_ParentTraversalWorkspace_FailsBeforeStartingServer()
    {
        var traversal = Path.Combine(Path.GetTempPath(), "forge-mcp-tests", "..", "escape");
        var (exitCode, stdout, _) = await RunAsync(new[] { "serve", "--workspace", traversal, "--json" });

        Assert.Equal(2, exitCode);
        var envelope = LastJsonLine(stdout);
        Assert.Equal("E_ARG_INVALID", (string?)envelope["code"]);
    }

    [Fact]
    public async Task Help_ListsServeCommandAndOptions()
    {
        var (exitCode, stdout, _) = await RunAsync(new[] { "--help" });

        Assert.Equal(0, exitCode);
        Assert.Contains("serve", stdout, StringComparison.Ordinal);
        Assert.Contains("--port", stdout, StringComparison.Ordinal);
        Assert.Contains("--token", stdout, StringComparison.Ordinal);
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = await CliApplication.RunAsync(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    private static JsonObject LastJsonLine(string stdout)
    {
        var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.NotEmpty(lines);
        return JsonNode.Parse(lines[^1])!.AsObject();
    }
}

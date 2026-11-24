using System.Text.Json;
using System.Text.Json.Nodes;
using GalA11yForge.Core;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Cli.Mcp;

/// <summary>
/// <c>forge serve</c>：在本机 127.0.0.1 上启动 MCP HTTP 服务器，默认端口 30705。
/// 打印可复制的地址与配置片段，按 Ctrl+C 优雅停止。
/// </summary>
internal static class McpServerCommand
{
    public const int DefaultPort = McpServerOptions.DefaultPort;

    public static async Task<int> RunAsync(
        CliOptions options,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var port = options.ServePort ?? McpServerOptions.DefaultPort;

        string workspace;
        string? game = null;
        try
        {
            var workspacePath = string.IsNullOrWhiteSpace(options.WorkspacePath)
                ? ForgeWorkspace.DefaultRootPath
                : options.WorkspacePath;
            workspace = McpPathGuard.ResolveWorkspace(workspacePath);
            if (!string.IsNullOrWhiteSpace(options.GamePath))
            {
                game = McpPathGuard.ResolveGame(options.GamePath);
                if (!Directory.Exists(game))
                {
                    throw new McpToolException(
                        ForgeErrorCodes.ArgumentInvalid,
                        $"--game 目录不存在：{game}",
                        "传真实存在的游戏根目录绝对路径；也可以不传，之后在工具参数里给 game。");
                }
            }
        }
        catch (McpToolException ex)
        {
            return WriteError(stdout, options.Json, ex.Code, ex.Message, ex.Suggestion);
        }

        var serverOptions = new McpServerOptions
        {
            Port = port,
            Token = options.ServeToken,
            WorkspacePath = workspace,
            GamePath = game,
            Verbose = options.Verbose,
            Log = stderr,
        };

        await using var server = new McpServer(serverOptions);
        try
        {
            server.Start();
        }
        catch (McpServerException ex)
        {
            var code = ex.InnerException is System.Net.HttpListenerException { ErrorCode: 5 }
                ? ForgeErrorCodes.PathUnsafe
                : ForgeErrorCodes.Internal;
            return WriteError(stdout, options.Json, code, ex.Message, ex.Suggestion);
        }
        catch (InvalidOperationException ex)
        {
            return WriteError(
                stdout,
                options.Json,
                ForgeErrorCodes.Internal,
                $"MCP 服务器启动失败：{ex.Message}",
                "换一个端口重试，例如 forge serve --port 30706。");
        }

        if (options.Json)
        {
            var payload = new JsonObject
            {
                ["url"] = serverOptions.McpUrl,
                ["healthUrl"] = serverOptions.HealthUrl,
                ["workspace"] = serverOptions.ResolvedWorkspace,
                ["game"] = serverOptions.ResolvedGame,
                ["authRequired"] = serverOptions.AuthRequired,
                ["protocol"] = McpProtocol.LatestVersion,
                ["protocols"] = ToJsonArray(McpProtocol.SupportedVersions),
                ["tools"] = McpToolCatalog.Tools.Count,
                ["transport"] = "http",
            };
            var response = new CliResponse
            {
                Ok = true,
                Command = "serve",
                Message = $"MCP 服务器已启动：{serverOptions.McpUrl}（仅本机可访问）。",
                Data = payload,
            };
            await stdout.WriteLineAsync(JsonSerializer.Serialize(response, ForgeJson.Compact)).ConfigureAwait(false);
            await stdout.FlushAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(serverOptions.Token))
            {
                await stderr.WriteLineAsync("提示：未设置 --token，本机任何进程都能调用这些工具。").ConfigureAwait(false);
            }
        }
        else
        {
            await WriteBannerAsync(stdout, serverOptions).ConfigureAwait(false);
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
        {
            // 让 Ctrl+C 走优雅停止，而不是直接杀进程。
            eventArgs.Cancel = true;
            linked.Cancel();
        };

        Console.CancelKeyPress += onCancel;
        try
        {
            await server.RunAsync(linked.Token).ConfigureAwait(false);
            return ExitCodes.Success;
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            return ExitCodes.Success;
        }
        catch (McpServerException ex)
        {
            return WriteError(stdout, options.Json, ForgeErrorCodes.Internal, ex.Message, ex.Suggestion);
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static async Task WriteBannerAsync(TextWriter stdout, McpServerOptions options)
    {
        var lines = new List<string>
        {
            "",
            "GalA11yForge MCP 服务器已启动（只绑定 127.0.0.1，不对外网开放）",
            "",
            $"  MCP 地址    {options.McpUrl}",
            $"  健康检查    {options.HealthUrl}",
            $"  工作区      {options.ResolvedWorkspace}",
            $"  游戏        {options.ResolvedGame ?? "（未指定，调用工具时用 game 参数传绝对路径）"}",
            $"  鉴权        {(options.AuthRequired ? "已启用 Bearer 令牌（Authorization: Bearer <token>）" : "未启用（仅本机可用；需要时加 --token <t>）")}",
            $"  协议        2025-03-26 / 2025-06-18（按客户端协商）",
            $"  工具        {McpToolCatalog.Tools.Count} 个：{string.Join(", ", McpToolCatalog.Names)}",
            "",
            "配置片段（Claude Desktop 等 MCP 客户端的 mcpServers 里）",
            $"  {McpProtocolConfigJson(options)}",
            "",
            "自检命令",
            $"  curl.exe -s {options.HealthUrl}",
            $"  curl.exe -s -X POST {options.McpUrl} -H \"Content-Type: application/json\" -d \"{{\\\"jsonrpc\\\":\\\"2.0\\\",\\\"id\\\":1,\\\"method\\\":\\\"tools/list\\\"}}\"",
            "",
            "按 Ctrl+C 停止服务器。",
            "",
        };
        foreach (var line in lines)
        {
            await stdout.WriteLineAsync(line).ConfigureAwait(false);
        }

        await stdout.FlushAsync().ConfigureAwait(false);
    }

    private static string McpProtocolConfigJson(McpServerOptions options) =>
        options.AuthRequired
            ? $"{{\"mcpServers\":{{\"{McpProtocol.ServerName}\":{{\"url\":\"{options.McpUrl}\",\"headers\":{{\"Authorization\":\"Bearer <token>\"}}}}}}}}"
            : $"{{\"mcpServers\":{{\"{McpProtocol.ServerName}\":{{\"url\":\"{options.McpUrl}\"}}}}}}";

    private static int WriteError(TextWriter stdout, bool json, string code, string message, string? suggestion)
    {
        if (json)
        {
            var response = new CliResponse
            {
                Ok = false,
                Command = "serve",
                Code = code,
                Message = message,
                Suggestion = suggestion,
            };
            stdout.WriteLine(JsonSerializer.Serialize(response, ForgeJson.Compact));
        }
        else
        {
            stdout.WriteLine("MCP 服务器启动失败。");
            stdout.WriteLine($"  原因：{message}");
            if (!string.IsNullOrWhiteSpace(suggestion))
            {
                stdout.WriteLine($"  建议：{suggestion}");
            }
        }

        stdout.Flush();
        return ExitCodes.ArgumentError;
    }

    private static JsonArray ToJsonArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add(value);
        }

        return array;
    }
}

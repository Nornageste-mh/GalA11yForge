using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GalA11yForge.Gui.Core;

/// <summary>
/// 本机 MCP 服务的地址、启动参数与 MCP 客户端配置片段。
/// 端口固定 30705（与 CLI 的 <c>forge serve</c> 约定一致），只监听回环地址。
/// </summary>
public static class McpEndpoint
{
    public const string DefaultHost = "127.0.0.1";
    public const int DefaultPort = 30705;
    public const string DefaultServerName = "gala11y-forge";

    /// <summary>MCP 端点：<c>http://127.0.0.1:30705/mcp</c>。</summary>
    public static string Url(int port = DefaultPort) => $"http://{DefaultHost}:{FormatPort(port)}/mcp";

    /// <summary>健康检查地址：<c>http://127.0.0.1:30705/health</c>。</summary>
    public static string HealthUrl(int port = DefaultPort) => $"http://{DefaultHost}:{FormatPort(port)}/health";

    /// <summary>把界面上可能手填的端口规范成 1–65535；非法值退回默认端口。</summary>
    public static int NormalizePort(int port) => port is >= 1 and <= 65535 ? port : DefaultPort;

    public static int ParsePort(string? text)
    {
        if (!string.IsNullOrWhiteSpace(text)
            && int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port)
            && port is >= 1 and <= 65535)
        {
            return port;
        }

        return DefaultPort;
    }

    /// <summary>
    /// <c>forge serve --port 30705 [--workspace &lt;目录&gt;]</c> 的参数部分。
    /// 工作区为空时省略 <c>--workspace</c>，让 CLI 用它自己的默认工作区。
    /// </summary>
    public static IReadOnlyList<string> BuildServeArguments(string? workspace = null, int port = DefaultPort)
    {
        var arguments = new List<string> { "serve", "--port", FormatPort(NormalizePort(port)).ToString(CultureInfo.InvariantCulture) };
        if (!string.IsNullOrWhiteSpace(workspace))
        {
            arguments.Add("--workspace");
            arguments.Add(workspace!.Trim());
        }

        return arguments;
    }

    /// <summary>给人看的启动命令（状态行/提示用），例如 <c>forge serve --port 30705 --workspace C:\ws</c>。</summary>
    public static string DescribeServeCommand(string? workspace = null, int port = DefaultPort)
    {
        var arguments = BuildServeArguments(workspace, port);
        return "forge " + string.Join(' ', arguments.Select(QuoteIfNeeded));
    }

    /// <summary>
    /// 复制给 AI 客户端用的配置片段：
    /// <c>{"mcpServers":{"gala11y-forge":{"url":"http://127.0.0.1:30705/mcp"}}}</c>。
    /// </summary>
    public static string BuildConfigJson(
        string serverName = DefaultServerName,
        int port = DefaultPort,
        bool indented = true)
    {
        var name = string.IsNullOrWhiteSpace(serverName) ? DefaultServerName : serverName.Trim();
        var config = new Dictionary<string, object>
        {
            ["mcpServers"] = new Dictionary<string, object>
            {
                [name] = new Dictionary<string, object>
                {
                    ["url"] = Url(port),
                },
            },
        };

        return JsonSerializer.Serialize(config, new JsonSerializerOptions
        {
            WriteIndented = indented,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        });
    }

    /// <summary>状态行里显示的端点文字（读屏会逐字念，别用花哨缩写）。</summary>
    public static string DescribeEndpoint(int port = DefaultPort) => Url(port);

    private static string FormatPort(int port) => NormalizePort(port).ToString(CultureInfo.InvariantCulture);

    private static string QuoteIfNeeded(string value)
        => value.Contains(' ', StringComparison.Ordinal) ? "\"" + value + "\"" : value;
}

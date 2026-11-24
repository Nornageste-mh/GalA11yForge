using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Cli.Mcp;

/// <summary>
/// MCP 服务器的启动配置。服务器只绑定 loopback（127.0.0.1），
/// 默认端口 30705；工具调用默认 300 秒超时，forge_run 默认 1800 秒。
/// </summary>
internal sealed class McpServerOptions
{
    /// <summary>固定只监听本机回环地址，绝不暴露到局域网/公网。</summary>
    public const string LoopbackHost = "127.0.0.1";

    public const int DefaultPort = 30705;

    public const int DefaultToolTimeoutSeconds = 300;

    public const int DefaultRunTimeoutSeconds = 1800;

    public const int DefaultMaxTimeoutSeconds = 3600;

    public const int DefaultMaxBodyBytes = 1024 * 1024;

    public int Port { get; init; } = DefaultPort;

    /// <summary>Bearer 令牌；为空时不鉴权（只建议在本机使用）。</summary>
    public string? Token { get; init; }

    /// <summary>serve 启动时给定的工作区；为空时用 %LOCALAPPDATA%\GalA11yForge。</summary>
    public string? WorkspacePath { get; init; }

    /// <summary>serve 启动时给定的游戏目录；可为空，工具调用时再传。</summary>
    public string? GamePath { get; init; }

    public int ToolTimeoutSeconds { get; init; } = DefaultToolTimeoutSeconds;

    public int RunTimeoutSeconds { get; init; } = DefaultRunTimeoutSeconds;

    public int MaxTimeoutSeconds { get; init; } = DefaultMaxTimeoutSeconds;

    public int MaxBodyBytes { get; init; } = DefaultMaxBodyBytes;

    public bool Verbose { get; init; }

    /// <summary>诊断输出（默认丢弃；serve 时写 stderr）。</summary>
    public TextWriter Log { get; init; } = TextWriter.Null;

    public bool AuthRequired => !string.IsNullOrWhiteSpace(Token);

    public string BaseUrl => $"http://{LoopbackHost}:{Port}/";

    public string McpUrl => $"http://{LoopbackHost}:{Port}/mcp";

    public string HealthUrl => $"http://{LoopbackHost}:{Port}/health";

    public string ResolvedWorkspace =>
        string.IsNullOrWhiteSpace(WorkspacePath) ? ForgeWorkspace.DefaultRootPath : Path.GetFullPath(WorkspacePath);

    public string? ResolvedGame =>
        string.IsNullOrWhiteSpace(GamePath) ? null : Path.GetFullPath(GamePath);
}

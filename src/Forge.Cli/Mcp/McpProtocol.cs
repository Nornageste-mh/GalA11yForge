using System.Text.Json.Nodes;

namespace GalA11yForge.Cli.Mcp;

/// <summary>MCP 协议常量与 JSON-RPC 错误码。</summary>
internal static class McpProtocol
{
    public const string Version20250326 = "2025-03-26";

    public const string Version20250618 = "2025-06-18";

    public const string LatestVersion = Version20250618;

    /// <summary>与 GUI 的 McpEndpoint.DefaultServerName 保持一致，避免健康检查认不出。</summary>
    public const string ServerName = "gala11y-forge";

    public const string ServerTitle = "GalA11yForge 本地无障碍补丁工具";

    public const int ParseError = -32700;

    public const int InvalidRequest = -32600;

    public const int MethodNotFound = -32601;

    public const int InvalidParams = -32602;

    public const int InternalError = -32603;

    public static IReadOnlyList<string> SupportedVersions { get; } =
        new[] { Version20250326, Version20250618 };

    public static bool IsSupportedVersion(string? version) =>
        version is Version20250326 or Version20250618;

    /// <summary>客户端要求支持的版本就原样回显，否则回最新版。</summary>
    public static string NegotiateVersion(string? requested) =>
        IsSupportedVersion(requested) ? requested! : LatestVersion;
}

/// <summary>工具层可预期错误：转成 isError=true 的工具结果，而不是 JSON-RPC error。</summary>
internal sealed class McpToolException : Exception
{
    public McpToolException(string code, string message, string? suggestion = null)
        : base(message)
    {
        Code = code;
        Suggestion = suggestion;
    }

    public string Code { get; }

    public string? Suggestion { get; }
}

/// <summary>协议层错误（非法 JSON-RPC）：转成 JSON-RPC error 对象。</summary>
internal sealed class McpProtocolException : Exception
{
    public McpProtocolException(int errorCode, string message, JsonNode? data = null)
        : base(message)
    {
        ErrorCode = errorCode;
        ErrorData = data;
    }

    public int ErrorCode { get; }

    public JsonNode? ErrorData { get; }
}

/// <summary>服务器无法启动等致命问题。</summary>
internal sealed class McpServerException : Exception
{
    public McpServerException(string message, string? suggestion = null, Exception? inner = null)
        : base(message, inner)
    {
        Suggestion = suggestion;
    }

    public string? Suggestion { get; }
}

/// <summary>HTTP 层响应（body 已序列化为文本，null 表示空响应体）。</summary>
internal sealed class McpHttpResponse
{
    private McpHttpResponse(int statusCode, string? body)
    {
        StatusCode = statusCode;
        Body = body;
    }

    public int StatusCode { get; }

    public string? Body { get; }

    public static McpHttpResponse Json(int statusCode, JsonNode? body) =>
        new(statusCode, body?.ToJsonString(McpJson.Compact));

    public static McpHttpResponse Empty(int statusCode) => new(statusCode, null);
}

/// <summary>一次工具调用的结果。</summary>
internal sealed class McpToolResult
{
    public bool IsError { get; init; }

    public JsonObject Payload { get; init; } = new();

    public static McpToolResult Ok(JsonObject payload) => new() { IsError = false, Payload = payload };

    public static McpToolResult Error(JsonObject payload) => new() { IsError = true, Payload = payload };
}

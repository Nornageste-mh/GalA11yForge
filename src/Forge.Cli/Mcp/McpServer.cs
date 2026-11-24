using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using GalA11yForge.Core;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Cli.Mcp;

/// <summary>
/// 只用 BCL 的 MCP HTTP 服务器：GET /health 做健康检查，POST /mcp 处理 JSON-RPC 2.0。
/// 只绑定 127.0.0.1，可选 Bearer 令牌；不依赖 ASP.NET、不加 NuGet。
/// </summary>
internal sealed class McpServer : IAsyncDisposable
{
    private readonly McpServerOptions _options;
    private readonly McpJsonRpcHandler _handler;
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private bool _started;
    private bool _disposed;

    public McpServer(McpServerOptions options)
    {
        _options = options;
        _handler = new McpJsonRpcHandler(options);
    }

    public McpServerOptions Options => _options;

    public bool IsStarted => _started;

    public bool IsListening => _listener.IsListening;

    /// <summary>绑定端口并开始监听；失败时抛出带中文建议的 <see cref="McpServerException"/>。</summary>
    public void Start()
    {
        if (_started)
        {
            return;
        }

        _listener.Prefixes.Add(_options.BaseUrl);
        try
        {
            _listener.Start();
        }
        catch (HttpListenerException ex)
        {
            throw new McpServerException(
                $"MCP 服务器无法监听 {_options.BaseUrl}：{ex.Message}（错误码 {ex.ErrorCode}）",
                "端口可能被占用：换一个端口，例如 forge serve --port 30706；"
                + "如果提示拒绝访问，用管理员 PowerShell 执行：netsh http add urlacl url=http://127.0.0.1:30705/ user=%USERNAME% 后重试。",
                ex);
        }
        catch (ObjectDisposedException ex)
        {
            throw new McpServerException("MCP 服务器对象已释放，无法启动。", "重新调用 forge serve。", ex);
        }

        _started = true;
    }

    /// <summary>主循环：直到 token 取消（Ctrl+C / 调用方停止）才返回。</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Start();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
        var token = linked.Token;
        while (!token.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync().WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            _ = Task.Run(() => HandleHttpAsync(context, token), CancellationToken.None);
        }
    }

    /// <summary>供测试使用：处理一次 HTTP 请求（RunAsync 内部也走这里）。</summary>
    public async Task HandleHttpAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var response = context.Response;
        try
        {
            var path = (request.Url?.AbsolutePath ?? "/").TrimEnd('/');
            if (path.Length == 0)
            {
                path = "/";
            }

            var method = request.HttpMethod;
            if (string.Equals(path, "/health", StringComparison.OrdinalIgnoreCase) && IsGet(method))
            {
                await WriteAsync(response, McpHttpResponse.Json(200, BuildHealthJson())).ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, "/mcp", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
                {
                    response.Headers["Allow"] = "POST";
                    await WriteAsync(response, McpHttpResponse.Json(405, HttpError("method_not_allowed", "POST /mcp 只接受 POST 请求。"))).ConfigureAwait(false);
                    return;
                }

                if (!IsAuthorized(request))
                {
                    response.Headers["WWW-Authenticate"] = "Bearer";
                    await WriteAsync(response, McpHttpResponse.Json(401, HttpError("unauthorized", "缺少或错误的 Authorization: Bearer <token>。"))).ConfigureAwait(false);
                    return;
                }

                if (!IsJsonContentType(request.ContentType))
                {
                    await WriteAsync(response, McpHttpResponse.Json(415, HttpError("unsupported_media_type", "Content-Type 必须是 application/json。"))).ConfigureAwait(false);
                    return;
                }

                var body = await ReadBodyAsync(request, cancellationToken).ConfigureAwait(false);
                if (body is null)
                {
                    await WriteAsync(response, McpHttpResponse.Json(413, HttpError("payload_too_large", $"请求体超过 {_options.MaxBodyBytes} 字节上限。"))).ConfigureAwait(false);
                    return;
                }

                var result = await _handler.HandleAsync(body, cancellationToken).ConfigureAwait(false);
                await WriteAsync(response, result).ConfigureAwait(false);
                return;
            }

            await WriteAsync(response, McpHttpResponse.Json(404, HttpError("not_found", $"未知路径：{path}。可用：GET /health、POST /mcp。"))).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try
            {
                await WriteAsync(response, McpHttpResponse.Json(500, HttpError("internal_error", $"MCP 服务器内部错误：{ex.Message}"))).ConfigureAwait(false);
            }
            catch
            {
                // 连接已断开时无法回写，忽略。
            }
        }
        finally
        {
            try
            {
                response.Close();
            }
            catch (ObjectDisposedException)
            {
                // 已经写过响应体并关闭过。
            }
            catch (HttpListenerException)
            {
                // 客户端提前断开。
            }
        }
    }

    public JsonObject BuildHealthJson()
    {
        var result = new JsonObject
        {
            ["ok"] = true,
            ["product"] = ForgeInfo.ProductName,
            ["version"] = ForgeInfo.Version,
            ["server"] = McpProtocol.ServerName,
            ["title"] = McpProtocol.ServerTitle,
            ["transport"] = "http",
            ["endpoint"] = _options.McpUrl,
            ["health"] = _options.HealthUrl,
            ["workspace"] = _options.ResolvedWorkspace,
            ["game"] = _options.ResolvedGame,
            ["protocol"] = _handler.NegotiatedVersion,
            ["protocols"] = ToJsonArray(McpProtocol.SupportedVersions),
            ["tools"] = McpToolCatalog.Tools.Count,
            ["authRequired"] = _options.AuthRequired,
            ["initialized"] = _handler.Initialized,
            ["activeCalls"] = _handler.ActiveCallCount,
            ["uptimeSeconds"] = (int)Math.Round((DateTimeOffset.UtcNow - _startedAt).TotalSeconds),
        };
        return result;
    }

    public void Stop()
    {
        try
        {
            _stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已释放。
        }

        try
        {
            if (_listener.IsListening)
            {
                _listener.Stop();
            }
        }
        catch (ObjectDisposedException)
        {
            // 已释放。
        }

        _listener.Close();
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        Stop();
        _stop.Dispose();
        return ValueTask.CompletedTask;
    }

    private bool IsAuthorized(HttpListenerRequest request)
    {
        if (!_options.AuthRequired)
        {
            return true;
        }

        var header = request.Headers["Authorization"];
        if (string.IsNullOrWhiteSpace(header))
        {
            return false;
        }

        const string prefix = "Bearer ";
        if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var token = header[prefix.Length..].Trim();
        return string.Equals(token, _options.Token, StringComparison.Ordinal);
    }

    private async Task<string?> ReadBodyAsync(HttpListenerRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength64 > _options.MaxBodyBytes)
        {
            return null;
        }

        using var reader = new StreamReader(
            request.InputStream,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 16 * 1024,
            leaveOpen: true);
        var builder = new StringBuilder();
        var buffer = new char[8192];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
        {
            builder.Append(buffer, 0, read);
            if (builder.Length > _options.MaxBodyBytes)
            {
                return null;
            }
        }

        return builder.ToString();
    }

    private static async Task WriteAsync(HttpListenerResponse response, McpHttpResponse payload)
    {
        response.StatusCode = payload.StatusCode;
        response.Headers["Cache-Control"] = "no-store";
        if (payload.Body is null)
        {
            response.ContentLength64 = 0;
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(payload.Body);
        response.ContentType = "application/json; charset=utf-8";
        response.ContentEncoding = Encoding.UTF8;
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        await response.OutputStream.FlushAsync().ConfigureAwait(false);
    }

    private static bool IsGet(string method) =>
        string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
        || string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase);

    private static bool IsJsonContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            // 有些客户端不带 Content-Type；宽松放行，由 JSON 解析兜底。
            return true;
        }

        return contentType.Contains("application/json", StringComparison.OrdinalIgnoreCase)
               || contentType.Contains("text/json", StringComparison.OrdinalIgnoreCase);
    }

    private static JsonObject HttpError(string code, string message) => new()
    {
        ["ok"] = false,
        ["error"] = code,
        ["message"] = message,
    };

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

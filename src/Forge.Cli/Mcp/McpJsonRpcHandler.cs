using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using GalA11yForge.Core;

namespace GalA11yForge.Cli.Mcp;

/// <summary>
/// JSON-RPC 2.0 处理器：initialize、notifications/initialized、notifications/cancelled、
/// ping、tools/list、tools/call。非法请求返回 JSON-RPC error。
/// </summary>
internal sealed class McpJsonRpcHandler
{
    private readonly McpServerOptions _options;
    private readonly McpToolExecutor _executor;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeCalls = new();
    private int _initialized;
    private string _negotiatedVersion = McpProtocol.LatestVersion;

    public McpJsonRpcHandler(McpServerOptions options)
    {
        _options = options;
        _executor = new McpToolExecutor(options);
    }

    public bool Initialized => Volatile.Read(ref _initialized) == 1;

    public string NegotiatedVersion => _negotiatedVersion;

    public int ActiveCallCount => _activeCalls.Count;

    /// <summary>处理一次 POST /mcp 的请求体；返回 HTTP 层响应（body 为 JSON-RPC 响应文本）。</summary>
    public async Task<McpHttpResponse> HandleAsync(string body, CancellationToken cancellationToken)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            return McpHttpResponse.Json(400, ErrorResponse(null, McpProtocol.ParseError, "请求体不是合法 JSON。"));
        }

        if (root is JsonArray)
        {
            return McpHttpResponse.Json(400, ErrorResponse(null, McpProtocol.InvalidRequest, "暂不支持 JSON-RPC 批量（batch）请求，请一次只发一个对象。"));
        }

        if (root is not JsonObject request)
        {
            return McpHttpResponse.Json(400, ErrorResponse(null, McpProtocol.InvalidRequest, "JSON-RPC 请求必须是 JSON 对象。"));
        }

        var id = request.TryGetPropertyValue("id", out var idNode) ? idNode : null;
        var isNotification = !request.ContainsKey("id") || id is null;

        var jsonrpc = McpJson.String(request, "jsonrpc");
        if (!string.Equals(jsonrpc, "2.0", StringComparison.Ordinal))
        {
            return BadRequest(id, McpProtocol.InvalidRequest, "jsonrpc 字段必须是 \"2.0\"。");
        }

        var method = McpJson.String(request, "method");
        if (string.IsNullOrWhiteSpace(method))
        {
            return BadRequest(id, McpProtocol.InvalidRequest, "method 字段必须是非空字符串。");
        }

        JsonObject? parameters = null;
        if (request.TryGetPropertyValue("params", out var paramsNode) && paramsNode is not null)
        {
            if (paramsNode is not JsonObject paramsObject)
            {
                return BadRequest(id, McpProtocol.InvalidParams, "params 必须是 JSON 对象。");
            }

            parameters = paramsObject;
        }

        try
        {
            switch (method)
            {
                case "initialize":
                    return Initialize(id, isNotification, parameters);
                case "notifications/initialized":
                    Interlocked.Exchange(ref _initialized, 1);
                    return McpHttpResponse.Empty(202);
                case "notifications/cancelled":
                    CancelActiveCalls();
                    return McpHttpResponse.Empty(202);
                case "ping":
                    return isNotification
                        ? McpHttpResponse.Empty(202)
                        : McpHttpResponse.Json(200, ResultResponse(id, new JsonObject()));
                case "tools/list":
                    return isNotification
                        ? McpHttpResponse.Empty(202)
                        : McpHttpResponse.Json(200, ResultResponse(id, new JsonObject { ["tools"] = McpToolCatalog.BuildListJson() }));
                case "tools/call":
                    return await HandleToolCallAsync(id, isNotification, parameters, cancellationToken).ConfigureAwait(false);
                default:
                    if (method.StartsWith("notifications/", StringComparison.Ordinal))
                    {
                        return McpHttpResponse.Empty(202);
                    }

                    return isNotification
                        ? McpHttpResponse.Empty(202)
                        : McpHttpResponse.Json(200, ErrorResponse(id, McpProtocol.MethodNotFound, $"未知方法：{method}。支持 initialize、notifications/initialized、notifications/cancelled、ping、tools/list、tools/call。"));
            }
        }
        catch (McpProtocolException ex)
        {
            return McpHttpResponse.Json(200, ErrorResponse(id, ex.ErrorCode, ex.Message, ex.ErrorData));
        }
        catch (OperationCanceledException)
        {
            return McpHttpResponse.Json(200, ErrorResponse(id, McpProtocol.InternalError, "请求被取消。"));
        }
        catch (Exception ex)
        {
            return McpHttpResponse.Json(200, ErrorResponse(id, McpProtocol.InternalError, $"MCP 服务器内部错误：{ex.Message}"));
        }
    }

    private McpHttpResponse Initialize(JsonNode? id, bool isNotification, JsonObject? parameters)
    {
        if (isNotification)
        {
            return McpHttpResponse.Empty(202);
        }

        var requestedVersion = parameters is null ? null : McpJson.String(parameters, "protocolVersion");
        _negotiatedVersion = McpProtocol.NegotiateVersion(requestedVersion);
        Interlocked.Exchange(ref _initialized, 1);

        var result = new JsonObject
        {
            ["protocolVersion"] = _negotiatedVersion,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false },
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = McpProtocol.ServerName,
                ["title"] = McpProtocol.ServerTitle,
                ["version"] = ForgeInfo.Version,
            },
            ["instructions"] =
                "GalA11yForge 本地游戏无障碍补丁工具。默认生成会把正文朗读接在置信度最高的补丁点；"
                + "要改成别的点（例如置信度第二），先用 forge_candidates 看候选，再用 forge_override "
                + "改写 games/<slug>/tuning.json（mainHook/addHooks/dropPoints 都能改，完全自由），"
                + "然后 forge_plan 重新出方案。所有工具同步执行，长流程可用 forge_run 链式执行；"
                + "workspace/game 必须传绝对路径，工作区默认 %LOCALAPPDATA%\\GalA11yForge。",
        };
        return McpHttpResponse.Json(200, ResultResponse(id, result));
    }

    private async Task<McpHttpResponse> HandleToolCallAsync(
        JsonNode? id,
        bool isNotification,
        JsonObject? parameters,
        CancellationToken cancellationToken)
    {
        if (isNotification)
        {
            return McpHttpResponse.Empty(202);
        }

        var name = parameters is null ? null : McpJson.String(parameters, "name");
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new McpProtocolException(McpProtocol.InvalidParams, "tools/call 缺少参数 name（工具名）。");
        }

        var definition = McpToolCatalog.Find(name);
        if (definition is null)
        {
            throw new McpProtocolException(
                McpProtocol.InvalidParams,
                $"未知工具：{name}。",
                new JsonObject { ["availableTools"] = ToJsonArray(McpToolCatalog.Names) });
        }

        JsonObject? arguments = null;
        if (parameters!.TryGetPropertyValue("arguments", out var argumentsNode) && argumentsNode is not null)
        {
            if (argumentsNode is not JsonObject argumentsObject)
            {
                throw new McpProtocolException(McpProtocol.InvalidParams, "tools/call 的 arguments 必须是 JSON 对象。");
            }

            arguments = argumentsObject;
        }

        var callId = Guid.NewGuid().ToString("N");
        using var callCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _activeCalls[callId] = callCts;
        try
        {
            var result = await _executor.InvokeAsync(definition.Name, arguments, callCts.Token).ConfigureAwait(false);
            var callResult = new JsonObject
            {
                ["content"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = result.Payload.ToJsonString(McpJson.Indented),
                    },
                },
                ["isError"] = result.IsError,
            };
            if (string.Equals(_negotiatedVersion, McpProtocol.Version20250618, StringComparison.Ordinal))
            {
                callResult["structuredContent"] = result.Payload.DeepClone();
            }

            return McpHttpResponse.Json(200, ResultResponse(id, callResult));
        }
        finally
        {
            _activeCalls.TryRemove(callId, out _);
        }
    }

    private void CancelActiveCalls()
    {
        foreach (var call in _activeCalls.Values)
        {
            try
            {
                call.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 已经结束的调用。
            }
        }
    }

    private static McpHttpResponse BadRequest(JsonNode? id, int errorCode, string message) =>
        McpHttpResponse.Json(400, ErrorResponse(id, errorCode, message));

    private static JsonObject ResultResponse(JsonNode? id, JsonNode? result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["result"] = result ?? new JsonObject(),
    };

    private static JsonObject ErrorResponse(JsonNode? id, int errorCode, string message, JsonNode? data = null)
    {
        var error = new JsonObject
        {
            ["code"] = errorCode,
            ["message"] = message,
        };
        if (data is not null)
        {
            error["data"] = data.DeepClone();
        }

        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone(),
            ["error"] = error,
        };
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

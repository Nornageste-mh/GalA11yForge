namespace GalA11yForge.Gui.Core;

/// <summary>MCP 服务区显示的状态。</summary>
public enum McpHealthStatus
{
    /// <summary>还没启动（或本窗口没启动过）。</summary>
    NotStarted = 0,

    /// <summary>本窗口刚启动服务，端口还没就绪。</summary>
    Starting = 1,

    /// <summary>/health 返回成功，AI 接口可用。</summary>
    Connected = 2,

    /// <summary>进程在但 /health 不响应/报错，或端口上不是我们的服务。</summary>
    Unreachable = 3,

    /// <summary>30705 被其它程序占用（有 HTTP 响应但不是健康状态）。</summary>
    PortConflict = 4,

    /// <summary>当前 forge.exe 没有 serve 命令（需要 0.2.90 组件）。</summary>
    CommandMissing = 5,

    /// <summary>serve 启动就失败（参数/权限/工作区等问题）。</summary>
    LaunchFailed = 6,
}

/// <summary>一次健康探测的结果（由 GUI 层的 HttpClient 产生，纯逻辑层不碰网络）。</summary>
public enum McpProbeKind
{
    Unknown = 0,
    Ok = 1,
    HttpError = 2,
    Refused = 3,
    Timeout = 4,
    Failed = 5,
}

/// <summary>健康探测结果值对象；<see cref="McpHealthEvaluator"/> 只依赖它，方便单测。</summary>
public sealed record McpProbeResult
{
    public McpProbeKind Kind { get; init; } = McpProbeKind.Unknown;

    /// <summary>HTTP 状态码（仅 Ok / HttpError 时有意义）。</summary>
    public int? StatusCode { get; init; }

    /// <summary>响应体（截断到几百字符，用于判断 <c>"ok":false</c> 或显示版本）。</summary>
    public string? Body { get; init; }

    public string? Error { get; init; }

    public TimeSpan Elapsed { get; init; }

    public bool IndicatesHealthy => Kind == McpProbeKind.Ok
        && (StatusCode is null || (StatusCode >= 200 && StatusCode < 300))
        && !SaysNotOk;

    /// <summary>响应体明显是 <c>{"ok":false,...}</c> 时不当作健康。</summary>
    public bool SaysNotOk => !string.IsNullOrWhiteSpace(Body)
        && Body!.Replace(" ", string.Empty, StringComparison.Ordinal)
            .Contains("\"ok\":false", StringComparison.OrdinalIgnoreCase);

    public static McpProbeResult Ok(int statusCode = 200, string? body = null, TimeSpan elapsed = default) => new()
    {
        Kind = McpProbeKind.Ok,
        StatusCode = statusCode,
        Body = body,
        Elapsed = elapsed,
    };

    public static McpProbeResult HttpError(int statusCode, string? body = null, string? error = null) => new()
    {
        Kind = McpProbeKind.HttpError,
        StatusCode = statusCode,
        Body = body,
        Error = error,
    };

    public static McpProbeResult Refused(string? error = null) => new() { Kind = McpProbeKind.Refused, Error = error };

    public static McpProbeResult Timeout(string? error = null) => new() { Kind = McpProbeKind.Timeout, Error = error };

    public static McpProbeResult Failed(string? error = null) => new() { Kind = McpProbeKind.Failed, Error = error };
}

/// <summary>MCP 服务区当前状态的展示值。</summary>
public sealed record McpHealth
{
    public McpHealthStatus Status { get; init; } = McpHealthStatus.NotStarted;

    /// <summary>补充说明（读屏会念出来）；可空。</summary>
    public string? Detail { get; init; }

    public TimeSpan? Latency { get; init; }

    public bool IsHealthy => Status == McpHealthStatus.Connected;

    public string StatusText => TextOf(Status);

    /// <summary>状态行完整文字：状态 + 端点 + 说明。</summary>
    public string Text
    {
        get
        {
            var builder = new System.Text.StringBuilder(StatusText);
            builder.Append("：").Append(McpEndpoint.DescribeEndpoint());
            if (!string.IsNullOrWhiteSpace(Detail))
            {
                builder.Append("。").Append(Detail!.Trim());
            }

            if (IsHealthy && Latency is { } latency)
            {
                builder.Append($"（健康检查 {Math.Max(0, (int)latency.TotalMilliseconds)} 毫秒）");
            }

            return builder.ToString();
        }
    }

    public static string TextOf(McpHealthStatus status) => status switch
    {
        McpHealthStatus.NotStarted => "未启动",
        McpHealthStatus.Starting => "启动中",
        McpHealthStatus.Connected => "已连接",
        McpHealthStatus.Unreachable => "不可达",
        McpHealthStatus.PortConflict => "端口被占用",
        McpHealthStatus.CommandMissing => "组件不含 AI 服务",
        McpHealthStatus.LaunchFailed => "启动失败",
        _ => "未知",
    };
}

/// <summary>
/// 纯函数：根据「服务进程是否在跑 + 最近一次 /health 探测结果 + 启动错误」推断 MCP 状态。
/// 规则集中在 <see cref="Evaluate"/>，GUI 只负责把进程/网络事实喂进来，便于单测。
/// </summary>
public static class McpHealthEvaluator
{
    /// <summary>
    /// 状态判定：
    /// <list type="bullet">
    /// <item>启动错误里出现「未知命令 serve」→ <see cref="McpHealthStatus.CommandMissing"/>（降级提示）。</item>
    /// <item>启动错误其它内容 → <see cref="McpHealthStatus.LaunchFailed"/>。</item>
    /// <item>探测成功 → <see cref="McpHealthStatus.Connected"/>（即使进程不是本窗口启动的，端口能用就算可用）。</item>
    /// <item>进程在跑但探测不通 → 启动中（刚启动）/ 不可达（已确认在跑却连不上）。</item>
    /// <item>进程不在、端口有 HTTP 响应但不是健康状态 → 端口被占用。</item>
    /// <item>其余 → 未启动。</item>
    /// </list>
    /// </summary>
    public static McpHealth Evaluate(bool processRunning, McpProbeResult? probe = null, string? serveStartError = null)
    {
        if (!string.IsNullOrWhiteSpace(serveStartError))
        {
            var error = serveStartError!.Trim();
            if (LooksLikeMissingServeCommand(error))
            {
                return new McpHealth
                {
                    Status = McpHealthStatus.CommandMissing,
                    Detail = ToolFeedback.ServeUnavailableHint,
                };
            }

            if (LooksLikePortConflict(error))
            {
                return new McpHealth
                {
                    Status = McpHealthStatus.PortConflict,
                    Detail = $"端口 {McpEndpoint.DefaultPort} 已被其它程序占用，换一个端口或先关掉占用该端口的程序。原始信息：{error}",
                };
            }

            return new McpHealth
            {
                Status = McpHealthStatus.LaunchFailed,
                Detail = error,
            };
        }

        if (probe is { IndicatesHealthy: true })
        {
            return new McpHealth
            {
                Status = McpHealthStatus.Connected,
                Latency = probe.Elapsed,
                Detail = processRunning ? null : "服务由其它进程启动，本窗口只负责显示和检查。",
            };
        }

        if (processRunning)
        {
            return probe?.Kind switch
            {
                McpProbeKind.HttpError or McpProbeKind.Timeout or McpProbeKind.Failed => new McpHealth
                {
                    Status = McpHealthStatus.Unreachable,
                    Detail = DescribeProbeFailure(probe),
                },
                _ => new McpHealth
                {
                    Status = McpHealthStatus.Starting,
                    Detail = probe is null
                        ? "服务进程已启动，等待健康检查通过……"
                        : "端口还没开始监听，稍等片刻再检查。",
                },
            };
        }

        if (probe?.Kind == McpProbeKind.HttpError)
        {
            return new McpHealth
            {
                Status = McpHealthStatus.PortConflict,
                Detail = $"端口 {McpEndpoint.DefaultPort} 有其它程序在响应（HTTP {probe.StatusCode}），不是本工具的 MCP 服务。请先关掉占用该端口的程序。",
            };
        }

        if (probe?.Kind == McpProbeKind.Timeout)
        {
            return new McpHealth
            {
                Status = McpHealthStatus.Unreachable,
                Detail = "健康检查超时，端口可能有程序在占用但没有及时响应。",
            };
        }

        return new McpHealth
        {
            Status = McpHealthStatus.NotStarted,
            Detail = "点「启动 AI 服务」后，这里会显示 http://127.0.0.1:30705/mcp。",
        };
    }

    /// <summary>启动错误是否意味着「当前 forge.exe 没有 serve 命令」。</summary>
    public static bool LooksLikeMissingServeCommand(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return false;
        }

        var text = error!;
        return text.Contains("未知命令", StringComparison.Ordinal)
            || text.Contains("未知参数", StringComparison.Ordinal)
            || text.Contains("E_ARG_INVALID", StringComparison.OrdinalIgnoreCase)
            || (text.Contains("serve", StringComparison.OrdinalIgnoreCase)
                && (text.Contains("未找到", StringComparison.Ordinal)
                    || text.Contains("没有", StringComparison.Ordinal)
                    || text.Contains("not", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>启动错误是否意味着「30705 端口被占用」（新 CLI serve 启动失败时明确说了端口）。</summary>
    public static bool LooksLikePortConflict(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return false;
        }

        var text = error!;
        return (text.Contains("端口", StringComparison.Ordinal)
                && (text.Contains("占用", StringComparison.Ordinal)
                    || text.Contains("被使用", StringComparison.Ordinal)
                    || text.Contains("使用中", StringComparison.Ordinal)))
            || text.Contains("address already in use", StringComparison.OrdinalIgnoreCase)
            || text.Contains("only one usage of each socket address", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>给状态行补一句探测失败原因（截断，避免界面被长异常刷屏）。</summary>
    public static string DescribeProbeFailure(McpProbeResult? probe)
    {
        if (probe is null)
        {
            return "尚未检查健康状态。";
        }

        var reason = probe.Kind switch
        {
            McpProbeKind.HttpError => $"健康检查返回 HTTP {probe.StatusCode}",
            McpProbeKind.Refused => "本机没有程序监听 30705",
            McpProbeKind.Timeout => "健康检查超时",
            McpProbeKind.Failed => "健康检查出错",
            _ => "健康检查未完成",
        };

        if (string.IsNullOrWhiteSpace(probe.Error))
        {
            return reason + "。";
        }

        var error = probe.Error!.Trim();
        if (error.Length > 120)
        {
            error = error[..120] + "…";
        }

        return reason + "：" + error;
    }
}

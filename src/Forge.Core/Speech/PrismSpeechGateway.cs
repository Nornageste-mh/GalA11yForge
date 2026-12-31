using System.Text.Json;
using GalA11yForge.Core.Serialization;

namespace GalA11yForge.Core.Speech;

/// <summary>玩家对语音出口的选择模式（严格区分自动与指定，附录 B4 规则）。</summary>
public enum PrismSelectionMode
{
    Disabled = 0,
    Auto = 1,
    Pinned = 2,
}

public sealed class PrismGatewayOptions
{
    public string RunId { get; init; } = "run-default";
    public PrismSelectionMode Mode { get; init; } = PrismSelectionMode.Auto;
    /// <summary>当 Mode == Pinned 时必填（如 "NVDA" / "ZDSR" / "JAWS"）。失败绝不静默切换。</summary>
    public string? PinnedBackendName { get; init; }
    /// <summary>单段最大字符数；超长句按自然句界分段，任意一段失败整句判失败（PR07）。</summary>
    public int MaxChunkLength { get; init; } = 120;
}

public sealed class PrismSpeechOutcome
{
    public bool Accepted { get; init; }
    public bool Skipped { get; init; }
    public PrismError Error { get; init; }
    public string ActualBackend { get; init; } = string.Empty;
    public int SegmentsAttempted { get; init; }
    public int SegmentsAccepted { get; init; }
    public string? Message { get; init; }
}

/// <summary>
/// Forge 唯一主动语音调用入口（Prism v0.18.4 单一出口，附录 B2/B4/B5/B6）：
/// - 全仓单一生产调用入口、0 个厂商直连实现、0 个第二套优先级表；
/// - 串行访问单一活动后端实例，按需创建、退出即释放；
/// - 指定模式绝不静默换路；失焦/锁屏期间暂停外发且恢复不补播；
/// - 输出脱敏结构化 JSONL 事件（不含台词、角色名或选项原文，A5.3）。
/// </summary>
public sealed class PrismSpeechGateway : IDisposable
{
    private readonly IPrismNative _native;
    private readonly PrismGatewayOptions _options;
    private readonly object _gate = new();
    private readonly List<string> _telemetry = new();

    private nint _ctx;
    private nint _backend;
    private string _actualBackendName = string.Empty;
    private bool _foregroundActive = true;
    private bool _disposed;
    private int _requestCounter;

    public PrismSpeechGateway(IPrismNative native, PrismGatewayOptions options)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public int ActiveInstanceCount
    {
        get { lock (_gate) return _backend != 0 ? 1 : 0; }
    }

    public string ActualBackendName
    {
        get { lock (_gate) return _actualBackendName; }
    }

    public IReadOnlyList<string> DesensitizedEvents
    {
        get { lock (_gate) return _telemetry.ToList(); }
    }

    public void SetForegroundAndUnlocked(bool active)
    {
        lock (_gate)
        {
            _foregroundActive = active;
        }
    }

    /// <summary>
    /// 统一提交一次播报请求。
    /// 若禁用、已有原生有效通道或窗口失焦/锁屏，则跳过且不初始化新实例（PR01 / F15）。
    /// </summary>
    public PrismSpeechOutcome Submit(
        string text,
        string kind,
        int epoch,
        int seq,
        bool interrupt,
        bool nativeChannelSufficient = false)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return new PrismSpeechOutcome { Accepted = false, Error = PrismError.NotInitialized, Message = "语音出口已释放。" };
            }

            if (_options.Mode == PrismSelectionMode.Disabled || nativeChannelSufficient)
            {
                return new PrismSpeechOutcome { Accepted = false, Skipped = true, Error = PrismError.Ok, Message = "已跳过：禁用播报或原生通道已足够。" };
            }

            if (!_foregroundActive)
            {
                return new PrismSpeechOutcome { Accepted = false, Skipped = true, Error = PrismError.Ok, Message = "已暂停：窗口失焦或锁屏，不外发且不积压。" };
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                return new PrismSpeechOutcome { Accepted = false, Skipped = true, Error = PrismError.Ok };
            }

            var reqId = "q" + (++_requestCounter);
            if (string.Equals(kind, "dialogue", StringComparison.OrdinalIgnoreCase))
            {
                RecordTelemetry(epoch, seq, reqId, kind, "dialogue_committed", _actualBackendName, 0);
            }

            if (!EnsureBackendLocked(out var initErr, out var initMsg))
            {
                RecordTelemetry(epoch, seq, reqId, kind, "speech_failed", _actualBackendName, (int)initErr);
                return new PrismSpeechOutcome
                {
                    Accepted = false,
                    Error = initErr,
                    ActualBackend = _actualBackendName,
                    Message = initMsg,
                };
            }

            var chunks = SplitIntoChunks(text, _options.MaxChunkLength);
            var acceptedCount = 0;
            for (var i = 0; i < chunks.Count; i++)
            {
                var rc = _native.Speak(_backend, chunks[i], i == 0 && interrupt);
                if (rc != PrismError.Ok)
                {
                    // 实例已失效：立即释放，待下次显式请求或重读时通过同一入口重建（PR03 / PR04）
                    var failedBackend = _actualBackendName;
                    ReleaseBackendOnlyLocked();
                    RecordTelemetry(epoch, seq, reqId, kind, "speech_failed", failedBackend, (int)rc);
                    return new PrismSpeechOutcome
                    {
                        Accepted = false,
                        Error = rc,
                        ActualBackend = failedBackend,
                        SegmentsAttempted = i + 1,
                        SegmentsAccepted = acceptedCount,
                        Message = $"Prism 提交失败（{rc}），已释放失效实例；不会静默切换后端。",
                    };
                }
                acceptedCount++;
            }

            RecordTelemetry(epoch, seq, reqId, kind, "speech_accepted", _actualBackendName, 0);
            return new PrismSpeechOutcome
            {
                Accepted = true,
                Error = PrismError.Ok,
                ActualBackend = _actualBackendName,
                SegmentsAttempted = chunks.Count,
                SegmentsAccepted = acceptedCount,
            };
        }
    }

    public PrismError Stop()
    {
        lock (_gate)
        {
            if (_backend == 0) return PrismError.Ok;
            return _native.Stop(_backend);
        }
    }

    /// <summary>主动释放当前后端实例（例如切换后端或读屏器重启后由调用方触发重建）。</summary>
    public void ResetBackend()
    {
        lock (_gate)
        {
            ReleaseBackendOnlyLocked();
        }
    }

    private bool EnsureBackendLocked(out PrismError error, out string message)
    {
        if (_backend != 0)
        {
            error = PrismError.Ok;
            message = string.Empty;
            return true;
        }

        if (!_native.IsLoaded)
        {
            error = PrismError.LibraryLoadFailed;
            message = _native.LoadError ?? "Prism 运行库未加载，请先修复依赖（不启用厂商直连回退）。";
            return false;
        }

        if (_ctx == 0)
        {
            _ctx = _native.InitContext();
            if (_ctx == 0)
            {
                error = PrismError.Internal;
                message = "Prism 上下文初始化失败。";
                return false;
            }
        }

        if (_options.Mode == PrismSelectionMode.Auto)
        {
            // 自动模式直接交给 prism_registry_create_best（已初始化），不维护第二张优先级表
            var b = _native.CreateBestBackend(_ctx);
            if (b == 0)
            {
                error = PrismError.BackendNotAvailable;
                message = "Prism 自动选择未找到可用语音后端。";
                return false;
            }
            _backend = b;
            _actualBackendName = _native.GetBackendName(b);
            error = PrismError.Ok;
            message = string.Empty;
            return true;
        }

        // 指定模式：严格按玩家指定 ID 创建并初始化，失败绝不静默切换 SAPI 或其他后端
        var wanted = _options.PinnedBackendName ?? string.Empty;
        var id = _native.ResolveBackendId(_ctx, wanted);
        if (id == 0)
        {
            _actualBackendName = wanted;
            error = PrismError.BackendNotAvailable;
            message = $"指定的读屏后端不可用：{wanted}（未注册或不在当前构建中）。";
            return false;
        }

        var pinned = _native.CreateBackendById(_ctx, id);
        if (pinned == 0)
        {
            _actualBackendName = wanted;
            error = PrismError.BackendNotAvailable;
            message = $"无法创建指定的读屏后端实例：{wanted}。";
            return false;
        }

        var initRc = _native.InitializeBackend(pinned);
        if (initRc != PrismError.Ok)
        {
            _native.FreeBackend(pinned);
            _actualBackendName = wanted;
            error = initRc;
            message = $"指定的读屏后端初始化失败：{wanted}（{initRc}）；不会静默切换至其他后端。";
            return false;
        }

        _backend = pinned;
        _actualBackendName = _native.GetBackendName(pinned);
        if (string.IsNullOrWhiteSpace(_actualBackendName)) _actualBackendName = wanted;
        error = PrismError.Ok;
        message = string.Empty;
        return true;
    }

    private void ReleaseBackendOnlyLocked()
    {
        if (_backend != 0)
        {
            _native.FreeBackend(_backend);
            _backend = 0;
        }
        _actualBackendName = string.Empty;
    }

    private void RecordTelemetry(int epoch, int seq, string request, string kind, string ev, string backend, int rc)
    {
        // 严格脱敏：只写运行、场景、段号、请求、事件类型、后端与返回码，绝不落盘任何原文。
        var line = JsonSerializer.Serialize(new
        {
            run = _options.RunId,
            epoch,
            seq,
            request,
            kind,
            @event = ev,
            backend,
            rc,
        }, ForgeJson.Compact);
        _telemetry.Add(line);
    }

    public static IReadOnlyList<string> SplitIntoChunks(string text, int maxLen)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        var s = text.Trim();
        if (maxLen < 16) maxLen = 16;
        if (s.Length <= maxLen)
        {
            list.Add(s);
            return list;
        }

        var pos = 0;
        while (pos < s.Length)
        {
            while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
            if (pos >= s.Length) break;
            if (s.Length - pos <= maxLen)
            {
                list.Add(s[pos..].Trim());
                break;
            }
            var limit = pos + maxLen;
            var cut = FindCut(s, pos, limit);
            var chunk = s[pos..cut].Trim();
            if (chunk.Length > 0) list.Add(chunk);
            pos = cut;
        }
        return list;
    }

    private static int FindCut(string s, int start, int limit)
    {
        var minCut = start + (limit - start) / 3;
        for (var i = limit - 1; i >= minCut; i--)
        {
            var c = s[i];
            if (c is '。' or '！' or '？' or '；' or '\n' or '.' or '!' or '?' or ';')
                return i + 1;
        }
        for (var i = limit - 1; i >= minCut; i--)
        {
            var c = s[i];
            if (c is '，' or '、' or ',' or ' ')
                return i + 1;
        }
        return limit;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseBackendOnlyLocked();
            if (_ctx != 0)
            {
                _native.ShutdownContext(_ctx);
                _ctx = 0;
            }
        }
    }
}

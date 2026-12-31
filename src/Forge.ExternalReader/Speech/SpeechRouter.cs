using System.Collections.Concurrent;
using GalA11yForge.Core.Speech;

namespace GalA11yForge.ExternalReader.Speech;

/// <summary>
/// 朗读路由（已迁移至 Prism v0.18.4 单一出口，附录 B2/B4/B7）：
/// - 单一工作线程串行调用 <see cref="PrismSpeechGateway"/>，绝不阻塞 UI/抓词线程；
/// - 0 个厂商直连实现（已移除 NvdaBackend / SapiBackend），0 个第二套优先级表；
/// - 指定模式（如 nvda / zdsr / jaws）失败绝不静默切换 SAPI，仅记录真实错误并在下次请求时经同一入口重建。
/// </summary>
public sealed class SpeechRouter : IDisposable
{
    private sealed record Cmd(string Kind, string? Text = null, long T0 = 0);

    private const int MaxBacklog = 4;

    private readonly BlockingCollection<Cmd> _queue = new();
    private readonly Thread _thread;
    private readonly Options _o;
    private readonly Log _log;
    private readonly IPrismNative? _injectedNative;
    private readonly ManualResetEventSlim _ready = new(false);

    private IPrismNative? _ownedNative;
    private PrismSpeechGateway? _gateway;
    private volatile string _initError = "";
    private bool _stopping;
    private int _seq;

    public long SpeakRequests;
    public long Chunks;
    public long Failures;
    public long Dropped;
    public double MaxQueueWaitMs;
    public double MaxSpeakMs;
    public int Fallbacks;
    public string InitError => _initError;

    public SpeechRouter(Options options, Log log, IPrismNative? prismNativeOverride = null)
    {
        _o = options;
        _log = log;
        _injectedNative = prismNativeOverride;
        _thread = new Thread(Worker) { IsBackground = true, Name = "forgereader-prism" };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    public string BackendName
    {
        get
        {
            if (_o.Speech is "null" or "disabled" or "off") return "disabled";
            var actual = _gateway?.ActualBackendName;
            return string.IsNullOrWhiteSpace(actual) ? $"prism({_o.Speech})" : $"prism:{actual}";
        }
    }

    private void Worker()
    {
        try
        {
            var native = _injectedNative;
            if (native is null && _o.Speech is not ("null" or "disabled" or "off"))
            {
                var dllPath = PrismConstants.ResolveDllPath(_o.PrismDll);
                var loaded = PrismNativeLibrary.TryLoad(dllPath, _o.PrismSha256);
                _ownedNative = loaded;
                native = loaded;
                if (!loaded.IsLoaded)
                {
                    _initError = loaded.LoadError ?? "Prism 运行库未加载。";
                }
            }

            var mode = _o.Speech switch
            {
                "null" or "disabled" or "off" => PrismSelectionMode.Disabled,
                "auto" or "" => PrismSelectionMode.Auto,
                _ => PrismSelectionMode.Pinned,
            };

            var pinnedName = mode == PrismSelectionMode.Pinned
                ? NormalizeBackendName(_o.Speech)
                : null;

            var gwOpts = new PrismGatewayOptions
            {
                RunId = _log.RunId,
                Mode = mode,
                PinnedBackendName = pinnedName,
                MaxChunkLength = 80,
            };

            if (native is not null)
            {
                _gateway = new PrismSpeechGateway(native, gwOpts);
            }

            _log.Evt("speech.backend", null,
                ("backend", BackendName),
                ("requested", _o.Speech),
                ("prismVersion", PrismConstants.PinnedVersion),
                ("initError", _initError));
        }
        catch (Exception ex)
        {
            _initError = ex.GetType().Name + ": " + ex.Message;
            _log.Evt("speech.backend_failed", _initError);
        }
        finally
        {
            _ready.Set();
        }

        foreach (var cmd in _queue.GetConsumingEnumerable())
        {
            try
            {
                switch (cmd.Kind)
                {
                    case "speak":
                        if (_queue.Count > MaxBacklog)
                        {
                            Interlocked.Increment(ref Dropped);
                            _log.Evt("speech.drop", null, ("backlog", _queue.Count), ("dropped", Dropped),
                                ("len", (cmd.Text ?? "").Length));
                            break;
                        }
                        SpeakNow(cmd.Text ?? string.Empty, cmd.T0);
                        break;
                    case "cancel":
                        _gateway?.Stop();
                        break;
                    case "stop":
                        _stopping = true;
                        break;
                }
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref Failures);
                _log.Evt("speech.error", ex.GetType().Name + ": " + ex.Message);
            }
            if (_stopping) break;
        }

        try
        {
            _gateway?.Dispose();
            _gateway = null;
            _ownedNative?.Dispose();
            _ownedNative = null;
            _log.Evt("speech.stopped", null, ("requests", SpeakRequests), ("chunks", Chunks),
                ("dropped", Dropped), ("failures", Failures));
        }
        catch (Exception ex)
        {
            _log.Evt("speech.dispose_error", ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static string NormalizeBackendName(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "nvda" => "NVDA",
        "zdsr" => "ZDSR",
        "jaws" => "JAWS",
        "sapi" => "SAPI",
        "uia" => "UIA",
        var other => other,
    };

    private void SpeakNow(string text, long t0)
    {
        if (_gateway is null || string.IsNullOrWhiteSpace(text)) return;

        var waitMs = t0 > 0 ? Environment.TickCount64 - t0 : 0;
        if (waitMs > MaxQueueWaitMs) MaxQueueWaitMs = waitMs;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var seq = Interlocked.Increment(ref _seq);
        var outcome = _gateway.Submit(text, kind: "dialogue", epoch: 1, seq: seq, interrupt: true);
        Interlocked.Add(ref Chunks, outcome.SegmentsAttempted);

        if (!outcome.Accepted && !outcome.Skipped)
        {
            Interlocked.Increment(ref Failures);
            _log.Evt("speech.speak_failed", null,
                ("backend", outcome.ActualBackend),
                ("error", outcome.Error.ToString()),
                ("message", outcome.Message));
            return;
        }

        var ms = sw.Elapsed.TotalMilliseconds;
        if (ms > MaxSpeakMs) MaxSpeakMs = ms;
        if (_o.Verbose)
        {
            _log.Evt("speech.spoke", null,
                ("backend", outcome.ActualBackend),
                ("parts", outcome.SegmentsAccepted),
                ("waitMs", waitMs),
                ("ms", Math.Round(ms, 1)));
        }
    }

    public void Speak(string text)
    {
        Interlocked.Increment(ref SpeakRequests);
        _queue.Add(new Cmd("speak", text, Environment.TickCount64));
    }

    public void Cancel() => _queue.Add(new Cmd("cancel", null, Environment.TickCount64));

    public void Dispose()
    {
        try { while (_queue.TryTake(out _)) { } } catch { }
        try { _queue.Add(new Cmd("stop")); } catch { }
        try { _queue.CompleteAdding(); } catch { }
        _thread.Join(TimeSpan.FromSeconds(3));
        _ready.Dispose();
    }
}

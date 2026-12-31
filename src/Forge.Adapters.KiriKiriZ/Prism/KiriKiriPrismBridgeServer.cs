using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using GalA11yForge.Adapters.KiriKiriZ.Dialogue;
using GalA11yForge.Core.Speech;

namespace GalA11yForge.Adapters.KiriKiriZ.Prism;

/// <summary>
/// x64 Prism 语音桥服务端（附录 A5.1 / B2）：
/// - 通过 <see cref="PipeOptions.CurrentUserOnly"/> 本地命名管道接收 x86 独立插件发来的内存事件；
/// - 将事件送入 <see cref="KiriKiriSpeechSession"/> 与 <see cref="PrismSpeechGateway"/>（Prism v0.18.4 单一出口）；
/// - 仅将脱敏 JSONL 遥测（run/epoch/seq/request/kind/event/backend/rc）落盘，绝不把台词写入磁盘。
/// </summary>
public sealed class KiriKiriPrismBridgeServer : IDisposable
{
    private readonly string _pipeName;
    private readonly PrismSpeechGateway _gateway;
    private readonly KiriKiriSpeechSession _session;
    private readonly string? _desensitizedLogPath;
    private readonly ConcurrentDictionary<string, int> _eventCounts = new(StringComparer.Ordinal);

    public KiriKiriPrismBridgeServer(
        PrismSpeechGateway gateway,
        string pipeName = KiriKiriZConstants.NamedPipeName,
        string? desensitizedLogPath = null)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _session = new KiriKiriSpeechSession(gateway);
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? KiriKiriZConstants.NamedPipeName : pipeName;
        _desensitizedLogPath = desensitizedLogPath;
    }

    public KiriKiriSpeechSession Session => _session;

    public int EventsReceived { get; private set; }

    public bool PluginReadyObserved { get; private set; }

    /// <summary>返回脱敏事件类型计数摘要（不含任何原文）。</summary>
    public string FormatEventCounts() =>
        string.Join(",", _eventCounts.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}:{kv.Value}"));

    /// <summary>运行命名管道接收循环，直到取消或达到可选事件上限。</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            using var server = new NamedPipeServerStream(
                _pipeName,
                PipeDirection.In,
                maxNumberOfServerInstances: 1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

            try
            {
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            while (!cancellationToken.IsCancellationRequested && server.IsConnected)
            {
                string? line;
                try
                {
                    line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (line is null)
                {
                    break;
                }

                HandleEventLine(line);
            }
        }

        FlushDesensitizedEvents();
    }

    /// <summary>处理单条 JSONL 管道事件（纯内存，不将正文落盘）。</summary>
    public void HandleEventLine(string jsonLine)
    {
        if (string.IsNullOrWhiteSpace(jsonLine))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            var ev = root.TryGetProperty("ev", out var evProp) ? evProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(ev))
            {
                return;
            }

            EventsReceived++;
            _eventCounts.AddOrUpdate(ev, 1, (_, c) => c + 1);
            switch (ev)
            {
                case "ready":
                    PluginReadyObserved = true;
                    break;

                case "ch":
                {
                    var text = root.TryGetProperty("text", out var t) ? t.GetString() : null;
                    var speaker = root.TryGetProperty("speaker", out var sp) ? sp.GetString() : null;
                    var fore = !root.TryGetProperty("fore", out var f) || f.GetBoolean();
                    if (!string.IsNullOrEmpty(text))
                    {
                        _session.OnTextUpdate(
                            speaker,
                            text,
                            fore ? KiriKiriLayerSide.Foreground : KiriKiriLayerSide.Background,
                            isLineBreak: false);
                    }
                    break;
                }

                case "r":
                    _session.OnTextUpdate(null, " ", KiriKiriLayerSide.Foreground, isLineBreak: true);
                    break;

                case "wait":
                {
                    var kindStr = root.TryGetProperty("kind", out var k) ? k.GetString() : "l";
                    var kind = kindStr switch
                    {
                        "p" => KiriKiriWaitKind.PageWait,
                        "s" => KiriKiriWaitKind.Stop,
                        _ => KiriKiriWaitKind.LineWait,
                    };
                    _session.CommitOnWait(kind);
                    break;
                }

                case "repeat":
                    _session.RepeatLastDialogue();
                    break;

                case "hidden":
                {
                    var hidden = root.TryGetProperty("v", out var v) && v.GetBoolean();
                    _session.SetHidden(hidden);
                    break;
                }

                case "restore":
                    _session.ResetSceneEpoch();
                    break;

                case "stop":
                    _gateway.Stop();
                    break;
            }
        }
        catch (JsonException)
        {
            // 忽略畸形行，不影响桥运行
        }
    }

    public void FlushDesensitizedEvents()
    {
        if (string.IsNullOrWhiteSpace(_desensitizedLogPath))
        {
            return;
        }

        var dir = Path.GetDirectoryName(_desensitizedLogPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllLines(_desensitizedLogPath, _gateway.DesensitizedEvents, new UTF8Encoding(false));
    }

    public void Dispose()
    {
        FlushDesensitizedEvents();
        _gateway.Dispose();
    }
}

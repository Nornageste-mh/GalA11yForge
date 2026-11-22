namespace GalA11yForge.Gui.Core;

/// <summary>
/// 测试用播报记录：只记文本，不碰任何 UI（不创建控件、不发 UIA 事件），
/// 这样单测能在没有读屏、没有窗口句柄的机器上断言「这时候应该播报什么」。
/// </summary>
public sealed class RecordingNarrationSink : INarrationSink
{
    private readonly List<string> _messages = new();

    /// <summary>按调用顺序记录的所有非空播报文本。</summary>
    public IReadOnlyList<string> Messages => _messages;

    /// <summary>最后一次播报的文本；还没播报过时为 null。</summary>
    public string? Last => _messages.Count == 0 ? null : _messages[^1];

    /// <summary>已记录的播报条数。</summary>
    public int Count => _messages.Count;

    public void Announce(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        _messages.Add(text);
    }

    /// <summary>是否播报过包含指定片段的文本（断言用，避免把整句文案写死在测试里）。</summary>
    public bool Contains(string fragment)
        => !string.IsNullOrEmpty(fragment)
           && _messages.Exists(message => message.Contains(fragment, StringComparison.Ordinal));

    public void Clear() => _messages.Clear();
}

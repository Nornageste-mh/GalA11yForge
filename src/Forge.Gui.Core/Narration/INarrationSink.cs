namespace GalA11yForge.Gui.Core;

/// <summary>
/// 播报通道：把一句「用户需要听到的结论」交给读屏。
/// <para>
/// 生产实现是 <c>GalA11yForge.Gui.StatusNarrationSink</c>：写状态行，靠 <c>Label.LiveSetting = Assertive</c>
/// 让 WinForms 自己在文本变化时发 UIA LiveRegionChanged（读屏自动念），不额外发通知，避免同一句念两遍。
/// </para>
/// <para>
/// 单测用 <see cref="RecordingNarrationSink"/> 记录调用，断言「该播报的时候确实播报了、文案里有用户需要的信息」。
/// </para>
/// </summary>
public interface INarrationSink
{
    /// <summary>播报一句短文本；空白文本会被忽略。</summary>
    void Announce(string? text);
}

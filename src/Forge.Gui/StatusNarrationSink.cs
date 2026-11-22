using System.Windows.Forms.Automation;
using GalA11yForge.Gui.Core;

namespace GalA11yForge.Gui;

/// <summary>
/// 生产播报通道：把一句结论写到状态行，让读屏自动念。
/// <para>
/// 原理（.NET 8 WinForms）：<c>Label.LiveSetting = Assertive</c> 时，<c>Label.OnTextChanged</c> 内部会调用
/// <c>AccessibleObject.RaiseLiveRegionChanged()</c> 和 <c>RaiseAutomationPropertyChangedEvent</c>，
/// 所以只要改 Text，UIA 客户端（NVDA/讲述人）就会念出来——不需要 P/Invoke NotifyWinEvent，
/// 也不要再额外发 RaiseAutomationNotification，否则同一句话会念两遍。
/// </para>
/// <para>
/// 同一句话连说两次时（例如连按两次被禁用的 Alt+O），Text 没变就不会有文本变化事件，
/// 这时手动补发一次 LiveRegionChanged，保证「用户按了就有回应」，不会被误认为卡死。
/// </para>
/// </summary>
public sealed class StatusNarrationSink : INarrationSink
{
    private readonly Label _statusLabel;

    public StatusNarrationSink(Label statusLabel)
    {
        _statusLabel = statusLabel ?? throw new ArgumentNullException(nameof(statusLabel));
        _statusLabel.LiveSetting = AutomationLiveSetting.Assertive;
    }

    /// <summary>状态行当前文本（测试/诊断用）。</summary>
    public string StatusText => _statusLabel.Text;

    public void Announce(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (string.Equals(_statusLabel.Text, text, StringComparison.Ordinal))
        {
            // 文本没变：手动补发一次 LiveRegionChanged，同一句话也能再念一遍。
            TryRaiseLiveRegionChanged();
            return;
        }

        _statusLabel.Text = text;
    }

    private void TryRaiseLiveRegionChanged()
    {
        try
        {
            _statusLabel.AccessibilityObject?.RaiseLiveRegionChanged();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 没有 UIA 客户端、窗口句柄已销毁 —— 播报是增强，不能影响主流程。
        }
    }
}

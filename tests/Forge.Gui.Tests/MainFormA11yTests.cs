using System.Runtime.ExceptionServices;
using System.Windows.Forms.Automation;
using GalA11yForge.Gui;
using GalA11yForge.Gui.Core;

namespace Forge.Gui.Tests;

/// <summary>
/// 0.2.87 fix4：主窗口的「可听性」契约。
/// 用注入的 <see cref="RecordingNarrationSink"/> 断言：按了被禁用的 Alt+字母 会播报原因，
/// 状态行是 Assertive live region，可交互控件都有非空且唯一的 AutomationId（WinForms 取 Control.Name）。
/// </summary>
public sealed class MainFormA11yTests
{
    private const int InteractiveControlCount = 31; // 7 输入框（6 个路径 + 结果区）+ 3 复选 + 20 按钮 + 1 执行记录

    [Fact]
    public void StatusLabel_IsAssertiveLiveRegion()
    {
        RunSta(() =>
        {
            using var form = new MainForm(narrationSink: new RecordingNarrationSink());
            var status = Descendants(form).OfType<Label>().Single(c => c.Name == "StatusLabel");

            Assert.Equal(AutomationLiveSetting.Assertive, status.LiveSetting);
            Assert.False(string.IsNullOrWhiteSpace(status.AccessibleDescription));
        });
    }

    [Fact]
    public void InteractiveControls_HaveUniqueStableAutomationIds()
    {
        RunSta(() =>
        {
            using var form = new MainForm(narrationSink: new RecordingNarrationSink());
            var interactive = Descendants(form)
                .Where(control => control is TextBox or Button or CheckBox or ListBox)
                .ToList();

            // 本轮要求不增删控件；数量变了说明有人改了界面，需要同步 docs/32 的 43 个 UIA 节点。
            Assert.Equal(InteractiveControlCount, interactive.Count);

            var empty = interactive.Where(control => string.IsNullOrWhiteSpace(control.Name)).Select(control => control.GetType().Name).ToList();
            Assert.True(empty.Count == 0, "缺少 AutomationId 的控件：" + string.Join("、", empty));

            var duplicates = interactive
                .GroupBy(control => control.Name, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToList();
            Assert.True(duplicates.Count == 0, "AutomationId 重复：" + string.Join("、", duplicates));

            // 抽查几个关键控件，防止名字被重命名后 UIA 脚本/验收清单失效。
            // （StatusLabel 是 Label，不在「可交互控件」里，它的断言在 StatusLabel_IsAssertiveLiveRegion。）
            var names = interactive.Select(control => control.Name).ToHashSet(StringComparer.Ordinal);
            Assert.Contains("GamePathBox", names);
            Assert.Contains("ResultBox", names);
            Assert.Contains("ButtonBuildReuse", names);
            Assert.Contains("ButtonDiagnose", names);
            Assert.Contains("ButtonOneClick", names);
        });
    }

    [Fact]
    public void DisabledOneClick_AnnouncesWhyInsteadOfStayingSilent()
    {
        RunSta(() =>
        {
            var sink = new RecordingNarrationSink();
            using var form = new MainForm(narrationSink: sink);

            // 没填游戏目录、也没找到 forge.exe：按 Alt+O 原来一点声音都没有（本轮 P1）。
            Assert.True(form.HandleMnemonicWhenUnavailable('O'));

            Assert.Equal(1, sink.Count);
            Assert.Contains("现在不能执行", sink.Last);
            Assert.Contains("forge.exe", sink.Last);
        });
    }

    [Fact]
    public void DisabledCommandMnemonic_AnnouncesItsOwnReason()
    {
        RunSta(() =>
        {
            var sink = new RecordingNarrationSink();
            using var form = new MainForm(narrationSink: sink);

            Assert.True(form.HandleMnemonicWhenUnavailable('B'));

            Assert.Equal(1, sink.Count);
            Assert.Contains("构建补丁", sink.Last);
            Assert.Contains("现在不能执行", sink.Last);
        });
    }

    [Fact]
    public void StopWhenIdle_AnnouncesNothingIsRunning()
    {
        RunSta(() =>
        {
            var sink = new RecordingNarrationSink();
            using var form = new MainForm(narrationSink: sink);

            Assert.True(form.HandleMnemonicWhenUnavailable('X'));
            Assert.Contains("没有正在执行", sink.Last);
        });
    }

    [Fact]
    public void UnknownLetter_IsNotSwallowedByMnemonicFallback()
    {
        RunSta(() =>
        {
            var sink = new RecordingNarrationSink();
            using var form = new MainForm(narrationSink: sink);

            Assert.False(form.HandleMnemonicWhenUnavailable('Q'));
            Assert.Equal(0, sink.Count);
        });
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var grandChild in Descendants(child))
            {
                yield return grandChild;
            }
        }
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}

using System.Runtime.ExceptionServices;
using System.Windows.Forms.Automation;
using GalA11yForge.Gui;
using GalA11yForge.Gui.Core;

namespace Forge.Gui.Tests;

/// <summary>
/// 0.2.87 fix4：播报通道与文案的单测。
/// 目标：在没有读屏、没有窗口句柄的机器上也能断言「该播报的时候播报了、话里有用户要的信息」。
/// </summary>
public sealed class NarrationSinkTests
{
    [Fact]
    public void RecordingSink_IgnoresBlankAndKeepsOrder()
    {
        var sink = new RecordingNarrationSink();

        sink.Announce(null);
        sink.Announce("   ");
        sink.Announce("开始：识别引擎。");
        sink.Announce("识别引擎：成功。");

        Assert.Equal(2, sink.Count);
        Assert.Equal("识别引擎：成功。", sink.Last);
        Assert.True(sink.Contains("识别引擎"));
        Assert.False(sink.Contains("安装补丁"));

        sink.Clear();
        Assert.Equal(0, sink.Count);
        Assert.Null(sink.Last);
    }

    [Fact]
    public void StatusSink_TurnsLabelIntoAssertiveLiveRegion()
    {
        RunSta(() =>
        {
            using var label = new Label();
            var sink = new StatusNarrationSink(label);

            // 关键断言：不设 LiveSetting 的话，读屏根本不会自动念状态行（本轮 P1 的根因）。
            Assert.Equal(AutomationLiveSetting.Assertive, label.LiveSetting);

            sink.Announce("开始：识别引擎。");
            Assert.Equal("开始：识别引擎。", label.Text);

            sink.Announce("  ");
            Assert.Equal("开始：识别引擎。", label.Text);

            // 同一句再说一次不能抛异常（手动补发 LiveRegionChanged 也必须被吞掉失败）。
            sink.Announce("开始：识别引擎。");
            Assert.Equal("开始：识别引擎。", label.Text);
        });
    }

    [Fact]
    public void CommandStarted_SaysStepNumbersOnlyForMultiStep()
    {
        Assert.Equal("开始：识别引擎。", NarrationMessages.CommandStarted("识别引擎", 1, 1));
        Assert.Equal(
            "开始第 2 步（共 4 步）：分析文本。",
            NarrationMessages.CommandStarted("分析文本", 2, 4));
    }

    [Fact]
    public void CommandBlocked_IncludesTitleAndReason()
    {
        var message = NarrationMessages.CommandBlocked("一键", "请先选择「游戏目录」（Alt+1 跳到输入框）。");

        Assert.Contains("一键", message);
        Assert.Contains("现在不能执行", message);
        Assert.Contains("游戏目录", message);
    }

    [Fact]
    public void Ready_TellsWhetherForgeExeWasFoundAndWhetherGamePathIsMissing()
    {
        var missingExe = NarrationMessages.Ready(forgeExeFound: false, hasGamePath: false);
        Assert.Contains("界面已就绪", missingExe);
        Assert.Contains("没找到 forge.exe", missingExe);
        Assert.Contains("Alt+4", missingExe);
        Assert.Contains("先按 Alt+1", missingExe);

        var ready = NarrationMessages.Ready(forgeExeFound: true, hasGamePath: true);
        Assert.Contains("命令工具已找到", ready);
        Assert.DoesNotContain("Alt+4", ready);
        Assert.DoesNotContain("Alt+1", ready);

        var withProblems = NarrationMessages.Ready(true, true, new[] { "未知参数：--foo（已忽略）" });
        Assert.Contains("未知参数：--foo", withProblems);
    }

    [Fact]
    public void OtherMessages_AreReadableChineseSentences()
    {
        Assert.Contains("其他操作", NarrationMessages.BusyRejected());
        Assert.Contains("已取消", NarrationMessages.Canceled("安装补丁"));
        Assert.Contains("安装补丁", NarrationMessages.Canceled("安装补丁"));
        Assert.Contains("正在停止", NarrationMessages.StopRequested());
        Assert.Contains("没有正在执行", NarrationMessages.StopIdle());
        Assert.Contains("执行记录还在", NarrationMessages.Cleared());
        Assert.Contains("已调出记录", NarrationMessages.HistoryRecalled("12:00:00　识别引擎：成功（退出码 0）"));
        Assert.Contains("没有选中", NarrationMessages.NoHistorySelected());
        Assert.Contains("结果区", NarrationMessages.InterfaceError());
    }

    [Fact]
    public void Condense_FlattensNewlinesAndTruncates()
    {
        Assert.Equal("第一行 第二行", NarrationMessages.Condense("第一行\r\n第二行"));
        Assert.Equal("甲 乙", NarrationMessages.Condense("  甲   乙  "));

        var longText = new string('字', 30);
        var condensed = NarrationMessages.Condense(longText, maxLength: 10);
        Assert.Equal(12, condensed.Length); // 10 个字 + 「……」
        Assert.EndsWith("……", condensed);

        Assert.Equal(string.Empty, NarrationMessages.Condense(null));
        Assert.Equal(string.Empty, NarrationMessages.Condense("   "));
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

using GalA11yForge.ExternalReader.Speech;

namespace GalA11yForge.ExternalReader.Tests;

// 使用合成的观测值和单调时钟，不访问桌面、不启动语音后端。
public sealed class TextPipelineTests
{
    private static TextObservation Observation(string text, string id = "dialogue")
        => new("uia", id, "Text", text, false);

    [Theory]
    [InlineData(null, "")]
    [InlineData(" \uFEFF今 天\t好\u200B\u0001 \r\n\nYes   please  ", "今天好 \nYes please")]
    [InlineData("英 文  Demo  Menu", "英文 Demo Menu")]
    public void Normalize_RemovesInvisibleNoiseAndKeepsWordBoundaries(string? raw, string expected)
        => Assert.Equal(expected, TextNormalizer.Normalize(raw));

    [Fact]
    public void ChromeFilter_RejectsWindowDecorationsButKeepsDialogueAndGameActions()
    {
        Assert.True(TextNoise.IsChrome(Observation("示例窗口"), "示例窗口"));
        Assert.True(TextNoise.IsChrome(Observation("关闭") with { ControlType = "Button" }, null));
        Assert.False(TextNoise.IsChrome(Observation("请关闭窗口。"), "示例窗口"));
        Assert.False(TextNoise.IsChrome(Observation("开始游戏") with { ControlType = "Button" }, null));
    }

    [Fact]
    public void Gate_WaitsFromLastChangeAndRemembersStaticNodesUntilReset()
    {
        var stats = new GateStats();
        var gate = new SpeechGate(new Options { SettleMs = 100, RepeatWindowMs = 500 }, stats);
        gate.Observe([Observation("第一")], 10);
        gate.Observe([Observation("第 一 句")], 60);
        gate.Observe([Observation("第一句")], 90);
        Assert.Empty(gate.Flush(159));
        Assert.Equal(new SpeechItem("uia", "dialogue", "第一句", 10, 160), Assert.Single(gate.Flush(160)));

        gate.Observe([Observation("第一句", "mirror")], 200);
        gate.Observe([Observation("第一句")], 800);
        Assert.Empty(gate.Flush(900));
        Assert.Equal(1, stats.SuppressedRepeat);
        Assert.Equal(1, stats.SuppressedUnchanged);

        gate.Forget();
        gate.Observe([Observation("第一句")], 910);
        Assert.Single(gate.Flush(1010));
        Assert.Equal(2, stats.Emitted);
    }

    [Fact]
    public void Gate_BlankOrFilteredReplacementCancelsPendingSpeech()
    {
        var gate = new SpeechGate(new Options { Filter = "读" }, new GateStats());
        gate.Observe([Observation("朗读"), Observation("读屏", "option")], 0);
        gate.Observe([Observation(""), Observation("忽略", "option")], 10);
        Assert.Empty(gate.Flush(500));
    }

    [Fact]
    public void Split_LimitsUnpunctuatedSpeechAndRejectsAnInvalidLimit()
    {
        Assert.Equal(new[] { "一二三四", "五六七八", "九" }, SentenceSplitter.Split("一二三四五六七八九", 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => SentenceSplitter.Split("示例", 0));
    }
}

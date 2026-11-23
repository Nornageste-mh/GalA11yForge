using System.Text;
using System.Text.Json;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Verify.Models;

namespace GalA11yForge.Verify.Tests;

public sealed class RpgMakerSpeechLogTests
{
    private const string HashA = "0123abcd";
    private const string HashB = "89abcdef";

    [Fact]
    public async Task Inspect_ten_normal_lines_counts_all_fields()
    {
        using var folder = new TempFolder();
        var lines = Enumerable.Range(1, 10)
            .Select(seq => A11yLine(seq, len: 10 + seq, hash: HashOf(seq)))
            .ToArray();
        var path = WriteLog(folder, lines);

        var summary = await RpgMakerSpeechLogInspector.InspectAsync(path);

        Assert.Equal(10, summary.TotalLines);
        Assert.Equal(10, summary.A11ySpeechLines);
        Assert.Equal(10, summary.ValidLines);
        Assert.Equal(10, summary.UniqueHashes);
        Assert.Equal(0, summary.ConsecutiveRepeats);
        Assert.Equal(0, summary.ZeroLengthLines);
        Assert.Equal(0, summary.BadLines);
        Assert.Equal(0, summary.OtherLines);
        Assert.False(summary.Truncated);
        Assert.True(summary.FileSize > 0);
    }

    [Fact]
    public async Task Empty_file_is_unverified_not_pass()
    {
        using var folder = new TempFolder();
        var path = WriteLog(folder);

        var summary = await RpgMakerSpeechLogInspector.InspectAsync(path);
        var result = RpgMakerSpeechChecks.Evaluate(summary);

        Assert.Equal(0, summary.TotalLines);
        Assert.Equal(RpgMakerSpeechVerdict.Unverified, result.Verdict);
        Assert.Equal(VerifyCheckStatus.Skip, result.Status);
        Assert.Contains("为空", result.Detail);
        Assert.NotEmpty(result.Unverified);
    }

    [Fact]
    public async Task Repeated_hash_and_zero_length_lines_are_counted()
    {
        using var folder = new TempFolder();
        var path = WriteLog(
            folder,
            A11yLine(1, 5, HashA),
            A11yLine(2, 6, HashA),
            A11yLine(3, 7, HashA),
            A11yLine(4, 8, HashB),
            A11yLine(5, 0, HashA),
            A11yLine(6, 0, HashB));

        var summary = await RpgMakerSpeechLogInspector.InspectAsync(path);
        var result = RpgMakerSpeechChecks.Evaluate(summary);

        Assert.Equal(6, summary.TotalLines);
        Assert.Equal(6, summary.A11ySpeechLines);
        Assert.Equal(4, summary.ValidLines);
        Assert.Equal(2, summary.UniqueHashes);
        Assert.Equal(2, summary.ConsecutiveRepeats);
        Assert.Equal(2, summary.ZeroLengthLines);
        Assert.Equal(0, summary.BadLines);
        Assert.Equal(RpgMakerSpeechVerdict.Pass, result.Verdict);
        Assert.Contains("唯一 hash 2", result.Detail);
        Assert.Contains("连续重复 2", result.Detail);
        Assert.Contains("len=0 行 2", result.Detail);
        Assert.Contains(result.Evidence, line => line.Contains("连续重复"));
    }

    [Fact]
    public async Task Bad_lines_and_other_lines_are_counted_without_plain_text()
    {
        using var folder = new TempFolder();
        var path = WriteLog(
            folder,
            A11yLine(1, 5, HashA),
            "[A11ySpeech] t=not-a-time len=3 hash=0123abcd seq=2",
            "[A11ySpeech] t=2026-11-23T15:00:03Z len=3 hash=zzzzzzzz seq=3",
            "[A11ySpeech] t=2026-11-23T15:00:04Z len=-1 hash=0123abcd seq=4",
            "这是普通日志行，含私密台词-不应泄漏-12345",
            "[Info   :   BepInEx] Loading [A11yPlugin 0.1.0.0]");

        var summary = await RpgMakerSpeechLogInspector.InspectAsync(path);
        var result = RpgMakerSpeechChecks.Evaluate(summary);

        Assert.Equal(6, summary.TotalLines);
        Assert.Equal(4, summary.A11ySpeechLines);
        Assert.Equal(1, summary.ValidLines);
        Assert.Equal(3, summary.BadLines);
        Assert.Equal(2, summary.OtherLines);
        Assert.Equal(RpgMakerSpeechVerdict.Pass, result.Verdict);

        var json = ForgeJson.Serialize(summary);
        Assert.DoesNotContain("私密台词", json);
        Assert.DoesNotContain("不应泄漏", json);
    }

    [Fact]
    public async Task Only_bad_a11y_lines_is_unverified()
    {
        using var folder = new TempFolder();
        var path = WriteLog(
            folder,
            "[A11ySpeech] t=garbage len=1 hash=0123abcd seq=1",
            "[A11ySpeech] t=2026-11-23T15:00:02Z len=1 hash=xyz seq=2");

        var summary = await RpgMakerSpeechLogInspector.InspectAsync(path);
        var result = RpgMakerSpeechChecks.Evaluate(summary);

        Assert.Equal(2, summary.A11ySpeechLines);
        Assert.Equal(0, summary.ValidLines);
        Assert.Equal(2, summary.BadLines);
        Assert.Equal(RpgMakerSpeechVerdict.Unverified, result.Verdict);
        Assert.Contains("有效行 0", result.Detail);
    }

    [Fact]
    public async Task Missing_file_is_unverified()
    {
        using var folder = new TempFolder();
        var missing = Path.Combine(folder.Root, "no-such-log.log");

        var result = await RpgMakerSpeechChecks.EvaluateAsync(missing);

        Assert.Equal(RpgMakerSpeechVerdict.Unverified, result.Verdict);
        Assert.Equal(VerifyCheckStatus.Skip, result.Status);
        Assert.Contains("不存在", result.Detail);
        Assert.NotEmpty(result.Unverified);
        Assert.DoesNotContain(folder.Root, result.Detail);
    }

    [Fact]
    public async Task Missing_directory_is_unverified()
    {
        using var folder = new TempFolder();
        var missing = Path.Combine(folder.Root, "no-such-dir", RpgMakerSpeechLogInspector.LogFileName);

        var result = await RpgMakerSpeechChecks.EvaluateAsync(missing);

        Assert.Equal(RpgMakerSpeechVerdict.Unverified, result.Verdict);
        Assert.Contains("目录不存在", result.Detail);
    }

    [Fact]
    public async Task Not_provided_log_is_unverified_not_pass()
    {
        var result = await RpgMakerSpeechChecks.EvaluateAsync(null);
        var report = new VerifyReport();

        await RpgMakerSpeechChecks.RunAsync(report, (string?)null);

        Assert.Equal(RpgMakerSpeechVerdict.Unverified, result.Verdict);
        Assert.Equal(VerifyCheckStatus.Skip, result.Status);
        Assert.Contains("未提供", result.Detail);
        Assert.Single(report.Checks);
        Assert.Single(report.Unverified);
        Assert.Contains("未提供", report.Unverified[0]);
    }

    [Fact]
    public async Task Normal_log_reports_pass_and_metrics()
    {
        using var folder = new TempFolder();
        var path = WriteLog(
            folder,
            Enumerable.Range(1, 10)
                .Select(seq => A11yLine(seq, len: 10 + seq, hash: HashOf(seq)))
                .ToArray());
        var report = new VerifyReport();
        var options = new VerifyOptions
        {
            GameDirectory = folder.Root,
            WorkspaceRoot = Path.Combine(folder.Root, "ws"),
            SpeechLogPath = path,
        };

        var result = await RpgMakerSpeechChecks.RunAsync(report, options);

        Assert.Equal(RpgMakerSpeechVerdict.Pass, result.Verdict);
        var check = Assert.Single(report.Checks);
        Assert.Equal(RpgMakerSpeechChecks.CheckId, check.Id);
        Assert.Equal(RpgMakerSpeechChecks.CheckName, check.Name);
        Assert.Equal(VerifyCheckStatus.Pass, check.Status);
        Assert.Equal(VerifyPriority.P1, check.Priority);
        Assert.Equal(10d, check.Metrics["rmSpeechValidLines"]);
        Assert.Equal(10d, report.Metrics["rmSpeechValidLines"]);
        Assert.Equal(10d, report.Metrics["rmSpeechTotalLines"]);
        Assert.Empty(report.Unverified);
        Assert.Equal(VerifyOverall.Pass, VerifyReport.ComputeOverall(report.Checks));
    }

    [Fact]
    public async Task All_zero_length_lines_is_fail()
    {
        using var folder = new TempFolder();
        var path = WriteLog(
            folder,
            A11yLine(1, 0, HashA),
            A11yLine(2, 0, HashB),
            A11yLine(3, 0, HashOf(3)));
        var report = new VerifyReport();

        var result = await RpgMakerSpeechChecks.RunAsync(report, path);

        Assert.Equal(RpgMakerSpeechVerdict.Fail, result.Verdict);
        Assert.Contains("len 全是 0", result.Detail);
        var check = Assert.Single(report.Checks);
        Assert.Equal(VerifyCheckStatus.Fail, check.Status);
        Assert.Equal(3d, check.Metrics["rmSpeechZeroLengthLines"]);
        Assert.Equal(VerifyOverall.Partial, VerifyReport.ComputeOverall(report.Checks));
    }

    [Fact]
    public async Task Report_json_does_not_leak_absolute_log_path_or_speech_text()
    {
        using var folder = new TempFolder();
        var path = WriteLog(
            folder,
            A11yLine(1, 12, HashA),
            "[A11ySpeech] t=2026-11-23T15:00:02Z len=0 hash=89abcdef seq=2",
            "私密台词-不应泄漏-12345");
        var report = new VerifyReport();

        await RpgMakerSpeechChecks.RunAsync(report, path);

        var json = ForgeJson.Serialize(report);
        Assert.DoesNotContain(folder.Root, json);
        Assert.DoesNotContain("AppData", json);
        Assert.DoesNotContain("私密台词", json);
        Assert.DoesNotContain("不应泄漏", json);
        using var document = JsonDocument.Parse(json);
        Assert.Equal("rm-speech", document.RootElement.GetProperty("checks")[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task Tail_read_marks_truncated()
    {
        using var folder = new TempFolder();
        var lines = Enumerable.Range(1, 200)
            .Select(seq => A11yLine(seq, len: 10, hash: HashOf(seq)))
            .ToArray();
        var path = WriteLog(folder, lines);

        var summary = await RpgMakerSpeechLogInspector.InspectAsync(path, maxBytes: 4096);

        Assert.True(summary.Truncated);
        Assert.True(summary.TotalLines > 0);
        Assert.True(summary.TotalLines < 200);
        Assert.Equal(summary.A11ySpeechLines, summary.TotalLines);
        Assert.Equal(summary.A11ySpeechLines, summary.ValidLines);
    }

    [Fact]
    public void Default_log_path_uses_game_directory()
    {
        var path = RpgMakerSpeechLogInspector.GetDefaultLogPath(@"C:\Games\Fivedays");

        Assert.Equal(Path.Combine(@"C:\Games\Fivedays", "GalA11ySpeech.log"), path);
        Assert.Throws<ArgumentException>(() => RpgMakerSpeechLogInspector.GetDefaultLogPath("  "));
    }

    private static string A11yLine(int seq, int len, string hash, string? timestamp = null)
        => $"[A11ySpeech] t={timestamp ?? "2026-11-23T15:00:00Z"} len={len} hash={hash} seq={seq}";

    private static string HashOf(int seq) => (seq + 0x1000).ToString("x8");

    private static string WriteLog(TempFolder folder, params string[] lines)
    {
        var path = Path.Combine(folder.Root, RpgMakerSpeechLogInspector.LogFileName);
        File.WriteAllLines(path, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }
}

using System.Text;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Verify.Models;
using GalA11yForge.Verify.Reporting;

namespace GalA11yForge.Verify.Tests;

public sealed class ReportWriterTests
{
    [Fact]
    public async Task Writes_json_and_markdown_with_required_sections()
    {
        using var fixture = new VerifyFixture();
        var verification = await fixture.RunAsync();
        Assert.True(verification.Ok, verification.Error?.Message);

        var outputDirectory = fixture.Temp.Sub("reports");
        var writer = new VerifyReportWriter(fixture.GameDir);
        var written = await writer.WriteAsync(verification.Value!, outputDirectory);

        Assert.True(written.Ok, written.Error?.Message);
        Assert.True(File.Exists(written.Value!.JsonPath));
        Assert.True(File.Exists(written.Value.MarkdownPath));

        var json = await File.ReadAllTextAsync(written.Value.JsonPath);
        Assert.Contains("\"artifact\": \"verify\"", json, StringComparison.Ordinal);
        Assert.Contains("\"overall\": \"pass\"", json, StringComparison.Ordinal);
        Assert.Contains("\"status\": \"pass\"", json, StringComparison.Ordinal);
        Assert.Contains("\"schemaVersion\": 1", json, StringComparison.Ordinal);

        var markdown = await File.ReadAllTextAsync(written.Value.MarkdownPath);
        Assert.Contains("## 检查结果", markdown, StringComparison.Ordinal);
        Assert.Contains("## 覆盖声明", markdown, StringComparison.Ordinal);
        Assert.Contains("## 未验证项", markdown, StringComparison.Ordinal);
        Assert.Contains("## 清理与还原", markdown, StringComparison.Ordinal);
        Assert.Contains("## 环境事实", markdown, StringComparison.Ordinal);
        Assert.Contains("## 指标", markdown, StringComparison.Ordinal);
        Assert.Contains("## 证据", markdown, StringComparison.Ordinal);
        Assert.Contains("skip 表示该项本次未验证，不是通过", markdown, StringComparison.Ordinal);

        var bytes = await File.ReadAllBytesAsync(written.Value.JsonPath);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
    }

    [Fact]
    public async Task Json_roundtrips_through_forge_json()
    {
        using var fixture = new VerifyFixture();
        var verification = await fixture.RunAsync();
        var outputDirectory = fixture.Temp.Sub("roundtrip");
        var written = await new VerifyReportWriter(fixture.GameDir)
            .WriteAsync(verification.Value!, outputDirectory);
        Assert.True(written.Ok);

        var json = await File.ReadAllTextAsync(written.Value!.JsonPath);
        var roundtrip = ForgeJson.Deserialize<VerifyReport>(json);

        Assert.NotNull(roundtrip);
        Assert.Equal(VerifyOverall.Pass, roundtrip!.Overall);
        Assert.Equal(17, roundtrip.Checks.Count);
        Assert.All(roundtrip.Checks, check => Assert.Equal(VerifyCheckStatus.Pass, check.Status));
        Assert.Equal(VerifyMode.Install, roundtrip.Mode);
    }

    [Fact]
    public async Task Refuses_to_write_into_game_directory()
    {
        using var fixture = new VerifyFixture();
        var verification = await fixture.RunAsync();
        var outputDirectory = Path.Combine(fixture.GameDir, "reports");
        var writer = new VerifyReportWriter(fixture.GameDir);

        var written = await writer.WriteAsync(verification.Value!, outputDirectory);

        Assert.False(written.Ok);
        Assert.Equal("E_GAME_WRITE_DENIED", written.Error!.Code);
        Assert.False(Directory.Exists(outputDirectory));
    }

    [Fact]
    public async Task Empty_unverified_uses_exact_phrase()
    {
        using var fixture = new VerifyFixture();
        var report = new VerifyReport
        {
            GeneratedAt = "2026-11-14T00:00:00+08:00",
            Overall = VerifyOverall.Pass,
            Checks = new List<VerifyCheck>
            {
                new()
                {
                    Id = "x-01",
                    Name = "示例检查",
                    Priority = VerifyPriority.P0,
                    Status = VerifyCheckStatus.Pass,
                    Detail = "ok",
                },
            },
        };

        var written = await new VerifyReportWriter().WriteAsync(report, fixture.Temp.Sub("empty"));
        Assert.True(written.Ok);

        var markdown = await File.ReadAllTextAsync(written.Value!.MarkdownPath);
        Assert.Contains("（无显式未验证项；这不等于全部已验证）", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rm-01", "RPG Maker 插件就位")]
    [InlineData("ts-01", "TyranoScript 插件就位")]
    [InlineData("b-01", "BepInEx 插件就位")]
    public async Task Coverage_declaration_follows_check_family(string checkId, string expectedCoverage)
    {
        using var fixture = new VerifyFixture();
        var report = new VerifyReport
        {
            GeneratedAt = "2026-11-23T00:00:00+08:00",
            Overall = VerifyOverall.Pass,
            Checks = new List<VerifyCheck>
            {
                new()
                {
                    Id = checkId,
                    Name = "示例检查",
                    Priority = VerifyPriority.P0,
                    Status = VerifyCheckStatus.Pass,
                    Detail = "ok",
                },
            },
        };

        var written = await new VerifyReportWriter().WriteAsync(
            report,
            fixture.Temp.Sub("coverage-" + checkId.Replace('-', '_')));
        Assert.True(written.Ok);

        var markdown = await File.ReadAllTextAsync(written.Value!.MarkdownPath);
        Assert.Contains(expectedCoverage, markdown, StringComparison.Ordinal);
        if (!checkId.StartsWith("b-", StringComparison.Ordinal))
        {
            Assert.DoesNotContain("BepInEx 插件就位", markdown, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Failed_check_is_rendered_as_fail_not_pass()
    {
        using var fixture = new VerifyFixture();
        File.Delete(fixture.LogPath);
        var verification = await fixture.RunAsync();
        Assert.Equal(VerifyOverall.Fail, verification.Value!.Overall);

        var outputDirectory = fixture.Temp.Sub("skips");
        var written = await new VerifyReportWriter(fixture.GameDir)
            .WriteAsync(verification.Value, outputDirectory);
        Assert.True(written.Ok);

        var markdown = await File.ReadAllTextAsync(written.Value!.MarkdownPath);
        Assert.Contains("| 失败 |", markdown, StringComparison.Ordinal);
        Assert.Contains("b-06", markdown, StringComparison.Ordinal);
        Assert.Contains("未通过", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("结论：**通过（离线检查全部通过）**", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Verify_and_write_combines_verification_and_rendering()
    {
        using var fixture = new VerifyFixture();
        var outputDirectory = fixture.Temp.Sub("combined");

        var written = await VerifyReportWriter.VerifyAndWriteAsync(fixture.Options(), outputDirectory);

        Assert.True(written.Ok, written.Error?.Message);
        Assert.True(File.Exists(written.Value!.JsonPath));
        Assert.True(File.Exists(written.Value.MarkdownPath));
        var json = await File.ReadAllTextAsync(written.Value.JsonPath, Encoding.UTF8);
        Assert.Contains("\"overall\": \"pass\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rollback_markdown_cleanup_section_uses_cli_rollback_counts()
    {
        using var fixture = new VerifyFixture();
        var report = new VerifyReport
        {
            GeneratedAt = "2026-11-24T00:00:00+08:00",
            Mode = VerifyMode.Rollback,
            Overall = VerifyOverall.Partial,
            Checks = new List<VerifyCheck>
            {
                new()
                {
                    Id = "r-rm-rollback",
                    Name = "RPG Maker 回滚",
                    Priority = VerifyPriority.P0,
                    Status = VerifyCheckStatus.Pass,
                    Detail = "还原 1 / 删除 3 / 清理目录 2 / 哈希不一致 0",
                    Evidence = new List<string> { "备份已清理：plugins.js" },
                },
                new()
                {
                    Id = "rm-speech",
                    Name = "RPG Maker 朗读日志",
                    Priority = VerifyPriority.P1,
                    Status = VerifyCheckStatus.Skip,
                    Detail = "回滚后不再验证朗读。",
                },
            },
            Unverified = new List<string> { "回滚后不再验证朗读（插件已移除）。" },
        };

        var written = await new VerifyReportWriter()
            .WriteAsync(report, fixture.Temp.Sub("cleanup-rollback-cli"));
        Assert.True(written.Ok, written.Error?.Message);

        var markdown = await File.ReadAllTextAsync(written.Value!.MarkdownPath);
        var section = CleanupSection(markdown);
        Assert.Contains("验证模式：回滚后检查", section, StringComparison.Ordinal);
        Assert.Contains(
            "回滚结果：还原 1 项 / 删除 3 项 / 清理目录 2 个 / 哈希不一致 0 项",
            section,
            StringComparison.Ordinal);
        Assert.Contains("是否已卸载/还原：是（回滚检查项已通过）", section, StringComparison.Ordinal);
        Assert.Contains("哈希一致性：通过（回滚结果未报告哈希不一致）", section, StringComparison.Ordinal);
        Assert.Contains("r-rm-rollback「RPG Maker 回滚」", section, StringComparison.Ordinal);
        Assert.DoesNotContain("不适用", section, StringComparison.Ordinal);
        Assert.DoesNotContain("未比对", section, StringComparison.Ordinal);
        Assert.DoesNotContain("（无）", section, StringComparison.Ordinal);
        Assert.DoesNotContain("未比对", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rollback_markdown_cleanup_section_reports_hash_mismatches()
    {
        using var fixture = new VerifyFixture();
        var report = new VerifyReport
        {
            GeneratedAt = "2026-11-24T00:00:00+08:00",
            Mode = VerifyMode.Rollback,
            Overall = VerifyOverall.Fail,
            Checks = new List<VerifyCheck>
            {
                new()
                {
                    Id = "r-ts-rollback",
                    Name = "TyranoScript 回滚",
                    Priority = VerifyPriority.P0,
                    Status = VerifyCheckStatus.Fail,
                    Detail = "还原 2 / 删除 0 / 清理目录 1 / 哈希不一致 1",
                },
            },
        };

        var written = await new VerifyReportWriter()
            .WriteAsync(report, fixture.Temp.Sub("cleanup-rollback-mismatch"));
        Assert.True(written.Ok);

        var markdown = await File.ReadAllTextAsync(written.Value!.MarkdownPath);
        var section = CleanupSection(markdown);
        Assert.Contains("哈希不一致 1 项", section, StringComparison.Ordinal);
        Assert.Contains("哈希一致性：未通过（存在哈希不一致）", section, StringComparison.Ordinal);
        Assert.Contains("是否已卸载/还原：否", section, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rollback_markdown_cleanup_section_uses_populated_cleanup_report()
    {
        using var fixture = new VerifyFixture();
        var report = new VerifyReport
        {
            GeneratedAt = "2026-11-24T00:00:00+08:00",
            Mode = VerifyMode.Rollback,
            Overall = VerifyOverall.Pass,
            Cleanup = new CleanupReport
            {
                Required = true,
                Uninstalled = true,
                Restored = new List<string> { "index.html 已还原" },
                HashMatch = true,
                Detail = "回滚后检查通过：还原 1 项，删除 0 项，哈希比对 1 项。",
            },
            Checks = new List<VerifyCheck>
            {
                new()
                {
                    Id = "r-01",
                    Name = "原有文件已还原",
                    Priority = VerifyPriority.P0,
                    Status = VerifyCheckStatus.Pass,
                    Detail = "1 个原文件已还原；哈希比对 1 项，0 项无可用安装前哈希。",
                    Metrics = new Dictionary<string, double> { ["restoredFiles"] = 1, ["restoreHashMismatches"] = 0 },
                },
            },
        };

        var written = await new VerifyReportWriter()
            .WriteAsync(report, fixture.Temp.Sub("cleanup-rollback-populated"));
        Assert.True(written.Ok);

        var markdown = await File.ReadAllTextAsync(written.Value!.MarkdownPath);
        var section = CleanupSection(markdown);
        Assert.Contains("回滚结果：还原 1 项 / 删除 0 项 / 清理目录 0 个 / 哈希不一致 0 项", section, StringComparison.Ordinal);
        Assert.Contains("是否已卸载/还原：是", section, StringComparison.Ordinal);
        Assert.Contains("哈希一致性：通过（已比对哈希全部一致）", section, StringComparison.Ordinal);
        Assert.Contains("index.html 已还原", section, StringComparison.Ordinal);
        Assert.Contains("r-01「原有文件已还原」", section, StringComparison.Ordinal);
        Assert.DoesNotContain("不适用", section, StringComparison.Ordinal);
        Assert.DoesNotContain("未比对", section, StringComparison.Ordinal);
        Assert.DoesNotContain("（无）", section, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rollback_markdown_cleanup_section_without_hash_comparison_does_not_say_unverified()
    {
        using var fixture = new VerifyFixture();
        var report = new VerifyReport
        {
            GeneratedAt = "2026-11-24T00:00:00+08:00",
            Mode = VerifyMode.Rollback,
            Overall = VerifyOverall.Partial,
            Cleanup = new CleanupReport
            {
                Required = true,
                Uninstalled = false,
                HashMatch = null,
                Detail = "回滚后检查未通过：还原 0 项，删除 0 项，1 项异常。",
            },
            Checks = new List<VerifyCheck>
            {
                new()
                {
                    Id = "r-01",
                    Name = "原有文件已还原",
                    Priority = VerifyPriority.P0,
                    Status = VerifyCheckStatus.Fail,
                    Detail = "readme.txt 未还原（文件缺失）",
                },
            },
        };

        var written = await new VerifyReportWriter()
            .WriteAsync(report, fixture.Temp.Sub("cleanup-rollback-nohash"));
        Assert.True(written.Ok);

        var markdown = await File.ReadAllTextAsync(written.Value!.MarkdownPath);
        var section = CleanupSection(markdown);
        Assert.Contains("未执行哈希比对", section, StringComparison.Ordinal);
        Assert.Contains("readme.txt 未还原", section, StringComparison.Ordinal);
        Assert.DoesNotContain("未比对", section, StringComparison.Ordinal);
        Assert.DoesNotContain("（无）", section, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_markdown_cleanup_section_says_install_completed()
    {
        using var fixture = new VerifyFixture();
        var report = new VerifyReport
        {
            GeneratedAt = "2026-11-24T00:00:00+08:00",
            Overall = VerifyOverall.Pass,
            Checks = new List<VerifyCheck>
            {
                new()
                {
                    Id = "b-01",
                    Name = "BepInEx 插件就位",
                    Priority = VerifyPriority.P0,
                    Status = VerifyCheckStatus.Pass,
                    Detail = "ok",
                },
            },
        };

        var written = await new VerifyReportWriter()
            .WriteAsync(report, fixture.Temp.Sub("cleanup-install"));
        Assert.True(written.Ok);

        var markdown = await File.ReadAllTextAsync(written.Value!.MarkdownPath);
        var section = CleanupSection(markdown);
        Assert.Contains("验证模式：安装后检查", section, StringComparison.Ordinal);
        Assert.Contains("安装已完成，回滚检查不适用", section, StringComparison.Ordinal);
        Assert.Contains("没有卸载/还原动作", section, StringComparison.Ordinal);
        Assert.DoesNotContain("（无）", section, StringComparison.Ordinal);
    }

    private static string CleanupSection(string markdown)
    {
        var start = markdown.IndexOf("## 清理与还原", StringComparison.Ordinal);
        Assert.True(start >= 0, "缺少「清理与还原」段");
        var end = markdown.IndexOf("## 环境事实", start, StringComparison.Ordinal);
        Assert.True(end > start, "「清理与还原」段后缺少「环境事实」段");
        return markdown[start..end];
    }
}

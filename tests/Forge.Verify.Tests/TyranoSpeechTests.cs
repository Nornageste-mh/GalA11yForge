using System.Security.Cryptography;
using System.Text;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Verify.Models;

namespace GalA11yForge.Verify.Tests;

public sealed class TyranoSpeechTests
{
    private const string PluginRelative = TyranoSpeechChecks.DefaultPluginRelativePath;
    private const string PluginContent = "/* GalA11y_Tyrano.js */\n(function(){/*a11y*/})();\n";
    private const string OriginalIndex =
        "<html><head><title>tyrano</title></head><body><div id=\"tyrano_base\"></div></body></html>";
    private const string HashA = "0123abcd";
    private const string HashB = "89abcdef";

    [Fact]
    public async Task Installed_game_with_matching_manifest_passes_all_checks()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        var logPath = WriteLog(gameDir, ValidLines(10));
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath));

        Assert.Equal(4, result.Checks.Count);
        Assert.False(result.HasFail);
        Assert.False(result.HasUnverified);
        Assert.All(result.Checks, check => Assert.Equal(VerifyCheckStatus.Pass, check.Status));
        Assert.Equal("ts-installed", result.Find("ts-installed")!.Id);
        Assert.Equal(VerifyPriority.P0, result.Find("ts-installed")!.Priority);
        Assert.Equal(VerifyPriority.P1, result.Find("ts-speech")!.Priority);
        Assert.Equal(VerifyOverall.Pass, VerifyReport.ComputeOverall(report.Checks));
        Assert.Empty(report.Unverified);
    }

    [Fact]
    public async Task Missing_plugin_with_manifest_fails_installed_check()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        File.Delete(Path.Combine(gameDir, PluginRelative.Replace('/', Path.DirectorySeparatorChar)));
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath: null));

        var check = result.Find("ts-installed")!;
        Assert.Equal(VerifyCheckStatus.Fail, check.Status);
        Assert.Equal(VerifyPriority.P0, check.Priority);
        Assert.Contains("插件文件不存在", check.Detail);
        Assert.Contains(PluginRelative, check.Detail);
        Assert.Equal(VerifyOverall.Fail, VerifyReport.ComputeOverall(report.Checks));
    }

    [Fact]
    public async Task Tampered_plugin_sha_mismatch_fails()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        WriteGame(gameDir, PluginRelative, PluginContent + "// tampered\n");
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath: null));

        var check = result.Find("ts-installed")!;
        Assert.Equal(VerifyCheckStatus.Fail, check.Status);
        Assert.Contains("SHA 与账本不一致", check.Detail);
        Assert.DoesNotContain(gameDir, check.Detail);
    }

    [Fact]
    public async Task Installed_without_manifest_is_unverified()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        WriteGame(gameDir, PluginRelative, PluginContent);
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath: null));

        var check = result.Find("ts-installed")!;
        Assert.Equal(VerifyCheckStatus.Skip, check.Status);
        Assert.Contains("没有安装账本", check.Detail);
        Assert.Contains(report.Unverified, text => text.StartsWith("ts-installed：", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Index_without_injection_tag_but_backup_present_fails_registered()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        WriteGame(gameDir, TyranoSpeechChecks.IndexHtmlRelativePath, OriginalIndex);
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath: null));

        var check = result.Find("ts-registered")!;
        Assert.Equal(VerifyCheckStatus.Fail, check.Status);
        Assert.Contains("补丁未生效", check.Detail);
    }

    [Fact]
    public async Task Injection_tag_without_backup_fails_registered()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        File.Delete(Path.Combine(gameDir, TyranoSpeechChecks.IndexHtmlBackupRelativePath));
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath: null));

        var check = result.Find("ts-registered")!;
        Assert.Equal(VerifyCheckStatus.Fail, check.Status);
        Assert.Contains("备份 index.html.gala11y.bak 不存在", check.Detail);
    }

    [Fact]
    public async Task Backup_sha_mismatch_fails_backup_check()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        WriteGame(gameDir, TyranoSpeechChecks.IndexHtmlBackupRelativePath, "<html>tampered backup</html>");
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath: null));

        var check = result.Find("ts-backup")!;
        Assert.Equal(VerifyCheckStatus.Fail, check.Status);
        Assert.Equal(VerifyPriority.P1, check.Priority);
        Assert.Contains("备份 SHA 与账本不一致", check.Detail);
    }

    [Fact]
    public async Task Missing_backup_with_manifest_fails_backup_check()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        File.Delete(Path.Combine(gameDir, TyranoSpeechChecks.IndexHtmlBackupRelativePath));
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath: null));

        var check = result.Find("ts-backup")!;
        Assert.Equal(VerifyCheckStatus.Fail, check.Status);
        Assert.Contains("备份文件 index.html.gala11y.bak 不存在", check.Detail);
    }

    [Fact]
    public async Task Empty_game_directory_is_all_unverified()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath: null));

        Assert.Equal(4, result.Checks.Count);
        Assert.All(result.Checks, check => Assert.Equal(VerifyCheckStatus.Skip, check.Status));
        Assert.Equal(VerifyOverall.PassWithSkips, VerifyReport.ComputeOverall(report.Checks));
        Assert.Equal(4, report.Unverified.Count);
    }

    [Fact]
    public async Task Rolled_back_manifest_skips_install_checks()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir, rolledBack: true);
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath: null));

        Assert.Equal(VerifyCheckStatus.Skip, result.Find("ts-installed")!.Status);
        Assert.Equal(VerifyCheckStatus.Skip, result.Find("ts-registered")!.Status);
        Assert.Equal(VerifyCheckStatus.Skip, result.Find("ts-backup")!.Status);
        Assert.Contains("已回滚", result.Find("ts-installed")!.Detail);
    }

    [Fact]
    public async Task Speech_log_zero_lines_is_unverified()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        var logPath = WriteLog(gameDir, Array.Empty<string>());
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath));

        var check = result.Find("ts-speech")!;
        Assert.Equal(VerifyCheckStatus.Skip, check.Status);
        Assert.Contains("为空", check.Detail);
        Assert.Contains(report.Unverified, text => text.StartsWith("ts-speech：", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Speech_log_without_marker_is_unverified()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        var logPath = WriteLog(gameDir, new[]
        {
            "[Info] tyrano boot",
            "[Info] backend=SAPI",
        });
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath));

        var check = result.Find("ts-speech")!;
        Assert.Equal(VerifyCheckStatus.Skip, check.Status);
        Assert.Contains("没有 [A11ySpeech] 行", check.Detail);
    }

    [Fact]
    public async Task Speech_log_all_zero_length_fails()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        var logPath = WriteLog(gameDir, new[]
        {
            A11yLine(1, 0, HashA),
            A11yLine(2, 0, HashB),
            A11yLine(3, 0, "0000beef"),
        });
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath));

        var check = result.Find("ts-speech")!;
        Assert.Equal(VerifyCheckStatus.Fail, check.Status);
        Assert.Contains("len 全是 0", check.Detail);
        Assert.Equal(3d, check.Metrics["tsSpeechZeroLengthLines"]);
        Assert.Equal(VerifyOverall.Partial, VerifyReport.ComputeOverall(report.Checks));
    }

    [Fact]
    public async Task Speech_log_bad_lines_are_unverified()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        var logPath = WriteLog(gameDir, new[]
        {
            "[A11ySpeech] t=oops len=5 hash=0123abcd seq=1",
            "[A11ySpeech] t=1730000000000 len=5 hash=zzzz seq=2",
            "[A11ySpeech] t=1730000000000 len=-1 hash=0123abcd seq=3",
        });
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath));

        var check = result.Find("ts-speech")!;
        Assert.Equal(VerifyCheckStatus.Skip, check.Status);
        Assert.Contains("有效行 0", check.Detail);
        Assert.Equal(3d, check.Metrics["tsSpeechBadLines"]);
    }

    [Fact]
    public async Task Speech_log_default_path_is_used_when_no_speech_log_option()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        WriteLog(gameDir, ValidLines(10));
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath: null));

        var check = result.Find("ts-speech")!;
        Assert.Equal(VerifyCheckStatus.Pass, check.Status);
        Assert.Equal(10d, check.Metrics["tsSpeechValidLines"]);
        Assert.Equal(10d, report.Metrics["tsSpeechTotalLines"]);
        Assert.Equal(10d, report.Metrics["tsSpeechUniqueHashes"]);
        Assert.Contains("gala11y-speech.log", check.Evidence[0]);
    }

    [Fact]
    public async Task Speech_log_with_repeats_and_zero_length_counts_correctly()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        var logPath = WriteLog(gameDir, new[]
        {
            A11yLine(1, 5, HashA),
            A11yLine(2, 6, HashA.ToUpperInvariant()),
            A11yLine(3, 7, HashA),
            A11yLine(4, 8, HashB),
            A11yLine(5, 0, HashA),
            A11yLine(6, 0, HashB),
        });
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath));

        var check = result.Find("ts-speech")!;
        Assert.Equal(VerifyCheckStatus.Pass, check.Status);
        Assert.Equal(4d, check.Metrics["tsSpeechValidLines"]);
        Assert.Equal(2d, check.Metrics["tsSpeechUniqueHashes"]);
        Assert.Equal(2d, check.Metrics["tsSpeechConsecutiveRepeats"]);
        Assert.Equal(2d, check.Metrics["tsSpeechZeroLengthLines"]);
    }

    [Fact]
    public async Task Report_json_does_not_leak_absolute_paths_or_speech_text()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        var logPath = WriteLog(gameDir, new[]
        {
            A11yLine(1, 12, HashA),
            A11yLine(2, 0, HashB),
            "私密台词-不应泄漏-12345",
        });
        var report = new VerifyReport();

        await TyranoSpeechChecks.RunAsync(report, Options(temp, gameDir, logPath));

        var json = ForgeJson.Serialize(report);
        Assert.DoesNotContain(temp.Root, json);
        Assert.DoesNotContain("AppData", json);
        Assert.DoesNotContain("私密台词", json);
        Assert.DoesNotContain("不应泄漏", json);
    }

    [Fact]
    public async Task Tyrano_and_rpgmaker_logs_are_isolated()
    {
        using var temp = new TempFolder();
        var rpgMakerStyle = WriteLog(
            temp.Root,
            "[A11ySpeech] t=2026-11-23T15:00:00Z len=5 hash=0123abcd seq=1");
        var tyranoStyle = WriteLog(
            temp.Root,
            A11yLine(1, 5, HashA),
            fileName: "tyrano.log");

        var tyranoSummary = await TyranoSpeechLogInspector.InspectAsync(rpgMakerStyle);
        var rpgSummary = await RpgMakerSpeechLogInspector.InspectAsync(tyranoStyle);

        Assert.Equal(0, tyranoSummary.ValidLines);
        Assert.Equal(1, tyranoSummary.BadLines);
        Assert.Equal(0, rpgSummary.ValidLines);
        Assert.Equal(1, rpgSummary.BadLines);
    }

    [Fact]
    public void Default_log_path_uses_game_directory()
    {
        var path = TyranoSpeechLogInspector.GetDefaultLogPath(@"C:\Games\TyranoDemo");

        Assert.Equal(Path.Combine(@"C:\Games\TyranoDemo", "gala11y-speech.log"), path);
        Assert.Throws<ArgumentException>(() => TyranoSpeechLogInspector.GetDefaultLogPath("  "));
    }

    [Fact]
    public async Task Real_format_manifest_maps_plugin_and_backup_shas()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath: null));

        var installed = result.Find("ts-installed")!;
        Assert.Equal(VerifyCheckStatus.Pass, installed.Status);
        Assert.Contains("SHA 与账本一致", installed.Detail);
        Assert.Contains(installed.Evidence, item => item.Contains(PluginRelative, StringComparison.Ordinal));

        var backup = result.Find("ts-backup")!;
        Assert.Equal(VerifyCheckStatus.Pass, backup.Status);
        Assert.Contains("备份 SHA 与账本一致", backup.Detail);
    }

    [Fact]
    public async Task Registered_sha_mismatch_fails_registered_check()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        WriteGame(
            gameDir,
            TyranoSpeechChecks.IndexHtmlRelativePath,
            InjectedIndex.Replace("</body>", "<!-- tampered --></body>", StringComparison.Ordinal));
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath: null));

        var check = result.Find("ts-registered")!;
        Assert.Equal(VerifyCheckStatus.Fail, check.Status);
        Assert.Contains("index.html SHA 与账本不一致", check.Detail);
    }

    [Fact]
    public async Task Legacy_files_manifest_is_still_tolerated()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        var legacy = new
        {
            schemaVersion = 1,
            kind = TyranoSpeechChecks.LegacyManifestKind,
            family = "tyranoscript",
            rolledBack = false,
            files = new object[]
            {
                new
                {
                    relativePath = PluginRelative,
                    action = "add",
                    sha256After = Sha(PluginContent),
                },
                new
                {
                    relativePath = TyranoSpeechChecks.IndexHtmlRelativePath,
                    action = "replace",
                    sha256Before = Sha(OriginalIndex),
                    sha256After = Sha(InjectedIndex),
                },
            },
        };
        WriteGame(
            gameDir,
            $"{TyranoSpeechChecks.ManifestDirectoryName}/{TyranoSpeechChecks.ManifestFileName}",
            ForgeJson.Serialize(legacy));
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath: null));

        Assert.Equal(VerifyCheckStatus.Pass, result.Find("ts-installed")!.Status);
        Assert.Equal(VerifyCheckStatus.Pass, result.Find("ts-backup")!.Status);
    }

    [Fact]
    public async Task Unknown_manifest_kind_is_unverified()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        WriteGame(
            gameDir,
            $"{TyranoSpeechChecks.ManifestDirectoryName}/{TyranoSpeechChecks.ManifestFileName}",
            ForgeJson.Serialize(new { schemaVersion = 1, kind = "gala11y.other/9", rolledBack = false }));
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath: null));

        var check = result.Find("ts-installed")!;
        Assert.Equal(VerifyCheckStatus.Skip, check.Status);
        Assert.Contains("kind 无法识别", check.Detail);
    }

    [Fact]
    public async Task Manifest_sha_conflict_fails_backup_check()
    {
        using var temp = new TempFolder();
        var gameDir = temp.Sub("game");
        InstallStandard(gameDir);
        var conflicting = new
        {
            schemaVersion = 1,
            kind = TyranoSpeechChecks.DeployManifestKind,
            indexHtmlRelativePath = TyranoSpeechChecks.IndexHtmlRelativePath,
            indexHtmlShaBefore = Sha(OriginalIndex),
            indexHtmlShaAfter = Sha(InjectedIndex),
            backupRelativePath = TyranoSpeechChecks.IndexHtmlBackupRelativePath,
            backupSha256 = Sha("<html>different baseline</html>"),
            rolledBack = false,
            newFiles = new object[]
            {
                new { relativePath = PluginRelative, sha256 = Sha(PluginContent), size = Encoding.UTF8.GetByteCount(PluginContent) },
            },
        };
        WriteGame(
            gameDir,
            $"{TyranoSpeechChecks.ManifestDirectoryName}/{TyranoSpeechChecks.ManifestFileName}",
            ForgeJson.Serialize(conflicting));
        var report = new VerifyReport();

        var result = await TyranoSpeechChecks.RunAsync(
            report,
            Options(temp, gameDir, logPath: null));

        var check = result.Find("ts-backup")!;
        Assert.Equal(VerifyCheckStatus.Fail, check.Status);
        Assert.Contains("账本自身不一致", check.Detail);
    }

    private static VerifyOptions Options(TempFolder temp, string gameDir, string? logPath) => new()
    {
        GameDirectory = gameDir,
        WorkspaceRoot = temp.Sub("ws"),
        SpeechLogPath = logPath,
    };

    private static string[] ValidLines(int count) => Enumerable
        .Range(1, count)
        .Select(seq => A11yLine(seq, len: 10 + seq, hash: (seq + 0x1000).ToString("x8")))
        .ToArray();

    private static string A11yLine(int seq, int len, string hash)
        => $"[A11ySpeech] t={1730000000000L + seq} len={len} hash={hash} seq={seq}";

    private static string WriteLog(string directory, string[] lines, string fileName = TyranoSpeechLogInspector.LogFileName)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        File.WriteAllLines(path, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private static string WriteLog(string directory, string line, string fileName = TyranoSpeechLogInspector.LogFileName)
        => WriteLog(directory, new[] { line }, fileName);

    private static void InstallStandard(string gameDir, bool rolledBack = false)
    {
        WriteGame(gameDir, PluginRelative, PluginContent);
        WriteGame(gameDir, TyranoSpeechChecks.IndexHtmlRelativePath, InjectedIndex);
        WriteGame(gameDir, TyranoSpeechChecks.IndexHtmlBackupRelativePath, OriginalIndex);

        var manifest = new
        {
            schemaVersion = 1,
            kind = TyranoSpeechChecks.DeployManifestKind,
            deploymentId = "dep-test",
            family = "tyranoscript",
            gamePath = gameDir,
            pluginName = "GalA11y_Tyrano",
            pluginVersion = "0.0.0-test",
            indexHtmlRelativePath = TyranoSpeechChecks.IndexHtmlRelativePath,
            indexHtmlShaBefore = Sha(OriginalIndex),
            indexHtmlShaAfter = Sha(InjectedIndex),
            injectedLine = "<script src=\"./data/others/gala11y/GalA11y_Tyrano.js\"></script>",
            backupRelativePath = TyranoSpeechChecks.IndexHtmlBackupRelativePath,
            backupSha256 = Sha(OriginalIndex),
            rolledBack,
            newFiles = new object[]
            {
                new
                {
                    relativePath = PluginRelative,
                    sha256 = Sha(PluginContent),
                    size = Encoding.UTF8.GetByteCount(PluginContent),
                },
            },
        };

        WriteGame(
            gameDir,
            $"{TyranoSpeechChecks.ManifestDirectoryName}/{TyranoSpeechChecks.ManifestFileName}",
            ForgeJson.Serialize(manifest));
    }

    private static string InjectedIndex => OriginalIndex.Replace(
        "</body>",
        "<script src=\"./data/others/gala11y/GalA11y_Tyrano.js\"></script>\n</body>",
        StringComparison.Ordinal);

    private static void WriteGame(string gameDir, string relativePath, string content)
    {
        var full = Path.Combine(gameDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(full, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string Sha(string content)
        => Convert.ToHexString(SHA256.HashData(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content)))
            .ToLowerInvariant();
}

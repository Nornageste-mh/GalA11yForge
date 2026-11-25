using System.Text;
using System.Text.Json;
using GalA11yForge.Core.Models;
using GalA11yForge.Adapters.Il2Cpp.Internal;

namespace GalA11yForge.Adapters.Il2Cpp.Tests;

/// <summary>
/// 自动 dump 的成功判定必须只看产物，不看 Il2CppDumper 的退出码：
/// 6.7.x 结尾的 Console.ReadKey 在重定向 stdin 下会抛异常，退出码可能是 -532462766，
/// 但 dump.cs 依然完整可用（SiliconHeart 实机反馈 B6）。
///
/// <para>
/// 用真实的子进程（假的 .cmd dumper）而不是 mock：退出码 1/0 必须真的从
/// <see cref="Il2CppAutoDumper.Produce"/> 的进程调用链里流出来，才能证明判定顺序正确。
/// </para>
/// </summary>
public sealed class AutoDumperTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "forge-il2cpp-autodump-tests",
        Guid.NewGuid().ToString("N"));

    public AutoDumperTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清不掉不影响断言结果。
        }
    }

    [Fact]
    public void Produce_NonZeroExitWithValidProduct_JudgedSuccessAndSaysExitCodeAbnormal()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var (context, layout) = PrepareGame(exitCode: 1, writeDump: true);

        var attempt = Il2CppAutoDumper.Produce(context, Il2CppOptions.From(context), layout, CancellationToken.None);

        Assert.True(attempt.Attempted);
        Assert.Null(attempt.Error);
        Assert.NotNull(attempt.DumpPath);
        Assert.True(File.Exists(attempt.DumpPath));
        Assert.True(new FileInfo(attempt.DumpPath!).Length >= 100 * 1024);

        // 关键口径：退出码非 0 时，note 必须明确说“退出码异常但产物有效”，不能让人误读成失败。
        Assert.NotNull(attempt.Note);
        Assert.Contains("Il2CppDumper 退出码 1 异常，但产物有效（dump.cs ", attempt.Note);
        Assert.Contains(" B，", attempt.Note);
        Assert.Contains("以产物为准", attempt.Note);
    }

    [Fact]
    public void Produce_ZeroExitWithValidProduct_ReportsNormalExitCode()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var (context, layout) = PrepareGame(exitCode: 0, writeDump: true);

        var attempt = Il2CppAutoDumper.Produce(context, Il2CppOptions.From(context), layout, CancellationToken.None);

        Assert.True(attempt.Attempted);
        Assert.NotNull(attempt.DumpPath);
        Assert.NotNull(attempt.Note);
        Assert.Contains("dumper 退出码 0", attempt.Note);
        Assert.DoesNotContain("异常", attempt.Note);
    }

    [Fact]
    public void Produce_NonZeroExitWithoutProduct_FailsWithDiagnostics()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var (context, layout) = PrepareGame(exitCode: 2, writeDump: false);

        var attempt = Il2CppAutoDumper.Produce(context, Il2CppOptions.From(context), layout, CancellationToken.None);

        Assert.True(attempt.Attempted);
        Assert.Null(attempt.DumpPath);
        Assert.NotNull(attempt.Error);
        Assert.Equal("产物缺失", attempt.Note);
        Assert.Contains("没有产出可用的 dump.cs", attempt.Error.Message);
        Assert.NotNull(attempt.Error.Details);
        Assert.Equal("2", attempt.Error.Details!["exitCode"]);
    }

    [Fact]
    public void Produce_TinyProduct_StillFailsEvenWithZeroExit()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var (context, layout) = PrepareGame(exitCode: 0, writeDump: true, payloadBytes: 4096);

        var attempt = Il2CppAutoDumper.Produce(context, Il2CppOptions.From(context), layout, CancellationToken.None);

        Assert.True(attempt.Attempted);
        Assert.Null(attempt.DumpPath);
        Assert.NotNull(attempt.Error);
        Assert.Equal("产物过小", attempt.Note);
        Assert.Contains("dump.cs 太小", attempt.Error.Message);
    }

    /// <summary>
    /// 造一个假的 IL2CPP 游戏目录 + 假 dumper 子进程。
    /// 假 dumper 是一个 .cmd：把预置的 payload 拷成 dump.cs，然后按指定退出码退出。
    /// </summary>
    private (GameContext Context, Il2CppLayout Layout) PrepareGame(int exitCode, bool writeDump, int payloadBytes = 160 * 1024)
    {
        var gameDirectory = Path.Combine(_root, "game");
        var workspaceRoot = Path.Combine(_root, "workspace");
        var dumperDirectory = Path.Combine(_root, "dumper");
        Directory.CreateDirectory(gameDirectory);
        Directory.CreateDirectory(workspaceRoot);
        Directory.CreateDirectory(dumperDirectory);

        var gameAssembly = Path.Combine(gameDirectory, "GameAssembly.dll");
        var metadata = Path.Combine(gameDirectory, "GameAssembly_Data", "il2cpp_data", "Metadata", "global-metadata.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(metadata)!);
        File.WriteAllBytes(gameAssembly, [0x4D, 0x5A]);
        File.WriteAllBytes(metadata, [0xAF, 0x1B, 0xB1, 0xFA]);

        if (writeDump)
        {
            var payload = new StringBuilder(payloadBytes);
            var line = "// <auto-generated> fake dump.cs for tests\n";
            while (payload.Length < payloadBytes)
            {
                payload.Append(line);
            }

            File.WriteAllText(
                Path.Combine(dumperDirectory, "dump-payload.cs"),
                payload.ToString(),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        var script = string.Join(
            "\r\n",
            "@echo off",
            "if not exist \"%~3\" mkdir \"%~3\"",
            writeDump ? "copy /y \"%~dp0dump-payload.cs\" \"%~3\\dump.cs\" >nul" : "rem no product on purpose",
            "exit /b " + exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture),
            string.Empty);
        var dumperPath = Path.Combine(dumperDirectory, "fake-il2cppdumper.cmd");
        File.WriteAllText(dumperPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var context = GameContext.Create(gameDirectory, workspaceRoot, "autodumptest");
        context.Profile = new ProfileDocument
        {
            Options =
            {
                ["il2cpp.dumperPath"] = JsonSerializer.SerializeToElement(dumperPath),
            },
        };

        var layout = new Il2CppLayout
        {
            GameDirectory = gameDirectory,
            GameAssemblyPath = gameAssembly,
            MetadataPath = metadata,
        };
        return (context, layout);
    }
}

using System.Text;
using System.Text.Json;
using GalA11yForge.Cli;

namespace GalA11yForge.Cli.Tests;

/// <summary>
/// forge auto 的一键流水线测试：全部用合成 Ren'Py 夹具（不是真实游戏），覆盖
/// dry-run、完整安装、重复执行幂等、人工确认节点与续跑、未知引擎、JSON 契约、取消。
/// 游戏目录只放在临时目录，绝不触碰 Steam。
/// </summary>
public sealed class AutoCommandTests : IDisposable
{
    private readonly List<string> _roots = new();

    [Fact]
    public void Parser_AutoFlags_AreAccepted()
    {
        var parsed = CommandLineParser.Parse(new[]
        {
            "auto", "--game", @"D:\games\g", "--resume", "--confirm", "--launch", "--no-rollback", "--yes", "--dry-run",
        });

        Assert.Null(parsed.Error);
        Assert.NotNull(parsed.Options);
        Assert.Equal(CliCommand.Auto, parsed.Options!.Command);
        Assert.True(parsed.Options.Resume);
        Assert.True(parsed.Options.Confirm);
        Assert.True(parsed.Options.Launch);
        Assert.True(parsed.Options.NoRollback);
        Assert.True(parsed.Options.Yes);
        Assert.True(parsed.Options.DryRun);
    }

    [Fact]
    public async Task Auto_WithoutGame_ReturnsArgumentError()
    {
        var (exit, stdout, _) = await RunForgeAsync("auto", "--json");

        Assert.Equal(2, exit);
        var json = ParseSingleJsonLine(stdout);
        Assert.False(json.GetProperty("ok").GetBoolean());
        Assert.Contains("--game", json.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Auto_DryRun_DoesNotWriteGameDirectory()
    {
        var fixture = NewRenpyFixture();
        var before = SnapshotFiles(fixture.GameDirectory);

        var (exit, stdout, stderr) = await RunForgeAsync(
            "auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace, "--dry-run");

        Assert.Equal(0, exit);
        Assert.Contains("dry-run", stdout, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, SnapshotFiles(fixture.GameDirectory));

        var statePath = Path.Combine(fixture.Workspace, "games", fixture.Slug, "auto", "state.json");
        Assert.True(File.Exists(statePath));
        using var state = JsonDocument.Parse(File.ReadAllText(statePath));
        Assert.Equal("dry_run_completed", state.RootElement.GetProperty("status").GetString());
        Assert.True(state.RootElement.GetProperty("dryRun").GetBoolean());

        var report = Path.Combine(fixture.Workspace, "reports", fixture.Slug, "auto-report.md");
        Assert.True(File.Exists(report));
        Assert.Contains("一键无障碍补丁流水线报告", File.ReadAllText(report));
        Assert.DoesNotContain("EXCEPTION", stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Auto_FullRun_InstallsAndReportsHumanAcceptance()
    {
        var fixture = NewRenpyFixture();

        var (exit, stdout, stderr) = await RunForgeAsync(
            "auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace);

        Assert.True(exit is 0 or 5, $"exit={exit}; stdout={stdout}; stderr={stderr}");
        Assert.True(
            Directory.Exists(Path.Combine(fixture.GameDirectory, "game", "a11y_platform"))
            || Directory.Exists(Path.Combine(fixture.GameDirectory, "game", "a11y_game")),
            "补丁覆盖层应已安装到 game/ 下。");

        var statePath = Path.Combine(fixture.Workspace, "games", fixture.Slug, "auto", "state.json");
        using var state = JsonDocument.Parse(File.ReadAllText(statePath));
        Assert.Equal("completed_with_todos", state.RootElement.GetProperty("status").GetString());
        Assert.Equal("succeeded", StageStatus(state.RootElement, "install"));
        Assert.Equal("succeeded", StageStatus(state.RootElement, "verify"));
        Assert.Equal(5, exit);

        var report = File.ReadAllText(Path.Combine(fixture.Workspace, "reports", fixture.Slug, "auto-report.md"));
        Assert.Contains("人工体验验收", report);
        Assert.Contains("自动通过 ≠ 玩家实际可读", report);
    }

    [Fact]
    public async Task Auto_ResumeAfterDryRun_RejectsModeMismatch()
    {
        var fixture = NewRenpyFixture();
        var dry = await RunForgeAsync("auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace, "--dry-run", "--json");
        Assert.Equal(0, dry.Exit);

        var (exit, stdout, _) = await RunForgeAsync(
            "auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace, "--resume", "--json");

        Assert.Equal(2, exit);
        var json = ParseSingleJsonLine(stdout);
        Assert.Contains("模式", json.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Auto_ResumeWithDifferentGame_IsRejected()
    {
        var fixture = NewRenpyFixture();
        Assert.Equal(0, (await RunForgeAsync(
            "auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace, "--dry-run")).Exit);

        var statePath = Path.Combine(fixture.Workspace, "games", fixture.Slug, "auto", "state.json");
        var state = File.ReadAllText(statePath);
        state = state.Replace(fixture.GameDirectory.Replace("\\", "\\\\", StringComparison.Ordinal), "D:\\\\games\\\\other", StringComparison.Ordinal);
        File.WriteAllText(statePath, state);

        var (exit, stdout, _) = await RunForgeAsync(
            "auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace, "--resume", "--json");

        Assert.Equal(2, exit);
        Assert.Contains("游戏与上次不一致", ParseSingleJsonLine(stdout).GetProperty("message").GetString());
    }

    [Fact]
    public async Task Auto_ConfirmGate_ResumeWithoutYes_StillStops()
    {
        var fixture = NewRenpyFixture();
        var first = await RunForgeAsync(
            "auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace, "--confirm");
        Assert.Equal(3, first.Exit);

        var second = await RunForgeAsync(
            "auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace, "--resume");
        Assert.Equal(3, second.Exit);
        Assert.False(Directory.Exists(Path.Combine(fixture.GameDirectory, "game", "a11y_platform")));

        var third = await RunForgeAsync(
            "auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace, "--resume", "--yes");
        Assert.True(third.Exit is 0 or 5, $"exit={third.Exit}; stderr={third.Stderr}");
    }

    [Fact]
    public async Task Auto_DependencyFailure_ThenResumeContinues()
    {
        var fixture = NewRenpyFixture();
        var exe = Path.Combine(fixture.GameDirectory, "SyntheticGal.exe");
        File.Delete(exe);

        var failed = await RunForgeAsync("auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace);
        Assert.Equal(3, failed.Exit); // 依赖阶段 WaitingForHuman

        File.WriteAllText(exe, string.Empty);
        var resumed = await RunForgeAsync(
            "auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace, "--resume");

        Assert.True(resumed.Exit is 0 or 5, $"exit={resumed.Exit}; stdout={resumed.Stdout}; stderr={resumed.Stderr}");
    }

    [Fact]
    public async Task Auto_PartialInstall_StopsForHumanInsteadOfSkipping()
    {
        var fixture = NewRenpyFixture();
        Assert.True((await RunForgeAsync(
            "auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace)).Exit is 0 or 5);

        async Task<string?> ScanStatus()
        {
            var scan = await RunForgeAsync("scan", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace,
                "--no-steam", "--json");
            Assert.Equal(0, scan.Exit);
            return ParseSingleJsonLine(scan.Stdout).GetProperty("data").GetProperty("games")[0].GetProperty("status").GetString();
        }

        Assert.Equal("patched", await ScanStatus());
        // 删除一个已安装的覆盖层文件 = 半装/被改动（只动补丁目录，不碰原游戏脚本）。
        var overlayDir = Path.Combine(fixture.GameDirectory, "game", "a11y_platform");
        Assert.True(Directory.Exists(overlayDir), "补丁覆盖层目录应已安装。");
        var overlayFile = Directory.GetFiles(overlayDir, "*", SearchOption.AllDirectories).First();
        File.Delete(overlayFile);
        Assert.Equal("partial_install", await ScanStatus());

        var (exit, stdout, _) = await RunForgeAsync(
            "auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace);

        Assert.Equal(3, exit);
        Assert.Contains("PF-08", stdout);
        Assert.Contains("不完整", stdout);
    }

    [Fact]
    public async Task Auto_RecoversInterruptedInstallTransactionBeforeReinstall()
    {
        var fixture = NewRenpyFixture();
        var workspace = new GalA11yForge.Core.Workspaces.ForgeWorkspace(fixture.Workspace, fixture.GameDirectory);
        workspace.EnsureCreated();
        var relative = "game/txn-recovery-probe.rpy";
        var bytes = "这是崩溃前写了一半的文件"u8.ToArray();
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        var begin = GalA11yForge.Core.Transactions.InstallTransaction.Begin(
            workspace,
            fixture.GameDirectory,
            "renpy",
            "dep-interrupted",
            null,
            new[]
            {
                new GalA11yForge.Core.Transactions.InstallTransactionEntry
                {
                    RelativePath = relative,
                    Action = GalA11yForge.Core.Models.DeployFileAction.Add,
                    ExistedBefore = false,
                    Sha256After = hash,
                    SizeAfter = bytes.LongLength,
                },
            });
        Assert.True(begin.Ok, begin.Error?.Message);
        var handle = begin.Value!;
        handle.BeforeWrite(relative);
        var target = Path.Combine(fixture.GameDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllBytes(target, bytes);
        handle.AfterWrite(relative, hash);
        handle.Dispose();

        var (exit, stdout, stderr) = await RunForgeAsync(
            "auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace);

        Assert.True(exit is 0 or 5, $"exit={exit}; stdout={stdout}; stderr={stderr}");
        Assert.False(File.Exists(target), "中断事务留下的新增文件应在预检时被恢复流程删除。");
        Assert.Empty(GalA11yForge.Core.Transactions.InstallTransaction.FindOpenForGame(workspace, fixture.GameDirectory));
        Assert.Contains("恢复", stdout);
    }

    [Fact]
    public async Task Auto_SecondRun_IsIdempotentAndSkipsReinstall()
    {
        var fixture = NewRenpyFixture();
        var first = await RunForgeAsync("auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace);
        Assert.True(first.Exit is 0 or 5);

        var (exit, _, _) = await RunForgeAsync("auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace);
        Assert.True(exit is 0 or 5);

        var statePath = Path.Combine(fixture.Workspace, "games", fixture.Slug, "auto", "state.json");
        using var state = JsonDocument.Parse(File.ReadAllText(statePath));
        Assert.Equal("skipped", StageStatus(state.RootElement, "install"));
        var install = state.RootElement.GetProperty("stages").EnumerateArray()
            .First(s => s.GetProperty("stage").GetString() == "install");
        Assert.Equal("already-installed", install.GetProperty("data").GetProperty("reason").GetString());

        // 第二跑仍必须真正验证，而不是把“跳过安装”当成“通过”。
        Assert.Equal("succeeded", StageStatus(state.RootElement, "verify"));
    }

    [Fact]
    public async Task Auto_ConfirmGate_StopsThenResumes()
    {
        var fixture = NewRenpyFixture();

        var (exit, stdout, _) = await RunForgeAsync(
            "auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace, "--confirm");
        Assert.Equal(3, exit);
        Assert.Contains("确认", stdout);
        Assert.False(Directory.Exists(Path.Combine(fixture.GameDirectory, "game", "a11y_platform")));

        var (resumeExit, _, resumeStderr) = await RunForgeAsync(
            "auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace, "--resume", "--yes");
        Assert.True(resumeExit is 0 or 5, $"exit={resumeExit}; stderr={resumeStderr}");

        var statePath = Path.Combine(fixture.Workspace, "games", fixture.Slug, "auto", "state.json");
        using var state = JsonDocument.Parse(File.ReadAllText(statePath));
        Assert.Equal(1, state.RootElement.GetProperty("resumeCount").GetInt32());
        Assert.Equal("succeeded", StageStatus(state.RootElement, "install"));
    }

    [Fact]
    public async Task Auto_ResumeWithoutState_ReturnsArgumentError()
    {
        var fixture = NewRenpyFixture();

        var (exit, stdout, _) = await RunForgeAsync(
            "auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace, "--resume", "--json");

        Assert.Equal(2, exit);
        var json = ParseSingleJsonLine(stdout);
        Assert.Contains("没有可恢复", json.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Auto_UnknownEngine_ReportsHumanPathWithoutInstalling()
    {
        var root = NewTempRoot();
        var game = Path.Combine(root, "MysteryGame");
        Directory.CreateDirectory(game);
        File.WriteAllBytes(Path.Combine(game, "mystery.exe"), new byte[64]);
        var workspace = Path.Combine(root, "workspace");

        var (exit, stdout, _) = await RunForgeAsync("auto", "--game", game, "--workspace", workspace);

        // 有 Ghidra 时可给出“人工分析兜底”路径（退出码 3）；没有时是 E_ENGINE_UNSUPPORTED（4）。
        Assert.True(exit is 3 or 4, $"未知引擎必须是需要人工或不支持，实际 exit={exit}; stdout={stdout}");
        var report = Path.Combine(workspace, "reports", "mysterygame", "auto-report.md");
        Assert.True(File.Exists(report), "未知引擎也必须给出完整报告与人工路径。");
        var markdown = File.ReadAllText(report);
        Assert.Contains("需要人工处理", markdown);
        Assert.Contains("没有内置适配器", markdown);
        Assert.Empty(Directory.GetFiles(game, "*", SearchOption.AllDirectories).Where(p => p.Contains("BepInEx", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task Auto_JsonMode_StdoutIsSingleJsonEnvelope()
    {
        var fixture = NewRenpyFixture();

        var (exit, stdout, _) = await RunForgeAsync(
            "auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace, "--dry-run", "--json");

        Assert.Equal(0, exit);
        var json = ParseSingleJsonLine(stdout);
        Assert.True(json.GetProperty("ok").GetBoolean());
        Assert.Equal("auto", json.GetProperty("command").GetString());
        var data = json.GetProperty("data");
        Assert.Equal(13, data.GetProperty("stages").GetArrayLength());
        Assert.Equal("dry_run_completed", data.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Auto_Cancelled_Returns130AndMarksState()
    {
        var fixture = NewRenpyFixture();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var (exit, _, _) = await RunForgeAsync(
            cts.Token,
            "auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace);

        Assert.Equal(130, exit);
        var statePath = Path.Combine(fixture.Workspace, "games", fixture.Slug, "auto", "state.json");
        using var state = JsonDocument.Parse(File.ReadAllText(statePath));
        Assert.Equal("cancelled", state.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Auto_AfterRollback_CanReinstallInsteadOfHalfInstallBlock()
    {
        var fixture = NewRenpyFixture();

        var first = await RunForgeAsync("auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace);
        Assert.True(first.Exit is 0 or 5, $"exit={first.Exit}; stderr={first.Stderr}");

        var rollback = await RunForgeAsync(
            "verify", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace, "--rollback", "--json");
        Assert.True(rollback.Exit == 0, $"rollback exit={rollback.Exit}; stdout={rollback.Stdout}; stderr={rollback.Stderr}");

        var reinstalled = await RunForgeAsync("auto", "--game", fixture.GameDirectory, "--workspace", fixture.Workspace);
        Assert.True(
            reinstalled.Exit is 0 or 5,
            $"回滚后重装不应被判成半装：exit={reinstalled.Exit}; stdout={reinstalled.Stdout}; stderr={reinstalled.Stderr}");
        Assert.DoesNotContain("PF-08", reinstalled.Stdout);

        var statePath = Path.Combine(fixture.Workspace, "games", fixture.Slug, "auto", "state.json");
        using var state = JsonDocument.Parse(File.ReadAllText(statePath));
        Assert.Equal("succeeded", StageStatus(state.RootElement, "install"));
    }

    // ---------- helpers ----------

    private async Task<(int Exit, string Stdout, string Stderr)> RunForgeAsync(params string[] args)
        => await RunForgeAsync(CancellationToken.None, args);

    private static async Task<(int Exit, string Stdout, string Stderr)> RunForgeAsync(
        CancellationToken cancellationToken,
        params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await CliApplication.RunAsync(args, stdout, stderr, cancellationToken);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static JsonElement ParseSingleJsonLine(string stdout)
    {
        var lines = stdout.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Single(lines);
        using var document = JsonDocument.Parse(lines[0]);
        return document.RootElement.Clone();
    }

    private static string StageStatus(JsonElement state, string stage)
        => state.GetProperty("stages").EnumerateArray()
            .First(s => s.GetProperty("stage").GetString() == stage)
            .GetProperty("status")
            .GetString()!;

    private static string[] SnapshotFiles(string directory)
        => Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(directory, path))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray()
            : Array.Empty<string>();

    private string NewTempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "forge-auto-cli-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        _roots.Add(root);
        return root;
    }

    private RenpyTestFixture NewRenpyFixture()
    {
        var root = NewTempRoot();
        var fixture = new RenpyTestFixture(root);
        fixture.Create();
        return fixture;
    }

    public void Dispose()
    {
        foreach (var root in _roots)
        {
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>合成 Ren'Py 安装目录（与 Forge.Adapters.Renpy.Tests 的夹具同构，不依赖真实游戏）。</summary>
    private sealed class RenpyTestFixture
    {
        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

        public RenpyTestFixture(string root)
        {
            Root = root;
            GameDirectory = Path.Combine(root, "installed", "SyntheticGal");
            Workspace = Path.Combine(root, "workspace");
        }

        public string Root { get; }

        public string GameDirectory { get; }

        public string Workspace { get; }

        public string Slug => "syntheticgal";

        public void Create()
        {
            Directory.CreateDirectory(Path.Combine(GameDirectory, "renpy"));
            Directory.CreateDirectory(Path.Combine(GameDirectory, "game"));
            Directory.CreateDirectory(Path.Combine(GameDirectory, "lib", "windows-i686"));
            Directory.CreateDirectory(Workspace);

            Write(Path.Combine(GameDirectory, "SyntheticGal.exe"), string.Empty);
            Write(Path.Combine(GameDirectory, "renpy", "vc_version.py"), "vc_version = 2187\n");
            Write(Path.Combine(GameDirectory, "renpy", "__init__.py"),
                """
                from renpy.vc_version import vc_version

                version_tuple = (6, 99, 12, 4, vc_version)
                version_name = "We get the job done."

                def version_only():
                    return ".".join(str(i) for i in version_tuple[:4])

                version = "Ren'Py " + version_only()
                """);
            Write(Path.Combine(GameDirectory, "lib", "windows-i686", "pythonw.exe"), string.Empty);
            Write(Path.Combine(GameDirectory, "renpy", "ast.py"),
                """
                class Say:
                    def execute(self):
                        if renpy.config.say_menu_text_filter:
                            filtered = renpy.config.say_menu_text_filter(text)
                        return filtered
                """);
            Write(Path.Combine(GameDirectory, "renpy", "config.py"),
                "say_menu_text_filter = None\ntts_function = None\nperiodic_callbacks = []\n");
            Write(Path.Combine(GameDirectory, "renpy", "display", "focus.py"), "focus_list = []\n");
            Write(Path.Combine(GameDirectory, "game", "script.rpy"),
                "label start:\n    \"synthetic line\"\n    return\n");

            var bytes = new byte[4096];
            var header = Encoding.ASCII.GetBytes("RPA-3.0 0000000000000000 00000000\n");
            header.CopyTo(bytes, 0);
            File.WriteAllBytes(Path.Combine(GameDirectory, "game", "archive.rpa"), bytes);
        }

        private static void Write(string path, string text)
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, text.Replace("\r\n", "\n", StringComparison.Ordinal), Utf8NoBom);
        }
    }
}

using System.Text.Json;
using GalA11yForge.Cli;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Cli.Tests;

/// <summary>
/// A1/A5 回归：install --reuse-build（--no-regenerate）跳过生成与构建直接装已有产物；
/// --reuse 在没有 forge.manifest.json 时退化为正常构建并给 warning，而不是 E_GENERATE_STALE。
/// </summary>
public sealed class ReuseBuildCommandTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "forge-cli-tests", Guid.NewGuid().ToString("N"));
    private readonly string _game;
    private readonly string _workspace;

    public ReuseBuildCommandTests()
    {
        Directory.CreateDirectory(_root);
        _game = Path.Combine(_root, "FakeGame");
        var managed = Path.Combine(_game, "FakeGame_Data", "Managed");
        Directory.CreateDirectory(managed);
        File.WriteAllBytes(Path.Combine(_game, "UnityPlayer.dll"), new byte[1_000_000]);
        File.WriteAllBytes(Path.Combine(managed, "Assembly-CSharp.dll"), new byte[200_000]);
        _workspace = Path.Combine(_root, "ws");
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
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Parser_ReuseBuildAliases_AreParsed()
    {
        var direct = CommandLineParser.Parse(["install", "--game", _game, "--reuse-build"]);
        Assert.NotNull(direct.Options);
        Assert.True(direct.Options!.ReuseBuild);
        Assert.False(direct.Options.Reuse);

        var alias = CommandLineParser.Parse(["install", "--game", _game, "--no-regenerate"]);
        Assert.NotNull(alias.Options);
        Assert.True(alias.Options!.ReuseBuild);
    }

    [Fact]
    public void Parser_UnknownOptionHint_ListsReuseBuildAndNoRegenerate()
    {
        var parsed = CommandLineParser.Parse(["install", "--game", _game, "--reusex"]);

        Assert.NotNull(parsed.Error);
        Assert.Contains("--reuse-build", parsed.Error!.Suggestion ?? "");
        Assert.Contains("--no-regenerate", parsed.Error.Suggestion ?? "");
    }

    [Fact]
    public async Task Install_ReuseBuildWithReuse_ReturnsArgumentError()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await CliApplication.RunAsync(
            ["install", "--game", _game, "--workspace", _workspace, "--reuse-build", "--reuse"], stdout, stderr);

        Assert.Equal(ExitCodes.ArgumentError, exitCode);
        Assert.Contains("E_ARG_INVALID", stderr.ToString());
        Assert.Contains("不能同时用", stderr.ToString());
    }

    [Fact]
    public async Task Build_ReuseBuild_ReturnsArgumentError()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await CliApplication.RunAsync(
            ["build", "--game", _game, "--workspace", _workspace, "--reuse-build"], stdout, stderr);

        Assert.Equal(ExitCodes.ArgumentError, exitCode);
        Assert.Contains("E_ARG_INVALID", stderr.ToString());
        Assert.Contains("只能和 install 一起用", stderr.ToString());
    }

    [Fact]
    public async Task Install_ReuseBuild_DryRun_InstallsStageBuildResult()
    {
        var dll = CreateArtifact("StagePlugin.dll", 1024);
        WriteStageBuildJson(dll, _workspace, _game);

        var (exitCode, stdout, stderr) = await RunInstallAsync("--dry-run", "--json");

        Assert.True(exitCode == ExitCodes.Success, stderr);
        var envelope = ParseEnvelope(stdout);
        Assert.True(envelope.GetProperty("ok").GetBoolean());
        var data = envelope.GetProperty("data");
        Assert.True(data.GetProperty("reusedBuild").GetBoolean());
        Assert.True(data.GetProperty("dryRun").GetBoolean());
        Assert.Equal(Path.GetFullPath(dll), data.GetProperty("artifacts")[0].GetString());
    }

    [Fact]
    public async Task Install_ReuseBuild_NoStageBuildJson_FallsBackToNewestWorkBuildDirectory()
    {
        var workDir = Path.Combine(_workspace, "work", "build-20260101-120000-abcdef12");
        Directory.CreateDirectory(workDir);
        var dll = Path.Combine(workDir, "WorkPlugin.dll");
        File.WriteAllBytes(dll, new byte[512]);

        var (exitCode, stdout, stderr) = await RunInstallAsync("--dry-run", "--json");

        Assert.True(exitCode == ExitCodes.Success, stderr);
        Assert.Contains("改用最新的构建目录", stderr.ToString());
        var data = ParseEnvelope(stdout).GetProperty("data");
        Assert.True(data.GetProperty("reusedBuild").GetBoolean());
        Assert.Equal(Path.GetFullPath(dll), data.GetProperty("artifacts")[0].GetString());
    }

    [Fact]
    public async Task Install_ReuseBuild_NoArtifacts_ReturnsArtifactInvalid()
    {
        WriteStageBuildJson(Path.Combine(_root, "artifacts", "gone.dll"), _workspace, _game);

        var (exitCode, stdout, _) = await RunInstallAsync("--json");

        Assert.Equal(ExitCodes.PartialSuccess, exitCode);
        var envelope = ParseEnvelope(stdout);
        Assert.Equal("E_ARTIFACT_INVALID", envelope.GetProperty("code").GetString());
        Assert.Contains("forge build", envelope.GetProperty("suggestion").GetString());
    }

    [Fact]
    public async Task Install_ReuseBuild_WithoutBuildResult_ReturnsArtifactInvalid()
    {
        var (exitCode, stdout, _) = await RunInstallAsync("--json");

        Assert.Equal(ExitCodes.PartialSuccess, exitCode);
        var envelope = ParseEnvelope(stdout);
        Assert.Equal("E_ARTIFACT_INVALID", envelope.GetProperty("code").GetString());
        Assert.Contains("没有可用的 04-build/build.json", envelope.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Install_ReuseBuild_DeploysExistingArtifact_WhenBepInExPackageAvailable()
    {
        var bepInExZip = TryFindBepInExPackage();
        if (bepInExZip is null)
        {
            // 干净克隆里 tools/bepinex*/*.zip 被 .gitignore 忽略；没有离线包时只跑 dry-run 路径。
            return;
        }

        var dll = CreateArtifact("ManualHookPlugin.dll", 2048);
        WriteStageBuildJson(dll, _workspace, _game);

        var (exitCode, stdout, stderr) = await RunInstallAsync("--json", "--bepinex", bepInExZip);

        Assert.True(exitCode == ExitCodes.Success, $"exit={exitCode}; stdout={stdout}; stderr={stderr}");
        var envelope = ParseEnvelope(stdout);
        Assert.True(envelope.GetProperty("ok").GetBoolean());
        var data = envelope.GetProperty("data");
        Assert.True(data.GetProperty("reusedBuild").GetBoolean());
        Assert.False(data.GetProperty("dryRun").GetBoolean());
        Assert.True(File.Exists(Path.Combine(_game, "BepInEx", "plugins", "ManualHookPlugin.dll")));
    }

    private async Task<(int ExitCode, string Stdout, string Stderr)> RunInstallAsync(params string[] extra)
    {
        var args = new List<string> { "install", "--game", _game, "--workspace", _workspace, "--reuse-build" };
        args.AddRange(extra);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = await CliApplication.RunAsync(args.ToArray(), stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    private string CreateArtifact(string fileName, int size)
    {
        // 部署器只接受工作区内的构建产物（E_PATH_UNSAFE 防线），所以夹具放在 <workspace>/work 下。
        var directory = Path.Combine(_workspace, "work", "build-fixture");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    private void WriteStageBuildJson(string artifactPath, string workspace, string game)
    {
        var slug = PipelineCommands.SlugFrom(game);
        var stage = Path.Combine(workspace, "games", slug, "04-build");
        Directory.CreateDirectory(stage);
        File.WriteAllText(
            Path.Combine(stage, "build.json"),
            JsonSerializer.Serialize(new
            {
                outputDirectory = Path.GetDirectoryName(artifactPath),
                artifacts = new[] { artifactPath },
                logPath = (string?)null,
                metadata = new Dictionary<string, string> { ["version"] = "0.1.0.0" },
            }));
    }

    private static JsonElement ParseEnvelope(string stdout)
    {
        var line = stdout
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Last(line => line.StartsWith('{'));
        return JsonDocument.Parse(line).RootElement;
    }

    /// <summary>本机开发/发布目录里的真 BepInEx 离线包；干净克隆没有（.gitignore）→ 测试跳过部署段。</summary>
    private static string? TryFindBepInExPackage()
    {
        var fromEnv = Environment.GetEnvironmentVariable("FORGE_BEPINEX_ZIP");
        if (!string.IsNullOrWhiteSpace(fromEnv) && File.Exists(fromEnv))
        {
            return Path.GetFullPath(fromEnv);
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 8 && directory is not null; depth++, directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "tools", "bepinex", "BepInEx_win_x64_5.4.23.5.zip");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}

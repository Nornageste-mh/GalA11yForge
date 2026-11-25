using GalA11yForge.Cli;

namespace GalA11yForge.Cli.Tests;

/// <summary>
/// 真实生成器链路的 A1/A5 回归：用 tests/fixtures/fake-game-unity-mono 合成 Unity Mono 夹具
/// 跑完整 analyze → plan → generate（夹具由 make-fixture.ps1 生成、默认 .gitignore 不提交，
/// 干净克隆里没有时这些用例直接跳过）。
/// </summary>
public sealed class UserHooksFixtureTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "forge-cli-tests", Guid.NewGuid().ToString("N"));

    public UserHooksFixtureTests()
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
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task Generate_WithForce_PreservesUserHooksAndBacksUpOnlyGeneratedEdits()
    {
        if (!TryCreateFixtureGame(out var game))
        {
            return;
        }

        var workspace = Path.Combine(_root, "ws");

        var (firstExit, _, firstErr) = await RunForgeAsync(["generate", "--game", game, "--workspace", workspace]);
        Assert.True(firstExit == ExitCodes.Success, firstErr);

        var projectDirectory = Path.Combine(workspace, "games", PipelineCommands.SlugFrom(game), "03-generate");
        var userHook = Path.Combine(projectDirectory, "Hooks", "User", "Hook_Custom.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(userHook)!);
        await File.WriteAllTextAsync(userHook, "// A1: 用户钩子内容");
        await File.AppendAllTextAsync(Path.Combine(projectDirectory, "Plugin.cs"), "\n// hand edit\n");

        var (exitCode, stdout, stderr) = await RunForgeAsync(["generate", "--game", game, "--workspace", workspace, "--force"]);

        Assert.True(exitCode == ExitCodes.Success, stderr);
        Assert.Equal("// A1: 用户钩子内容", await File.ReadAllTextAsync(userHook));
        Assert.Contains("[保留] 发现 1 个用户钩子文件", stdout);
        Assert.Contains("[保留] 已恢复 1 个用户钩子文件", stdout);

        // 手改的生成文件进了备份；用户钩子绝不能被挪进 backup/generate-edits。
        var backupRoot = Path.Combine(workspace, "backup", "generate-edits");
        var backups = Directory.GetDirectories(backupRoot);
        var backup = Assert.Single(backups);
        var backedUpFiles = Directory.EnumerateFiles(backup, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(backup, path))
            .ToList();
        Assert.Contains(backedUpFiles, path => path.Replace('\\', '/').EndsWith("Plugin.cs", StringComparison.Ordinal));
        Assert.DoesNotContain(backedUpFiles, path => path.Replace('\\', '/').Contains("Hooks/User", StringComparison.OrdinalIgnoreCase));

        // 生成工程仍是「SDK 默认通配」：没有逐文件 Compile 项，Hooks/User/**/*.cs 会随工程一起编译。
        var csproj = Path.Combine(projectDirectory, "Game.A11y.csproj");
        Assert.True(File.Exists(csproj), csproj);
        var csprojText = await File.ReadAllTextAsync(csproj);
        Assert.Contains("<Project Sdk=\"Microsoft.NET.Sdk\">", csprojText);
        Assert.DoesNotContain("<Compile Remove", csprojText);
        Assert.DoesNotContain("<Compile Include=\"Hooks", csprojText);
    }

    [Fact]
    public async Task Generate_WithoutForce_WithManifestAndUserHooks_DoesNotReportGenerateEdits()
    {
        if (!TryCreateFixtureGame(out var game))
        {
            return;
        }

        var workspace = Path.Combine(_root, "ws");
        var (firstExit, _, firstErr) = await RunForgeAsync(["generate", "--game", game, "--workspace", workspace]);
        Assert.True(firstExit == ExitCodes.Success, firstErr);

        var projectDirectory = Path.Combine(workspace, "games", PipelineCommands.SlugFrom(game), "03-generate");
        var userHook = Path.Combine(projectDirectory, "Hooks", "User", "Hook_Custom.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(userHook)!);
        await File.WriteAllTextAsync(userHook, "// A1: 用户钩子内容");

        // 有账本 + 只有用户新增文件：普通生成（不加 --force）不得报“生成工程被手改”。
        var (exitCode, stdout, stderr) = await RunForgeAsync(["generate", "--game", game, "--workspace", workspace]);

        Assert.True(exitCode == ExitCodes.Success, $"stdout={stdout} stderr={stderr}");
        Assert.DoesNotContain("E_GENERATE_EDITS", stdout + stderr);
        Assert.True(File.Exists(userHook));
    }

    [Fact]
    public async Task BuildReuse_WithoutManifest_DegradesToNormalBuildWithWarning()
    {
        if (!TryCreateFixtureGame(out var game))
        {
            return;
        }

        var workspace = Path.Combine(_root, "ws");
        var (firstExit, _, firstErr) = await RunForgeAsync(["generate", "--game", game, "--workspace", workspace]);
        Assert.True(firstExit == ExitCodes.Success, firstErr);
        var manifest = Path.Combine(workspace, "games", PipelineCommands.SlugFrom(game), "03-generate", "forge.manifest.json");
        Assert.True(File.Exists(manifest));
        File.Delete(manifest);

        var (exitCode, stdout, stderr) = await RunForgeAsync(["build", "--game", game, "--workspace", workspace, "--reuse", "--json"]);

        // A5：没有账本不再 E_GENERATE_STALE，而是 warning + 退化正常构建。
        Assert.DoesNotContain("E_GENERATE_STALE", stdout + stderr);
        Assert.Contains("没有生成账本", stderr);
        Assert.Contains("退化为正常构建", stderr);
        Assert.True(exitCode == ExitCodes.Success || exitCode == ExitCodes.ArgumentError || exitCode == ExitCodes.DependencyMissing || exitCode == ExitCodes.PartialSuccess, stderr);
    }

    private async Task<(int ExitCode, string Stdout, string Stderr)> RunForgeAsync(string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = await CliApplication.RunAsync(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    private bool TryCreateFixtureGame(out string game)
    {
        game = string.Empty;
        var fixture = FindFixtureDirectory();
        if (fixture is null)
        {
            return false;
        }

        game = Path.Combine(_root, "game");
        CopyDirectory(fixture, game);
        return true;
    }

    private static string? FindFixtureDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 8 && directory is not null; depth++, directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "tests", "fixtures", "fake-game-unity-mono");
            if (File.Exists(Path.Combine(candidate, "fixture-manifest.json")))
            {
                return candidate;
            }
        }

        return null;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}

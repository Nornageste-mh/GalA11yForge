using System.Text.Json;

namespace GalA11yForge.Cli.Tests;

/// <summary>
/// 0.2.87 批评轮修复：未安装补丁时 verify 必须以非 0 结束（E_NOT_INSTALLED → 退出码 3），
/// 不能再以 0 退出并提示“跳过安装后自检”。否则脚本和 AI 会把空跑当成验收通过。
/// </summary>
public sealed class VerifyCommandTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "forge-cli-tests", Guid.NewGuid().ToString("N"));
    private readonly string _game;

    public VerifyCommandTests()
    {
        Directory.CreateDirectory(_root);
        _game = Path.Combine(_root, "FakeGame");
        var managed = Path.Combine(_game, "FakeGame_Data", "Managed");
        Directory.CreateDirectory(managed);
        File.WriteAllBytes(Path.Combine(_game, "UnityPlayer.dll"), new byte[1_000_000]);
        File.WriteAllBytes(Path.Combine(managed, "Assembly-CSharp.dll"), new byte[200_000]);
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
    public async Task Verify_WhenPatchNotInstalled_ReturnsDependencyErrorWithNotInstalledCode()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await CliApplication.RunAsync(
            ["verify", "--game", _game, "--workspace", Path.Combine(_root, "ws")], stdout, stderr);

        Assert.Equal(ExitCodes.DependencyMissing, exitCode);
        var errorText = stderr.ToString();
        Assert.Contains("补丁尚未安装", errorText);
        Assert.Contains("E_NOT_INSTALLED", errorText);
        Assert.Contains("forge install", errorText);
        Assert.DoesNotContain("跳过安装后自检", errorText);
    }

    [Fact]
    public async Task Verify_WhenPatchNotInstalled_Json_ReturnsFailureEnvelope()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await CliApplication.RunAsync(
            ["verify", "--game", _game, "--workspace", Path.Combine(_root, "ws"), "--json"], stdout, stderr);

        Assert.Equal(ExitCodes.DependencyMissing, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());
        var lastLine = stdout.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Last();
        using var document = JsonDocument.Parse(lastLine);
        var root = document.RootElement;
        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal("verify", root.GetProperty("command").GetString());
        Assert.Equal("E_NOT_INSTALLED", root.GetProperty("code").GetString());
        Assert.Contains("补丁尚未安装", root.GetProperty("message").GetString());
        Assert.True(root.TryGetProperty("data", out var data));
        Assert.False(data.GetProperty("installed").GetBoolean());
    }

    [Fact]
    public async Task Help_ExplainsVerifyNotInstalledError()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await CliApplication.RunAsync(["--help"], stdout, stderr);

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Contains("E_NOT_INSTALLED", stdout.ToString());
        Assert.Contains("先 forge install", stdout.ToString());
    }
}

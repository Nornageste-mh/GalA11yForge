using System.Text.Json;

namespace GalA11yForge.Cli.Tests;

public sealed class DiagnoseAndDoctorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "forge-cli-tests", Guid.NewGuid().ToString("N"));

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
    public async Task Diagnose_WithoutGameOrSavedGames_ReturnsArgumentError()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await CliApplication.RunAsync(["diagnose", "--workspace", _root], stdout, stderr);

        Assert.Equal(ExitCodes.ArgumentError, exitCode);
        Assert.Contains("工作区里还没有保存的游戏", stderr.ToString());
    }

    [Fact]
    public async Task Diagnose_WithSavedSlug_WritesJsonAndMarkdownBriefs()
    {
        Directory.CreateDirectory(Path.Combine(_root, "games", "demo"));
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await CliApplication.RunAsync(["diagnose", "--workspace", _root], stdout, stderr);

        Assert.Contains(exitCode, new[] { ExitCodes.Success, ExitCodes.PartialSuccess });
        var reportDirectory = Path.Combine(_root, "reports", "demo");
        Assert.True(File.Exists(Path.Combine(reportDirectory, "repair-brief.json")));
        Assert.True(File.Exists(Path.Combine(reportDirectory, "REPAIR.md")));
        Assert.Contains("修复简报", stdout.ToString());
        Assert.Contains("REPAIR.md", stdout.ToString());
    }

    [Fact]
    public async Task Diagnose_Json_PrintsSingleParseableEnvelope()
    {
        Directory.CreateDirectory(Path.Combine(_root, "games", "demo"));
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await CliApplication.RunAsync(["diagnose", "--workspace", _root, "--json"], stdout, stderr);

        Assert.Contains(exitCode, new[] { ExitCodes.Success, ExitCodes.PartialSuccess });
        var text = stdout.ToString().Trim();
        var lastLine = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()).Last();
        using var document = JsonDocument.Parse(lastLine);
        Assert.Equal("diagnose", document.RootElement.GetProperty("command").GetString());
        Assert.True(document.RootElement.TryGetProperty("data", out var data));
        Assert.True(data.TryGetProperty("blocking", out _));
        Assert.Equal(string.Empty, stderr.ToString());
    }

    [Fact]
    public async Task Doctor_ListsSpeechBackendAndFrameworkSourceChecks()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        _ = await CliApplication.RunAsync(["doctor", "--workspace", _root], stdout, stderr);

        var text = stdout.ToString();
        Assert.Contains("speech-backend", text);
        Assert.Contains("framework-source", text);
        Assert.Contains("Tolk", text);
    }

    [Fact]
    public async Task Help_MentionsReuseDiagnoseAndNewExitCodeMeaning()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await CliApplication.RunAsync(["--help"], stdout, stderr);

        Assert.Equal(ExitCodes.Success, exitCode);
        var text = stdout.ToString();
        Assert.Contains("diagnose", text);
        Assert.Contains("--reuse", text);
        Assert.Contains("E_GENERATE_STALE", text);
        // 备份位置从工程内 _edits_backup 改到 <工作区>/backup/generate-edits/（避免被 csproj 通配编译）。
        Assert.Contains("backup/generate-edits", text);
        Assert.Contains("generate 没有 --reuse", text);
    }
}

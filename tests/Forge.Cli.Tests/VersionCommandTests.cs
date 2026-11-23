using System.Text.Json;
using GalA11yForge.Core;

namespace GalA11yForge.Cli.Tests;

/// <summary>
/// R6-08：forge version 及 --version 加 --json 时必须输出纯 JSON，不能把 --json 静默忽略。
/// </summary>
public sealed class VersionCommandTests
{
    [Fact]
    public async Task VersionCommand_Json_PrintsOnlyOneJsonLine()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await CliApplication.RunAsync(["version", "--json"], stdout, stderr);

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());
        using var document = JsonDocument.Parse(ReadSingleJsonLine(stdout));
        var root = document.RootElement;
        Assert.True(root.GetProperty("ok").GetBoolean());
        Assert.Equal("forge", root.GetProperty("product").GetString());
        Assert.Equal(ForgeInfo.ProductName, root.GetProperty("productName").GetString());
        Assert.Equal(ForgeInfo.Version, root.GetProperty("version").GetString());
        Assert.Equal(ForgeInfo.ProductNameChinese, root.GetProperty("chineseName").GetString());
    }

    [Fact]
    public async Task VersionFlag_Json_PrintsOnlyOneJsonLine()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await CliApplication.RunAsync(["--version", "--json"], stdout, stderr);

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());
        using var document = JsonDocument.Parse(ReadSingleJsonLine(stdout));
        Assert.Equal(ForgeInfo.Version, document.RootElement.GetProperty("version").GetString());
    }

    [Fact]
    public async Task VersionPlainText_UnchangedAndReadable()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await CliApplication.RunAsync(["version"], stdout, stderr);

        Assert.Equal(ExitCodes.Success, exitCode);
        var text = stdout.ToString();
        Assert.Contains(ForgeInfo.ProductName, text);
        Assert.Contains(ForgeInfo.Version, text);
        Assert.Contains(ForgeInfo.ProductNameChinese, text);
        Assert.DoesNotContain('{', text);
    }

    [Fact]
    public async Task Help_MentionsVersionJson()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await CliApplication.RunAsync(["--help"], stdout, stderr);

        Assert.Equal(ExitCodes.Success, exitCode);
        var text = stdout.ToString();
        Assert.Contains("version", text);
        Assert.Contains("纯 JSON", text);
        Assert.Contains("chineseName", text);
    }

    private static string ReadSingleJsonLine(StringWriter stdout)
    {
        var lines = stdout.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .ToArray();
        Assert.Single(lines);
        return lines[0];
    }
}

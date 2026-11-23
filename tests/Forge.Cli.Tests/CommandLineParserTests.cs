namespace GalA11yForge.Cli.Tests;

public sealed class CommandLineParserTests
{
    [Fact]
    public void ExpandsEnvironmentVariablesInPathOptions()
    {
        var parsed = CommandLineParser.Parse(["plan", "--game", @"%TEMP%\game-dir", "--workspace", @"%TEMP%\ws-dir"]);

        Assert.Null(parsed.Error);
        var expected = Environment.ExpandEnvironmentVariables(@"%TEMP%\game-dir");
        Assert.Equal(expected, parsed.Options!.GamePath);
        Assert.Equal(Environment.ExpandEnvironmentVariables(@"%TEMP%\ws-dir"), parsed.Options.WorkspacePath);
    }
    [Fact]
    public void UndefinedEnvironmentVariableInPath_ReturnsArgumentError()
    {
        var parsed = CommandLineParser.Parse(["plan", "--workspace", @"%GALA11Y_UNDEFINED_VAR%\ws"]);

        Assert.NotNull(parsed.Error);
        Assert.Equal("E_ARG_INVALID", parsed.Error!.Code);
        Assert.Contains("环境变量没有展开", parsed.Error.Message);
    }

    [Fact]
    public void ParsesReuseFlagOnBuild()
    {
        var parsed = CommandLineParser.Parse(["build", "--game", @"C:\games\demo", "--reuse"]);

        Assert.Null(parsed.Error);
        Assert.NotNull(parsed.Options);
        Assert.Equal(CliCommand.Build, parsed.Options!.Command);
        Assert.True(parsed.Options.Reuse);
        Assert.Equal(@"C:\games\demo", parsed.Options.GamePath);
    }

    [Fact]
    public void ParsesDiagnoseCommand()
    {
        var parsed = CommandLineParser.Parse(["diagnose", "--workspace", @"C:\ws"]);

        Assert.Null(parsed.Error);
        Assert.Equal(CliCommand.Diagnose, parsed.Options!.Command);
        Assert.Equal(@"C:\ws", parsed.Options.WorkspacePath);
    }

    [Fact]
    public void HelpForDiagnoseIsRecognized()
    {
        var parsed = CommandLineParser.Parse(["diagnose", "--help"]);

        Assert.True(parsed.HelpRequested);
        Assert.Equal(CliCommand.Diagnose, parsed.Options!.Command);
    }

    [Fact]
    public void UnknownOptionMentionsReuseInSuggestion()
    {
        var parsed = CommandLineParser.Parse(["build", "--reusex"]);

        Assert.NotNull(parsed.Error);
        Assert.Contains("--reuse", parsed.Error!.Suggestion ?? string.Empty);
    }

    [Fact]
    public void UnknownCommandMentionsDiagnoseInSuggestion()
    {
        var parsed = CommandLineParser.Parse(["diag"]);

        Assert.NotNull(parsed.Error);
        Assert.Contains("diagnose", parsed.Error!.Suggestion ?? string.Empty);
    }

    [Fact]
    public async Task ReuseOnNonBuildCommandIsRejectedByApplication()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await CliApplication.RunAsync(["detect", "--game", @"C:\games\demo", "--reuse"], stdout, stderr);

        Assert.Equal(ExitCodes.ArgumentError, exitCode);
        Assert.Contains("--reuse 只能和 build 或 install", stderr.ToString());
    }

    [Fact]
    public async Task ReuseWithForceIsRejectedByApplication()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await CliApplication.RunAsync(
            ["build", "--game", @"C:\games\demo", "--reuse", "--force"],
            stdout,
            stderr);

        Assert.Equal(ExitCodes.ArgumentError, exitCode);
        Assert.Contains("不能同时用", stderr.ToString());
    }
    [Fact]
    public void ParsesAllowMissingHookFlagOnPlan()
    {
        var parsed = CommandLineParser.Parse(["plan", "--game", @"C:\games\demo", "--allow-missing-hook"]);

        Assert.Null(parsed.Error);
        Assert.True(parsed.Options!.AllowMissingHook);
        Assert.Equal(CliCommand.Plan, parsed.Options.Command);
    }

    [Fact]
    public async Task AllowMissingHookOnDetectIsRejectedByApplication()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await CliApplication.RunAsync(
            ["detect", "--game", @"C:\games\demo", "--allow-missing-hook"],
            stdout,
            stderr);

        Assert.Equal(ExitCodes.ArgumentError, exitCode);
        Assert.Contains("--allow-missing-hook 只能和", stderr.ToString());
    }
}
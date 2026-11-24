using GalA11yForge.Gui.Core;

namespace GalA11yForge.Gui.Tests;

/// <summary>GUI 不经过 shell，路径里的 %VAR% / $env:VAR 必须由界面自己展开。</summary>
public sealed class EnvironmentPathExpansionTests
{
    private const string CmdVar = "GALA11Y_GUI_TEST_CMD";
    private const string PowerShellVar = "GALA11Y_GUI_TEST_PS";

    [Fact]
    public void ExpandsCmdStyleVariable()
    {
        var previous = Environment.GetEnvironmentVariable(CmdVar);
        var temp = Path.Combine(Path.GetTempPath(), "gala11y-gui-cmd");
        Environment.SetEnvironmentVariable(CmdVar, temp);
        try
        {
            var expanded = EnvironmentPathExpansion.Expand(@"%GALA11Y_GUI_TEST_CMD%\GalA11yForge");
            Assert.Equal(Path.Combine(temp, "GalA11yForge"), expanded);
        }
        finally
        {
            Environment.SetEnvironmentVariable(CmdVar, previous);
        }
    }

    [Fact]
    public void ExpandsPowerShellStyleVariable()
    {
        var previous = Environment.GetEnvironmentVariable(PowerShellVar);
        var temp = Path.Combine(Path.GetTempPath(), "gala11y-gui-ps");
        Environment.SetEnvironmentVariable(PowerShellVar, temp);
        try
        {
            Assert.Equal(
                Path.Combine(temp, "GalA11yForge"),
                EnvironmentPathExpansion.Expand("$env:GALA11Y_GUI_TEST_PS\\GalA11yForge"));
            Assert.Equal(
                Path.Combine(temp, "GalA11yForge"),
                EnvironmentPathExpansion.Expand("${env:GALA11Y_GUI_TEST_PS}\\GalA11yForge"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(PowerShellVar, previous);
        }
    }

    [Fact]
    public void UndefinedVariableIsLeftUntouched()
    {
        Assert.Equal(
            @"$env:GALA11Y_GUI_TEST_UNDEFINED\ws",
            EnvironmentPathExpansion.Expand(@"$env:GALA11Y_GUI_TEST_UNDEFINED\ws"));
        Assert.Equal(
            @"%GALA11Y_GUI_TEST_UNDEFINED%\ws",
            EnvironmentPathExpansion.Expand(@"%GALA11Y_GUI_TEST_UNDEFINED%\ws"));
    }

    [Fact]
    public void EmptyValueStaysEmpty()
    {
        Assert.Equal(string.Empty, EnvironmentPathExpansion.Expand(string.Empty));
        Assert.Null(EnvironmentPathExpansion.Expand(null));
    }
}

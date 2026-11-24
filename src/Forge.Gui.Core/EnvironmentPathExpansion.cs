using System.Text.RegularExpressions;

namespace GalA11yForge.Gui.Core;

/// <summary>
/// GUI 输入框里的路径展开：支持 cmd 的 <c>%LOCALAPPDATA%\GalA11yForge</c>
/// 与 PowerShell 的 <c>$env:LOCALAPPDATA\GalA11yForge</c>（含 <c>${env:NAME}</c>）。
/// GUI 不经过 shell，必须自己展开；未定义的变量原样保留，由 CLI 报参数错误。
/// </summary>
public static class EnvironmentPathExpansion
{
    private static readonly Regex PowerShellEnvPattern = new(
        @"\$\{?env:([A-Za-z_][A-Za-z0-9_]*)\}?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string? Expand(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        var expanded = Environment.ExpandEnvironmentVariables(value);
        return PowerShellEnvPattern.Replace(
            expanded,
            match => Environment.GetEnvironmentVariable(match.Groups[1].Value) ?? match.Value);
    }
}

using System.Globalization;
using System.Text.RegularExpressions;

namespace GalA11yForge.Gui.Core;

/// <summary>从 forge auto stderr 解析出的实时阶段进度。</summary>
public sealed record AutoStageProgress(
    int Index,
    int Total,
    string StageId,
    string Phase,
    string Message)
{
    public int Percent
    {
        get
        {
            if (Total <= 0)
            {
                return 0;
            }

            var completed = string.Equals(Phase, "running", StringComparison.OrdinalIgnoreCase)
                ? Math.Max(0, Index - 1)
                : Index;
            var pct = (int)Math.Round(completed * 100.0 / Total);
            return Math.Clamp(pct, 0, 100);
        }
    }

    public string FormatStatusLine()
        => $"[{Index}/{Total} · {Percent}%] {Message}";
}

/// <summary>解析 CLI `forge auto` 输出到 stderr 的 `[forge:stage i/n id phase] 文案` 实时进度行。</summary>
public static class AutoProgressParser
{
    private static readonly Regex Pattern = new(
        @"^\[forge:stage\s+(?<index>\d+)/(?<total>\d+)\s+(?<stage>[a-zA-Z0-9_-]+)\s+(?<phase>[a-zA-Z0-9_-]+)\]\s*(?<msg>.*)$",
        RegexOptions.Compiled);

    public static bool TryParse(string? line, out AutoStageProgress? progress)
    {
        progress = null;
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        var match = Pattern.Match(line.Trim());
        if (!match.Success)
        {
            return false;
        }

        if (!int.TryParse(match.Groups["index"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index)
            || !int.TryParse(match.Groups["total"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var total)
            || total <= 0
            || index <= 0)
        {
            return false;
        }

        progress = new AutoStageProgress(
            Math.Min(index, total),
            total,
            match.Groups["stage"].Value,
            match.Groups["phase"].Value,
            match.Groups["msg"].Value.Trim());
        return true;
    }
}

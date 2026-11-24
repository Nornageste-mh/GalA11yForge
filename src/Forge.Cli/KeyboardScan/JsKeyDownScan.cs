using System.Globalization;
using System.Text.RegularExpressions;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Cli.KeyboardScan;

/// <summary>
/// JS 里的 keydown 键位扫描（RPG Maker 插件与 Tyrano 插件共用）：
/// 只在“确实注册了 keydown 监听”的文件里找 keyCode/which 数字判断与 event.key 字面量，
/// 产出低置信度绑定；数字无法映射常见键名时保留 KeyCode&lt;N&gt;，不猜。
/// </summary>
internal static class JsKeyDownScan
{
    /// <summary>每文件最多展开的键数，避免个别插件（宏/输入法封装）刷屏。</summary>
    public const int DefaultMaxPerFile = 24;

    private static readonly Regex KeyDownMarkerPattern = new(
        @"(?i)(?:addEventListener|\.on)\s*\(\s*['""]keydown['""]|onkeydown\s*=\s*|['""]keydown['""]\s*:|keydown\s*:\s*function",
        RegexOptions.CultureInvariant);

    private static readonly Regex KeyCodePattern = new(
        @"(?:keyCode|which)\s*(?:===|==|!==|!=|:)\s*(?<code>\d{1,3})",
        RegexOptions.CultureInvariant);

    private static readonly Regex DomKeyPattern = new(
        @"(?:event|e|evt)\s*\.\s*key\s*(?:===|==)\s*['""](?<key>[^'""\r\n]{1,16})['""]",
        RegexOptions.CultureInvariant);

    /// <summary>扫描一段 JS 文本里 keydown 监听的键位；返回新增绑定数。seen 用于跨文件去重。</summary>
    public static int Scan(
        string text,
        string evidencePath,
        string source,
        double confidence,
        KeyboardSurfaceReport report,
        ISet<string> seen,
        int maxPerFile = DefaultMaxPerFile)
    {
        if (!KeyDownMarkerPattern.IsMatch(text))
        {
            return 0;
        }

        var added = 0;
        var codes = new SortedSet<int>();
        foreach (Match match in KeyCodePattern.Matches(text))
        {
            if (int.TryParse(match.Groups["code"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code)
                && code is >= 1 and <= 255)
            {
                codes.Add(code);
            }
        }

        foreach (var code in codes)
        {
            var known = KeyNameNormalizer.FromKeyCode(code);
            var binding = new KeyboardBinding
            {
                Key = known ?? "KeyCode" + code.ToString(CultureInfo.InvariantCulture),
                Action = "keydown-handler",
                Source = source,
                EvidencePath = evidencePath,
                Confidence = known is null ? Math.Max(0.5, confidence - 0.05) : confidence,
                Note = known is null
                    ? $"JS keydown 监听里判断 keyCode {code}（未映射到常见键名，保留原始编号）"
                    : $"JS keydown 监听里判断 keyCode {code}",
            };
            if (AddBinding(report, binding, seen))
            {
                added++;
            }

            if (added >= maxPerFile)
            {
                return added;
            }
        }

        foreach (Match match in DomKeyPattern.Matches(text))
        {
            var raw = match.Groups["key"].Value;
            var key = KeyNameNormalizer.Normalize(raw);
            if (string.IsNullOrEmpty(key) || key.Length > 16)
            {
                continue;
            }

            var binding = new KeyboardBinding
            {
                Key = key,
                Action = "keydown-handler",
                Source = source,
                EvidencePath = evidencePath,
                Confidence = Math.Min(0.6, confidence + 0.05),
                Note = $"JS keydown 监听里判断 event.key === '{raw}'",
            };
            if (AddBinding(report, binding, seen))
            {
                added++;
            }

            if (added >= maxPerFile)
            {
                break;
            }
        }

        return added;
    }

    /// <summary>按 (来源, 键, 动作, 证据文件) 去重后加入报告；返回是否真的新增。</summary>
    internal static bool AddBinding(KeyboardSurfaceReport report, KeyboardBinding binding, ISet<string> seen)
    {
        var signature = string.Join(
            '|',
            binding.Source,
            binding.Key,
            binding.Action,
            binding.EvidencePath ?? string.Empty);
        if (!seen.Add(signature))
        {
            return false;
        }

        report.Bindings.Add(binding);
        return true;
    }
}

using System.Text.RegularExpressions;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Core.Keyboard;

/// <summary>
/// 面向 HTML5/Electron/NW.js 引擎（GameCreator、WebGAL 等）的只读 JS 按键占用扫描器。
/// 扫描 index.html、script.js 及少量顶层/脚本目录 .js 文件中的 keyCode / e.key / e.code / Keyboard.F* 常量，
/// 填充 <see cref="KeyboardSurfaceReport"/>，供 <see cref="HotkeyAllocator"/> 自动跳过游戏已占用按键。
/// </summary>
public static partial class JsKeyScanner
{
    private const int MaxFilesToScan = 32;
    private const long MaxFileBytes = 4 * 1024 * 1024;

    private static readonly Dictionary<int, string> KeyCodeMap = new()
    {
        [9] = "Tab",
        [13] = "Enter",
        [27] = "Esc",
        [32] = "Space",
        [37] = "Left",
        [38] = "Up",
        [39] = "Right",
        [40] = "Down",
        [112] = "F1",
        [113] = "F2",
        [114] = "F3",
        [115] = "F4",
        [116] = "F5",
        [117] = "F6",
        [118] = "F7",
        [119] = "F8",
        [120] = "F9",
        [121] = "F10",
        [122] = "F11",
        [123] = "F12",
        [187] = "=",
        [189] = "-",
        [192] = "`",
    };

    public static KeyboardSurfaceReport ScanDirectory(
        string gameRoot,
        IEnumerable<string>? engineDefaults = null,
        string sourceLabel = "js-keydown")
    {
        var report = new KeyboardSurfaceReport();
        if (engineDefaults is not null)
        {
            foreach (var def in engineDefaults)
            {
                if (!string.IsNullOrWhiteSpace(def))
                {
                    report.EngineDefaults.Add(def);
                }
            }
        }

        if (string.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot))
        {
            return report;
        }

        var files = CollectCandidateJsFiles(gameRoot);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scannedCount = 0;

        foreach (var file in files)
        {
            if (scannedCount >= MaxFilesToScan)
            {
                break;
            }

            try
            {
                var info = new FileInfo(file);
                if (!info.Exists || info.Length == 0 || info.Length > MaxFileBytes)
                {
                    continue;
                }

                scannedCount++;
                var text = File.ReadAllText(file);
                var rel = Path.GetRelativePath(gameRoot, file);
                ScanText(text, rel, sourceLabel, report, seen);
            }
            catch
            {
                // 只读扫描单个文件失败不影响整体
            }
        }

        report.RebuildOccupiedKeys();
        report.Notes.Add($"静态只读扫描了 {scannedCount} 个 HTML/JS 脚本文件，发现 {report.OccupiedKeys.Count} 个疑似游戏占用键。");
        return report;
    }

    internal static void ScanText(
        string text,
        string evidencePath,
        string sourceLabel,
        KeyboardSurfaceReport report,
        HashSet<string> seen)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        // 1) e.key === "F2" / e.code == 'KeyF' / event.key === "="
        foreach (Match m in KeyStringRegex().Matches(text))
        {
            var raw = m.Groups[1].Value;
            var norm = NormalizeJsKeyToken(raw);
            if (norm is not null && seen.Add(norm))
            {
                report.Bindings.Add(new KeyboardBinding
                {
                    Key = norm,
                    Action = "game-js-key",
                    Source = sourceLabel,
                    EvidencePath = evidencePath,
                    Confidence = 0.7,
                    Note = $"静态扫描命中 {m.Value.Trim()}",
                });
            }
        }

        // 2) keyCode === 113 / which == 114
        foreach (Match m in NumericKeyCodeRegex().Matches(text))
        {
            if (int.TryParse(m.Groups[1].Value, out var code)
                && KeyCodeMap.TryGetValue(code, out var mapped)
                && seen.Add(mapped))
            {
                report.Bindings.Add(new KeyboardBinding
                {
                    Key = mapped,
                    Action = "game-js-keycode",
                    Source = sourceLabel,
                    EvidencePath = evidencePath,
                    Confidence = 0.65,
                    Note = $"静态扫描命中 keyCode={code}",
                });
            }
        }

        // 3) Laya/GameCreator Keyboard.F2 / Keyboard.ENTER / Keyboard.ESCAPE
        foreach (Match m in LayaKeyboardRegex().Matches(text))
        {
            var raw = m.Groups[1].Value;
            var norm = NormalizeJsKeyToken(raw);
            if (norm is not null && seen.Add(norm))
            {
                report.Bindings.Add(new KeyboardBinding
                {
                    Key = norm,
                    Action = "game-laya-keyboard",
                    Source = sourceLabel,
                    EvidencePath = evidencePath,
                    Confidence = 0.75,
                    Note = $"静态扫描命中 {m.Value.Trim()}",
                });
            }
        }
    }

    private static List<string> CollectCandidateJsFiles(string gameRoot)
    {
        var result = new List<string>();
        var directNames = new[] { "index.html", "script.js", "main.js", "game.js" };
        foreach (var name in directNames)
        {
            var full = Path.Combine(gameRoot, name);
            if (File.Exists(full))
            {
                result.Add(full);
            }
        }

        // 浅层扫描 assets/ / js/ / src/ 下的非混淆或入口 JS
        var subDirs = new[] { "assets", "asset", "js", "src", "game" };
        foreach (var sub in subDirs)
        {
            var dir = Path.Combine(gameRoot, sub);
            if (!Directory.Exists(dir))
            {
                continue;
            }

            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.js", SearchOption.TopDirectoryOnly))
                {
                    if (!result.Contains(file, StringComparer.OrdinalIgnoreCase))
                    {
                        result.Add(file);
                    }
                }
            }
            catch
            {
                // 忽略无权限目录
            }
        }

        return result;
    }

    private static string? NormalizeJsKeyToken(string raw)
    {
        var norm = HotkeyAllocator.NormalizeKey(raw);
        if (norm.Length == 0)
        {
            return null;
        }

        // 仅收录明确的功能键、控制键与常用快捷键符号，避免把无关单字母误判成全键盘占用
        if (norm.Length == 2 && norm[0] == 'F' && char.IsAsciiDigit(norm[1]))
        {
            return norm;
        }

        if (norm.Length == 3 && norm[0] == 'F' && norm[1] == '1' && norm[2] is >= '0' and <= '2')
        {
            return norm;
        }

        return norm switch
        {
            "ENTER" or "ESC" or "SPACE" or "TAB" or "UP" or "DOWN" or "LEFT" or "RIGHT" or "=" or "-" or "`" => norm,
            _ => null,
        };
    }

    [GeneratedRegex(@"(?:key|code)\s*===?\s*['""]([A-Za-z0-9_=+-`]{1,16})['""]", RegexOptions.Compiled)]
    private static partial Regex KeyStringRegex();

    [GeneratedRegex(@"(?:keyCode|which)\s*===?\s*(\d{1,3})\b", RegexOptions.Compiled)]
    private static partial Regex NumericKeyCodeRegex();

    [GeneratedRegex(@"\bKeyboard\.(F(?:1[0-2]|[1-9])|ENTER|ESCAPE|SPACE|TAB|UP|DOWN|LEFT|RIGHT)\b", RegexOptions.Compiled)]
    private static partial Regex LayaKeyboardRegex();
}

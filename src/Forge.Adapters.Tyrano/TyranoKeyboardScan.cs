using System.Globalization;
using System.Text.RegularExpressions;
using GalA11yForge.Core.Keyboard;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Adapters.Tyrano;

/// <summary>
/// TyranoScript 键盘面静态扫描：
/// 1) <c>data/system/KeyConfig.js</c>（TyranoBuilder/v5+ 的 <c>__tyrano_key_config.key</c>）
///    与 <c>KeyConfig.tjs</c> / <c>Config.tjs</c>（经典 TJS 的 KeyConfig 赋值）里的键位映射；
/// 2) <c>tyrano/plugins</c>、<c>data/others</c> 下 JS 的 keydown/keyCode；
/// 3) <c>data/scenario/*.ks</c> 的 <c>[key]</c> 标签。
/// Electron 打包版（resources/app）与普通目录版都覆盖；读不到时写 Unscannable，不猜。
/// </summary>
public static class TyranoKeyboardScan
{
    private const int ConfigMaxBytes = 1024 * 1024;
    private const int ScriptMaxBytes = 512 * 1024;
    private const int MaxBindings = 220;
    private const int MaxScenarioFiles = 400;
    private const int MaxPluginFiles = 60;

    private static readonly Regex JsKeyBlockPattern = new(
        @"""key""\s*:\s*\{(?<body>[^}]*)\}",
        RegexOptions.CultureInvariant);

    private static readonly Regex JsKeyEntryPattern = new(
        @"""(?<code>\d{1,3})""\s*:\s*""(?<action>[A-Za-z_][A-Za-z0-9_]*)""",
        RegexOptions.CultureInvariant);

    private static readonly Regex NumberActionPattern = new(
        @"['""]?(?<code>\d{1,3})['""]?\s*[:=]\s*['""](?<action>[A-Za-z_][A-Za-z0-9_]*)['""]",
        RegexOptions.CultureInvariant);

    private static readonly Regex ActionVirtualKeyPattern = new(
        @"(?<action>[A-Za-z_][A-Za-z0-9_]*)\s*[:=]\s*['""](?<vk>VK_[A-Za-z0-9_]+)['""]",
        RegexOptions.CultureInvariant);

    private static readonly Regex VirtualKeyActionPattern = new(
        @"['""](?<vk>VK_[A-Za-z0-9_]+)['""]\s*=>?\s*['""]?(?<action>[A-Za-z_][A-Za-z0-9_]*)['""]?",
        RegexOptions.CultureInvariant);

    private static readonly Regex BracketActionVirtualKeyPattern = new(
        @"\[\s*['""](?<action>[A-Za-z_][A-Za-z0-9_]*)['""]\s*\]\s*=\s*['""](?<vk>VK_[A-Za-z0-9_]+)['""]",
        RegexOptions.CultureInvariant);

    private static readonly Regex MouseBlockPattern = new(
        @"""mouse""\s*:\s*\{(?<body>[^}]*)\}",
        RegexOptions.CultureInvariant);

    private static readonly Regex MouseEntryPattern = new(
        @"""(?<name>[a-z_]+)""\s*:\s*""(?<action>[A-Za-z_][A-Za-z0-9_]*)""",
        RegexOptions.CultureInvariant);

    private static readonly Regex KeyTagPattern = new(
        @"\[key\b(?<attrs>[^\]]*)\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex AttrPattern = new(
        @"(?<name>[A-Za-z_][A-Za-z0-9_.-]*)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value2>[^']*)'|(?<value3>[^\s\]]+))",
        RegexOptions.CultureInvariant);

    /// <summary>扫描一个 TyranoScript 游戏目录（含 resources/app 打包布局），返回键盘面。</summary>
    public static KeyboardSurfaceReport Scan(string gameDirectory)
    {
        var report = new KeyboardSurfaceReport();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var layout = TyranoScanLayout.For(gameDirectory);

        var configSeen = false;
        var configParsed = false;
        var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var keyFiles = layout.FindFiles(new[]
        {
            "data/system/KeyConfig.js",
            "data/system/KeyConfig.tjs",
            "KeyConfig.js",
            "KeyConfig.tjs",
        }).ToList();
        var fallbackFiles = layout.FindFiles(new[]
        {
            "data/system/Config.tjs",
            "Config.tjs",
        }).ToList();

        foreach (var candidate in keyFiles.Concat(fallbackFiles))
        {
            if (!handled.Add(candidate.Absolute))
            {
                continue;
            }

            configSeen = true;
            var isKeyFile = keyFiles.Any(item => string.Equals(item.Absolute, candidate.Absolute, StringComparison.OrdinalIgnoreCase));
            var text = ScanIO.TryReadPrefix(candidate.Absolute, ConfigMaxBytes, out var truncated);
            if (text is null)
            {
                report.Unscannable.Add(new KeyboardUnscannable
                {
                    Source = candidate.Relative,
                    Reason = "键位配置文件存在但读取失败（权限/占用/编码），键位未知。",
                    SuggestedAction = "runtime-probe",
                });
                continue;
            }

            var added = isKeyFile
                ? ParseKeyConfig(text, candidate.Relative, report, seen)
                : ParseConfigTjsKeyConfig(text, candidate.Relative, report, seen);
            if (added > 0)
            {
                configParsed = true;
                if (isKeyFile)
                {
                    // KeyConfig 是权威来源；解析成功后不再用 Config.tjs 覆盖。
                    break;
                }
            }

            if (truncated)
            {
                report.Notes.Add($"{candidate.Relative} 超过 1MB，只扫描前缀；文件尾部的键位映射可能漏读。");
            }
        }

        if (!configSeen)
        {
            report.Unscannable.Add(new KeyboardUnscannable
            {
                Source = "keyconfig",
                Reason = "没有找到 data/system/KeyConfig.js、KeyConfig.tjs 或 Config.tjs：Tyrano 键位来源不可读（可能资源打包/加密），不猜键位。",
                SuggestedAction = "runtime-probe",
            });
        }
        else if (!configParsed)
        {
            report.Unscannable.Add(new KeyboardUnscannable
            {
                Source = "keyconfig",
                Reason = "找到了 KeyConfig/Config 文件，但没解析出键位映射（格式未知/加密/二进制），不猜键位。",
                SuggestedAction = "runtime-probe",
            });
        }

        AddEngineDefaults(report);

        var scenarioDirectories = layout.ScenarioDirectories().ToList();
        var scenarioFiles = new List<(string Absolute, string Relative)>();
        foreach (var directory in scenarioDirectories)
        {
            foreach (var file in ScanIO.EnumerateFiles(directory, "*.ks", MaxScenarioFiles, recursive: true))
            {
                scenarioFiles.Add((file, ScanIO.Relative(gameDirectory, file)));
            }
        }

        var garbled = false;
        var keyTagCount = 0;
        foreach (var (absolute, relative) in scenarioFiles)
        {
            var text = ScanIO.TryReadPrefix(absolute, ScriptMaxBytes, out _);
            if (text is null)
            {
                continue;
            }

            if (ScanIO.LooksGarbled(text))
            {
                garbled = true;
            }

            foreach (Match match in KeyTagPattern.Matches(text))
            {
                var attrs = match.Groups["attrs"].Value;
                var rawKey = AttrValue(attrs, "key") ?? AttrValue(attrs, "code") ?? AttrValue(attrs, "name");
                if (string.IsNullOrWhiteSpace(rawKey))
                {
                    continue;
                }

                var key = KeyNameNormalizer.Normalize(rawKey);
                var action = AttrValue(attrs, "action") ?? "key-tag";
                var binding = new KeyboardBinding
                {
                    Key = key,
                    Action = action,
                    Source = "ks-tag",
                    EvidencePath = relative,
                    Confidence = 0.65,
                    Note = $".ks 的 [key] 标签：{Compact(match.Value)}",
                };
                if (JsKeyDownScan.AddBinding(report, binding, seen))
                {
                    keyTagCount++;
                }
            }

            if (report.Bindings.Count >= MaxBindings)
            {
                report.Notes.Add($"键位绑定达到上限（{MaxBindings} 条），其余 .ks 未继续展开。");
                break;
            }
        }

        if (scenarioFiles.Count == 0)
        {
            report.Notes.Add("没有找到 data/scenario/*.ks（可能资源打包/加密），.ks 里的 [key] 标签不可读；键位以 KeyConfig/Config 为准。");
        }
        else if (keyTagCount == 0)
        {
            report.Notes.Add($"扫描了 {scenarioFiles.Count} 个 .ks，没有发现 [key] 标签（多数 Tyrano 游戏不写该标签，键位来自 KeyConfig）。");
        }

        if (garbled)
        {
            report.Notes.Add("部分 .ks 不是 UTF-8 编码（解码出现替换字符）：标签可读但参数文本可能乱码，本工具不做转码。");
        }

        ScanPluginJs(layout, gameDirectory, report, seen);

        report.Notes.Add("静态只读 Tyrano 脚本：加密/打包资源、运行时改键、鼠标/手势映射、手柄与输入法层不在键盘统计内，需真机确认。");
        report.Notes.Add("KeyConfig.js 的 mouse/gesture 段是鼠标/触屏映射，不是键盘占用；仅当存在时记入 Notes 供参考。");
        report.Notes.Add("KeyboardOnlyEvidence=false：没有找到“仅键盘可完成全部操作”的明确证据，不宣称键盘可玩。");

        report.RebuildOccupiedKeys();
        return report;
    }

    private static void ScanPluginJs(
        TyranoScanLayout layout,
        string gameDirectory,
        KeyboardSurfaceReport report,
        ISet<string> seen)
    {
        var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unreadable = new List<string>();
        foreach (var root in layout.Roots)
        {
            foreach (var directoryName in new[] { "tyrano/plugins", "data/others" })
            {
                var directory = Path.Combine(root, directoryName.Replace('/', Path.DirectorySeparatorChar));
                foreach (var file in ScanIO.EnumerateFiles(directory, "*.js", MaxPluginFiles, recursive: true))
                {
                    if (!handled.Add(file))
                    {
                        continue;
                    }

                    var relative = ScanIO.Relative(gameDirectory, file);
                    var text = ScanIO.TryReadPrefix(file, ScriptMaxBytes, out var truncated);
                    if (text is null)
                    {
                        unreadable.Add(relative);
                        continue;
                    }

                    JsKeyDownScan.Scan(text, relative, "js-keydown", 0.55, report, seen);
                    if (truncated)
                    {
                        report.Notes.Add($"{relative} 超过 512KB，只扫描前缀；文件后半段的键位判断可能漏读。");
                    }
                }
            }
        }

        if (unreadable.Count > 0)
        {
            report.Unscannable.Add(new KeyboardUnscannable
            {
                Source = "js-scripts",
                Reason = $"有 {unreadable.Count} 个 Tyrano 插件 JS 读取失败（权限/占用/编码），其中的键位判断未扫描：{string.Join("、", unreadable.Take(5))}",
                SuggestedAction = "runtime-probe",
            });
        }
    }

    private static int ParseKeyConfig(
        string text,
        string relativePath,
        KeyboardSurfaceReport report,
        ISet<string> seen)
    {
        var added = 0;
        var pairs = new SortedDictionary<int, string>();
        foreach (Match block in JsKeyBlockPattern.Matches(text))
        {
            foreach (Match entry in JsKeyEntryPattern.Matches(block.Groups["body"].Value))
            {
                if (int.TryParse(entry.Groups["code"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
                {
                    pairs[code] = entry.Groups["action"].Value;
                }
            }
        }

        foreach (Match match in NumberActionPattern.Matches(text))
        {
            if (!int.TryParse(match.Groups["code"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
            {
                continue;
            }

            // 只接受 1..255 的键码，避免把 "2": "0" 之类普通配置误当键位。
            if (code is >= 1 and <= 255)
            {
                pairs.TryAdd(code, match.Groups["action"].Value);
            }
        }

        foreach (var pair in pairs)
        {
            var key = KeyNameNormalizer.FromKeyCode(pair.Key) ?? "KeyCode" + pair.Key.ToString(CultureInfo.InvariantCulture);
            var binding = new KeyboardBinding
            {
                Key = key,
                Action = pair.Value,
                Source = "keyconfig",
                EvidencePath = relativePath,
                Confidence = 0.8,
                Note = $"KeyConfig 键位映射：keyCode {pair.Key} → '{pair.Value}'（Tyrano 语义动作）",
            };
            if (JsKeyDownScan.AddBinding(report, binding, seen))
            {
                added++;
            }
        }

        foreach (var (action, keyName) in ParseVirtualKeyPairs(text))
        {
            var binding = new KeyboardBinding
            {
                Key = keyName,
                Action = action,
                Source = "keyconfig",
                EvidencePath = relativePath,
                Confidence = 0.8,
                Note = $"KeyConfig 键位映射：{action} → {keyName}",
            };
            if (JsKeyDownScan.AddBinding(report, binding, seen))
            {
                added++;
            }
        }

        foreach (Match mouseBlock in MouseBlockPattern.Matches(text))
        {
            var entries = MouseEntryPattern.Matches(mouseBlock.Groups["body"].Value)
                .Select(match => match.Groups["name"].Value + "→" + match.Groups["action"].Value)
                .ToList();
            if (entries.Count > 0)
            {
                report.Notes.Add($"{relativePath} 还定义了鼠标映射（{string.Join("、", entries)}）；本报告只统计键盘占用。");
            }
        }

        return added;
    }

    private static int ParseConfigTjsKeyConfig(
        string text,
        string relativePath,
        KeyboardSurfaceReport report,
        ISet<string> seen)
    {
        // Config.tjs 绝大多数内容是画面/音量配置；只有明确提到 KeyConfig 时才按键位解析，避免误报。
        var mentionsKeyConfig = text.Contains("KeyConfig", StringComparison.OrdinalIgnoreCase)
            || text.Contains("key_config", StringComparison.OrdinalIgnoreCase);
        if (!mentionsKeyConfig)
        {
            return 0;
        }

        var added = 0;
        var pairs = new SortedDictionary<int, string>();
        foreach (Match match in NumberActionPattern.Matches(text))
        {
            if (int.TryParse(match.Groups["code"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code)
                && code is >= 1 and <= 255)
            {
                pairs.TryAdd(code, match.Groups["action"].Value);
            }
        }

        foreach (var pair in pairs)
        {
            var binding = new KeyboardBinding
            {
                Key = KeyNameNormalizer.FromKeyCode(pair.Key) ?? "KeyCode" + pair.Key.ToString(CultureInfo.InvariantCulture),
                Action = pair.Value,
                Source = "keyconfig",
                EvidencePath = relativePath,
                Confidence = 0.75,
                Note = $"Config.tjs 里的 KeyConfig 映射：keyCode {pair.Key} → '{pair.Value}'",
            };
            if (JsKeyDownScan.AddBinding(report, binding, seen))
            {
                added++;
            }
        }

        foreach (var (action, keyName) in ParseVirtualKeyPairs(text))
        {
            var binding = new KeyboardBinding
            {
                Key = keyName,
                Action = action,
                Source = "keyconfig",
                EvidencePath = relativePath,
                Confidence = 0.75,
                Note = $"Config.tjs 里的 KeyConfig 映射：{action} → {keyName}",
            };
            if (JsKeyDownScan.AddBinding(report, binding, seen))
            {
                added++;
            }
        }

        return added;
    }

    private static IEnumerable<(string Action, string Key)> ParseVirtualKeyPairs(string text)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in ActionVirtualKeyPattern.Matches(text))
        {
            var pair = (match.Groups["action"].Value, KeyNameNormalizer.Normalize(match.Groups["vk"].Value));
            if (seen.Add(pair.Item1 + "|" + pair.Item2))
            {
                yield return pair;
            }
        }

        foreach (Match match in BracketActionVirtualKeyPattern.Matches(text))
        {
            var pair = (match.Groups["action"].Value, KeyNameNormalizer.Normalize(match.Groups["vk"].Value));
            if (seen.Add(pair.Item1 + "|" + pair.Item2))
            {
                yield return pair;
            }
        }

        foreach (Match match in VirtualKeyActionPattern.Matches(text))
        {
            var pair = (match.Groups["action"].Value, KeyNameNormalizer.Normalize(match.Groups["vk"].Value));
            if (seen.Add(pair.Item1 + "|" + pair.Item2))
            {
                yield return pair;
            }
        }
    }

    private static void AddEngineDefaults(KeyboardSurfaceReport report)
    {
        report.EngineDefaults.Add("方向键 ↑↓←→（选项/菜单导航；TyranoScript 默认）");
        report.EngineDefaults.Add("Enter（继续/确认；TyranoScript 默认）");
        report.EngineDefaults.Add("Space（隐藏消息框/继续；TyranoScript 默认）");
        report.EngineDefaults.Add("Ctrl（按住跳过；TyranoScript 默认）");
        report.EngineDefaults.Add("Esc（取消/打开菜单；TyranoScript 默认）");
        report.EngineDefaults.Add("PageUp / PageDown（历史/翻页；TyranoScript 默认）");
        report.Notes.Add("EngineDefaults 是 TyranoScript 引擎默认键位（可被 KeyConfig.tjs / KeyConfig.js 覆盖）；具体以 Bindings 的 keyconfig 条目为准。");
    }

    private static string? AttrValue(string attrs, string name)
    {
        foreach (Match match in AttrPattern.Matches(attrs))
        {
            if (!string.Equals(match.Groups["name"].Value, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (match.Groups["value"].Success)
            {
                return match.Groups["value"].Value;
            }

            if (match.Groups["value2"].Success)
            {
                return match.Groups["value2"].Value;
            }

            return match.Groups["value3"].Value;
        }

        return null;
    }

    private static string Compact(string raw)
    {
        var value = raw.Replace("\r", " ").Replace("\n", " ").Trim();
        return value.Length <= 120 ? value : value[..120] + "…";
    }
}

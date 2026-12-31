using System.Globalization;
using System.Text.RegularExpressions;
using GalA11yForge.Core.Keyboard;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Adapters.RpgMaker;

/// <summary>
/// RPG Maker MV/MZ 键盘面静态扫描：
/// 1) 核心脚本（<c>www/js/rpg_core.js</c> / <c>js/rmmz_core.js</c>）里的 <c>Input.keyMapper</c>；
/// 2) <c>js/plugins/*.js</c> 与 <c>js/*.js</c> 里的 <c>Input.keyMapper[N]=…</c> 覆盖与 keydown 键位判断。
/// 只读源码，不执行 JS；读不到（缺失/加密/混淆）时写 Unscannable，不猜键位。
/// </summary>
public static class RpgMakerKeyboardScan
{
    private const int CoreMaxBytes = 2 * 1024 * 1024;
    private const int ScriptMaxBytes = 512 * 1024;
    private const int MaxScriptFiles = 120;
    private const int MaxBindings = 260;

    private static readonly Regex KeyMapperBlockPattern = new(
        @"Input\s*\.\s*keyMapper\s*=\s*\{(?<body>[^}]*)\}",
        RegexOptions.CultureInvariant);

    private static readonly Regex KeyMapperAssignPattern = new(
        @"Input\s*\.\s*keyMapper\s*\[\s*(?<code>\d{1,3})\s*\]\s*=\s*['""](?<symbol>[^'""\r\n]{1,32})['""]",
        RegexOptions.CultureInvariant);

    private static readonly Regex KeyMapperEntryPattern = new(
        @"(?<code>\d{1,3})\s*:\s*['""](?<symbol>[^'""\r\n]{1,32})['""]",
        RegexOptions.CultureInvariant);

    /// <summary>扫描一个 RPG Maker 游戏目录，返回键盘面（引擎默认键 + 源码可读的绑定）。</summary>
    public static KeyboardSurfaceReport Scan(string gameDirectory, bool isMz)
    {
        var report = new KeyboardSurfaceReport();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var jsRoot = RpgMakerScanLayout.JsRoot(gameDirectory, isMz);
        var coreName = RpgMakerScanLayout.CoreFileName(isMz);
        var coreRelative = RpgMakerScanLayout.CoreRelativePath(isMz);
        var corePath = Path.Combine(jsRoot, coreName);

        var keyMapperEntries = 0;
        if (File.Exists(corePath))
        {
            var text = ScanIO.TryReadPrefix(corePath, CoreMaxBytes, out var truncated);
            if (text is null)
            {
                report.Unscannable.Add(new KeyboardUnscannable
                {
                    Source = coreRelative,
                    Reason = "核心脚本存在但读取失败（权限/占用/编码问题），Input.keyMapper 未读出，键位未知。",
                    SuggestedAction = "runtime-probe",
                });
            }
            else
            {
                var context = (isMz ? "rmmz_core" : "rpg_core") + " Input.keyMapper";
                keyMapperEntries = AddKeyMapperBindings(text, coreRelative, 0.85, "js-keymap", report, seen, context);
                if (truncated)
                {
                    report.Notes.Add($"{coreRelative} 超过 {CoreMaxBytes / (1024 * 1024)}MB，只扫描前缀；文件尾部若有 keyMapper 覆盖可能漏读。");
                }

                if (keyMapperEntries == 0)
                {
                    report.Unscannable.Add(new KeyboardUnscannable
                    {
                        Source = "js-keymap",
                        Reason = $"{coreRelative} 里没有解析到 Input.keyMapper（可能被混淆/加密、被裁剪成自定义输入层），不猜键位。",
                        SuggestedAction = "runtime-probe",
                    });
                }
            }
        }
        else
        {
            report.Unscannable.Add(new KeyboardUnscannable
            {
                Source = coreRelative,
                Reason = $"没有找到核心脚本 {coreRelative}：读不到引擎键位映射（目录不完整/资源加密/非标准布局），不猜键位。",
                SuggestedAction = "runtime-probe",
            });
        }

        AddEngineDefaults(report);

        var pluginDirectory = Path.Combine(jsRoot, "plugins");
        var scriptFiles = new List<string>();
        scriptFiles.AddRange(ScanIO.EnumerateFiles(pluginDirectory, "*.js", MaxScriptFiles));
        scriptFiles.AddRange(ScanIO.EnumerateFiles(jsRoot, "*.js", MaxScriptFiles));

        var scannedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unreadable = new List<string>();
        var scannedScripts = 0;
        foreach (var file in scriptFiles)
        {
            if (!scannedFiles.Add(file))
            {
                continue;
            }

            var fileName = Path.GetFileName(file);
            if (string.Equals(fileName, coreName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(fileName, "plugins.js", StringComparison.OrdinalIgnoreCase)
                || string.Equals(fileName, RpgMakerAdapter.PluginFileName, StringComparison.OrdinalIgnoreCase))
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

            scannedScripts++;
            AddKeyMapperBindings(text, relative, 0.8, "js-keymap", report, seen, "插件覆盖 Input.keyMapper");
            JsKeyDownScan.Scan(text, relative, "js-keydown", 0.55, report, seen);
            if (truncated)
            {
                report.Notes.Add($"{relative} 超过 512KB，只扫描前缀；文件后半段的键位判断可能漏读。");
            }

            if (report.Bindings.Count >= MaxBindings)
            {
                report.Notes.Add($"键位绑定达到上限（{MaxBindings} 条），其余脚本未继续展开。");
                break;
            }
        }

        if (unreadable.Count > 0)
        {
            report.Unscannable.Add(new KeyboardUnscannable
            {
                Source = "js-scripts",
                Reason = $"有 {unreadable.Count} 个 JS 文件读取失败（权限/占用/编码），其中的键位判断未扫描：{string.Join("、", unreadable.Take(5))}",
                SuggestedAction = "runtime-probe",
            });
        }

        if (!Directory.Exists(pluginDirectory))
        {
            report.Notes.Add($"没有 {ScanIO.Relative(gameDirectory, pluginDirectory)} 目录（插件未安装或目录被裁剪），插件里的键位与命令窗口无法展开。");
        }
        else if (scannedScripts == 0)
        {
            report.Notes.Add("js/plugins 与 js 根目录下没有可读的脚本文件，插件键位未扫描。");
        }

        report.Notes.Add("静态只读 JS 源码：加密/混淆插件、运行时动态改键、手柄/输入法/AutoHotkey 等外部输入层都看不到，键位占用需真机确认。");
        report.Notes.Add("js-keydown 只代表“插件源码里出现了 keydown 键位判断”，不等于该键一定被游戏占用；选无障碍热键时按 OccupiedKeys 避让并真机验证。");
        report.Notes.Add("本工具生成的 GalA11y_RPGMaker.js 与 plugins.js 注册表已跳过，不把工具自身热键算作游戏占用。");
        report.Notes.Add("KeyboardOnlyEvidence=false：没有找到“仅键盘可完成全部操作”的明确证据，不宣称键盘可玩。");

        report.RebuildOccupiedKeys();
        return report;
    }

    private static void AddEngineDefaults(KeyboardSurfaceReport report)
    {
        report.EngineDefaults.Add("方向键 ↑↓←→（菜单/地图移动，MV/MZ 默认）");
        report.EngineDefaults.Add("Enter / Z / 空格（确认，MV/MZ 默认）");
        report.EngineDefaults.Add("Esc / X（取消或打开菜单，MV/MZ 默认）");
        report.EngineDefaults.Add("Shift（冲刺/加速，MV/MZ 默认）");
        report.EngineDefaults.Add("PageUp / PageDown（翻页/滚动，MV/MZ 默认）");
        report.EngineDefaults.Add("Tab（界面切换，部分插件使用）");
        report.Notes.Add("EngineDefaults 是 MV/MZ 引擎默认键位（rpg_core/rmmz_core 的默认 Input.keyMapper），游戏可在核心脚本或插件里改；以 Bindings 的 js-keymap 条目为准。");
    }

    private static int AddKeyMapperBindings(
        string text,
        string evidencePath,
        double confidence,
        string source,
        KeyboardSurfaceReport report,
        ISet<string> seen,
        string context)
    {
        var pairs = new SortedDictionary<int, string>();
        foreach (Match block in KeyMapperBlockPattern.Matches(text))
        {
            foreach (Match entry in KeyMapperEntryPattern.Matches(block.Groups["body"].Value))
            {
                if (!int.TryParse(entry.Groups["code"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
                {
                    continue;
                }

                pairs.TryAdd(code, entry.Groups["symbol"].Value);
            }
        }

        foreach (Match match in KeyMapperAssignPattern.Matches(text))
        {
            if (!int.TryParse(match.Groups["code"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
            {
                continue;
            }

            pairs[code] = match.Groups["symbol"].Value;
        }

        var added = 0;
        foreach (var pair in pairs)
        {
            var symbol = pair.Value;
            var key = KeyNameNormalizer.FromKeyCode(pair.Key);
            if (key is null)
            {
                var resolved = KeyNameNormalizer.Normalize(symbol);
                key = string.Equals(resolved, symbol, StringComparison.OrdinalIgnoreCase)
                    ? "KeyCode" + pair.Key.ToString(CultureInfo.InvariantCulture)
                    : resolved;
            }

            var binding = new KeyboardBinding
            {
                Key = key,
                Action = symbol,
                Source = source,
                EvidencePath = evidencePath,
                Confidence = confidence,
                Note = $"{context}：keyCode {pair.Key} → '{symbol}'（{DescribeSymbol(symbol)}）",
            };
            if (JsKeyDownScan.AddBinding(report, binding, seen))
            {
                added++;
            }
        }

        return added;
    }

    private static string DescribeSymbol(string symbol)
    {
        var value = symbol.ToLowerInvariant();
        if (value.Length == 1 && value[0] is >= 'a' and <= 'z' or >= '0' and <= '9')
        {
            return "字母/数字键，插件或调试可能占用";
        }

        return value switch
        {
            "ok" => "确认",
            "cancel" => "取消",
            "escape" => "取消/打开菜单",
            "shift" => "冲刺/加速",
            "tab" => "界面切换",
            "pageup" or "pagedown" => "翻页/滚动",
            "left" or "right" or "up" or "down" => "菜单/移动导航",
            "control" or "ctrl" or "alt" => "修饰键",
            "debug" => "调试",
            _ => "插件/自定义语义",
        };
    }
}

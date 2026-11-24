using System.Globalization;
using System.Text.RegularExpressions;
using GalA11yForge.Core.Models;
using GalA11yForge.Cli.KeyboardScan;

namespace GalA11yForge.Cli.ControlScan;

/// <summary>
/// RPG Maker MV/MZ 控件面静态扫描：只看 <c>js/plugins/*.js</c>，
/// 识别 <c>Window_Command</c>/<c>Window_ChoiceList</c>/<c>Window_HorzCommand</c> 类与
/// <c>addCommand(</c>/<c>setHandler(</c> 附近的字符串字面量，作为命令名/选项标签候选。
/// 全部是启发式，标签可能来自运行时变量/多语言字典，需人工复核（SuggestedAction=review）。
/// </summary>
internal static class RpgMakerControlScan
{
    private const int ScriptMaxBytes = 1024 * 1024;
    private const int MaxScriptFiles = 80;
    private const int MaxControls = 120;
    private const int MaxNavigation = 60;
    private const int MaxClassDistance = 4000;

    private static readonly Regex ClassDeclPattern = new(
        @"class\s+(?<cls>Window_[A-Za-z0-9_]+)",
        RegexOptions.CultureInvariant);

    private static readonly Regex PrototypePattern = new(
        @"(?<cls>Window_[A-Za-z0-9_]+)\s*\.\s*prototype\s*\.",
        RegexOptions.CultureInvariant);

    private static readonly Regex AddCommandPattern = new(
        @"\baddCommand\s*\(\s*['""](?<label>[^'""\r\n]{1,80})['""]",
        RegexOptions.CultureInvariant);

    private static readonly Regex SetHandlerPattern = new(
        @"\bsetHandler\s*\(\s*['""](?<symbol>[A-Za-z_][A-Za-z0-9_]*)['""]\s*,\s*(?<handler>[A-Za-z_$][A-Za-z0-9_$.]*)",
        RegexOptions.CultureInvariant);

    private static readonly Regex SymbolArgumentPattern = new(
        @"['""][^'""\r\n]*['""]\s*,\s*['""](?<symbol>[A-Za-z_][A-Za-z0-9_]*)['""]",
        RegexOptions.CultureInvariant);

    /// <summary>扫描一个 RPG Maker 游戏目录的插件 JS，返回控件面。</summary>
    public static ControlSurfaceReport Scan(string gameDirectory, bool isMz)
    {
        var report = new ControlSurfaceReport();
        var jsRoot = RpgMakerScanLayout.JsRoot(gameDirectory, isMz);
        var pluginDirectory = Path.Combine(jsRoot, "plugins");
        var files = ScanIO.EnumerateFiles(pluginDirectory, "*.js", MaxScriptFiles);

        if (files.Count == 0)
        {
            report.Notes.Add($"没有 {ScanIO.Relative(gameDirectory, pluginDirectory)}/*.js：RPG Maker 的命令/选项都在插件或核心脚本里，本次控件面为空，不代表游戏没有按钮/选项。");
            report.Notes.Add("静态启发式：只读插件源码里的字符串字面量，运行时动态生成的命令（事件指令变量文本、多语言字典）未展开。");
            return report;
        }

        var controls = new List<(ControlFact Fact, string File, int Index)>();
        var idSeed = 1;
        var unreadable = new List<string>();
        foreach (var file in files)
        {
            var relative = ScanIO.Relative(gameDirectory, file);
            var text = ScanIO.TryReadPrefix(file, ScriptMaxBytes, out var truncated);
            if (text is null)
            {
                unreadable.Add(relative);
                continue;
            }

            var classMarkers = CollectClassMarkers(text);
            var events = new List<(int Index, string Kind, string Member, string? Label, string? Symbol, string? Handler)>();

            foreach (Match match in AddCommandPattern.Matches(text))
            {
                var label = match.Groups["label"].Value;
                var symbol = FindSymbolArgument(text, match.Index, match.Length);
                events.Add((match.Index, "addCommand", "addCommand", label, symbol, null));
            }

            foreach (Match match in SetHandlerPattern.Matches(text))
            {
                events.Add((
                    match.Index,
                    "setHandler",
                    "setHandler",
                    null,
                    match.Groups["symbol"].Value,
                    match.Groups["handler"].Value));
            }

            events.Sort((left, right) => left.Index.CompareTo(right.Index));

            foreach (var classMarker in classMarkers)
            {
                if (!IsCommandWindow(classMarker.Name) || classMarker.Emitted)
                {
                    continue;
                }

                classMarker.Emitted = true;
                var kind = classMarker.Name.Contains("Choice", StringComparison.Ordinal) ? "choice" : "command";
                AddControl(
                    controls,
                    ref idSeed,
                    new ControlFact
                    {
                        OwnerType = classMarker.Name,
                        Member = "class",
                        Kind = kind,
                        LabelField = null,
                        LabelSource = "none",
                        Confidence = 0.5,
                        SuggestedAction = "review",
                        Evidence = new List<string>
                        {
                            $"[文件] {relative}（{classMarker.Name} 类定义）",
                        },
                    },
                    relative,
                    classMarker.Index);
            }

            foreach (var item in events)
            {
                var ownerType = ResolveOwnerType(classMarkers, item.Index) ?? "(unknown)";
                var kind = item.Kind == "addCommand"
                    ? (ownerType.Contains("Choice", StringComparison.Ordinal) ? "choice" : "command")
                    : "command";
                var fact = new ControlFact
                {
                    OwnerType = ownerType,
                    Member = item.Member,
                    Kind = kind,
                    LabelField = item.Label,
                    LabelSource = item.Label is null ? "none" : "js-literal",
                    Confidence = item.Kind == "addCommand" ? 0.65 : 0.5,
                    SuggestedAction = "review",
                    Evidence = new List<string>
                    {
                        $"[文件] {relative}:{LineNumber(text, item.Index)}",
                    },
                };
                if (item.Symbol is not null)
                {
                    fact.Evidence.Add($"[符号] {item.Member}('{item.Symbol}')");
                }

                if (item.Handler is not null)
                {
                    fact.Handlers.Add(item.Handler);
                }

                AddControl(controls, ref idSeed, fact, relative, item.Index);
                if (controls.Count >= MaxControls)
                {
                    break;
                }
            }

            if (truncated)
            {
                report.Notes.Add($"{relative} 超过 1MB，只扫描前缀；文件后半段的命令窗口可能漏读。");
            }

            if (controls.Count >= MaxControls)
            {
                report.Notes.Add($"控件识别达到上限（{MaxControls} 条），其余插件未继续展开。");
                break;
            }
        }

        controls.Sort((left, right) =>
        {
            var byFile = string.CompareOrdinal(left.File, right.File);
            return byFile != 0 ? byFile : left.Index.CompareTo(right.Index);
        });
        foreach (var (fact, _, _) in controls)
        {
            report.Controls.Add(fact);
        }

        // 重新按顺序分配稳定 Id（ctl-001…），并把 Id 用于绑定/导航。
        for (var index = 0; index < report.Controls.Count; index++)
        {
            report.Controls[index].Id = "ctl-" + (index + 1).ToString("000", CultureInfo.InvariantCulture);
        }

        foreach (var control in report.Controls)
        {
            var suggest = control.Kind == "choice" ? "include" : "review";
            report.Navigation.Add(new NavigationCandidate
            {
                ControlId = control.Id,
                Suggest = suggest,
                Confidence = control.Confidence,
                Reason = control.Kind == "choice"
                    ? $"选项/命令窗口候选：{control.OwnerType}.{control.Member}（静态识别，需人工确认真实选项列表）"
                    : $"命令窗口候选：{control.OwnerType}.{control.Member}；确认真实菜单后纳入导航",
            });
        }

        report.Navigation.Sort((left, right) =>
        {
            var byConfidence = right.Confidence.CompareTo(left.Confidence);
            return byConfidence != 0 ? byConfidence : string.CompareOrdinal(left.ControlId, right.ControlId);
        });
        if (report.Navigation.Count > MaxNavigation)
        {
            report.Notes.Add($"导航候选截断为前 {MaxNavigation} 条（按置信度排序）。");
            report.Navigation.RemoveRange(MaxNavigation, report.Navigation.Count - MaxNavigation);
        }

        if (unreadable.Count > 0)
        {
            report.Notes.Add($"有 {unreadable.Count} 个插件 JS 读取失败（权限/占用/编码），其中的命令窗口未扫描：{string.Join("、", unreadable.Take(5))}");
        }

        report.Notes.Add("静态启发式：只读插件 JS 的 Window_* 类与 addCommand/setHandler 邻近字符串；标签可能是运行时变量/多语言字典/事件指令文本，需人工复核，不能保证覆盖全部按钮。");
        report.Notes.Add("命令/选项的“有没有进入屏幕阅读器导航”是生成期决策；本报告只给候选与置信度，不修改游戏。");
        return report;
    }

    private static void AddControl(
        List<(ControlFact Fact, string File, int Index)> controls,
        ref int idSeed,
        ControlFact fact,
        string file,
        int index)
    {
        var duplicate = controls.Any(item =>
            string.Equals(item.Fact.OwnerType, fact.OwnerType, StringComparison.Ordinal)
            && string.Equals(item.Fact.Member, fact.Member, StringComparison.Ordinal)
            && string.Equals(item.Fact.LabelField, fact.LabelField, StringComparison.Ordinal)
            && string.Equals(item.File, file, StringComparison.OrdinalIgnoreCase));
        if (duplicate)
        {
            return;
        }

        fact.Id = "pending-" + idSeed.ToString(CultureInfo.InvariantCulture);
        idSeed++;
        controls.Add((fact, file, index));
    }

    private static List<ClassMarker> CollectClassMarkers(string text)
    {
        var markers = new List<ClassMarker>();
        foreach (Match match in ClassDeclPattern.Matches(text))
        {
            markers.Add(new ClassMarker(match.Index, match.Groups["cls"].Value));
        }

        foreach (Match match in PrototypePattern.Matches(text))
        {
            markers.Add(new ClassMarker(match.Index, match.Groups["cls"].Value));
        }

        markers.Sort((left, right) => left.Index.CompareTo(right.Index));
        return markers;
    }

    private static string? ResolveOwnerType(List<ClassMarker> markers, int index)
    {
        string? owner = null;
        var ownerIndex = -1;
        foreach (var marker in markers)
        {
            if (marker.Index > index)
            {
                break;
            }

            if (index - marker.Index > MaxClassDistance)
            {
                continue;
            }

            owner = marker.Name;
            ownerIndex = marker.Index;
        }

        return ownerIndex >= 0 ? owner : null;
    }

    private static string? FindSymbolArgument(string text, int start, int length)
    {
        var windowStart = start + length;
        var windowLength = Math.Min(200, text.Length - windowStart);
        if (windowLength <= 0)
        {
            return null;
        }

        var match = SymbolArgumentPattern.Match(text.Substring(windowStart, windowLength));
        return match.Success ? match.Groups["symbol"].Value : null;
    }

    private static bool IsCommandWindow(string className)
        => className.Contains("Command", StringComparison.Ordinal)
           || className.Contains("Choice", StringComparison.Ordinal);

    private static int LineNumber(string text, int index)
    {
        var line = 1;
        var limit = Math.Min(index, text.Length);
        for (var position = 0; position < limit; position++)
        {
            if (text[position] == '\n')
            {
                line++;
            }
        }

        return line;
    }

    private sealed class ClassMarker
    {
        public ClassMarker(int index, string name)
        {
            Index = index;
            Name = name;
        }

        public int Index { get; }

        public string Name { get; }

        public bool Emitted { get; set; }
    }
}

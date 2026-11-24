using System.Globalization;
using System.Text.RegularExpressions;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Adapters.Renpy.Internal;

/// <summary>
/// 静态扫描 Ren'Py 脚本里的 screen 定义与 menu 选项，填充 <see cref="ControlSurfaceReport"/>。
///
/// <para>只做静态可证实的部分：screen 里的 textbutton / imagebutton / button / bar / key 语句与
/// menu 的字面量选项；循环、条件、变量文本与 imagemap 等动态生成方式不展开，只写 Notes 说明。
/// RPA/.rpyc 里的字节码只能提取菜单文本（见 <see cref="RenpyScriptInventory.MenuScripts"/>），
/// 不能还原 screen 结构，所以这部分控件只作为“菜单文本证据”记录。</para>
/// </summary>
internal static class RenpyControlSurface
{
    /// <summary>Controls 上限，超过后截断并写 Notes。</summary>
    public const int MaxControls = 40;

    /// <summary>Bindings 上限，超过后截断并写 Notes。</summary>
    public const int MaxBindings = 120;

    private const int MaxMemberLength = 80;
    private const int MaxHandlerLength = 100;
    private const int MaxEvidenceLines = 12;

    private static readonly Regex ScreenDefRegex = new(
        @"^(?<indent>[ \t]*)screen\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex LabelDefRegex = new(
        @"^(?<indent>[ \t]*)label\s+(?<name>[A-Za-z_][A-Za-z0-9_.]*)\s*(?:\([^)]*\))?\s*:\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MenuDefRegex = new(
        @"^(?<indent>[ \t]*)menu\b(?<rest>[^:]*):\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ChoiceLineRegex = new(
        @"^(?<indent>[ \t]*)(?<q>[""'])(?<text>(?:[^""'\\]|\\.)*)\k<q>(?<rest>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TextbuttonRegex = new(
        @"^(?<indent>[ \t]*)textbutton\b(?<rest>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ImagebuttonRegex = new(
        @"^(?<indent>[ \t]*)imagebutton\b(?<rest>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ButtonRegex = new(
        @"^(?<indent>[ \t]*)button\b(?<rest>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex BarRegex = new(
        @"^(?<indent>[ \t]*)(?<kind>v?bar)\b(?<rest>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex KeyControlRegex = new(
        @"^(?<indent>[ \t]*)key\s+(?<q>[""'])(?<key>[^""']+)\k<q>(?<rest>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TextLiteralRegex = new(
        @"(?:_\(\s*)?(?<q>[""'])(?<text>(?:[^""'\\]|\\.)*)\k<q>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TextChildRegex = new(
        @"^[ \t]*text\s+(?:_\(\s*)?(?<q>[""'])(?<text>(?:[^""'\\]|\\.)*)\k<q>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ActionRegex = new(
        @"\baction\s+(?<action>[^#\r\n]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex LoopRegex = new(
        @"^[ \t]*(?:for|while)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static ControlSurfaceReport Build(RenpyScriptInventory inventory)
    {
        var state = new ScanState();

        foreach (var script in inventory.TextScripts)
        {
            ScanTextScript(script, state);
        }

        foreach (var menuScript in inventory.MenuScripts)
        {
            AddPackedMenuChoices(menuScript, state);
        }

        return state.Build(inventory);
    }

    private static void ScanTextScript(RenpyTextScriptSource script, ScanState state)
    {
        var lines = script.Text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        string? currentLabel = null;
        var i = 0;

        while (i < lines.Length)
        {
            var line = lines[i];
            if (IsBlankOrComment(line))
            {
                i++;
                continue;
            }

            var screenMatch = ScreenDefRegex.Match(line);
            if (screenMatch.Success)
            {
                var owner = screenMatch.Groups["name"].Value;
                var baseIndent = IndentWidth(line);
                var end = FindBlockEnd(lines, i, baseIndent);
                ScanScreenBlock(script.DisplayPath, lines, i, end, owner, baseIndent, state);
                i = end;
                continue;
            }

            var menuMatch = MenuDefRegex.Match(line);
            if (menuMatch.Success)
            {
                var explicitName = menuMatch.Groups["rest"].Value.Trim();
                var owner = explicitName.Length > 0 ? explicitName : currentLabel ?? "menu";
                var baseIndent = IndentWidth(line);
                var end = FindBlockEnd(lines, i, baseIndent);
                ScanMenuBlock(script.DisplayPath, lines, i, end, owner, baseIndent, state);
                i = end;
                continue;
            }

            var labelMatch = LabelDefRegex.Match(line);
            if (labelMatch.Success)
            {
                currentLabel = labelMatch.Groups["name"].Value;
                i++;
                continue;
            }

            i++;
        }
    }

    private static void ScanScreenBlock(
        string displayPath,
        string[] lines,
        int startLine,
        int endLine,
        string owner,
        int baseIndent,
        ScanState state)
    {
        for (var j = startLine + 1; j < endLine; j++)
        {
            var line = lines[j];
            if (IsBlankOrComment(line))
            {
                continue;
            }

            if (LoopRegex.IsMatch(line))
            {
                state.LoopCount++;
                continue;
            }

            var keyMatch = KeyControlRegex.Match(line);
            if (keyMatch.Success)
            {
                AddKeyControl(displayPath, j + 1, owner, keyMatch, state);
                continue;
            }

            var textbuttonMatch = TextbuttonRegex.Match(line);
            if (textbuttonMatch.Success)
            {
                AddTextButton(displayPath, lines, j, endLine, owner, textbuttonMatch, state);
                continue;
            }

            var imagebuttonMatch = ImagebuttonRegex.Match(line);
            if (imagebuttonMatch.Success)
            {
                AddImageButton(displayPath, lines, j, endLine, owner, imagebuttonMatch, state);
                continue;
            }

            var buttonMatch = ButtonRegex.Match(line);
            if (buttonMatch.Success)
            {
                AddPlainButton(displayPath, lines, j, endLine, owner, buttonMatch, state);
                continue;
            }

            var barMatch = BarRegex.Match(line);
            if (barMatch.Success)
            {
                AddBar(displayPath, lines, j, endLine, owner, barMatch, state);
            }
        }
    }

    private static void AddKeyControl(
        string displayPath,
        int lineNumber,
        string owner,
        Match match,
        ScanState state)
    {
        var rawKey = match.Groups["key"].Value.Trim();
        var key = RenpyKeyNormalizer.Normalize(rawKey);
        var action = ExtractAction(match.Groups["rest"].Value, string.Empty);
        var evidence = $"{displayPath}:{lineNumber}（screen {owner} 的 key 控件）";

        state.AddControl(new ControlDraft
        {
            OwnerType = owner,
            Kind = "key",
            Member = key,
            LabelField = null,
            LabelSource = "none",
            Confidence = 0.75,
            SuggestedAction = "review",
            Handlers = action.Length > 0 && action != "key" ? new List<string> { action } : new List<string>(),
            EvidencePath = displayPath,
            LineNumber = lineNumber,
            Evidence = evidence + "；key 不是可聚焦文本控件，只记录键位。",
            NavigationReason = "key 控件是按键触发，不是可聚焦文本控件；建议记录键位并在真机确认。",
        });
    }

    private static void AddTextButton(
        string displayPath,
        string[] lines,
        int index,
        int endLine,
        string owner,
        Match match,
        ScanState state)
    {
        var rest = match.Groups["rest"].Value;
        var action = ExtractAction(rest, lines, index, endLine, IndentWidth(lines[index]));
        var text = ExtractFirstLiteral(rest, beforeKeyword: "action");
        var hasText = text is not null;
        var member = hasText ? TrimMember(text!) : "line " + (index + 1).ToString(CultureInfo.InvariantCulture);
        var evidence = $"{displayPath}:{index + 1}（screen {owner} 的 textbutton）";
        var note = hasText
            ? evidence
            : evidence + "；文本不是字面量（变量/拼接），静态未展开。";

        state.AddControl(new ControlDraft
        {
            OwnerType = owner,
            Kind = "button",
            Member = member,
            LabelField = hasText ? "text" : null,
            LabelSource = hasText ? "screen" : "none",
            Confidence = hasText ? 0.85 : 0.7,
            SuggestedAction = hasText ? "include" : "review",
            Handlers = action.Length > 0 && action != "key" ? new List<string> { action } : new List<string>(),
            EvidencePath = displayPath,
            LineNumber = index + 1,
            Evidence = note,
            NavigationReason = hasText
                ? "screen 内文本按钮，静态看有可读标签，建议纳入导航（真机确认焦点顺序）。"
                : "控件存在但文本不是字面量，需运行期或补丁确认可读性。",
        });
    }

    private static void AddImageButton(
        string displayPath,
        string[] lines,
        int index,
        int endLine,
        string owner,
        Match match,
        ScanState state)
    {
        var rest = match.Groups["rest"].Value;
        var action = ExtractAction(rest, lines, index, endLine, IndentWidth(lines[index]));
        var image = ExtractFirstLiteral(rest, beforeKeyword: "action");
        var evidence = $"{displayPath}:{index + 1}（screen {owner} 的 imagebutton）";
        if (image is not null)
        {
            evidence += "；图片：" + TrimMember(image);
        }

        state.AddControl(new ControlDraft
        {
            OwnerType = owner,
            Kind = "button",
            Member = "line " + (index + 1).ToString(CultureInfo.InvariantCulture),
            LabelField = null,
            LabelSource = "none",
            Confidence = 0.7,
            SuggestedAction = "review",
            Handlers = action.Length > 0 && action != "key" ? new List<string> { action } : new List<string>(),
            EvidencePath = displayPath,
            LineNumber = index + 1,
            Evidence = evidence + "；imagebutton 的可读文本不在静态脚本里。",
            NavigationReason = "imagebutton 的可读文本未在静态脚本中出现，需补丁或运行期确认。",
        });
    }

    private static void AddPlainButton(
        string displayPath,
        string[] lines,
        int index,
        int endLine,
        string owner,
        Match match,
        ScanState state)
    {
        var controlIndent = IndentWidth(lines[index]);
        var childText = FindChildText(lines, index, endLine, controlIndent);
        var action = ExtractAction(match.Groups["rest"].Value, lines, index, endLine, controlIndent);
        var hasText = childText is not null;
        var evidence = $"{displayPath}:{index + 1}（screen {owner} 的 button）";

        state.AddControl(new ControlDraft
        {
            OwnerType = owner,
            Kind = "button",
            Member = hasText ? TrimMember(childText!) : "line " + (index + 1).ToString(CultureInfo.InvariantCulture),
            LabelField = hasText ? "text" : null,
            LabelSource = hasText ? "screen" : "none",
            Confidence = hasText ? 0.8 : 0.7,
            SuggestedAction = hasText ? "include" : "review",
            Handlers = action.Length > 0 && action != "key" ? new List<string> { action } : new List<string>(),
            EvidencePath = displayPath,
            LineNumber = index + 1,
            Evidence = hasText
                ? evidence + "；可读文本来自子 text 语句。"
                : evidence + "；未找到子 text 字面量，静态未展开。",
            NavigationReason = hasText
                ? "button 的子 text 是字面量，建议纳入导航（真机确认焦点顺序）。"
                : "控件存在但可读文本不是字面量，需运行期或补丁确认。",
        });
    }

    private static void AddBar(
        string displayPath,
        string[] lines,
        int index,
        int endLine,
        string owner,
        Match match,
        ScanState state)
    {
        var kind = match.Groups["kind"].Value;
        var controlIndent = IndentWidth(lines[index]);
        var action = ExtractAction(match.Groups["rest"].Value, lines, index, endLine, controlIndent);
        var evidence = $"{displayPath}:{index + 1}（screen {owner} 的 {kind}）";

        state.AddControl(new ControlDraft
        {
            OwnerType = owner,
            Kind = "bar",
            Member = "line " + (index + 1).ToString(CultureInfo.InvariantCulture),
            LabelField = null,
            LabelSource = "none",
            Confidence = 0.75,
            SuggestedAction = "review",
            Handlers = action.Length > 0 && action != "key" ? new List<string> { action } : new List<string>(),
            EvidencePath = displayPath,
            LineNumber = index + 1,
            Evidence = evidence + "；bar 的值/范围不是文本标签。",
            NavigationReason = "bar 的值/范围不是文本标签，需运行期确认能否用方向键调节与朗读。",
        });
    }

    private static void ScanMenuBlock(
        string displayPath,
        string[] lines,
        int startLine,
        int endLine,
        string owner,
        int baseIndent,
        ScanState state)
    {
        var block = new MenuBlockDraft { OwnerType = owner, DisplayPath = displayPath, StartLine = startLine + 1 };
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (var j = startLine + 1; j < endLine; j++)
        {
            var line = lines[j];
            if (IsBlankOrComment(line))
            {
                continue;
            }

            // 只收 menu 语句的直属选项（缩进比 menu 多一级）；嵌套 menu 未展开，留给 Notes 说明。
            if (IndentWidth(line) != baseIndent + 4)
            {
                continue;
            }

            var choice = ChoiceLineRegex.Match(line);
            if (!choice.Success)
            {
                continue;
            }

            var rest = choice.Groups["rest"].Value.Trim();
            if (!rest.EndsWith(':'))
            {
                continue;
            }

            var conditional = rest.StartsWith("if ", StringComparison.Ordinal);
            if (!conditional && rest != ":" && !rest.StartsWith("(", StringComparison.Ordinal))
            {
                // "text" + 其它修饰（例如脚本里自定义的菜单项参数）静态不展开，按字面量选项记录即可。
                conditional = false;
            }

            var text = UnescapeLiteral(choice.Groups["text"].Value).Trim();
            if (text.Length == 0 || !seen.Add(text))
            {
                continue;
            }

            state.LooseChoiceLabels.Add(text);
            block.Drafts.Add(state.AddControl(new ControlDraft
            {
                OwnerType = owner,
                Kind = "choice",
                Member = TrimMember(text),
                LabelField = "text",
                LabelSource = "screen",
                Confidence = conditional ? 0.8 : 0.85,
                SuggestedAction = "include",
                Handlers = new List<string>(),
                EvidencePath = displayPath,
                LineNumber = j + 1,
                Evidence = $"{displayPath}:{j + 1}（menu 选项，所属 {(owner == "menu" ? "匿名 menu" : "label " + owner)}）"
                           + (conditional ? "；选项带 if 条件，运行期是否出现未知。" : string.Empty),
                NavigationReason = conditional
                    ? "menu 选项带 if 条件，静态看有可读标签，建议纳入导航并在真机确认出现条件。"
                    : "menu 选项文本可直接作为可朗读标签，建议纳入导航。",
            }));
        }

        if (block.Drafts.Count > 0)
        {
            state.MenuBlocks.Add(block);
        }
    }

    private static void AddPackedMenuChoices(RenpyMenuScriptSource script, ScanState state)
    {
        var block = new MenuBlockDraft
        {
            OwnerType = "menu",
            DisplayPath = script.DisplayPath,
            StartLine = 0,
            IsBytecode = true,
        };
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var raw in script.Menus)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var text = UnescapeLiteral(raw).Trim();
            if (text.Length == 0 || !seen.Add(text))
            {
                continue;
            }

            // 松散 .rpy 里已经扫到的同名选项不再重复记录。
            if (state.LooseChoiceLabels.Contains(text))
            {
                continue;
            }

            var interpolated = text.Contains("[", StringComparison.Ordinal) || text.Contains("{", StringComparison.Ordinal);
            state.LooseChoiceLabels.Add(text);
            block.Drafts.Add(state.AddControl(new ControlDraft
            {
                OwnerType = "menu",
                Kind = "choice",
                Member = TrimMember(text),
                LabelField = "text",
                LabelSource = "screen",
                Confidence = interpolated ? 0.7 : 0.75,
                SuggestedAction = "include",
                Handlers = new List<string>(),
                EvidencePath = script.DisplayPath,
                LineNumber = 0,
                IsBytecode = true,
                Evidence = $"source:{script.DisplayPath} 的 .rpyc 提取出的 Menu 文本（界面/label 上下文未展开）"
                           + (interpolated ? "；含 [] 变量插值，朗读文本需运行期确认。" : "。"),
                NavigationReason = interpolated
                    ? "从 .rpyc 提取的 menu 文本，含变量插值，朗读内容需运行期确认。"
                    : "从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。",
            }));
        }

        if (block.Drafts.Count > 0)
        {
            state.MenuBlocks.Add(block);
        }
    }

    /// <summary>取文本字符串里第一个字面量；<paramref name="beforeKeyword"/> 之后出现的字面量不算（避免把 action 参数当标签）。</summary>
    private static string? ExtractFirstLiteral(string text, string beforeKeyword)
    {
        var keywordIndex = text.IndexOf(beforeKeyword, StringComparison.Ordinal);
        var limit = keywordIndex >= 0 ? keywordIndex : text.Length;
        foreach (Match match in TextLiteralRegex.Matches(text))
        {
            if (match.Groups["text"].Index >= limit)
            {
                break;
            }

            var value = UnescapeLiteral(match.Groups["text"].Value).Trim();
            if (value.Length > 0)
            {
                return value;
            }
        }

        return null;
    }

    private static string? FindChildText(string[] lines, int startIndex, int endExclusive, int controlIndent)
    {
        var limit = Math.Min(endExclusive, startIndex + MaxEvidenceLines);
        for (var j = startIndex + 1; j < limit; j++)
        {
            var line = lines[j];
            if (IsBlankOrComment(line))
            {
                continue;
            }

            if (IndentWidth(line) <= controlIndent)
            {
                return null;
            }

            var match = TextChildRegex.Match(line);
            if (match.Success)
            {
                var value = UnescapeLiteral(match.Groups["text"].Value).Trim();
                if (value.Length > 0)
                {
                    return value;
                }
            }
        }

        return null;
    }

    /// <summary>取控件的 action 表达式（同行或子块；只用于 handler 绑定证据，不推断行为）。</summary>
    private static string ExtractAction(string inlineRest, string[] lines, int startIndex, int endExclusive, int controlIndent)
    {
        var inline = ExtractAction(inlineRest, string.Empty);
        if (inline.Length > 0 && inline != "key")
        {
            return inline;
        }

        var limit = Math.Min(endExclusive, startIndex + MaxEvidenceLines);
        for (var j = startIndex + 1; j < limit; j++)
        {
            var line = lines[j];
            if (IsBlankOrComment(line))
            {
                continue;
            }

            if (IndentWidth(line) <= controlIndent)
            {
                break;
            }

            var action = ExtractAction(line, string.Empty);
            if (action.Length > 0 && action != "key")
            {
                return action;
            }
        }

        return string.Empty;
    }

    private static string ExtractAction(string rest, string fallback)
    {
        var match = ActionRegex.Match(rest);
        if (!match.Success)
        {
            return fallback;
        }

        var action = RenpySupport.OneLine(match.Groups["action"].Value.Trim());
        if (action.Length == 0)
        {
            return fallback;
        }

        return action.Length <= MaxHandlerLength ? action : action[..(MaxHandlerLength - 1)] + "…";
    }

    private static int FindBlockEnd(string[] lines, int start, int baseIndent)
    {
        for (var j = start + 1; j < lines.Length; j++)
        {
            var line = lines[j];
            if (IsBlankOrComment(line))
            {
                continue;
            }

            if (IndentWidth(line) <= baseIndent)
            {
                return j;
            }
        }

        return lines.Length;
    }

    private static bool IsBlankOrComment(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.Length == 0 || trimmed.StartsWith('#');
    }

    private static int IndentWidth(string line)
    {
        var width = 0;
        foreach (var ch in line)
        {
            if (ch == ' ')
            {
                width++;
            }
            else if (ch == '\t')
            {
                width += 4;
            }
            else
            {
                break;
            }
        }

        return width;
    }

    private static string TrimMember(string value)
    {
        var text = RenpySupport.OneLine(value).Trim();
        return text.Length <= MaxMemberLength ? text : text[..(MaxMemberLength - 1)] + "…";
    }

    private static string UnescapeLiteral(string value)
    {
        return value.Replace("\\\"", "\"", StringComparison.Ordinal)
            .Replace("\\'", "'", StringComparison.Ordinal)
            .Replace("\\n", " ", StringComparison.Ordinal);
    }

    /// <summary>收集扫描结果并在最后统一排序、分配 ctl-xxx id、构造模型对象。</summary>
    private sealed class ScanState
    {
        private readonly List<ControlDraft> _controls = new();
        private readonly Dictionary<string, ControlDraft> _controlIndex = new(StringComparer.Ordinal);

        public List<MenuBlockDraft> MenuBlocks { get; } = new();

        public HashSet<string> LooseChoiceLabels { get; } = new(StringComparer.Ordinal);

        public int LoopCount { get; set; }

        public int SkippedMenuBlocks { get; set; }

        public ControlDraft AddControl(ControlDraft draft)
        {
            var identity = draft.OwnerType + "\u001f" + draft.Kind + "\u001f" + draft.Member;
            if (_controlIndex.TryGetValue(identity, out var existing))
            {
                existing.Occurrences++;
                return existing;
            }

            _controlIndex[identity] = draft;
            _controls.Add(draft);
            return draft;
        }

        public ControlSurfaceReport Build(RenpyScriptInventory inventory)
        {
            var report = new ControlSurfaceReport();

            var ordered = _controls
                .OrderBy(SuggestRank)
                .ThenByDescending(c => c.Confidence)
                .ThenBy(c => c.OwnerType, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Member, StringComparer.Ordinal)
                .ThenBy(c => c.EvidencePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.LineNumber)
                .ToList();

            if (ordered.Count > MaxControls)
            {
                report.Notes.Add($"静态扫描到 {ordered.Count} 个控件，超过上限 {MaxControls} 个，只保留前 {MaxControls} 个。");
                ordered = ordered.Take(MaxControls).ToList();
            }

            var idByDraft = new Dictionary<ControlDraft, string>();
            for (var i = 0; i < ordered.Count; i++)
            {
                var draft = ordered[i];
                var id = "ctl-" + (i + 1).ToString("D3", CultureInfo.InvariantCulture);
                idByDraft[draft] = id;

                report.Controls.Add(new ControlFact
                {
                    Id = id,
                    OwnerType = draft.OwnerType,
                    Member = draft.Member,
                    Kind = draft.Kind,
                    LabelField = draft.LabelField,
                    LabelSource = draft.LabelSource,
                    Handlers = new List<string>(draft.Handlers),
                    Confidence = draft.Confidence,
                    SuggestedAction = draft.SuggestedAction,
                    Evidence = new List<string> { draft.Evidence },
                });

                report.Navigation.Add(new NavigationCandidate
                {
                    ControlId = id,
                    Suggest = draft.SuggestedAction,
                    Confidence = draft.Confidence,
                    Reason = draft.NavigationReason,
                });
            }

            AddBindings(report, idByDraft);

            AddNotes(report, inventory);
            return report;
        }

        private void AddBindings(ControlSurfaceReport report, Dictionary<ControlDraft, string> idByDraft)
        {
            var bindings = new List<ControlBinding>();

            foreach (var (draft, id) in idByDraft.OrderBy(pair => pair.Value, StringComparer.Ordinal))
            {
                if (draft.LabelField == "text")
                {
                    var to = draft.IsBytecode
                        ? "menu:bytecode"
                        : draft.Kind == "choice"
                            ? "menu:" + draft.OwnerType
                            : "screen:" + draft.OwnerType;
                    bindings.Add(new ControlBinding
                    {
                        From = id,
                        To = to,
                        Kind = "label",
                        Confidence = draft.Confidence >= 0.7 ? 0.9 : 0.6,
                        Note = draft.IsBytecode
                            ? "来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。"
                            : draft.Kind == "choice"
                                ? "menu 选项文本直接作为可朗读标签。"
                                : "screen 内可读文本直接作为标签绑定。",
                    });
                }

                foreach (var handler in draft.Handlers)
                {
                    bindings.Add(new ControlBinding
                    {
                        From = id,
                        To = "handler:" + draft.OwnerType + "." + handler,
                        Kind = "handler",
                        Confidence = 0.6,
                        Note = "action 表达式，只作为事件线索；具体可读反馈需运行期确认。",
                    });
                }
            }

            foreach (var block in MenuBlocks)
            {
                var ids = block.Drafts
                    .Where(idByDraft.ContainsKey)
                    .Select(draft => idByDraft[draft])
                    .ToList();
                for (var i = 0; i + 1 < ids.Count; i++)
                {
                    bindings.Add(new ControlBinding
                    {
                        From = ids[i],
                        To = ids[i + 1],
                        Kind = "menu-group",
                        Confidence = 0.4,
                        Note = "同一 menu 的相邻选项，导航/朗读顺序需真机确认。",
                    });
                }
            }

            if (bindings.Count > MaxBindings)
            {
                report.Notes.Add($"控件绑定 {bindings.Count} 条，超过上限 {MaxBindings} 条，只保留前 {MaxBindings} 条。");
                bindings = bindings.Take(MaxBindings).ToList();
            }

            report.Bindings.AddRange(bindings);
        }

        private void AddNotes(ControlSurfaceReport report, RenpyScriptInventory inventory)
        {
            if (_controls.Count == 0)
            {
                report.Notes.Add(
                    "未在可读 .rpy 中发现 screen 定义或 menu 选项；控件可能定义在 .rpyc/RPA 里。");
            }
            else
            {
                report.Notes.Add(
                    $"静态扫描到 {_controls.Count} 个控件；include 表示静态看有可读文本，review 表示控件存在但文本/绑定需人工确认，record 表示仅记录存在。");
            }

            report.Notes.Add(
                "静态扫 screen 文本与 menu 选项：循环/条件/变量文本生成的控件、imagemap 与样式未展开；" +
                "控件文本可能被 screen 参数或翻译覆盖，构建补丁后仍需 verify 与真机确认。");

            if (LoopCount > 0)
            {
                report.Notes.Add(
                    $"screen 里有 {LoopCount} 处 for/while 循环，循环生成的控件只按静态文本记录一份，未按运行期展开。");
            }

            if (inventory.SkippedOverlayDirectories)
            {
                report.Notes.Add(
                    "已跳过本工具生成的覆盖层目录 game/" + string.Join("、", inventory.OverlayDirectories) + "。");
            }

            var packedSources = inventory.MenuScripts.Where(s => s.Menus.Count > 0).ToList();
            if (packedSources.Count > 0)
            {
                report.Notes.Add(
                    $"有 {packedSources.Count} 个 .rpyc/RPA 脚本只能提取菜单文本（共 {packedSources.Sum(s => s.Menus.Count)} 条），" +
                    "screen 内部的按钮/焦点结构未展开。");
            }

            if (inventory.LooseRpycTotal > 0)
            {
                report.Notes.Add(
                    $"game/ 下另有 {inventory.LooseRpycTotal} 个松散 .rpyc；字节码只能提取菜单文本，控件结构不可静态读。");
            }

            foreach (var archive in inventory.Archives.Where(a => a.RpycCount > 0))
            {
                report.Notes.Add(
                    $"{archive.DisplayPath} 内 {archive.RpycCount} 个 .rpyc 以字节码打包：只提取菜单文本，screen 定义不可静态读。");
            }

            foreach (var truncated in inventory.TruncatedSources)
            {
                report.Notes.Add(truncated);
            }
        }

        private static int SuggestRank(ControlDraft draft) => draft.SuggestedAction switch
        {
            "include" => 0,
            "review" => 1,
            _ => 2,
        };
    }

    private sealed class MenuBlockDraft
    {
        public string OwnerType { get; init; } = "menu";

        public string DisplayPath { get; init; } = string.Empty;

        public int StartLine { get; init; }

        public bool IsBytecode { get; init; }

        public List<ControlDraft> Drafts { get; } = new();
    }

    private sealed class ControlDraft
    {
        public string OwnerType { get; init; } = string.Empty;

        public string Kind { get; init; } = string.Empty;

        public string Member { get; init; } = string.Empty;

        public string? LabelField { get; init; }

        public string LabelSource { get; init; } = "none";

        public double Confidence { get; init; }

        public string SuggestedAction { get; init; } = "record";

        public List<string> Handlers { get; init; } = new();

        public string EvidencePath { get; init; } = string.Empty;

        public int LineNumber { get; init; }

        public bool IsBytecode { get; init; }

        public string Evidence { get; init; } = string.Empty;

        public string NavigationReason { get; init; } = string.Empty;

        public int Occurrences { get; set; } = 1;
    }
}

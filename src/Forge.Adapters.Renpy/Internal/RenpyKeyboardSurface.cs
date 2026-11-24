using System.Text;
using System.Text.RegularExpressions;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Adapters.Renpy.Internal;

/// <summary>
/// 从可静态读取的 Ren'Py 脚本里收集键盘证据，填充 <see cref="KeyboardSurfaceReport"/>。
///
/// <para>只做静态文本扫描：<c>key</c> 语句（屏幕/界面里声明的按键）与 <c>config.keymap</c> 赋值
/// （改写引擎键位）。Ren'Py 引擎自带的默认键位单独放在 <see cref="KeyboardSurfaceReport.EngineDefaults"/>，
/// 绝不混进 <see cref="KeyboardSurfaceReport.Bindings"/>；读不到的来源（.rpyc/RPA/超限）写进 Unscannable，
/// 不猜、不编造。</para>
/// </summary>
internal static class RenpyKeyboardSurface
{
    /// <summary>Bindings 上限，超过后截断并写 Notes（防止超长 Brief）。</summary>
    public const int MaxBindings = 120;

    private const int MaxActionLength = 100;

    /// <summary>Ren'Py 引擎默认键位（config.keymap 出厂值里最常用的导航/推进/跳过键）。</summary>
    private static readonly string[] DefaultEngineKeys =
    {
        "UpArrow",
        "DownArrow",
        "LeftArrow",
        "RightArrow",
        "Enter",
        "Space",
        "Escape",
        "Tab",
        "Ctrl",
        "PageUp",
    };

    private static readonly Regex KeyStatementRegex = new(
        @"^\s*key\s+(?<q>[""'])(?<key>[^""']+)\k<q>(?<rest>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex KeymapItemAssignRegex = new(
        @"^\s*config\.keymap\s*\[\s*[""'](?<name>[A-Za-z_][A-Za-z0-9_]*)[""']\s*\]\s*\+?=\s*(?<rhs>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex KeymapAppendRegex = new(
        @"^\s*config\.keymap\s*\[\s*[""'](?<name>[A-Za-z_][A-Za-z0-9_]*)[""']\s*\]\.append\s*\((?<rhs>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex KeymapDictAssignRegex = new(
        @"^\s*config\.keymap\s*=\s*(?<rhs>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex QuotedLiteralRegex = new(
        @"[""'](?<value>[^""']*)[""']",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DictPairListRegex = new(
        @"[""']?(?<name>[A-Za-z_][A-Za-z0-9_]*)[""']?\s*:\s*\[(?<items>[^\]]*)\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DictPairSingleRegex = new(
        @"[""']?(?<name>[A-Za-z_][A-Za-z0-9_]*)[""']?\s*:\s*[""'](?<key>[^""']+)[""']",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FuncPairListRegex = new(
        @"(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*\[(?<items>[^\]]*)\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FuncPairSingleRegex = new(
        @"(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*[""'](?<key>[^""']+)[""']",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static KeyboardSurfaceReport Build(RenpyScriptInventory inventory)
    {
        var report = new KeyboardSurfaceReport();
        var keyStatements = new Dictionary<string, BindingDraft>(StringComparer.Ordinal);
        var keymapAssignments = new Dictionary<string, BindingDraft>(StringComparer.Ordinal);

        foreach (var script in inventory.TextScripts)
        {
            ScanTextScript(script, keyStatements, keymapAssignments);
        }

        var ordered = keyStatements.Values
            .Concat(keymapAssignments.Values)
            .OrderBy(b => b.Key, StringComparer.OrdinalIgnoreCase)
            .ThenBy(b => b.Source, StringComparer.Ordinal)
            .ThenBy(b => b.EvidencePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(b => b.Action, StringComparer.Ordinal)
            .ToList();

        if (ordered.Count > MaxBindings)
        {
            report.Notes.Add($"静态扫描到 {ordered.Count} 条键位绑定，超过上限 {MaxBindings} 条，只保留前 {MaxBindings} 条。");
            ordered = ordered.Take(MaxBindings).ToList();
            inventory.TruncatedSources.Add($"键位绑定超过 {MaxBindings} 条，已截断。");
        }

        foreach (var draft in ordered)
        {
            report.Bindings.Add(new KeyboardBinding
            {
                Key = draft.Key,
                Action = draft.Action,
                Source = draft.Source,
                EvidencePath = draft.EvidencePath,
                Confidence = draft.Confidence,
                Note = draft.BuildNote(),
            });
        }

        report.RebuildOccupiedKeys();

        report.EngineDefaults.AddRange(DefaultEngineKeys);
        report.KeyboardOnlyEvidence = false;

        AddNotes(report, inventory);
        AddUnscannable(report, inventory);
        return report;
    }

    private static void ScanTextScript(
        RenpyTextScriptSource script,
        Dictionary<string, BindingDraft> keyStatements,
        Dictionary<string, BindingDraft> keymapAssignments)
    {
        var lines = script.Text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];

            var keyMatch = KeyStatementRegex.Match(line);
            if (keyMatch.Success)
            {
                var rawKey = keyMatch.Groups["key"].Value.Trim();
                if (rawKey.Length > 0)
                {
                    AddKeyStatement(keyStatements, script.DisplayPath, i + 1, rawKey, keyMatch.Groups["rest"].Value);
                }

                continue;
            }

            var itemMatch = KeymapItemAssignRegex.Match(line);
            if (itemMatch.Success)
            {
                var block = CollectBlock(lines, i, itemMatch.Groups["rhs"].Index, out var lastLine);
                AddKeymapAssignment(
                    keymapAssignments,
                    script.DisplayPath,
                    i + 1,
                    itemMatch.Groups["name"].Value,
                    ExtractQuotedLiterals(block));
                i = lastLine;
                continue;
            }

            var appendMatch = KeymapAppendRegex.Match(line);
            if (appendMatch.Success)
            {
                var block = CollectBlock(lines, i, appendMatch.Groups["rhs"].Index, out var lastLine);
                AddKeymapAssignment(
                    keymapAssignments,
                    script.DisplayPath,
                    i + 1,
                    appendMatch.Groups["name"].Value,
                    ExtractQuotedLiterals(block));
                i = lastLine;
                continue;
            }

            var dictMatch = KeymapDictAssignRegex.Match(line);
            if (dictMatch.Success)
            {
                var block = CollectBlock(lines, i, dictMatch.Groups["rhs"].Index, out var lastLine);
                foreach (var pair in ParseKeymapDict(block))
                {
                    AddKeymapAssignment(keymapAssignments, script.DisplayPath, i + 1, pair.Name, pair.Keys);
                }

                i = lastLine;
            }
        }
    }

    private static void AddKeyStatement(
        Dictionary<string, BindingDraft> bindings,
        string displayPath,
        int lineNumber,
        string rawKey,
        string rest)
    {
        var known = RenpyKeyNormalizer.TryNormalize(rawKey, out var normalized);
        var remainder = rest.Trim();
        string action;
        string? note = null;
        if (remainder.StartsWith(':'))
        {
            action = "key";
            note = "key 语句的 action 在子块里，静态扫描未展开。";
        }
        else
        {
            action = ExtractAction(remainder);
        }

        if (!known)
        {
            note = AppendNote(note, $"未识别的键名 {rawKey}，按原文保留，需真机确认。");
        }

        var evidence = displayPath + ":" + lineNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var identity = normalized + "\u001f" + action + "\u001f" + evidence;
        if (bindings.TryGetValue(identity, out var existing))
        {
            existing.RawVariants.Add(rawKey);
            return;
        }

        bindings[identity] = new BindingDraft
        {
            Key = normalized,
            Action = action,
            Source = "rpy-key",
            EvidencePath = evidence,
            Confidence = known ? 0.8 : 0.5,
            Note = note,
        }
        .WithRawKey(rawKey);
    }

    private static void AddKeymapAssignment(
        Dictionary<string, BindingDraft> bindings,
        string displayPath,
        int lineNumber,
        string entryName,
        IReadOnlyList<string> rawKeys)
    {
        if (rawKeys.Count == 0)
        {
            return;
        }

        var evidence = displayPath + ":" + lineNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var rawKey in rawKeys)
        {
            var known = RenpyKeyNormalizer.TryNormalize(rawKey, out var normalized);
            var identity = normalized + "\u001f" + entryName;
            if (bindings.TryGetValue(identity, out var existing))
            {
                existing.RawVariants.Add(rawKey);
                existing.Occurrences++;
                continue;
            }

            bindings[identity] = new BindingDraft
            {
                Key = normalized,
                Action = entryName,
                Source = "keymap",
                EvidencePath = evidence,
                Confidence = known ? 0.9 : 0.5,
                Note = known
                    ? $"config.keymap 的 {entryName} 条目被赋值/追加；运行期是否生效取决于 init 顺序与条件。"
                    : $"未识别的键名 {rawKey}，按原文保留，需真机确认。",
            }
            .WithRawKey(rawKey);
        }
    }

    /// <summary>把 key 语句 rest 里的 action 表达式裁成 Brief 可显示的短文本。</summary>
    private static string ExtractAction(string remainder)
    {
        var text = remainder;
        if (text.StartsWith("action", StringComparison.Ordinal)
            && (text.Length == 6 || !char.IsLetterOrDigit(text[6])))
        {
            text = text[6..].TrimStart();
        }

        if (text.Length == 0)
        {
            return "key";
        }

        text = RenpySupport.OneLine(text);
        return text.Length <= MaxActionLength ? text : text[..(MaxActionLength - 1)] + "…";
    }

    /// <summary>从一段表达式里取出所有字面量字符串（用于 keymap 的键位列表）。</summary>
    private static List<string> ExtractQuotedLiterals(string block)
    {
        var values = new List<string>();
        foreach (Match match in QuotedLiteralRegex.Matches(block))
        {
            var value = match.Groups["value"].Value.Trim();
            if (value.Length > 0)
            {
                values.Add(value);
            }
        }

        return values;
    }

    /// <summary>解析 config.keymap = {...} / dict(...) 里的条目：条目名 → 键位字面量列表。</summary>
    private static List<(string Name, List<string> Keys)> ParseKeymapDict(string block)
    {
        var pairs = new List<(string Name, List<string> Keys)>();
        var isFuncForm = block.Contains("dict(", StringComparison.Ordinal);
        var pairRegex = isFuncForm ? FuncPairListRegex : DictPairListRegex;
        var singleRegex = isFuncForm ? FuncPairSingleRegex : DictPairSingleRegex;

        foreach (Match match in pairRegex.Matches(block))
        {
            var keys = ExtractQuotedLiterals(match.Groups["items"].Value);
            if (keys.Count > 0)
            {
                pairs.Add((match.Groups["name"].Value, keys));
            }
        }

        if (pairs.Count == 0)
        {
            foreach (Match match in singleRegex.Matches(block))
            {
                pairs.Add((match.Groups["name"].Value, new List<string> { match.Groups["key"].Value }));
            }
        }

        return pairs;
    }

    /// <summary>
    /// 从 <paramref name="startLine"/> 的 <paramref name="startColumn"/> 起收集一个括号块
    /// （[ ( { 任意一种，允许跨行）；用于 keymap 赋值的右侧表达式。没有括号时返回本行剩余部分。
    /// </summary>
    private static string CollectBlock(string[] lines, int startLine, int startColumn, out int lastLine)
    {
        lastLine = startLine;
        var builder = new StringBuilder();
        var depth = 0;
        var seenBracket = false;

        for (var i = startLine; i < lines.Length; i++)
        {
            var line = lines[i];
            var from = i == startLine ? startColumn : 0;
            if (from >= line.Length)
            {
                builder.Append('\n');
                continue;
            }

            foreach (var ch in line[from..])
            {
                builder.Append(ch);
                switch (ch)
                {
                    case '[':
                    case '(':
                    case '{':
                        depth++;
                        seenBracket = true;
                        break;
                    case ']':
                    case ')':
                    case '}':
                        depth--;
                        break;
                }

                if (seenBracket && depth <= 0)
                {
                    lastLine = i;
                    return builder.ToString();
                }
            }

            builder.Append('\n');
            lastLine = i;
            if (!seenBracket)
            {
                return builder.ToString();
            }
        }

        return builder.ToString();
    }

    private static void AddNotes(KeyboardSurfaceReport report, RenpyScriptInventory inventory)
    {
        report.Notes.Add(
            "键位来自 game/ 下可读 .rpy 的静态文本扫描（key 语句与 config.keymap 赋值），没有运行游戏；" +
            "条件分支/循环里未执行的赋值无法判断，建议真机复核。");
        report.Notes.Add(
            "EngineDefaults 是 Ren'Py 引擎默认键位（可被游戏覆盖），只作对照，未计入 Bindings。");

        if (inventory.SkippedOverlayDirectories)
        {
            report.Notes.Add(
                "已跳过本工具生成的覆盖层目录 game/" + string.Join("、", inventory.OverlayDirectories) +
                "（其中的 key 语句来自生成物，不计入游戏自定义键）。");
        }

        if (report.Bindings.Count == 0)
        {
            report.Notes.Add(
                "未在可读 .rpy 中发现 key 语句或 config.keymap 赋值；键位可能定义在 .rpyc/RPA 里或完全使用引擎默认。");
        }
        else
        {
            var keyCount = report.OccupiedKeys.Count;
            report.Notes.Add(
                $"静态扫描到 {report.Bindings.Count} 条游戏自定义键位，去重后占用 {keyCount} 个键名；同一键名可能存在多个动作。");
        }

        foreach (var truncated in inventory.TruncatedSources)
        {
            report.Notes.Add(truncated);
        }
    }

    private static void AddUnscannable(KeyboardSurfaceReport report, RenpyScriptInventory inventory)
    {
        if (inventory.LooseRpycTotal > 0)
        {
            report.Unscannable.Add(new KeyboardUnscannable
            {
                Source = "game/*.rpyc",
                Reason = $"game/ 下另有 {inventory.LooseRpycTotal} 个松散 .rpyc 是编译字节码：" +
                         "菜单文本可提取，但键位/screen 定义静态不可读。",
                SuggestedAction = "runtime-probe",
            });
        }

        foreach (var archive in inventory.Archives)
        {
            if (archive.RpycCount == 0)
            {
                continue;
            }

            report.Unscannable.Add(new KeyboardUnscannable
            {
                Source = archive.DisplayPath,
                Reason = $"归档内 {archive.RpycCount} 个 .rpyc 编译字节码（已解析 {archive.RpycRead} 个，提取菜单 {archive.ExtractedMenuItems} 条）；" +
                         "键位与 screen 定义在字节码里，静态不可读。",
                SuggestedAction = "runtime-probe",
            });
        }

        foreach (var failure in inventory.Failures
                     .OrderBy(f => f.Source, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(f => f.Reason, StringComparer.Ordinal))
        {
            report.Unscannable.Add(new KeyboardUnscannable
            {
                Source = failure.Source,
                Reason = failure.Reason,
                SuggestedAction = "runtime-probe",
            });
        }
    }

    private static string AppendNote(string? existing, string addition)
    {
        if (string.IsNullOrEmpty(existing))
        {
            return addition;
        }

        return existing + " " + addition;
    }

    /// <summary>收集阶段的内部草稿；去重后转成模型里的 KeyboardBinding。</summary>
    private sealed class BindingDraft
    {
        public string Key { get; init; } = string.Empty;

        public string Action { get; init; } = string.Empty;

        public string Source { get; init; } = string.Empty;

        public string EvidencePath { get; init; } = string.Empty;

        public double Confidence { get; init; }

        public string? Note { get; init; }

        public SortedSet<string> RawVariants { get; } = new(StringComparer.Ordinal);

        public int Occurrences { get; set; } = 1;

        public BindingDraft WithRawKey(string rawKey)
        {
            RawVariants.Add(rawKey);
            return this;
        }

        public string? BuildNote()
        {
            var note = Note;
            if (RawVariants.Count > 0)
            {
                var raw = string.Join("、", RawVariants);
                var differs = RawVariants.Count > 1 || !string.Equals(raw, Key, StringComparison.Ordinal);
                if (differs)
                {
                    note = AppendNote(note, "原始写法：" + raw + "。");
                }
            }

            if (Occurrences > 1)
            {
                note = AppendNote(note, $"该 keymap 条目共被赋值/追加 {Occurrences} 处，已合并。");
            }

            return note;
        }
    }
}

/// <summary>
/// Ren'Py keysym / 键名 → 报告里的规范化键名。只映射有把握的名字；
/// 未知名字按原文返回（调用方会标注“未识别”），不猜。
/// </summary>
internal static class RenpyKeyNormalizer
{
    private static readonly Dictionary<string, string> KeysymNames = new(StringComparer.Ordinal)
    {
        ["RETURN"] = "Enter",
        ["ESCAPE"] = "Escape",
        ["TAB"] = "Tab",
        ["SPACE"] = "Space",
        ["BACKSPACE"] = "Backspace",
        ["DELETE"] = "Delete",
        ["LSHIFT"] = "Shift",
        ["RSHIFT"] = "Shift",
        ["SHIFT"] = "Shift",
        ["LCTRL"] = "Ctrl",
        ["RCTRL"] = "Ctrl",
        ["CTRL"] = "Ctrl",
        ["LALT"] = "Alt",
        ["RALT"] = "Alt",
        ["ALT"] = "Alt",
        ["UP"] = "UpArrow",
        ["DOWN"] = "DownArrow",
        ["LEFT"] = "LeftArrow",
        ["RIGHT"] = "RightArrow",
        ["PAGEUP"] = "PageUp",
        ["PAGEDOWN"] = "PageDown",
        ["HOME"] = "Home",
        ["END"] = "End",
        ["INSERT"] = "Insert",
    };

    private static readonly HashSet<string> CanonicalNames = new(StringComparer.Ordinal)
    {
        "Enter",
        "Escape",
        "Tab",
        "Space",
        "Backspace",
        "Delete",
        "Shift",
        "Ctrl",
        "Alt",
        "UpArrow",
        "DownArrow",
        "LeftArrow",
        "RightArrow",
        "PageUp",
        "PageDown",
        "Home",
        "End",
        "Insert",
    };

    public static string Normalize(string raw) => TryNormalize(raw, out var key) ? key : NormalizeFallback(raw);

    public static bool TryNormalize(string raw, out string key)
    {
        key = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var value = raw.Trim();
        while (value.StartsWith("repeat_", StringComparison.OrdinalIgnoreCase))
        {
            value = value["repeat_".Length..];
        }

        if (value.StartsWith("K_", StringComparison.Ordinal))
        {
            return TryNormalizeKeysym(value[2..], out key);
        }

        if (CanonicalNames.Contains(value))
        {
            key = value;
            return true;
        }

        if (value.Length == 1)
        {
            if (char.IsAsciiDigit(value[0]))
            {
                key = value;
                return true;
            }

            if (char.IsAsciiLetter(value[0]))
            {
                key = char.ToUpperInvariant(value[0]).ToString();
                return true;
            }
        }

        return false;
    }

    private static bool TryNormalizeKeysym(string name, out string key)
    {
        key = string.Empty;
        if (name.Length == 0)
        {
            return false;
        }

        if (KeysymNames.TryGetValue(name, out var mapped))
        {
            key = mapped;
            return true;
        }

        if (name.Length == 1)
        {
            if (char.IsAsciiLetter(name[0]))
            {
                key = char.ToUpperInvariant(name[0]).ToString();
                return true;
            }

            if (char.IsAsciiDigit(name[0]))
            {
                key = name;
                return true;
            }
        }

        // K_KP0..K_KP9 与 pygame 2 的 K_KP_0..K_KP_9 两种写法。
        if (TryParseKeypad(name, out key))
        {
            return true;
        }

        if (name.Length is >= 2 and <= 3 && name[0] == 'F' && int.TryParse(name[1..], out var functionKey)
            && functionKey is >= 1 and <= 12)
        {
            key = "F" + functionKey.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }

        return false;
    }

    private static bool TryParseKeypad(string name, out string key)
    {
        key = string.Empty;
        var digits = name.StartsWith("KP_", StringComparison.Ordinal) ? name[3..] : name.StartsWith("KP", StringComparison.Ordinal) ? name[2..] : null;
        if (digits is { Length: 1 } && char.IsAsciiDigit(digits[0]))
        {
            key = "KeyPad" + digits;
            return true;
        }

        return false;
    }

    private static string NormalizeFallback(string raw)
    {
        var value = raw.Trim();
        while (value.StartsWith("repeat_", StringComparison.OrdinalIgnoreCase))
        {
            value = value["repeat_".Length..];
        }

        return value.Length == 0 ? "unknown" : value;
    }
}

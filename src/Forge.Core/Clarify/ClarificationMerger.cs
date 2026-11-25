using GalA11yForge.Core.Models;

namespace GalA11yForge.Core.Models;

/// <summary>
/// 把 clarify.json 的回答合并进 analysis/plan。只做“真的能影响产物”的映射：
/// - AffectsAnalysis：全键盘确认、补充按键 → 写回 KeyboardSurface；
/// - ManualTodo：QTE/避开配音等无法自动处理的项 → plan.json 的人工待办；
/// 其余只写 DerivedNotes，不冒充任何已实现能力。
/// </summary>
public static class ClarificationMerger
{
    public const string UserClarifySource = "user-clarify";
    public const string ManualTodoPrefix = "clarify-";

    /// <summary>把可合并的答案写进分析结果（就地修改）。重复调用是幂等的。</summary>
    public static void ApplyToAnalysis(AnalysisReport analysis, ClarificationSheet? sheet)
    {
        if (sheet is null || analysis is null)
        {
            return;
        }

        analysis.Keyboard ??= new KeyboardSurfaceReport();
        var keyboard = analysis.Keyboard;

        if (sheet.Answers.TryGetValue(ClarificationCatalog.FullKeyboard, out var fullKeyboard)
            && fullKeyboard.Confirmed)
        {
            if (IsAffirmative(fullKeyboard.Value))
            {
                if (!keyboard.KeyboardOnlyEvidence)
                {
                    keyboard.KeyboardOnlyEvidence = true;
                }

                AddNote(keyboard.Notes, "用户/AI 在澄清表确认：游戏可全程用键盘完成（来源 clarify.json，未经运行期验证）。");
            }
            else if (IsNegative(fullKeyboard.Value))
            {
                if (keyboard.KeyboardOnlyEvidence)
                {
                    keyboard.KeyboardOnlyEvidence = false;
                }

                AddNote(keyboard.Notes, "用户/AI 在澄清表确认：游戏需要鼠标/触摸，不能全程键盘完成（来源 clarify.json）。");
            }
        }

        if (sheet.Answers.TryGetValue(ClarificationCatalog.OccupiedKeys, out var occupied) && occupied.Confirmed)
        {
            if (IsNegative(occupied.Value) && !HasExtraKeysAnswer(sheet))
            {
                AddNote(keyboard.Notes, "用户/AI 在澄清表确认：没有静态分析之外的按键占用（来源 clarify.json）。");
            }
            else if (IsAffirmative(occupied.Value) && !HasExtraKeysAnswer(sheet))
            {
                AddNote(keyboard.Notes, "用户/AI 在澄清表表示还有未探测到的按键占用，但未给出键名；热键避让请人工复核（来源 clarify.json）。");
            }
        }

        if (sheet.Answers.TryGetValue(ClarificationCatalog.OccupiedKeysList, out var list) && list.Confirmed
            && !string.IsNullOrWhiteSpace(list.Value) && !IsUnknown(list.Value))
        {
            var added = 0;
            foreach (var raw in SplitKeys(list.Value))
            {
                var key = NormalizeKeyName(raw);
                if (key.Length == 0)
                {
                    continue;
                }

                if (keyboard.Bindings.Any(b => string.Equals(b.Key, key, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                keyboard.Bindings.Add(new KeyboardBinding
                {
                    Key = key,
                    Action = "user-reported",
                    Source = UserClarifySource,
                    EvidencePath = "clarify.json",
                    Confidence = 1.0,
                    Note = "来自 clarify.json 的用户/AI 回答；静态分析未发现此键。",
                });
                added++;
            }

            keyboard.RebuildOccupiedKeys();
            if (added > 0)
            {
                AddNote(keyboard.Notes, $"已从 clarify.json 合并 {added} 个用户/AI 补充的按键（置信度 1.0，未经运行期验证）。");
            }
        }
    }

    /// <summary>把澄清结果写进 plan 的人工待办（就地对 plan 修改；重复调用按 Id 去重）。</summary>
    public static void AddToPlan(PatchPlan plan, ClarificationSheet? sheet)
    {
        if (plan is null || sheet is null)
        {
            return;
        }

        plan.ManualTodo ??= new List<ManualTodoItem>();

        foreach (var question in sheet.Questions)
        {
            if (!question.ImportantForQuality || sheet.IsAnswered(question.Id))
            {
                continue;
            }

            // occupied-keys-list 已经补充了键名时，occupied-keys 的“还有吗”已被覆盖，
            // 不再提示用户重复回答，避免 plan 里出现一条已经过时的待办。
            if (string.Equals(question.Id, ClarificationCatalog.OccupiedKeys, StringComparison.OrdinalIgnoreCase)
                && HasExtraKeysAnswer(sheet))
            {
                continue;
            }

            AddTodo(plan, question.Id,
                "澄清未回答：" + question.Text,
                $"{question.Why} 运行 forge clarify --answer {question.Id}=<值> 记录答案；未确认不会当成已知条件。",
                blocking: false);
        }

        if (TryGet(sheet, ClarificationCatalog.Qte, out var qte) && IsAffirmative(qte.Value))
        {
            AddTodo(plan, ClarificationCatalog.Qte,
                "游戏有快速反应环节（用户告知）",
                "工具不能自动降低 QTE/限时选项难度，也不会修改游戏规则。请人工确认是否需要外挂脚本、改配置或替代操作；本项已如实标为人工处理。",
                blocking: false);
        }

        if (TryGet(sheet, ClarificationCatalog.QteAssist, out var assist) && IsAffirmative(assist.Value))
        {
            AddTodo(plan, ClarificationCatalog.QteAssist,
                "需要降低 QTE 难度（人工处理）",
                "本工具没有实现游戏内 QTE 降难度，也不承诺能做到；请人工评估（改游戏配置/社区补丁/延长时间等），不要把此项当作已解决。",
                blocking: false);
        }

        if (TryGet(sheet, ClarificationCatalog.AvoidVoicedLines, out var avoid) && IsAffirmative(avoid.Value))
        {
            AddTodo(plan, ClarificationCatalog.AvoidVoicedLines,
                "需要避开已配音台词（人工处理）",
                "工具目前没有逐句配音元数据，无法自动判断哪些台词有配音。请人工确认是否接受“配音+TTS 双读”，或提供配音清单后再调整。",
                blocking: false);
        }

        if (TryGet(sheet, ClarificationCatalog.FullKeyboard, out var keyboard) && IsNegative(keyboard.Value))
        {
            AddTodo(plan, ClarificationCatalog.FullKeyboard,
                "游戏不能全程键盘完成（用户告知）",
                "无障碍热键只能避让，不能替代鼠标/触摸操作；请在验收报告中明确“缺少完整键盘导航”，不要把它算作已解决。",
                blocking: false);
        }
    }

    /// <summary>由回答派生、可写进 clarify.json/report 的短说明（不含未确认答案）。</summary>
    public static List<string> BuildDerivedNotes(ClarificationSheet? sheet)
    {
        var notes = new List<string>();
        if (sheet is null)
        {
            return notes;
        }

        foreach (var question in sheet.Questions)
        {
            if (!sheet.Answers.TryGetValue(question.Id, out var answer) || !answer.Confirmed)
            {
                continue;
            }

            notes.Add($"{question.Id} = {answer.Value}");
        }

        return notes;
    }

    private static bool TryGet(ClarificationSheet sheet, string id, out ClarificationAnswer answer)
    {
        answer = new ClarificationAnswer();
        return sheet.Answers.TryGetValue(id, out answer!) && answer.Confirmed;
    }

    private static bool HasExtraKeysAnswer(ClarificationSheet sheet)
        => sheet.Answers.TryGetValue(ClarificationCatalog.OccupiedKeysList, out var list)
           && list.Confirmed && !string.IsNullOrWhiteSpace(list.Value) && !IsUnknown(list.Value);

    private static void AddTodo(PatchPlan plan, string id, string title, string detail, bool blocking)
    {
        var todoId = ManualTodoPrefix + id;
        if (plan.ManualTodo.Any(item => string.Equals(item.Id, todoId, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        plan.ManualTodo.Add(new ManualTodoItem
        {
            Id = todoId,
            Title = title,
            Detail = detail,
            Blocking = blocking,
        });
    }

    private static void AddNote(List<string> notes, string text)
    {
        if (!notes.Contains(text, StringComparer.Ordinal))
        {
            notes.Add(text);
        }
    }

    internal static bool IsAffirmative(string? value)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Length == 0 || IsUnknown(text))
        {
            return false;
        }

        if (text.StartsWith("不是", StringComparison.Ordinal)
            || text.StartsWith("否", StringComparison.Ordinal)
            || text.StartsWith("没有", StringComparison.Ordinal)
            || text.StartsWith("不", StringComparison.Ordinal)
            || text.StartsWith("无", StringComparison.Ordinal)
            || text.StartsWith("非", StringComparison.Ordinal))
        {
            return false;
        }

        return text.StartsWith("是", StringComparison.Ordinal)
               || text.StartsWith("有", StringComparison.Ordinal)
               || text.StartsWith("需要", StringComparison.Ordinal)
               || text.StartsWith("完全键盘", StringComparison.Ordinal);
    }

    internal static bool IsNegative(string? value)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Length == 0 || IsUnknown(text))
        {
            return false;
        }

        return text.StartsWith("不是", StringComparison.Ordinal)
               || text.StartsWith("否", StringComparison.Ordinal)
               || text.StartsWith("没有", StringComparison.Ordinal)
               || text.StartsWith("不需要", StringComparison.Ordinal)
               || text.StartsWith("无", StringComparison.Ordinal)
               || text.StartsWith("非", StringComparison.Ordinal);
    }

    internal static bool IsUnknown(string? value)
        => (value ?? string.Empty).Trim().StartsWith("不确定", StringComparison.Ordinal);

    private static IEnumerable<string> SplitKeys(string value)
        => value.Split(new[] { ',', '，', '、', ';', '；', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Trim())
            .Where(part => part.Length > 0);

    /// <summary>把常见中文键名归一化到 KeyboardSurface 的规范键名；未知写法原样保留。</summary>
    internal static string NormalizeKeyName(string raw)
    {
        var key = (raw ?? string.Empty).Trim();
        if (key.Length == 0)
        {
            return string.Empty;
        }

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["空格"] = "Space",
            ["空格键"] = "Space",
            ["回车"] = "Enter",
            ["回车键"] = "Enter",
            ["确认"] = "Enter",
            ["退出"] = "Escape",
            ["返回"] = "Escape",
            ["上"] = "UpArrow",
            ["下"] = "DownArrow",
            ["左"] = "LeftArrow",
            ["右"] = "RightArrow",
            ["制表"] = "Tab",
            ["Tab键"] = "Tab",
            ["删除"] = "Delete",
            ["退格"] = "Backspace",
            ["控制"] = "Ctrl",
            ["控制键"] = "Ctrl",
        };

        if (map.TryGetValue(key, out var mapped))
        {
            return mapped;
        }

        if (key.StartsWith("F", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(key[1..], out var functionKey)
            && functionKey is >= 1 and <= 12)
        {
            return "F" + functionKey.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (key.Length == 1 && char.IsLetter(key[0]))
        {
            return key.ToUpperInvariant();
        }

        if (key.Length == 1 && char.IsDigit(key[0]))
        {
            return key;
        }

        return key;
    }
}

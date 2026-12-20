using GalA11yForge.Core.Models;

namespace GalA11yForge.Core.Keyboard;

/// <summary>一条需要分配的无障碍快捷键请求（按候选优先级排序）。</summary>
public sealed class HotkeyRequest
{
    public required string ActionId { get; init; }

    public required string DisplayName { get; init; }

    /// <summary>按优先级排列的候选按键（第一个未被游戏占用的将被选中）。</summary>
    public required IReadOnlyList<string> Candidates { get; init; }
}

/// <summary>
/// 规划阶段产出的单条快捷键分配结果（记录在 plan.json.hotkeys 里）。
/// 若默认按键已被游戏占用，则自动跳过该占用键并顺延到下一个空闲键；
/// 若候选链全部被占用，则 <see cref="Skipped"/> 为 true（<see cref="AssignedKey"/> 为 null），绝不强抢游戏原键位。
/// </summary>
public sealed class AllocatedHotkey
{
    public string ActionId { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string PreferredKey { get; set; } = string.Empty;

    /// <summary>最终分配到的按键；全部候选均被游戏占用时为 null（已跳过绑定）。</summary>
    public string? AssignedKey { get; set; }

    /// <summary>是否因全部候选键均被游戏占用而跳过绑定。</summary>
    public bool Skipped { get; set; }

    /// <summary>因已被游戏占用（或已被前序无障碍动作占用）而跳过的按键清单。</summary>
    public List<string> SkippedKeys { get; set; } = new();

    /// <summary>面向玩家/日志的中文说明。</summary>
    public string Reason { get; set; } = string.Empty;
}

/// <summary>
/// 游戏占用键检查与无障碍热键分配器：
/// 根据静态扫描得到的 <see cref="KeyboardSurfaceReport"/>（OccupiedKeys + EngineDefaults），
/// 在生成补丁前检查每个候选无障碍热键；若已被游戏占用则自动跳过，避免与游戏原生按键冲突。
/// </summary>
public static class HotkeyAllocator
{
    /// <summary>按优先级为一组无障碍动作分配不与游戏冲突的热键。</summary>
    public static List<AllocatedHotkey> Allocate(
        KeyboardSurfaceReport? keyboard,
        IReadOnlyList<HotkeyRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);

        var occupiedByGame = BuildOccupiedSet(keyboard);
        var allocatedCanonical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<AllocatedHotkey>(requests.Count);

        foreach (var req in requests)
        {
            var preferred = req.Candidates.Count > 0 ? req.Candidates[0] : string.Empty;
            var skipped = new List<string>();
            string? chosen = null;

            foreach (var candidate in req.Candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                var canonical = NormalizeKey(candidate);
                if (occupiedByGame.Contains(canonical))
                {
                    skipped.Add(candidate);
                    continue;
                }

                if (allocatedCanonical.Contains(canonical))
                {
                    skipped.Add(candidate);
                    continue;
                }

                chosen = candidate;
                allocatedCanonical.Add(canonical);
                break;
            }

            if (chosen is not null)
            {
                var reason = skipped.Count == 0
                    ? $"使用默认键 {chosen}（未检测到游戏占用）。"
                    : $"检测到占用键 [{string.Join("、", skipped)}]，已自动跳过并改用 {chosen}。";
                results.Add(new AllocatedHotkey
                {
                    ActionId = req.ActionId,
                    DisplayName = req.DisplayName,
                    PreferredKey = preferred,
                    AssignedKey = chosen,
                    Skipped = false,
                    SkippedKeys = skipped,
                    Reason = reason,
                });
            }
            else
            {
                results.Add(new AllocatedHotkey
                {
                    ActionId = req.ActionId,
                    DisplayName = req.DisplayName,
                    PreferredKey = preferred,
                    AssignedKey = null,
                    Skipped = true,
                    SkippedKeys = skipped,
                    Reason = skipped.Count > 0
                        ? $"候选键 [{string.Join("、", skipped)}] 均已被游戏占用，已跳过绑定以免冲突。"
                        : "未提供候选键，已跳过绑定。",
                });
            }
        }

        return results;
    }

    /// <summary>从已分配结果中读取指定动作的最终按键；若已跳过则返回空串，未配置时返回 fallback。</summary>
    public static string ResolveAssignedKey(
        IReadOnlyList<AllocatedHotkey>? allocations,
        string actionId,
        string fallbackKey)
    {
        if (allocations is null || allocations.Count == 0)
        {
            return fallbackKey;
        }

        for (var i = 0; i < allocations.Count; i++)
        {
            var item = allocations[i];
            if (!string.Equals(item.ActionId, actionId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return item.Skipped ? string.Empty : (item.AssignedKey ?? string.Empty);
        }

        return fallbackKey;
    }

    /// <summary>把各引擎的键名（Unity KeyCode / Ren'Py K_* / JS KeyboardEvent.code）统一归一化，用于冲突比对。</summary>
    public static string NormalizeKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var trimmed = raw.Trim();
        // 保留组合键结构（如 Ctrl+Alt+R），逐段归一化
        if (trimmed.Contains('+', StringComparison.Ordinal))
        {
            var parts = trimmed
                .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(NormalizeSingleToken);
            return string.Join("+", parts);
        }

        return NormalizeSingleToken(trimmed);
    }

    private static HashSet<string> BuildOccupiedSet(KeyboardSurfaceReport? keyboard)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (keyboard is null)
        {
            return set;
        }

        foreach (var key in keyboard.OccupiedKeys)
        {
            var norm = NormalizeKey(key);
            if (norm.Length > 0)
            {
                set.Add(norm);
            }
        }

        foreach (var key in keyboard.EngineDefaults)
        {
            var norm = NormalizeKey(key);
            if (norm.Length > 0)
            {
                set.Add(norm);
            }
        }

        foreach (var binding in keyboard.Bindings)
        {
            var norm = NormalizeKey(binding.Key);
            if (norm.Length > 0)
            {
                set.Add(norm);
            }
        }

        return set;
    }

    private static string NormalizeSingleToken(string token)
    {
        var t = token.Trim();
        if (t.StartsWith("K_", StringComparison.OrdinalIgnoreCase) && t.Length > 2)
        {
            t = t[2..];
        }
        else if (t.StartsWith("KeyCode.", StringComparison.OrdinalIgnoreCase) && t.Length > 8)
        {
            t = t[8..];
        }
        else if (t.StartsWith("Key", StringComparison.OrdinalIgnoreCase)
            && t.Length == 4
            && char.IsAsciiLetter(t[3]))
        {
            t = t[3..];
        }
        else if (t.StartsWith("Digit", StringComparison.OrdinalIgnoreCase)
            && t.Length == 6
            && char.IsAsciiDigit(t[5]))
        {
            t = t[5..];
        }
        else if (t.StartsWith("Alpha", StringComparison.OrdinalIgnoreCase)
            && t.Length == 6
            && char.IsAsciiDigit(t[5]))
        {
            t = t[5..];
        }

        return t.ToUpperInvariant() switch
        {
            "EQUALS" or "EQUAL" or "=" => "=",
            "MINUS" or "-" => "-",
            "BACKQUOTE" or "GRAVE" or "`" => "`",
            "RETURN" or "ENTER" or "KP_ENTER" or "KEYPADENTER" => "ENTER",
            "ESCAPE" or "ESC" => "ESC",
            "SPACE" or "SPACEBAR" or " " => "SPACE",
            "CONTROL" or "CTRL" or "LEFTCONTROL" or "RIGHTCONTROL" or "LCTRL" or "RCTRL" => "CTRL",
            "ALT" or "LEFTALT" or "RIGHTALT" or "LALT" or "RALT" => "ALT",
            "SHIFT" or "LEFTSHIFT" or "RIGHTSHIFT" or "LSHIFT" or "RSHIFT" => "SHIFT",
            "UPARROW" or "ARROWUP" or "UP" => "UP",
            "DOWNARROW" or "ARROWDOWN" or "DOWN" => "DOWN",
            "LEFTARROW" or "ARROWLEFT" or "LEFT" => "LEFT",
            "RIGHTARROW" or "ARROWRIGHT" or "RIGHT" => "RIGHT",
            var other => other,
        };
    }
}

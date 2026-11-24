using System.Globalization;

namespace GalA11yForge.Cli.KeyboardScan;

/// <summary>
/// 键名规范化：把 keyCode 数字、DOM <c>event.key</c>、RPG Maker 的语义符号（ok/cancel/...）、
/// TJS 虚拟键名（VK_RETURN/...）统一成简报约定的物理键名（Enter/F1/KeyPad8/UpArrow/A/0...）。
/// 识别不了时返回原始串；数字键 code 未知时由调用方加 KeyCode&lt;N&gt; 前缀，不编造键名。
/// </summary>
internal static class KeyNameNormalizer
{
    private static readonly Dictionary<int, string> KeyCodeNames = BuildKeyCodeNames();

    private static readonly Dictionary<string, string> Aliases = BuildAliases();

    /// <summary>keyCode 数字 → 约定键名；未知返回 null。</summary>
    public static string? FromKeyCode(int code)
        => KeyCodeNames.TryGetValue(code, out var name) ? name : null;

    /// <summary>尽力规范化任意键名/键码；识别不了时保留去空白后的原串。</summary>
    public static string Normalize(string? raw)
    {
        var value = raw?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
        {
            return FromKeyCode(code) ?? "KeyCode" + code.ToString(CultureInfo.InvariantCulture);
        }

        if (value.StartsWith("VK_", StringComparison.OrdinalIgnoreCase))
        {
            var virtualKey = value[3..];
            if (Aliases.TryGetValue("vk:" + virtualKey, out var virtualAlias))
            {
                return virtualAlias;
            }
        }

        if (Aliases.TryGetValue(value, out var alias))
        {
            return alias;
        }

        if (value.Length == 1)
        {
            var ch = value[0];
            if (ch is >= 'a' and <= 'z')
            {
                return char.ToUpperInvariant(ch).ToString();
            }

            if (ch is >= 'A' and <= 'Z')
            {
                return ch.ToString();
            }

            if (ch is >= '0' and <= '9')
            {
                return ch.ToString();
            }

            if (ch == ' ')
            {
                return "Space";
            }
        }

        return value;
    }

    private static Dictionary<int, string> BuildKeyCodeNames()
    {
        var names = new Dictionary<int, string>
        {
            [8] = "Backspace",
            [9] = "Tab",
            [13] = "Enter",
            [16] = "Shift",
            [17] = "Ctrl",
            [18] = "Alt",
            [19] = "Pause",
            [20] = "CapsLock",
            [27] = "Escape",
            [32] = "Space",
            [33] = "PageUp",
            [34] = "PageDown",
            [35] = "End",
            [36] = "Home",
            [37] = "LeftArrow",
            [38] = "UpArrow",
            [39] = "RightArrow",
            [40] = "DownArrow",
            [44] = "PrintScreen",
            [45] = "Insert",
            [46] = "Delete",
            [91] = "Meta",
            [92] = "Meta",
            [93] = "Meta",
            [96] = "KeyPad0",
            [97] = "KeyPad1",
            [98] = "KeyPad2",
            [99] = "KeyPad3",
            [100] = "KeyPad4",
            [101] = "KeyPad5",
            [102] = "KeyPad6",
            [103] = "KeyPad7",
            [104] = "KeyPad8",
            [105] = "KeyPad9",
            [106] = "KeyPadMultiply",
            [107] = "KeyPadAdd",
            [109] = "KeyPadSubtract",
            [110] = "KeyPadDecimal",
            [111] = "KeyPadDivide",
            [144] = "NumLock",
            [145] = "ScrollLock",
            [186] = "Semicolon",
            [187] = "Equal",
            [188] = "Comma",
            [189] = "Minus",
            [190] = "Period",
            [191] = "Slash",
            [192] = "Backquote",
            [219] = "BracketLeft",
            [220] = "Backslash",
            [221] = "BracketRight",
            [222] = "Quote",
        };

        for (var code = 48; code <= 57; code++)
        {
            names[code] = ((char)code).ToString();
        }

        for (var code = 65; code <= 90; code++)
        {
            names[code] = ((char)code).ToString();
        }

        for (var index = 1; index <= 12; index++)
        {
            names[111 + index] = "F" + index.ToString(CultureInfo.InvariantCulture);
        }

        return names;
    }

    private static Dictionary<string, string> BuildAliases()
    {
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["enter"] = "Enter",
            ["return"] = "Enter",
            ["esc"] = "Escape",
            ["escape"] = "Escape",
            ["tab"] = "Tab",
            ["space"] = "Space",
            ["backspace"] = "Backspace",
            ["back"] = "Backspace",
            ["delete"] = "Delete",
            ["del"] = "Delete",
            ["insert"] = "Insert",
            ["ins"] = "Insert",
            ["home"] = "Home",
            ["end"] = "End",
            ["pageup"] = "PageUp",
            ["pagedown"] = "PageDown",
            ["up"] = "UpArrow",
            ["down"] = "DownArrow",
            ["left"] = "LeftArrow",
            ["right"] = "RightArrow",
            ["uparrow"] = "UpArrow",
            ["downarrow"] = "DownArrow",
            ["leftarrow"] = "LeftArrow",
            ["rightarrow"] = "RightArrow",
            ["arrowup"] = "UpArrow",
            ["arrowdown"] = "DownArrow",
            ["arrowleft"] = "LeftArrow",
            ["arrowright"] = "RightArrow",
            ["shift"] = "Shift",
            ["control"] = "Ctrl",
            ["ctrl"] = "Ctrl",
            ["alt"] = "Alt",
            ["menu"] = "Alt",
            ["meta"] = "Meta",
            ["win"] = "Meta",
            ["windows"] = "Meta",
            ["command"] = "Meta",
            ["cmd"] = "Meta",
            ["capslock"] = "CapsLock",
            ["numlock"] = "NumLock",
            ["scrolllock"] = "ScrollLock",
            ["printscreen"] = "PrintScreen",
            ["pause"] = "Pause",
            ["contextmenu"] = "ContextMenu",
            // RPG Maker 的 Input.keyMapper 语义符号；code 未知时按默认物理键兜底，Note 会写明。
            ["ok"] = "Enter",
            ["cancel"] = "Escape",
            ["debug"] = "F9",
            ["pagedn"] = "PageDown",
            ["pageup2"] = "PageUp",
        };

        for (var index = 1; index <= 12; index++)
        {
            var name = "f" + index.ToString(CultureInfo.InvariantCulture);
            aliases[name] = "F" + index.ToString(CultureInfo.InvariantCulture);
            aliases["vk:" + name.ToUpperInvariant()] = "F" + index.ToString(CultureInfo.InvariantCulture);
            aliases["vk:" + name.ToUpperInvariant() + "_KEY"] = "F" + index.ToString(CultureInfo.InvariantCulture);
        }

        for (var index = 0; index <= 9; index++)
        {
            aliases["kp" + index.ToString(CultureInfo.InvariantCulture)] = "KeyPad" + index.ToString(CultureInfo.InvariantCulture);
            aliases["numpad" + index.ToString(CultureInfo.InvariantCulture)] = "KeyPad" + index.ToString(CultureInfo.InvariantCulture);
            aliases["vk:numpad" + index.ToString(CultureInfo.InvariantCulture)] = "KeyPad" + index.ToString(CultureInfo.InvariantCulture);
            aliases["keypad" + index.ToString(CultureInfo.InvariantCulture)] = "KeyPad" + index.ToString(CultureInfo.InvariantCulture);
        }

        void Vk(string name, string canonical) => aliases["vk:" + name] = canonical;

        Vk("RETURN", "Enter");
        Vk("ENTER", "Enter");
        Vk("ESCAPE", "Escape");
        Vk("ESC", "Escape");
        Vk("TAB", "Tab");
        Vk("SPACE", "Space");
        Vk("BACK", "Backspace");
        Vk("BACKSPACE", "Backspace");
        Vk("DELETE", "Delete");
        Vk("INSERT", "Insert");
        Vk("HOME", "Home");
        Vk("END", "End");
        Vk("PRIOR", "PageUp");
        Vk("PAGEUP", "PageUp");
        Vk("NEXT", "PageDown");
        Vk("PAGEDOWN", "PageDown");
        Vk("UP", "UpArrow");
        Vk("DOWN", "DownArrow");
        Vk("LEFT", "LeftArrow");
        Vk("RIGHT", "RightArrow");
        Vk("SHIFT", "Shift");
        Vk("LSHIFT", "Shift");
        Vk("RSHIFT", "Shift");
        Vk("CONTROL", "Ctrl");
        Vk("CTRL", "Ctrl");
        Vk("LCONTROL", "Ctrl");
        Vk("RCONTROL", "Ctrl");
        Vk("MENU", "Alt");
        Vk("ALT", "Alt");
        Vk("LMENU", "Alt");
        Vk("RMENU", "Alt");
        Vk("CAPITAL", "CapsLock");
        Vk("CAPSLOCK", "CapsLock");
        Vk("NUMLOCK", "NumLock");
        Vk("SCROLL", "ScrollLock");
        Vk("SNAPSHOT", "PrintScreen");
        Vk("PAUSE", "Pause");
        Vk("OEM_1", "Semicolon");
        Vk("OEM_PLUS", "Equal");
        Vk("OEM_COMMA", "Comma");
        Vk("OEM_MINUS", "Minus");
        Vk("OEM_PERIOD", "Period");
        Vk("OEM_2", "Slash");
        Vk("OEM_3", "Backquote");
        Vk("OEM_4", "BracketLeft");
        Vk("OEM_5", "Backslash");
        Vk("OEM_6", "BracketRight");
        Vk("OEM_7", "Quote");

        return aliases;
    }
}

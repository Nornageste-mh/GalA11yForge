using System.Globalization;

namespace GalA11yForge.Adapters.UnityMono.Internal;

/// <summary>
/// 按键名归一化：Unity InputManager 的 YAML 键名 / Input System 控件名 / <c>UnityEngine.KeyCode</c> 数值
/// → <see cref="GalA11yForge.Core.Models.KeyboardBinding.Key"/> 的统一写法。
///
/// <para>
/// 统一键名约定（与 KeyboardSurface 模型文档一致）：F1..F12、Enter、Escape、Tab、Space、Backspace、
/// Delete、Shift、Ctrl、Alt、UpArrow/DownArrow/LeftArrow/RightArrow、KeyPad0..9、A..Z、0..9。
/// 约定外但语义明确的键给可读 PascalCase 名（PageUp/Home/MouseLeft…），并在 Note 里保留原始写法；
/// 完全不认识的**原样保留**并由调用方标注“未识别”，绝不猜成别的键。
/// </para>
///
/// <para>本类只做纯函数映射，不读文件、不写盘，便于单元测试与复核。</para>
/// </summary>
internal static class UnityKeyNames
{
    private readonly record struct KeyNameMapping(string Key, string? Note);

    private static readonly Dictionary<string, KeyNameMapping> InputManagerMap = BuildInputManagerMap();

    private static readonly Dictionary<string, KeyNameMapping> InputSystemMap = BuildInputSystemMap();

    private static readonly Dictionary<int, string> KeyCodeMap = BuildKeyCodeMap();

    /// <summary>
    /// 规范化 InputManager 轴里的 positiveButton/negativeButton/alt* 键名。
    /// 返回 false 表示未识别（<paramref name="key"/> 为清洗后的原始写法，调用方应原样保留并标注）。
    /// </summary>
    public static bool TryNormalizeInputManagerKey(string raw, out string key, out string? note)
    {
        var cleaned = Clean(raw);
        if (cleaned.Length == 0)
        {
            key = raw;
            note = null;
            return false;
        }

        if (InputManagerMap.TryGetValue(cleaned, out var mapping))
        {
            key = mapping.Key;
            note = mapping.Note;
            return true;
        }

        key = cleaned;
        note = $"未识别的 InputManager 键名 \"{cleaned}\"，原样保留；静态扫描无法确认其含义。";
        return false;
    }

    /// <summary>
    /// 规范化 Input System 绑定路径里的控件段（如 <c>f5</c>、<c>numpad8</c>、<c>upArrow</c>）。
    /// 返回 false 表示未识别（<paramref name="key"/> 为清洗后的原始写法）。
    /// </summary>
    public static bool TryNormalizeInputSystemControl(string raw, out string key, out string? note)
    {
        var cleaned = Clean(raw);
        if (cleaned.Length == 0)
        {
            key = raw;
            note = null;
            return false;
        }

        if (InputSystemMap.TryGetValue(cleaned, out var mapping))
        {
            key = mapping.Key;
            note = mapping.Note;
            return true;
        }

        if (cleaned.Length == 1 && char.IsLetter(cleaned[0]))
        {
            key = char.ToUpperInvariant(cleaned[0]).ToString();
            note = null;
            return true;
        }

        if (cleaned.Length == 1 && char.IsDigit(cleaned[0]))
        {
            key = cleaned;
            note = null;
            return true;
        }

        if (cleaned.Length is >= 2 and <= 3 && cleaned[0] == 'f' &&
            int.TryParse(cleaned.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var function) &&
            function is >= 1 and <= 15)
        {
            key = "F" + function.ToString(CultureInfo.InvariantCulture);
            note = null;
            return true;
        }

        if (cleaned.StartsWith("numpad", StringComparison.OrdinalIgnoreCase) &&
            cleaned.Length == 7 && char.IsDigit(cleaned[6]))
        {
            key = "KeyPad" + cleaned[6];
            note = null;
            return true;
        }

        key = cleaned;
        note = $"未识别的 Input System 控件名 \"{cleaned}\"，原样保留；静态扫描无法确认其含义。";
        return false;
    }

    /// <summary>
    /// <c>UnityEngine.KeyCode</c> 数值 → 统一键名；不是键盘/鼠标类按键时返回 null（不参与键盘面）。
    /// </summary>
    public static string? TryDescribeKeyCode(int value) =>
        KeyCodeMap.TryGetValue(value, out var key) ? key : null;

    /// <summary>InputManager 里形如 <c>joystick button 0</c>、<c>[0]</c> 的手柄/摇杆绑定。</summary>
    public static bool IsNonKeyboardDevice(string raw)
    {
        var cleaned = Clean(raw);
        return cleaned.StartsWith("joystick", StringComparison.OrdinalIgnoreCase) ||
               cleaned.StartsWith("mouse", StringComparison.OrdinalIgnoreCase) && raw.StartsWith('[');
    }

    private static string Clean(string raw) => raw.Trim().Trim('"', '\'').Trim();

    private static Dictionary<string, KeyNameMapping> BuildInputManagerMap()
    {
        var map = new Dictionary<string, KeyNameMapping>(StringComparer.OrdinalIgnoreCase);

        void Add(string raw, string key, string? note = null) => map[raw] = new KeyNameMapping(key, note);

        Add("backspace", "Backspace");
        Add("tab", "Tab");
        Add("return", "Enter", "InputManager 键名 return 是 Unity 对回车的写法，规范化为 Enter。");
        Add("enter", "Enter");
        Add("escape", "Escape");
        Add("space", "Space");
        Add("delete", "Delete");
        Add("insert", "Insert");
        Add("home", "Home");
        Add("end", "End");
        Add("page up", "PageUp");
        Add("page down", "PageDown");
        Add("caps lock", "CapsLock");
        Add("numlock", "NumLock");
        Add("scroll lock", "ScrollLock");
        Add("print screen", "PrintScreen");
        Add("pause", "Pause");

        Add("up", "UpArrow", "InputManager 键名 up 规范化为 UpArrow。");
        Add("down", "DownArrow", "InputManager 键名 down 规范化为 DownArrow。");
        Add("left", "LeftArrow", "InputManager 键名 left 规范化为 LeftArrow。");
        Add("right", "RightArrow", "InputManager 键名 right 规范化为 RightArrow。");

        Add("left shift", "Shift", "左右 Shift 合并记为 Shift，原始写法保留在绑定 Note。");
        Add("right shift", "Shift", "左右 Shift 合并记为 Shift，原始写法保留在绑定 Note。");
        Add("left ctrl", "Ctrl", "左右 Ctrl 合并记为 Ctrl，原始写法保留在绑定 Note。");
        Add("right ctrl", "Ctrl", "左右 Ctrl 合并记为 Ctrl，原始写法保留在绑定 Note。");
        Add("left alt", "Alt", "左右 Alt 合并记为 Alt，原始写法保留在绑定 Note。");
        Add("right alt", "Alt", "左右 Alt 合并记为 Alt，原始写法保留在绑定 Note。");
        Add("left command", "Meta");
        Add("right command", "Meta");

        Add("back quote", "Backquote");
        Add("quote", "Quote");
        Add("semicolon", "Semicolon");
        Add("comma", "Comma");
        Add("period", "Period");
        Add("slash", "Slash");
        Add("backslash", "Backslash");
        Add("left bracket", "LeftBracket");
        Add("right bracket", "RightBracket");
        Add("minus", "Minus");
        Add("equals", "Equals");

        for (var i = 1; i <= 15; i++)
        {
            var text = i.ToString(CultureInfo.InvariantCulture);
            Add("f" + text, "F" + text);
        }

        for (var c = 'a'; c <= 'z'; c++)
        {
            map[c.ToString()] = new KeyNameMapping(char.ToUpperInvariant(c).ToString(), null);
        }

        for (var d = 0; d <= 9; d++)
        {
            var text = d.ToString(CultureInfo.InvariantCulture);
            Add(text, text);
            Add("keypad " + text, "KeyPad" + text);
        }

        Add("keypad enter", "KeyPadEnter");
        Add("keypad period", "KeyPadPeriod");
        Add("keypad divide", "KeyPadDivide");
        Add("keypad multiply", "KeyPadMultiply");
        Add("keypad minus", "KeyPadMinus");
        Add("keypad plus", "KeyPadPlus");
        Add("keypad equals", "KeyPadEquals");

        Add("mouse 0", "MouseLeft");
        Add("mouse 1", "MouseRight");
        Add("mouse 2", "MouseMiddle");
        for (var i = 3; i <= 6; i++)
        {
            Add("mouse " + i.ToString(CultureInfo.InvariantCulture), "MouseButton" + i.ToString(CultureInfo.InvariantCulture));
        }

        return map;
    }

    private static Dictionary<string, KeyNameMapping> BuildInputSystemMap()
    {
        var map = new Dictionary<string, KeyNameMapping>(StringComparer.OrdinalIgnoreCase);

        void Add(string control, string key, string? note = null) => map[control] = new KeyNameMapping(key, note);

        Add("space", "Space");
        Add("enter", "Enter");
        Add("escape", "Escape");
        Add("tab", "Tab");
        Add("backspace", "Backspace");
        Add("delete", "Delete");
        Add("insert", "Insert");
        Add("home", "Home");
        Add("end", "End");
        Add("pageUp", "PageUp");
        Add("pageDown", "PageDown");
        Add("capsLock", "CapsLock");
        Add("numLock", "NumLock");
        Add("scrollLock", "ScrollLock");
        Add("printScreen", "PrintScreen");
        Add("pause", "Pause");

        Add("upArrow", "UpArrow");
        Add("downArrow", "DownArrow");
        Add("leftArrow", "LeftArrow");
        Add("rightArrow", "RightArrow");

        Add("leftShift", "Shift", "左右 Shift 合并记为 Shift，原始写法保留在绑定 Note。");
        Add("rightShift", "Shift", "左右 Shift 合并记为 Shift，原始写法保留在绑定 Note。");
        Add("leftCtrl", "Ctrl", "左右 Ctrl 合并记为 Ctrl，原始写法保留在绑定 Note。");
        Add("rightCtrl", "Ctrl", "左右 Ctrl 合并记为 Ctrl，原始写法保留在绑定 Note。");
        Add("leftAlt", "Alt", "左右 Alt 合并记为 Alt，原始写法保留在绑定 Note。");
        Add("rightAlt", "Alt", "左右 Alt 合并记为 Alt，原始写法保留在绑定 Note。");
        Add("leftMeta", "Meta");
        Add("rightMeta", "Meta");

        Add("backquote", "Backquote");
        Add("quote", "Quote");
        Add("semicolon", "Semicolon");
        Add("comma", "Comma");
        Add("period", "Period");
        Add("slash", "Slash");
        Add("backslash", "Backslash");
        Add("leftBracket", "LeftBracket");
        Add("rightBracket", "RightBracket");
        Add("minus", "Minus");
        Add("equals", "Equals");

        for (var i = 1; i <= 15; i++)
        {
            var text = i.ToString(CultureInfo.InvariantCulture);
            Add("f" + text, "F" + text);
        }

        for (var d = 0; d <= 9; d++)
        {
            var text = d.ToString(CultureInfo.InvariantCulture);
            Add(text, text);
            Add("numpad" + text, "KeyPad" + text);
        }

        Add("numpadEnter", "KeyPadEnter");
        Add("numpadDivide", "KeyPadDivide");
        Add("numpadMultiply", "KeyPadMultiply");
        Add("numpadPlus", "KeyPadPlus");
        Add("numpadMinus", "KeyPadMinus");
        Add("numpadPeriod", "KeyPadPeriod");
        Add("numpadEquals", "KeyPadEquals");

        return map;
    }

    private static Dictionary<int, string> BuildKeyCodeMap()
    {
        var map = new Dictionary<int, string>
        {
            [8] = "Backspace",
            [9] = "Tab",
            [12] = "Clear",
            [13] = "Enter",
            [19] = "Pause",
            [27] = "Escape",
            [32] = "Space",
            [127] = "Delete",
        };

        for (var d = 0; d <= 9; d++)
        {
            map[48 + d] = d.ToString(CultureInfo.InvariantCulture);
        }

        for (var c = 'a'; c <= 'z'; c++)
        {
            map[97 + (c - 'a')] = char.ToUpperInvariant(c).ToString();
        }

        for (var d = 0; d <= 9; d++)
        {
            map[256 + d] = "KeyPad" + d.ToString(CultureInfo.InvariantCulture);
        }

        map[266] = "KeyPadPeriod";
        map[267] = "KeyPadDivide";
        map[268] = "KeyPadMultiply";
        map[269] = "KeyPadMinus";
        map[270] = "KeyPadPlus";
        map[271] = "KeyPadEnter";
        map[272] = "KeyPadEquals";
        map[273] = "UpArrow";
        map[274] = "DownArrow";
        map[275] = "RightArrow";
        map[276] = "LeftArrow";
        map[277] = "Insert";
        map[278] = "Home";
        map[279] = "End";
        map[280] = "PageUp";
        map[281] = "PageDown";
        map[300] = "NumLock";
        map[301] = "CapsLock";
        map[302] = "ScrollLock";
        map[303] = "Shift";
        map[304] = "Shift";
        map[305] = "Ctrl";
        map[306] = "Ctrl";
        map[307] = "Alt";
        map[308] = "Alt";
        map[309] = "Meta";
        map[310] = "Meta";
        map[323] = "MouseLeft";
        map[324] = "MouseRight";
        map[325] = "MouseMiddle";
        map[326] = "MouseButton3";
        map[327] = "MouseButton4";
        map[328] = "MouseButton5";
        map[329] = "MouseButton6";
        map[330] = "MouseButton7";
        map[331] = "MouseButton8";

        for (var i = 0; i < 12; i++)
        {
            map[282 + i] = "F" + (i + 1).ToString(CultureInfo.InvariantCulture);
        }

        for (var i = 0; i < 3; i++)
        {
            map[294 + i] = "F" + (13 + i).ToString(CultureInfo.InvariantCulture);
        }

        return map;
    }
}

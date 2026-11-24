using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace GalA11yForge.Core.Archives;

/// <summary>
/// 受限 pickle 解析失败时抛出。消息包含出错偏移与原因。
/// </summary>
public sealed class PickleFormatException : Exception
{
    public PickleFormatException(string message)
        : base(message)
    {
    }

    public PickleFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// pickle 中记录的类引用（GLOBAL / STACK_GLOBAL）。只保存模块名与类名，
/// 解析器不会加载或执行任何类型。
/// </summary>
public sealed class PickleClassRef
{
    internal PickleClassRef(string module, string name)
    {
        Module = module;
        Name = name;
    }

    /// <summary>模块名，例如 <c>renpy.ast</c>。</summary>
    public string Module { get; }

    /// <summary>类名，例如 <c>Say</c>。</summary>
    public string Name { get; }

    /// <summary><c>Module.Name</c>；模块名为空时仅返回类名。</summary>
    public string FullName => Module.Length == 0 ? Name : Module + "." + Name;

    internal bool IsBuiltin => Module is "__builtin__" or "builtins" or "exceptions";

    internal bool IsCopyReg => Module is "copy_reg" or "copyreg";

    public override string ToString() => "class:" + FullName;
}

/// <summary>
/// 受限解析得到的“惰性实例”：只保留类名、构造参数与状态字段，
/// 绝不调用原类构造器或 <c>__setstate__</c>。适用于读取 Ren'Py AST 这类
/// 只需要查看字段的静态分析场景。
/// </summary>
public sealed class PickleInstance
{
    private readonly object?[] _arguments;
    private readonly Dictionary<string, object?> _fields = new(StringComparer.Ordinal);

    internal PickleInstance(string module, string name, IReadOnlyList<object?> arguments)
    {
        Module = module;
        Name = name;
        _arguments = arguments is object?[] array ? (object?[])array.Clone() : arguments.ToArray();
    }

    /// <summary>类所在模块名；未知时可能为空。</summary>
    public string Module { get; }

    /// <summary>类名。</summary>
    public string Name { get; }

    /// <summary><c>Module.Name</c>；模块名为空时仅返回类名。</summary>
    public string ClassName => Module.Length == 0 ? Name : Module + "." + Name;

    /// <summary>构造参数（NEWOBJ / REDUCE / INST / OBJ 携带的参数）。</summary>
    public IReadOnlyList<object?> Arguments => _arguments;

    /// <summary>BUILD 合并后的字段：<c>__dict__</c> 与 <c>__slots__</c> 状态都并入这里。</summary>
    public IReadOnlyDictionary<string, object?> Fields => _fields;

    /// <summary>无法按字段字典合并的 BUILD 状态（例如 PyCode 的 4 元组状态）。</summary>
    public object? RawState { get; internal set; }

    /// <summary>读取字段；字段不存在时返回 <c>null</c>。用 <see cref="TryGetField"/> 区分缺失与 null。</summary>
    public object? GetField(string name) => TryGetField(name, out object? value) ? value : null;

    /// <summary>尝试读取字段。</summary>
    public bool TryGetField(string name, out object? value)
    {
        if (name is not null && _fields.TryGetValue(name, out object? found))
        {
            value = found;
            return true;
        }

        value = null;
        return false;
    }

    internal void SetField(string name, object? value) => _fields[name] = value;

    public override string ToString() => "pickle:" + ClassName;
}

/// <summary>
/// pickle 元组。实现结构相等，便于作为字典键使用。
/// </summary>
public sealed class PickleTuple : IEquatable<PickleTuple>
{
    private readonly object?[] _items;

    internal PickleTuple(IEnumerable<object?> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = items is object?[] array ? (object?[])array.Clone() : items.ToArray();
    }

    /// <summary>元组元素。</summary>
    public IReadOnlyList<object?> Items => _items;

    /// <summary>元素个数。</summary>
    public int Count => _items.Length;

    /// <summary>按下标读取元素。</summary>
    public object? this[int index] => _items[index];

    public bool Equals(PickleTuple? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (_items.Length != other._items.Length)
        {
            return false;
        }

        for (int i = 0; i < _items.Length; i++)
        {
            if (!object.Equals(_items[i], other._items[i]))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as PickleTuple);

    public override int GetHashCode()
    {
        HashCode hash = new();
        foreach (object? item in _items)
        {
            hash.Add(item);
        }

        return hash.ToHashCode();
    }

    public override string ToString() => "tuple:" + _items.Length.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// 受限 pickle 解析结果。
/// </summary>
public sealed class PickleDocument
{
    internal PickleDocument(object? root, int protocol, IReadOnlyList<string> warnings)
    {
        Root = root;
        Protocol = protocol;
        Warnings = warnings;
    }

    /// <summary>pickle 根对象（栈顶）；空栈损坏时由解析器报错。</summary>
    public object? Root { get; }

    /// <summary>PROTO opcode 声明的协议版本；未声明时为 0。</summary>
    public int Protocol { get; }

    /// <summary>不影响解析结果的告警（尾部多余字节、未知 REDUCE 目标等）。</summary>
    public IReadOnlyList<string> Warnings { get; }
}

/// <summary>
/// <see cref="PickleReader"/> 产出的值到常用 BCL 值的宽松转换辅助。
/// </summary>
public static class PickleValue
{
    /// <summary>文本：字符串原样返回；字节串按 UTF-8 解码；其它类型返回 <c>null</c>。</summary>
    public static string? ToText(object? value) => value switch
    {
        null => null,
        string text => text,
        byte[] bytes => Encoding.UTF8.GetString(bytes),
        _ => null,
    };

    /// <summary>字节串：字节数组原样返回（不复制）；字符串按 UTF-8 编码；其它类型返回 <c>null</c>。</summary>
    public static byte[]? ToBytes(object? value) => value switch
    {
        null => null,
        byte[] bytes => bytes,
        string text => Encoding.UTF8.GetBytes(text),
        _ => null,
    };

    /// <summary>整数：数值类型与布尔值转换；其它类型返回 <c>null</c>。</summary>
    public static long? ToInt64(object? value) => value switch
    {
        long number => number,
        int number => number,
        short number => number,
        sbyte number => number,
        byte number => number,
        ushort number => number,
        uint number => number,
        bool boolean => boolean ? 1L : 0L,
        _ => null,
    };

    /// <summary>序列视图：列表、元组、数组；其它类型返回 <c>null</c>。</summary>
    public static IReadOnlyList<object?>? AsSequence(object? value) => value switch
    {
        List<object?> list => list,
        PickleTuple tuple => tuple.Items,
        object?[] array => array,
        _ => null,
    };

    /// <summary>字典视图；其它类型返回 <c>null</c>。</summary>
    public static IReadOnlyDictionary<object, object?>? AsDictionary(object? value) =>
        value as IReadOnlyDictionary<object, object?>;
}

/// <summary>
/// 受限 pickle 解析器：支持 Python pickle 协议 0–5 的常用子集，只做数据结构重建，
/// 不导入模块、不创建任意 BCL 类型、不执行任何可调用对象。
///
/// <para>遇到持久化 ID、扩展注册表、带外缓冲区等需要运行时代码参与的 opcode 会抛出
/// <see cref="PickleFormatException"/>，而不是尝试兜底执行。</para>
/// </summary>
public static class PickleReader
{
    /// <summary>允许解析的 pickle 载荷上限（256 MiB）。</summary>
    public const int MaxPayloadBytes = 256 * 1024 * 1024;

    private const int MaxOpcodes = 20_000_000;
    private const int MaxMemoEntries = 2_000_000;
    private const int MaxStackDepth = 2_000_000;

    /// <summary>解析一段 pickle 字节；失败抛出 <see cref="PickleFormatException"/>。</summary>
    public static PickleDocument Load(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length == 0)
        {
            throw new PickleFormatException("pickle 载荷为空。");
        }

        if (payload.Length > MaxPayloadBytes)
        {
            throw new PickleFormatException($"pickle 载荷为 {payload.Length} 字节，超过 {MaxPayloadBytes} 字节上限。");
        }

        return new PickleStreamReader(payload).Run();
    }

    private sealed class PickleStreamReader
    {
        private readonly byte[] _data;
        private readonly List<object?> _stack = [];
        private readonly List<int> _marks = [];
        private readonly Dictionary<int, object?> _memo = [];
        private readonly List<string> _warnings = [];
        private int _pos;
        private int _protocol;
        private int _opcodeOffset;
        private int _opcodeCount;

        internal PickleStreamReader(byte[] data)
        {
            _data = data;
        }

        internal PickleDocument Run()
        {
            while (true)
            {
                if (++_opcodeCount > MaxOpcodes)
                {
                    throw Error($"opcode 数量超过 {MaxOpcodes}，疑似损坏或恶意构造的数据");
                }

                if (_pos >= _data.Length)
                {
                    throw Error("载荷在没有 STOP opcode 的情况下结束");
                }

                _opcodeOffset = _pos;
                byte opcode = _data[_pos++];

                switch (opcode)
                {
                    case 0x80: // PROTO
                    {
                        int protocol = ReadByte();
                        if (protocol > 5)
                        {
                            throw Error($"不支持的 pickle 协议版本 {protocol}（支持 0–5）");
                        }

                        _protocol = protocol;
                        break;
                    }

                    case 0x95: // FRAME
                        ReadFrame();
                        break;

                    case (byte)'(':
                        PushMark();
                        break;

                    case (byte)'.':
                        return Finish();

                    case (byte)'0':
                        Pop();
                        break;

                    case (byte)'1':
                        PopMarkItems();
                        break;

                    case (byte)'2':
                        Push(Peek());
                        break;

                    case (byte)'N':
                        Push(null);
                        break;

                    case 0x88: // NEWTRUE
                        Push(true);
                        break;

                    case 0x89: // NEWFALSE
                        Push(false);
                        break;

                    case (byte)'I':
                        Push(ParseIntOpcode());
                        break;

                    case (byte)'J':
                        Push((long)ReadInt32());
                        break;

                    case (byte)'K':
                        Push((long)ReadByte());
                        break;

                    case (byte)'M':
                        Push((long)ReadUInt16("BININT2 值"));
                        break;

                    case (byte)'L':
                        Push(ParseLongOpcode());
                        break;

                    case 0x8A: // LONG1
                        Push(ReadLittleEndianInteger(ReadByte(), "LONG1"));
                        break;

                    case 0x8B: // LONG4
                    {
                        int count = ReadLength32("LONG4 长度");
                        Push(ReadLittleEndianInteger(count, "LONG4"));
                        break;
                    }

                    case (byte)'F':
                        Push(ParseFloatOpcode());
                        break;

                    case (byte)'G':
                        Ensure(8);
                        Push(BinaryPrimitives.ReadDoubleBigEndian(_data.AsSpan(_pos, 8)));
                        _pos += 8;
                        break;

                    case (byte)'S':
                        Push(ParseStringLiteral(ReadLineText()));
                        break;

                    case (byte)'T':
                        Push(ReadBytes(ReadLength32("BINSTRING 长度"), "BINSTRING"));
                        break;

                    case (byte)'U':
                        Push(ReadBytes(ReadByte(), "SHORT_BINSTRING"));
                        break;

                    case (byte)'X':
                        Push(ReadUtf8(ReadLength32("BINUNICODE 长度"), "BINUNICODE"));
                        break;

                    case 0x8C: // SHORT_BINUNICODE
                        Push(ReadUtf8(ReadByte(), "SHORT_BINUNICODE"));
                        break;

                    case 0x8D: // BINUNICODE8
                        Push(ReadUtf8(ReadLength64("BINUNICODE8 长度"), "BINUNICODE8"));
                        break;

                    case (byte)'B':
                        Push(ReadBytes(ReadLength32("BINBYTES 长度"), "BINBYTES"));
                        break;

                    case (byte)'C':
                        Push(ReadBytes(ReadByte(), "SHORT_BINBYTES"));
                        break;

                    case 0x8E: // BINBYTES8
                        Push(ReadBytes(ReadLength64("BINBYTES8 长度"), "BINBYTES8"));
                        break;

                    case 0x96: // BYTEARRAY8
                        Push(ReadBytes(ReadLength64("BYTEARRAY8 长度"), "BYTEARRAY8"));
                        break;

                    case (byte)']':
                        Push(new List<object?>());
                        break;

                    case (byte)'a':
                    {
                        object? value = Pop();
                        if (Peek() is not List<object?> list)
                        {
                            throw Error($"APPEND 的目标不是列表（{Describe(Peek())}）");
                        }

                        list.Add(value);
                        break;
                    }

                    case (byte)'e':
                    {
                        List<object?> items = PopMarkItems();
                        if (Peek() is not List<object?> list)
                        {
                            throw Error($"APPENDS 的目标不是列表（{Describe(Peek())}）");
                        }

                        list.AddRange(items);
                        break;
                    }

                    case (byte)'l':
                        Push(new List<object?>(PopMarkItems()));
                        break;

                    case (byte)')':
                        Push(new PickleTuple(Array.Empty<object?>()));
                        break;

                    case (byte)'t':
                        Push(new PickleTuple(PopMarkItems()));
                        break;

                    case 0x85: // TUPLE1
                        Push(new PickleTuple([Pop()]));
                        break;

                    case 0x86: // TUPLE2
                    {
                        object? second = Pop();
                        object? first = Pop();
                        Push(new PickleTuple([first, second]));
                        break;
                    }

                    case 0x87: // TUPLE3
                    {
                        object? third = Pop();
                        object? second = Pop();
                        object? first = Pop();
                        Push(new PickleTuple([first, second, third]));
                        break;
                    }

                    case (byte)'}':
                        Push(new Dictionary<object, object?>());
                        break;

                    case (byte)'d':
                    {
                        List<object?> items = PopMarkItems();
                        Push(CreateDictionary(items));
                        break;
                    }

                    case (byte)'s':
                    {
                        object? value = Pop();
                        object? key = Pop();
                        SetDictItem(PeekDictionary("SETITEM"), key, value);
                        break;
                    }

                    case (byte)'u':
                    {
                        List<object?> items = PopMarkItems();
                        Dictionary<object, object?> dictionary = PeekDictionary("SETITEMS");
                        for (int i = 0; i + 1 < items.Count; i += 2)
                        {
                            SetDictItem(dictionary, items[i], items[i + 1]);
                        }

                        break;
                    }

                    case 0x8F: // EMPTY_SET
                        Push(new HashSet<object?>());
                        break;

                    case 0x90: // ADDITEMS
                    {
                        List<object?> items = PopMarkItems();
                        if (Peek() is not HashSet<object?> set)
                        {
                            throw Error($"ADDITEMS 的目标不是集合（{Describe(Peek())}）");
                        }

                        foreach (object? item in items)
                        {
                            set.Add(item);
                        }

                        break;
                    }

                    case 0x91: // FROZENSET
                        Push(new HashSet<object?>(PopMarkItems()));
                        break;

                    case (byte)'p':
                        PutMemo(ParseMemoIndex(ReadLineText(), "PUT"), Peek());
                        break;

                    case (byte)'q':
                        PutMemo(ReadByte(), Peek());
                        break;

                    case (byte)'r':
                        PutMemo(ReadMemoIndex32("LONG_BINPUT"), Peek());
                        break;

                    case (byte)'g':
                        GetMemo(ParseMemoIndex(ReadLineText(), "GET"));
                        break;

                    case (byte)'h':
                        GetMemo(ReadByte());
                        break;

                    case (byte)'j':
                        GetMemo(ReadMemoIndex32("LONG_BINGET"));
                        break;

                    case 0x94: // MEMOIZE
                        PutMemo(_memo.Count, Peek());
                        break;

                    case (byte)'c':
                    {
                        string module = ReadLineText();
                        string name = ReadLineText();
                        if (module.Length == 0 || name.Length == 0)
                        {
                            throw Error("GLOBAL 的模块名或类名为空");
                        }

                        Push(new PickleClassRef(module, name));
                        break;
                    }

                    case 0x93: // STACK_GLOBAL
                    {
                        string? name = PickleValue.ToText(Pop());
                        string? module = PickleValue.ToText(Pop());
                        if (string.IsNullOrEmpty(module) || string.IsNullOrEmpty(name))
                        {
                            throw Error("STACK_GLOBAL 的模块名或类名不是文本");
                        }

                        Push(new PickleClassRef(module, name));
                        break;
                    }

                    case (byte)'R':
                    {
                        PickleTuple arguments = PopTuple("REDUCE 参数");
                        PickleClassRef callable = PopClass("REDUCE 可调用对象");
                        Push(ApplyReduce(callable, arguments.Items));
                        break;
                    }

                    case 0x81: // NEWOBJ
                    {
                        PickleTuple arguments = PopTuple("NEWOBJ 参数");
                        PickleClassRef target = PopClass("NEWOBJ 目标类");
                        Push(CreateInstance(target, arguments.Items));
                        break;
                    }

                    case 0x92: // NEWOBJ_EX
                    {
                        object? keywordArguments = Pop();
                        PickleTuple arguments = PopTuple("NEWOBJ_EX 参数");
                        PickleClassRef target = PopClass("NEWOBJ_EX 目标类");
                        PickleInstance instance = CreateInstance(target, arguments.Items);
                        if (keywordArguments is Dictionary<object, object?> keywordDictionary)
                        {
                            MergeFields(instance, keywordDictionary, "NEWOBJ_EX 关键字参数");
                        }
                        else if (keywordArguments is not null)
                        {
                            _warnings.Add("NEWOBJ_EX 的关键字参数不是字典，已忽略。");
                        }

                        Push(instance);
                        break;
                    }

                    case (byte)'b':
                    {
                        object? state = Pop();
                        object? target = Peek();
                        ApplyBuild(target, state);
                        break;
                    }

                    case (byte)'i':
                    {
                        string module = ReadLineText();
                        string name = ReadLineText();
                        List<object?> arguments = PopMarkItems();
                        Push(CreateInstance(new PickleClassRef(module, name), arguments));
                        break;
                    }

                    case (byte)'o':
                    {
                        PickleClassRef target = PopClass("OBJ 目标类");
                        List<object?> arguments = PopMarkItems();
                        Push(CreateInstance(target, arguments));
                        break;
                    }

                    case (byte)'P':
                        throw Error("不支持 PERSID（持久化 ID）opcode：解析该类数据需要运行时状态");

                    case (byte)'Q':
                        throw Error("不支持 BINPERSID（持久化 ID）opcode：解析该类数据需要运行时状态");

                    case 0x82:
                        throw Error("不支持 EXT1（扩展注册表）opcode");

                    case 0x83:
                        throw Error("不支持 EXT2（扩展注册表）opcode");

                    case 0x84:
                        throw Error("不支持 EXT4（扩展注册表）opcode");

                    case 0x97:
                        throw Error("不支持 NEXT_BUFFER（带外缓冲区）opcode");

                    case 0x98:
                        throw Error("不支持 READONLY_BUFFER（带外缓冲区）opcode");

                    default:
                        throw Error($"不支持的 pickle opcode 0x{opcode:X2}");
                }
            }
        }

        private void ReadFrame()
        {
            ulong frameLength = ReadUInt64("FRAME 长度");
            ulong remaining = (ulong)(_data.Length - _pos);
            if (frameLength > remaining)
            {
                throw Error($"FRAME 长度 {frameLength} 超出剩余载荷 {remaining} 字节");
            }
        }

        private object ParseIntOpcode()
        {
            string text = ReadLineText().Trim();
            return text switch
            {
                "00" => false,
                "01" => true,
                _ => ParseIntText(text, "INT"),
            };
        }

        private long ParseLongOpcode()
        {
            string text = ReadLineText().Trim();
            if (text.EndsWith('L') || text.EndsWith('l'))
            {
                text = text[..^1];
            }

            return ParseIntText(text, "LONG");
        }

        private long ParseIntText(string text, string what)
        {
            if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value))
            {
                throw Error($"{what} 整数无法解析或超出 64 位范围：'{text}'");
            }

            return value;
        }

        private double ParseFloatOpcode()
        {
            string text = ReadLineText().Trim();
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            {
                return value;
            }

            switch (text.ToLowerInvariant())
            {
                case "nan":
                    return double.NaN;
                case "inf":
                case "infinity":
                    return double.PositiveInfinity;
                case "-inf":
                case "-infinity":
                    return double.NegativeInfinity;
                default:
                    throw Error($"FLOAT 无法解析为浮点数：'{text}'");
            }
        }

        private long ReadLittleEndianInteger(int count, string what)
        {
            if (count < 0 || count > 8)
            {
                throw Error($"{what} 整数长度 {count} 超出 8 字节限制（不支持大整数）");
            }

            long value = 0;
            for (int i = 0; i < count; i++)
            {
                value |= (long)ReadByte() << (8 * i);
            }

            int bits = count * 8;
            if (bits is > 0 and < 64 && (value & (1L << (bits - 1))) != 0)
            {
                value |= ~((1L << bits) - 1);
            }

            return value;
        }

        private static byte[] ParseStringLiteral(string literal)
        {
            if (literal.Length < 2)
            {
                throw new PickleFormatException($"pickle STRING 字面量过短：'{literal}'");
            }

            char quote = literal[0];
            if (quote is not ('\'' or '"') || literal[^1] != quote)
            {
                throw new PickleFormatException($"pickle STRING 字面量不是 Python 字符串表示：'{literal}'");
            }

            string body = literal[1..^1];
            List<byte> bytes = new(body.Length);
            for (int i = 0; i < body.Length; i++)
            {
                char character = body[i];
                if (character != '\\')
                {
                    bytes.Add((byte)character);
                    continue;
                }

                i++;
                if (i >= body.Length)
                {
                    throw new PickleFormatException("pickle STRING 字面量以单个反斜杠结尾");
                }

                char escape = body[i];
                switch (escape)
                {
                    case '\\':
                        bytes.Add((byte)'\\');
                        break;
                    case '\'':
                        bytes.Add((byte)'\'');
                        break;
                    case '"':
                        bytes.Add((byte)'"');
                        break;
                    case 'n':
                        bytes.Add((byte)'\n');
                        break;
                    case 'r':
                        bytes.Add((byte)'\r');
                        break;
                    case 't':
                        bytes.Add((byte)'\t');
                        break;
                    case 'x':
                    {
                        if (i + 2 >= body.Length)
                        {
                            throw new PickleFormatException("pickle STRING 字面量中的 \\x 转义不完整");
                        }

                        string hex = body.Substring(i + 1, 2);
                        if (!byte.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte escaped))
                        {
                            throw new PickleFormatException($"pickle STRING 字面量中的 \\x{hex} 转义无效");
                        }

                        bytes.Add(escaped);
                        i += 2;
                        break;
                    }

                    default:
                        // Python 对未知转义保留字符本身；这里保持一致。
                        bytes.Add((byte)escape);
                        break;
                }
            }

            return bytes.ToArray();
        }

        private Dictionary<object, object?> CreateDictionary(List<object?> items)
        {
            Dictionary<object, object?> dictionary = new();
            for (int i = 0; i + 1 < items.Count; i += 2)
            {
                SetDictItem(dictionary, items[i], items[i + 1]);
            }

            return dictionary;
        }

        private Dictionary<object, object?> PeekDictionary(string what)
        {
            if (Peek() is Dictionary<object, object?> dictionary)
            {
                return dictionary;
            }

            throw Error($"{what} 的目标不是字典（{Describe(Peek())}）");
        }

        private static void SetDictItem(Dictionary<object, object?> dictionary, object? key, object? value)
        {
            if (key is null)
            {
                throw new PickleFormatException("pickle 字典包含 None 键，无法表示。");
            }

            dictionary[key] = value;
        }

        private object ApplyReduce(PickleClassRef callable, IReadOnlyList<object?> arguments)
        {
            if (callable.IsBuiltin)
            {
                return ReduceBuiltin(callable, arguments);
            }

            if (callable.IsCopyReg)
            {
                switch (callable.Name)
                {
                    case "_reconstructor":
                    {
                        if (arguments.Count == 0 || arguments[0] is not PickleClassRef target)
                        {
                            throw Error($"{callable.FullName} 的第一个参数应为类引用");
                        }

                        PickleInstance instance = new(target.Module, target.Name, Array.Empty<object?>());
                        if (arguments.Count > 2)
                        {
                            instance.RawState = arguments[2];
                        }

                        return instance;
                    }

                    case "__newobj__":
                    case "__newobj_ex__":
                    {
                        if (arguments.Count == 0 || arguments[0] is not PickleClassRef target)
                        {
                            throw Error($"{callable.FullName} 的第一个参数应为类引用");
                        }

                        return new PickleInstance(target.Module, target.Name, arguments.Skip(1).ToArray());
                    }
                }
            }

            _warnings.Add($"pickle REDUCE 引用了未知可调用对象 '{callable.FullName}'，已记录为惰性实例但未执行。");
            return new PickleInstance(callable.Module, callable.Name, arguments);
        }

        private object ReduceBuiltin(PickleClassRef callable, IReadOnlyList<object?> arguments)
        {
            switch (callable.Name)
            {
                case "set":
                case "frozenset":
                {
                    HashSet<object?> set = [];
                    foreach (object? item in ExpandConstructorArguments(arguments))
                    {
                        set.Add(item);
                    }

                    return set;
                }

                case "list":
                    return new List<object?>(ExpandConstructorArguments(arguments));

                case "tuple":
                    return new PickleTuple(ExpandConstructorArguments(arguments));

                case "bytes":
                case "bytearray":
                    return arguments.Count > 0 ? PickleValue.ToBytes(arguments[0]) ?? Array.Empty<byte>() : Array.Empty<byte>();

                case "str":
                case "unicode":
                    return arguments.Count > 0 ? PickleValue.ToText(arguments[0]) ?? string.Empty : string.Empty;

                case "int":
                case "long":
                {
                    if (arguments.Count == 0)
                    {
                        return 0L;
                    }

                    long? number = PickleValue.ToInt64(arguments[0]);
                    if (number is not null)
                    {
                        return number.Value;
                    }

                    if (PickleValue.ToText(arguments[0]) is string text &&
                        long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
                    {
                        return parsed;
                    }

                    throw Error("builtins.int REDUCE 的参数无法解析为整数");
                }

                case "bool":
                    return arguments.Count > 0 && IsTruthy(arguments[0]);

                case "float":
                {
                    if (arguments.Count == 0)
                    {
                        return 0.0;
                    }

                    if (PickleValue.ToInt64(arguments[0]) is long number)
                    {
                        return (double)number;
                    }

                    if (arguments[0] is double real)
                    {
                        return real;
                    }

                    if (PickleValue.ToText(arguments[0]) is string text &&
                        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
                    {
                        return parsed;
                    }

                    throw Error("builtins.float REDUCE 的参数无法解析为浮点数");
                }

                case "dict":
                {
                    if (arguments.Count == 0)
                    {
                        return new Dictionary<object, object?>();
                    }

                    if (arguments[0] is Dictionary<object, object?> source)
                    {
                        return new Dictionary<object, object?>(source);
                    }

                    if (PickleValue.AsSequence(arguments[0]) is { } pairs)
                    {
                        Dictionary<object, object?> dictionary = new();
                        foreach (object? pair in pairs)
                        {
                            if (PickleValue.AsSequence(pair) is not { Count: 2 } keyValue)
                            {
                                throw Error("builtins.dict REDUCE 的参数不是键值对序列");
                            }

                            SetDictItem(dictionary, keyValue[0], keyValue[1]);
                        }

                        return dictionary;
                    }

                    throw Error("builtins.dict REDUCE 的参数无法转换为字典");
                }

                case "object":
                    return new PickleInstance(callable.Module, callable.Name, arguments);

                default:
                    _warnings.Add($"pickle REDUCE 引用了未知内建可调用对象 '{callable.FullName}'，已记录为惰性实例但未执行。");
                    return new PickleInstance(callable.Module, callable.Name, arguments);
            }
        }

        private static List<object?> ExpandConstructorArguments(IReadOnlyList<object?> arguments)
        {
            if (arguments.Count == 1 && PickleValue.AsSequence(arguments[0]) is { } sequence)
            {
                return [.. sequence];
            }

            return [.. arguments];
        }

        private PickleInstance CreateInstance(PickleClassRef target, IReadOnlyList<object?> arguments)
        {
            if (target.Name.Length == 0)
            {
                throw Error("实例化目标类没有类名");
            }

            return new PickleInstance(target.Module, target.Name, arguments);
        }

        private void ApplyBuild(object? target, object? state)
        {
            if (target is not PickleInstance instance)
            {
                _warnings.Add($"BUILD 的目标不是类实例（{Describe(target)}），状态已忽略。");
                return;
            }

            if (state is Dictionary<object, object?> dictionary)
            {
                MergeFields(instance, dictionary, "BUILD 状态");
                return;
            }

            if (state is PickleTuple { Items.Count: 2 } tuple &&
                (tuple.Items[0] is null or Dictionary<object, object?>) &&
                (tuple.Items[1] is null or Dictionary<object, object?>))
            {
                if (tuple.Items[0] is Dictionary<object, object?> instanceDict)
                {
                    MergeFields(instance, instanceDict, "__dict__ 状态");
                }

                if (tuple.Items[1] is Dictionary<object, object?> slotsDict)
                {
                    MergeFields(instance, slotsDict, "__slots__ 状态");
                }

                return;
            }

            instance.RawState = state;
        }

        private void MergeFields(PickleInstance instance, Dictionary<object, object?> state, string source)
        {
            foreach (KeyValuePair<object, object?> pair in state)
            {
                string? name = PickleValue.ToText(pair.Key);
                if (string.IsNullOrEmpty(name))
                {
                    _warnings.Add($"实例 {instance.ClassName} 的 {source} 含非文本字段名，已跳过。");
                    continue;
                }

                instance.SetField(name, pair.Value);
            }
        }

        private static bool IsTruthy(object? value) => value switch
        {
            null => false,
            bool boolean => boolean,
            long number => number != 0,
            int number => number != 0,
            double number => number != 0,
            string text => text.Length != 0,
            byte[] bytes => bytes.Length != 0,
            List<object?> list => list.Count != 0,
            PickleTuple tuple => tuple.Count != 0,
            _ => true,
        };

        private void PushMark()
        {
            if (_marks.Count >= MaxStackDepth)
            {
                throw Error($"MARK 数量超过 {MaxStackDepth} 上限");
            }

            _marks.Add(_stack.Count);
        }

        private List<object?> PopMarkItems()
        {
            if (_marks.Count == 0)
            {
                throw Error("需要 MARK 标记但标记栈为空");
            }

            int mark = _marks[^1];
            _marks.RemoveAt(_marks.Count - 1);
            if (mark < 0 || mark > _stack.Count)
            {
                throw Error("MARK 位置与操作数栈不一致");
            }

            int count = _stack.Count - mark;
            List<object?> items = new(count);
            for (int i = mark; i < _stack.Count; i++)
            {
                items.Add(_stack[i]);
            }

            _stack.RemoveRange(mark, count);
            return items;
        }

        private void Push(object? value)
        {
            if (_stack.Count >= MaxStackDepth)
            {
                throw Error($"操作数栈深度超过 {MaxStackDepth} 上限");
            }

            _stack.Add(value);
        }

        private object? Pop()
        {
            if (_stack.Count == 0)
            {
                throw Error("操作数栈下溢");
            }

            object? value = _stack[^1];
            _stack.RemoveAt(_stack.Count - 1);
            return value;
        }

        private object? Peek()
        {
            if (_stack.Count == 0)
            {
                throw Error("操作数栈下溢");
            }

            return _stack[^1];
        }

        private PickleTuple PopTuple(string what)
        {
            object? value = Pop();
            return value as PickleTuple ?? throw Error($"{what} 应为元组，实际为 {Describe(value)}");
        }

        private PickleClassRef PopClass(string what)
        {
            object? value = Pop();
            return value as PickleClassRef ?? throw Error($"{what} 应为类引用，实际为 {Describe(value)}");
        }

        private void PutMemo(int index, object? value)
        {
            if (index < 0 || index >= MaxMemoEntries)
            {
                throw Error($"memo 索引 {index} 超出 0–{MaxMemoEntries - 1} 范围");
            }

            _memo[index] = value;
        }

        private void GetMemo(int index)
        {
            if (!_memo.TryGetValue(index, out object? value))
            {
                throw Error($"memo 索引 {index} 未定义");
            }

            Push(value);
        }

        private static int ParseMemoIndex(string text, string what)
        {
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) || index < 0)
            {
                throw new PickleFormatException($"{what} 的 memo 索引无效：'{text}'");
            }

            return index;
        }

        private int ReadMemoIndex32(string what)
        {
            uint index = ReadUInt32(what);
            if (index >= MaxMemoEntries)
            {
                throw Error($"{what} 的 memo 索引 {index} 超出 0–{MaxMemoEntries - 1} 范围");
            }

            return (int)index;
        }

        private PickleDocument Finish()
        {
            if (_stack.Count == 0)
            {
                throw Error("STOP 时操作数栈为空，pickle 没有根对象");
            }

            if (_marks.Count > 0)
            {
                _warnings.Add("STOP 时仍有未闭合的 MARK 标记。");
            }

            object? root = Pop();
            if (_stack.Count > 0)
            {
                _warnings.Add($"STOP 后操作数栈仍剩余 {_stack.Count} 个对象。");
                _stack.Clear();
            }

            if (_marks.Count > 0)
            {
                _marks.Clear();
            }

            int trailing = _data.Length - _pos;
            if (trailing > 0)
            {
                _warnings.Add($"pickle 在 STOP 之后还有 {trailing} 个多余字节。");
            }

            return new PickleDocument(root, _protocol, _warnings.ToArray());
        }

        private byte ReadByte()
        {
            Ensure(1);
            return _data[_pos++];
        }

        private ushort ReadUInt16(string what)
        {
            Ensure(2);
            ushort value = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(_pos, 2));
            _pos += 2;
            return value;
        }

        private int ReadInt32()
        {
            Ensure(4);
            int value = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(_pos, 4));
            _pos += 4;
            // pickle 的 BININT 是有符号 int32，负数（如 Ren'Py 里的坐标、偏移）必须原样接受。
            return value;
        }

        private uint ReadUInt32(string what)
        {
            Ensure(4);
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(_pos, 4));
            _pos += 4;
            return value;
        }

        private ulong ReadUInt64(string what)
        {
            Ensure(8);
            ulong value = BinaryPrimitives.ReadUInt64LittleEndian(_data.AsSpan(_pos, 8));
            _pos += 8;
            return value;
        }

        private int ReadLength32(string what)
        {
            uint value = ReadUInt32(what);
            if (value > int.MaxValue)
            {
                throw Error($"{what} {value} 超出支持范围");
            }

            return (int)value;
        }

        private int ReadLength64(string what)
        {
            ulong value = ReadUInt64(what);
            if (value > int.MaxValue)
            {
                throw Error($"{what} {value} 超出支持范围");
            }

            return (int)value;
        }

        private void Ensure(int count)
        {
            if (count < 0)
            {
                throw Error("请求读取负数字节数");
            }

            int remaining = _data.Length - _pos;
            if (count > remaining)
            {
                throw Error($"载荷被截断：需要 {count} 字节，仅剩 {remaining} 字节");
            }
        }

        private byte[] ReadBytes(int count, string what)
        {
            Ensure(count);
            byte[] value = _data.AsSpan(_pos, count).ToArray();
            _pos += count;
            return value;
        }

        private string ReadUtf8(int count, string what)
        {
            Ensure(count);
            string value = Encoding.UTF8.GetString(_data.AsSpan(_pos, count));
            _pos += count;
            return value;
        }

        private ReadOnlySpan<byte> ReadLineBytes()
        {
            int start = _pos;
            while (_pos < _data.Length && _data[_pos] != (byte)'\n')
            {
                _pos++;
            }

            if (_pos >= _data.Length)
            {
                throw Error("行式 opcode 的数据没有换行符（载荷被截断）");
            }

            ReadOnlySpan<byte> line = _data.AsSpan(start, _pos - start);
            _pos++;
            if (line.Length > 0 && line[^1] == (byte)'\r')
            {
                line = line[..^1];
            }

            return line;
        }

        private string ReadLineText() => Encoding.UTF8.GetString(ReadLineBytes());

        private PickleFormatException Error(string message) => new($"pickle 偏移 {_opcodeOffset}：{message}");

        private static string Describe(object? value) => value switch
        {
            null => "None",
            string => "文本",
            byte[] => "字节串",
            bool => "布尔值",
            long => "整数",
            double => "浮点数",
            PickleTuple => "元组",
            List<object?> => "列表",
            Dictionary<object, object?> => "字典",
            HashSet<object?> => "集合",
            PickleInstance instance => $"pickle 实例 {instance.ClassName}",
            PickleClassRef reference => $"类引用 {reference.FullName}",
            _ => value.GetType().Name,
        };
    }
}

using System.Buffers.Binary;
using System.IO.Compression;
using GalA11yForge.Core.Archives;

namespace GalA11yForge.Core.Renpy;

/// <summary>
/// Ren'Py 脚本静态文本提取器：解析 .rpyc 的 RENPY RPC2 容器（或旧式无容器格式），
/// 用受限 pickle 还原 AST，再遍历语句图收集 Say 文本与 Menu 菜单项文本。
///
/// <para>只做静态分析：不导入 Ren'Py 代码、不执行脚本、不依赖游戏运行时。
/// 所有输入按不可信数据处理，失败时抛出带原因的 <see cref="RenpyExtractionException"/>。</para>
/// </summary>
public static class RenpyTextExtractor
{
    /// <summary>单个 slot 解压后的最大字节数（64 MiB），用于防止 zlib 压缩炸弹。</summary>
    public const int MaxSlotBytes = 64 * 1024 * 1024;

    private const int MaxSlots = 256;
    private const int MaxVisitedObjects = 2_000_000;
    private const int MaxIterations = MaxVisitedObjects * 4;

    private const string SayNodeName = "Say";
    private const string MenuNodeName = "Menu";
    private const string SayTextField = "what";
    private const string MenuItemsField = "items";

    private static readonly byte[] Rpyc2Magic = "RENPY RPC2"u8.ToArray();

    /// <summary>
    /// 从 .rpyc 字节内容提取对话与菜单文本。输入为空、容器损坏、pickle 无法解析等情况
    /// 抛出 <see cref="RenpyExtractionException"/>。
    /// </summary>
    public static RenpyScriptText Extract(byte[] rpycBytes)
    {
        ArgumentNullException.ThrowIfNull(rpycBytes);

        RpycContainer container = RpycContainer.Parse(rpycBytes);
        if (!container.Slots.TryGetValue(1, out byte[]? slot1))
        {
            throw new RenpyExtractionException("RPYC 文件缺少 slot 1（脚本 AST），无法提取文本。");
        }

        PickleDocument document;
        try
        {
            document = PickleReader.Load(slot1);
        }
        catch (PickleFormatException ex)
        {
            throw new RenpyExtractionException($"无法解析 RPYC slot 1 的 pickle：{ex.Message}", ex);
        }

        List<string> warnings = [.. document.Warnings];

        if (container.TrailingBytes is not (0 or 16))
        {
            warnings.Add($"RPYC 最后一块数据之后还有 {container.TrailingBytes} 个未识别字节。");
        }

        if (container.Legacy)
        {
            warnings.Add("该 .rpyc 是旧格式（没有 RENPY RPC2 容器），已按整文件 zlib+pickle 解析。");
        }

        if (document.Protocol >= 4)
        {
            warnings.Add($"pickle 协议版本为 {document.Protocol}（Ren'Py 8.x），当前仅尽力解析，未在真实 8.x 游戏上验证。");
        }

        object? statements = ResolveStatements(document.Root);
        List<string> says = [];
        List<string> menus = [];
        int menuNodeCount = 0;
        WalkGraph(statements, says, menus, ref menuNodeCount, warnings);

        return new RenpyScriptText(
            says.ToArray(),
            menus.ToArray(),
            warnings.ToArray(),
            document.Protocol,
            container.Legacy,
            container.SlotIds,
            menuNodeCount);
    }

    /// <summary>读取并解析一个 .rpyc 文件。</summary>
    public static RenpyScriptText ExtractFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("RPYC 文件路径不能为空。", nameof(path));
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new RenpyExtractionException($"无法读取 RPYC 文件 '{path}'：{ex.Message}", ex);
        }

        try
        {
            return Extract(bytes);
        }
        catch (RenpyExtractionException ex)
        {
            throw new RenpyExtractionException($"解析 RPYC 文件 '{path}' 失败：{ex.Message}", ex);
        }
    }

    private static object? ResolveStatements(object? root)
    {
        object? statements = root;
        if (root is PickleTuple { Count: 2 } rootTuple)
        {
            statements = rootTuple[1];
        }

        if (statements is PickleTuple or List<object?>)
        {
            return statements;
        }

        throw new RenpyExtractionException(
            $"RPYC slot 1 反序列化后不是语句列表（顶层为 {Describe(root)}），无法提取文本。");
    }

    private static void WalkGraph(object? root, List<string> says, List<string> menus, ref int menuNodeCount, List<string> warnings)
    {
        HashSet<object?> visited = new(ReferenceEqualityComparer.Instance);
        Stack<object?> pending = new();
        pending.Push(root);
        int skippedSays = 0;
        int iterations = 0;

        while (pending.Count > 0)
        {
            if (++iterations > MaxIterations)
            {
                throw new RenpyExtractionException($"AST 遍历超过 {MaxIterations} 步上限，疑似对象图异常或恶意构造。");
            }

            object? value = pending.Pop();
            switch (value)
            {
                case null:
                case string:
                case bool:
                case long:
                case int:
                case double:
                case byte[]:
                    continue;

                case PickleInstance instance:
                {
                    if (!visited.Add(instance))
                    {
                        continue;
                    }

                    if (visited.Count > MaxVisitedObjects)
                    {
                        throw new RenpyExtractionException($"AST 对象数超过 {MaxVisitedObjects} 上限，疑似恶意构造。");
                    }

                    if (string.Equals(instance.Name, SayNodeName, StringComparison.Ordinal))
                    {
                        string? text = PickleValue.ToText(instance.GetField(SayTextField));
                        if (text is null)
                        {
                            skippedSays++;
                        }
                        else
                        {
                            says.Add(text);
                        }
                    }
                    else if (string.Equals(instance.Name, MenuNodeName, StringComparison.Ordinal))
                    {
                        menuNodeCount++;
                        CollectMenuItems(instance, menus);
                    }

                    foreach (KeyValuePair<string, object?> field in instance.Fields)
                    {
                        pending.Push(field.Value);
                    }

                    for (int i = 0; i < instance.Arguments.Count; i++)
                    {
                        pending.Push(instance.Arguments[i]);
                    }

                    if (instance.RawState is not null)
                    {
                        pending.Push(instance.RawState);
                    }

                    break;
                }

                case List<object?> list:
                {
                    if (!visited.Add(list))
                    {
                        continue;
                    }

                    // 逆序压栈：出栈时即为脚本中的原始顺序。
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        pending.Push(list[i]);
                    }

                    break;
                }

                case PickleTuple tuple:
                {
                    if (!visited.Add(tuple))
                    {
                        continue;
                    }

                    for (int i = tuple.Count - 1; i >= 0; i--)
                    {
                        pending.Push(tuple[i]);
                    }

                    break;
                }

                case Dictionary<object, object?> dictionary:
                {
                    if (!visited.Add(dictionary))
                    {
                        continue;
                    }

                    foreach (KeyValuePair<object, object?> pair in dictionary)
                    {
                        pending.Push(pair.Key);
                        pending.Push(pair.Value);
                    }

                    break;
                }

                case HashSet<object?> set:
                {
                    if (!visited.Add(set))
                    {
                        continue;
                    }

                    foreach (object? item in set)
                    {
                        pending.Push(item);
                    }

                    break;
                }

                default:
                    // 未知值类型（如 PickleClassRef）没有需要继续遍历的子对象。
                    continue;
            }
        }

        if (skippedSays > 0)
        {
            warnings.Add($"{skippedSays} 个 Say 节点的 {SayTextField} 字段不是可读文本，已跳过。");
        }
    }

    private static void CollectMenuItems(PickleInstance menu, List<string> menus)
    {
        IReadOnlyList<object?>? items = PickleValue.AsSequence(menu.GetField(MenuItemsField));
        if (items is null)
        {
            return;
        }

        foreach (object? itemValue in items)
        {
            IReadOnlyList<object?>? item = PickleValue.AsSequence(itemValue);
            if (item is null || item.Count == 0)
            {
                continue;
            }

            string? label = PickleValue.ToText(item[0]);
            if (label is not null)
            {
                menus.Add(label);
            }
        }
    }

    private static string Describe(object? value) => value switch
    {
        null => "None",
        string => "文本",
        byte[] => "字节串",
        long => "整数",
        double => "浮点数",
        PickleTuple => "元组",
        List<object?> => "列表",
        Dictionary<object, object?> => "字典",
        PickleInstance instance => $"pickle 实例 {instance.ClassName}",
        _ => value.GetType().Name,
    };

    /// <summary>RENPY RPC2 容器解析结果：slot 表与解压后的 slot 数据。</summary>
    private sealed class RpycContainer
    {
        private RpycContainer(bool legacy, int[] slotIds, Dictionary<int, byte[]> slots, int trailingBytes)
        {
            Legacy = legacy;
            SlotIds = slotIds;
            Slots = slots;
            TrailingBytes = trailingBytes;
        }

        internal bool Legacy { get; }

        internal int[] SlotIds { get; }

        internal Dictionary<int, byte[]> Slots { get; }

        internal int TrailingBytes { get; }

        internal static RpycContainer Parse(byte[] raw)
        {
            if (raw.Length == 0)
            {
                throw new RenpyExtractionException("RPYC 文件为空。");
            }

            if (raw.Length < Rpyc2Magic.Length || !raw.AsSpan(0, Rpyc2Magic.Length).SequenceEqual(Rpyc2Magic))
            {
                return ParseLegacy(raw);
            }

            int pos = Rpyc2Magic.Length;
            List<(int Slot, int Start, int Length)> records = [];
            HashSet<int> seenSlots = [];

            while (true)
            {
                if (records.Count >= MaxSlots)
                {
                    throw new RenpyExtractionException($"RPYC slot 表超过 {MaxSlots} 项上限。");
                }

                if (pos > raw.Length - 12)
                {
                    throw new RenpyExtractionException($"RPYC slot 表在偏移 {pos} 处被截断（文件长度 {raw.Length}）。");
                }

                uint slotId = ReadUInt32(raw, pos);
                uint start = ReadUInt32(raw, pos + 4);
                uint length = ReadUInt32(raw, pos + 8);
                pos += 12;

                if (slotId == 0)
                {
                    break;
                }

                if (slotId > int.MaxValue)
                {
                    throw new RenpyExtractionException($"RPYC slot 编号 {slotId} 过大。");
                }

                int slot = (int)slotId;
                if (!seenSlots.Add(slot))
                {
                    throw new RenpyExtractionException($"RPYC slot {slot} 在 slot 表中重复出现。");
                }

                if (start > int.MaxValue || length > int.MaxValue)
                {
                    throw new RenpyExtractionException($"RPYC slot {slot} 的起点或长度超出支持范围。");
                }

                int startOffset = (int)start;
                int slotLength = (int)length;
                if (startOffset < pos)
                {
                    throw new RenpyExtractionException(
                        $"RPYC slot {slot} 的起点 {startOffset} 位于 slot 表内部（表结束于偏移 {pos}）。");
                }

                if ((long)startOffset + slotLength > raw.Length)
                {
                    throw new RenpyExtractionException(
                        $"RPYC slot {slot} 的数据区间（起点 {startOffset}，长度 {slotLength}）超出文件长度 {raw.Length}。");
                }

                records.Add((slot, startOffset, slotLength));
            }

            Dictionary<int, byte[]> slots = [];
            int maxEnd = pos;

            foreach ((int slot, int startOffset, int slotLength) in records)
            {
                int end = startOffset + slotLength;
                if (end > maxEnd)
                {
                    maxEnd = end;
                }

                byte[] compressed = raw[startOffset..end];
                byte[] plain;
                try
                {
                    plain = ZlibCodec.Decompress(compressed, MaxSlotBytes, $"RPYC slot {slot}");
                }
                catch (InvalidDataException ex)
                {
                    throw new RenpyExtractionException($"RPYC slot {slot} 不是有效的 zlib 数据：{ex.Message}", ex);
                }

                slots.Add(slot, plain);
            }

            if (!slots.ContainsKey(1))
            {
                throw new RenpyExtractionException("RPYC 容器中没有 slot 1（脚本 AST）。");
            }

            int[] slotIds = records.Select(record => record.Slot).OrderBy(slot => slot).ToArray();
            return new RpycContainer(false, slotIds, slots, raw.Length - maxEnd);
        }

        private static RpycContainer ParseLegacy(byte[] raw)
        {
            byte[] plain;
            try
            {
                plain = ZlibCodec.Decompress(raw, MaxSlotBytes, "旧格式 RPYC 载荷");
            }
            catch (InvalidDataException ex)
            {
                throw new RenpyExtractionException(
                    "文件既不是 RENPY RPC2 容器，也不是有效的旧格式（整文件 zlib+pickle）RPYC：" + ex.Message,
                    ex);
            }

            if (plain.Length == 0)
            {
                throw new RenpyExtractionException("旧格式 RPYC 解压后为空。");
            }

            Dictionary<int, byte[]> slots = new() { [1] = plain };
            return new RpycContainer(true, [1], slots, 0);
        }

        private static uint ReadUInt32(byte[] data, int offset) =>
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
    }
}

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using GalA11yForge.Core.Renpy;

namespace GalA11yForge.Core.Tests;

/// <summary>构造合成 RENPY RPC2 容器与最小 Ren'Py AST pickle。</summary>
internal static class RpycFixture
{
    private static readonly byte[] Magic = "RENPY RPC2"u8.ToArray();

    /// <summary>构造 ((data 字典), (语句列表)) 的 pickle；每个 node 往语句列表里追加一个节点。</summary>
    public static byte[] Statements(params Action<PickleWriter>[] nodes)
    {
        PickleWriter writer = new();
        writer.Proto(2).EmptyDict().EmptyList();
        foreach (Action<PickleWriter> node in nodes)
        {
            node(writer);
            writer.Append();
        }

        writer.Tuple2().Stop();
        return writer.ToArray();
    }

    /// <summary>追加一个 renpy.ast.Say 节点：what/who/linenumber 字段。</summary>
    public static void Say(PickleWriter writer, string what, string? who = "m")
    {
        writer.Global("renpy.ast", "Say");
        writer.EmptyTuple();
        writer.NewObj();
        writer.EmptyDict();
        writer.Text("what").Text(what).SetItem();
        if (who is not null)
        {
            writer.Text("who").Text(who).SetItem();
        }

        writer.Text("linenumber").Int(17).SetItem();
        writer.Build();
    }

    /// <summary>追加一个 renpy.ast.Menu 节点：items 为 [(label, None, [])]。</summary>
    public static void Menu(PickleWriter writer, params string[] labels)
    {
        writer.Global("renpy.ast", "Menu");
        writer.EmptyTuple();
        writer.NewObj();
        writer.EmptyDict();
        writer.Text("items").EmptyList();
        foreach (string label in labels)
        {
            writer.Text(label).None().EmptyList().Tuple3().Append();
        }

        writer.SetItem();
        writer.Build();
    }

    /// <summary>把各个 pickle 放进 slot 1..N，生成完整 RPYC2 文件。</summary>
    public static byte[] Table(params byte[][] slotPayloads) =>
        TableWithSlots(slotPayloads.Select((payload, index) => (Slot: index + 1, Data: payload)));

    /// <summary>按指定 slot 编号生成完整 RPYC2 文件，可追加文件尾部字节。</summary>
    public static byte[] TableWithSlots(IEnumerable<(int Slot, byte[] Data)> slots, byte[]? trailing = null)
    {
        List<(int Slot, byte[] Compressed)> entries = slots
            .Select(slot => (slot.Slot, Compressed: TestZlib.Compress(slot.Data)))
            .ToList();

        int tableEnd = Magic.Length + (12 * (entries.Count + 1));
        int cursor = tableEnd;
        int total = tableEnd + entries.Sum(entry => entry.Compressed.Length) + (trailing?.Length ?? 0);
        byte[] result = new byte[total];
        Span<byte> span = result;
        Magic.CopyTo(span);

        int position = Magic.Length;
        foreach ((int slot, byte[] compressed) in entries)
        {
            WriteUInt32(span, position, (uint)slot);
            WriteUInt32(span, position + 4, (uint)cursor);
            WriteUInt32(span, position + 8, (uint)compressed.Length);
            position += 12;
            compressed.CopyTo(span[cursor..]);
            cursor += compressed.Length;
        }

        // 终止记录（slot=0）由数组初始化时的 0 字节承担。
        position += 12;
        if (position != tableEnd)
        {
            throw new InvalidOperationException("fixture slot 表长度不一致");
        }

        if (trailing is not null)
        {
            trailing.CopyTo(span[cursor..]);
        }

        return result;
    }

    /// <summary>只生成 slot 表记录（含终止记录），不含数据区；调用方自行拼接 payload。</summary>
    public static byte[] RawTable(params (int Slot, int Start, int Length)[] records)
    {
        byte[] result = new byte[Magic.Length + (12 * (records.Length + 1))];
        Magic.CopyTo(result, 0);
        int position = Magic.Length;
        foreach ((int slot, int start, int length) in records)
        {
            WriteUInt32(result, position, (uint)slot);
            WriteUInt32(result, position + 4, (uint)start);
            WriteUInt32(result, position + 8, (uint)length);
            position += 12;
        }

        return result;
    }

    /// <summary>旧格式（无 RPC2 容器）：整文件 zlib(pickle)。</summary>
    public static byte[] Legacy(byte[] pickle) => TestZlib.Compress(pickle);

    public static byte[] Concat(params byte[][] parts)
    {
        byte[] result = new byte[parts.Sum(part => part.Length)];
        int offset = 0;
        foreach (byte[] part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }

        return result;
    }

    private static void WriteUInt32(Span<byte> target, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(target[offset..], value);
}

public sealed class RenpyTextExtractorTests
{
    [Fact]
    public void ExtractSaysInScriptOrder()
    {
        byte[] rpyc = RpycFixture.Table(RpycFixture.Statements(
            writer => RpycFixture.Say(writer, "Hello."),
            writer => RpycFixture.Say(writer, "Second line.", "y")));

        RenpyScriptText result = RenpyTextExtractor.Extract(rpyc);

        Assert.Equal(new[] { "Hello.", "Second line." }, result.Says);
        Assert.Equal(2, result.SayCount);
        Assert.Empty(result.Menus);
        Assert.Equal(0, result.MenuNodeCount);
        Assert.Equal(2, result.Protocol);
        Assert.False(result.Legacy);
        Assert.Equal(new[] { 1 }, result.Slots);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void ExtractMenuLabelsFromMenuNodes()
    {
        byte[] rpyc = RpycFixture.Table(RpycFixture.Statements(
            writer => RpycFixture.Menu(writer, "Yes", "No"),
            writer => RpycFixture.Say(writer, "After the choice."),
            writer => RpycFixture.Menu(writer, "Start")));

        RenpyScriptText result = RenpyTextExtractor.Extract(rpyc);

        Assert.Equal(new[] { "Yes", "No", "Start" }, result.Menus);
        Assert.Equal(2, result.MenuNodeCount);
        Assert.Equal(3, result.MenuItemCount);
        Assert.Equal(new[] { "After the choice." }, result.Says);
    }

    [Fact]
    public void LegacyFileWithoutContainerIsParsed()
    {
        byte[] legacy = RpycFixture.Legacy(RpycFixture.Statements(writer => RpycFixture.Say(writer, "From legacy.")));

        RenpyScriptText result = RenpyTextExtractor.Extract(legacy);

        Assert.True(result.Legacy);
        Assert.Equal(new[] { 1 }, result.Slots);
        Assert.Equal(new[] { "From legacy." }, result.Says);
        Assert.Contains(result.Warnings, warning => warning.Contains("旧格式", StringComparison.Ordinal));
    }

    [Fact]
    public void SlotTwoAndMd5TrailerAreTolerated()
    {
        byte[] slot2 = new PickleWriter().Proto(2).EmptyDict().Stop().ToArray();
        byte[] rpyc = RpycFixture.TableWithSlots(
            new (int Slot, byte[] Data)[] { (1, RpycFixture.Statements(writer => RpycFixture.Say(writer, "Hi."))), (2, slot2) },
            new byte[16]);

        RenpyScriptText result = RenpyTextExtractor.Extract(rpyc);

        Assert.Equal(new[] { 1, 2 }, result.Slots);
        Assert.Equal(new[] { "Hi." }, result.Says);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void UnexpectedTrailingBytesWarn()
    {
        byte[] rpyc = RpycFixture.TableWithSlots(
            new (int Slot, byte[] Data)[] { (1, RpycFixture.Statements(writer => RpycFixture.Say(writer, "Hi."))) },
            [1, 2, 3]);

        RenpyScriptText result = RenpyTextExtractor.Extract(rpyc);

        Assert.Contains(result.Warnings, warning => warning.Contains("未识别字节", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingSlotOneThrows()
    {
        byte[] rpyc = RpycFixture.TableWithSlots(
            new (int Slot, byte[] Data)[] { (2, new PickleWriter().Proto(2).EmptyDict().Stop().ToArray()) });

        RenpyExtractionException exception = Assert.Throws<RenpyExtractionException>(() => RenpyTextExtractor.Extract(rpyc));
        Assert.Contains("slot 1", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateSlotIdThrows()
    {
        byte[] slotTable = RpycFixture.RawTable((1, 46, 3), (1, 49, 3));
        byte[] rpyc = RpycFixture.Concat(slotTable, [1, 2, 3], [4, 5, 6]);

        RenpyExtractionException exception = Assert.Throws<RenpyExtractionException>(() => RenpyTextExtractor.Extract(rpyc));
        Assert.Contains("重复出现", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CorruptSlotZlibThrows()
    {
        byte[] slotTable = RpycFixture.RawTable((1, 34, 4));
        byte[] rpyc = RpycFixture.Concat(slotTable, [0x01, 0x02, 0x03, 0x04]);

        RenpyExtractionException exception = Assert.Throws<RenpyExtractionException>(() => RenpyTextExtractor.Extract(rpyc));
        Assert.Contains("不是有效的 zlib 数据", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TruncatedSlotTableThrows()
    {
        byte[] rpyc = RpycFixture.Concat("RENPY RPC2"u8.ToArray(), [1, 2, 3, 4, 5]);

        RenpyExtractionException exception = Assert.Throws<RenpyExtractionException>(() => RenpyTextExtractor.Extract(rpyc));
        Assert.Contains("截断", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SlotStartInsideTableThrows()
    {
        byte[] slotTable = RpycFixture.RawTable((1, 10, 4));
        byte[] rpyc = RpycFixture.Concat(slotTable, [1, 2, 3, 4]);

        RenpyExtractionException exception = Assert.Throws<RenpyExtractionException>(() => RenpyTextExtractor.Extract(rpyc));
        Assert.Contains("表内部", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SlotOutsideFileThrows()
    {
        byte[] slotTable = RpycFixture.RawTable((1, 1000, 4));
        byte[] rpyc = RpycFixture.Concat(slotTable, [1, 2, 3, 4]);

        RenpyExtractionException exception = Assert.Throws<RenpyExtractionException>(() => RenpyTextExtractor.Extract(rpyc));
        Assert.Contains("超出文件长度", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NonRpycBytesThrow()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("this is not a renpy script at all");

        RenpyExtractionException exception = Assert.Throws<RenpyExtractionException>(() => RenpyTextExtractor.Extract(bytes));
        Assert.Contains("RENPY RPC2", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyInputThrows()
    {
        RenpyExtractionException exception = Assert.Throws<RenpyExtractionException>(() => RenpyTextExtractor.Extract([]));
        Assert.Contains("为空", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ProtocolFourProducesWarning()
    {
        PickleWriter writer = new();
        writer.Proto(4).EmptyDict().EmptyList();
        RpycFixture.Say(writer, "Next generation.");
        writer.Append().Tuple2().Stop();
        byte[] rpyc = RpycFixture.Table(writer.ToArray());

        RenpyScriptText result = RenpyTextExtractor.Extract(rpyc);

        Assert.Equal(4, result.Protocol);
        Assert.Equal(new[] { "Next generation." }, result.Says);
        Assert.Contains(result.Warnings, warning => warning.Contains("Ren'Py 8.x", StringComparison.Ordinal));
    }

    [Fact]
    public void SayWithoutTextIsSkippedWithWarning()
    {
        byte[] rpyc = RpycFixture.Table(RpycFixture.Statements(writer =>
        {
            writer.Global("renpy.ast", "Say");
            writer.EmptyTuple();
            writer.NewObj();
            writer.EmptyDict();
            writer.Text("what").Int(7).SetItem();
            writer.Build();
        }));

        RenpyScriptText result = RenpyTextExtractor.Extract(rpyc);

        Assert.Empty(result.Says);
        Assert.Contains(result.Warnings, warning => warning.Contains("已跳过", StringComparison.Ordinal));
    }

    [Fact]
    public void CyclicNextFieldDoesNotHang()
    {
        byte[] rpyc = RpycFixture.Table(RpycFixture.Statements(writer =>
        {
            writer.Global("renpy.ast", "Say");
            writer.EmptyTuple();
            writer.NewObj();
            writer.Memo(0);
            writer.EmptyDict();
            writer.Text("what").Text("cycle").SetItem();
            writer.Text("next").Get(0).SetItem();
            writer.Build();
        }));

        RenpyScriptText result = RenpyTextExtractor.Extract(rpyc);

        Assert.Equal(new[] { "cycle" }, result.Says);
    }

    [Fact]
    public void StatementRootMustBeList()
    {
        byte[] slot1 = new PickleWriter().Proto(2).EmptyDict().Stop().ToArray();

        RenpyExtractionException exception = Assert.Throws<RenpyExtractionException>(
            () => RenpyTextExtractor.Extract(RpycFixture.Table(slot1)));
        Assert.Contains("不是语句列表", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtractFileReadsStagedFixture()
    {
        using TempFolder folder = new();
        byte[] rpyc = RpycFixture.Table(RpycFixture.Statements(writer => RpycFixture.Say(writer, "From file.")));
        string path = Path.Combine(folder.Root, "script.rpyc");
        System.IO.File.WriteAllBytes(path, rpyc);

        RenpyScriptText result = RenpyTextExtractor.ExtractFile(path);

        Assert.Equal(new[] { "From file." }, result.Says);
        Assert.False(result.Legacy);
    }

    [Fact]
    public void ExtractFileMissingThrows()
    {
        string missing = Path.Combine(Path.GetTempPath(), "gaforge-tests", Guid.NewGuid().ToString("N"), "missing.rpyc");

        RenpyExtractionException exception = Assert.Throws<RenpyExtractionException>(() => RenpyTextExtractor.ExtractFile(missing));
        Assert.Contains("无法读取 RPYC 文件", exception.Message, StringComparison.Ordinal);
    }
}

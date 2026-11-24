using System.Globalization;
using System.IO.Compression;
using System.Text;
using GalA11yForge.Core.Archives;

namespace GalA11yForge.Core.Tests;

/// <summary>
/// 测试用最小 pickle 编码器：只写本仓库 PickleReader 支持、且测试需要的 opcode。
/// 用于构造合成 RPA 索引与合成 RPYC slot 数据，不依赖 Python。
/// </summary>
internal sealed class PickleWriter
{
    private readonly List<byte> _bytes = [];

    public byte[] ToArray() => _bytes.ToArray();

    public PickleWriter Proto(int version)
    {
        _bytes.Add(0x80);
        _bytes.Add((byte)version);
        return this;
    }

    public PickleWriter None() => Op(0x4e);

    public PickleWriter Int(int value)
    {
        Op(0x4a);
        WriteInt32(value);
        return this;
    }

    public PickleWriter Text(string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        Op(0x58);
        WriteInt32(utf8.Length);
        _bytes.AddRange(utf8);
        return this;
    }

    public PickleWriter Bytes(byte[] value)
    {
        Op(0x42);
        WriteInt32(value.Length);
        _bytes.AddRange(value);
        return this;
    }

    public PickleWriter EmptyDict() => Op(0x7d);

    public PickleWriter EmptyList() => Op(0x5d);

    public PickleWriter EmptyTuple() => Op(0x29);

    public PickleWriter Append() => Op(0x61);

    public PickleWriter SetItem() => Op(0x73);

    public PickleWriter Tuple2() => Op(0x86);

    public PickleWriter Tuple3() => Op(0x87);

    public PickleWriter Global(string module, string name)
    {
        Op(0x63);
        WriteAsciiLine(module);
        WriteAsciiLine(name);
        return this;
    }

    public PickleWriter NewObj() => Op(0x81);

    public PickleWriter Build() => Op(0x62);

    public PickleWriter Memo(byte index)
    {
        Op(0x71);
        _bytes.Add(index);
        return this;
    }

    public PickleWriter Get(byte index)
    {
        Op(0x68);
        _bytes.Add(index);
        return this;
    }

    public PickleWriter Stop() => Op(0x2e);

    public PickleWriter Raw(params byte[] bytes)
    {
        _bytes.AddRange(bytes);
        return this;
    }

    private PickleWriter Op(byte opcode)
    {
        _bytes.Add(opcode);
        return this;
    }

    private void WriteInt32(int value)
    {
        _bytes.Add((byte)value);
        _bytes.Add((byte)(value >> 8));
        _bytes.Add((byte)(value >> 16));
        _bytes.Add((byte)(value >> 24));
    }

    private void WriteAsciiLine(string value)
    {
        _bytes.AddRange(Encoding.ASCII.GetBytes(value));
        _bytes.Add(0x0a);
    }
}

/// <summary>测试用 zlib 压缩封装。</summary>
internal static class TestZlib
{
    public static byte[] Compress(byte[] data)
    {
        using MemoryStream output = new();
        using (ZLibStream stream = new(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            stream.Write(data, 0, data.Length);
        }

        return output.ToArray();
    }
}

internal sealed class RpaFixtureEntry
{
    public required string Name { get; init; }

    public required byte[] Data { get; init; }

    public byte[]? Prefix { get; init; }

    /// <summary>大于 0 且小于 Data 长度时，把数据拆成两个归档数据块。</summary>
    public int SplitAt { get; init; } = -1;
}

/// <summary>构造合成 RPA-3.0 / RPA-2.0 归档字节。</summary>
internal static class RpaFixture
{
    public static byte[] Build(int version, long key, params RpaFixtureEntry[] entries)
    {
        int headerLength = version == 3 ? 34 : 25;
        List<PlacedEntry> placed = [];
        long cursor = headerLength;

        foreach (RpaFixtureEntry entry in entries)
        {
            byte[][] segments = Split(entry);
            long[] offsets = new long[segments.Length];
            for (int i = 0; i < segments.Length; i++)
            {
                offsets[i] = cursor;
                cursor += segments[i].Length;
            }

            placed.Add(new PlacedEntry(entry, segments, offsets));
        }

        byte[] indexPickle = BuildIndex(placed, key);
        byte[] compressedIndex = TestZlib.Compress(indexPickle);
        long indexOffset = cursor;
        byte[] headerBytes = Encoding.ASCII.GetBytes(Header(version, indexOffset, key));
        if (headerBytes.Length != headerLength)
        {
            throw new InvalidOperationException($"fixture 头部长度错误：{headerBytes.Length} != {headerLength}");
        }

        using MemoryStream stream = new();
        stream.Write(headerBytes);
        foreach (PlacedEntry placedEntry in placed)
        {
            foreach (byte[] segment in placedEntry.Segments)
            {
                stream.Write(segment);
            }
        }

        if (stream.Position != indexOffset)
        {
            throw new InvalidOperationException("fixture 数据布局与索引偏移不一致");
        }

        stream.Write(compressedIndex);
        return stream.ToArray();
    }

    /// <summary>构造归档：头部 + 调用方给定 payload + 调用方给定索引字节（可指定是否已压缩）。</summary>
    public static byte[] BuildRaw(int version, long key, byte[] payload, byte[] indexBytes, bool indexCompressed = true)
    {
        int headerLength = version == 3 ? 34 : 25;
        long indexOffset = headerLength + payload.Length;
        byte[] headerBytes = Encoding.ASCII.GetBytes(Header(version, indexOffset, key));
        using MemoryStream stream = new();
        stream.Write(headerBytes);
        stream.Write(payload);
        stream.Write(indexCompressed ? TestZlib.Compress(indexBytes) : indexBytes);
        return stream.ToArray();
    }

    private static string Header(int version, long indexOffset, long key) => version == 3
        ? $"RPA-3.0 {indexOffset:x16} {(uint)key:x8}\n"
        : $"RPA-2.0 {indexOffset:x16}\n";

    private static byte[][] Split(RpaFixtureEntry entry)
    {
        if (entry.SplitAt > 0 && entry.SplitAt < entry.Data.Length)
        {
            return
            [
                entry.Data[..entry.SplitAt],
                entry.Data[entry.SplitAt..],
            ];
        }

        return [entry.Data];
    }

    private static byte[] BuildIndex(List<PlacedEntry> placed, long key)
    {
        PickleWriter writer = new();
        writer.Proto(2).EmptyDict();

        foreach (PlacedEntry placedEntry in placed)
        {
            writer.Text(placedEntry.Entry.Name).EmptyList();
            for (int i = 0; i < placedEntry.Segments.Length; i++)
            {
                byte[]? prefix = i == 0 ? placedEntry.Entry.Prefix : null;
                long storedLength = prefix is { Length: > 0 }
                    ? prefix.Length + placedEntry.Segments[0].Length
                    : placedEntry.Segments[i].Length;

                writer.Int(checked((int)(placedEntry.Offsets[i] ^ key)));
                writer.Int(checked((int)(storedLength ^ key)));
                if (prefix is { Length: > 0 } prefixBytes)
                {
                    writer.Bytes(prefixBytes).Tuple3();
                }
                else
                {
                    writer.Tuple2();
                }

                writer.Append();
            }

            writer.SetItem();
        }

        writer.Stop();
        return writer.ToArray();
    }

    private sealed record PlacedEntry(RpaFixtureEntry Entry, byte[][] Segments, long[] Offsets);
}

public sealed class RpaArchiveTests
{
    [Fact]
    public void OpenRpa3DeobfuscatesAndReadsEntries()
    {
        using TempFolder folder = new();
        byte[] payloadA = Encoding.UTF8.GetBytes("hello rpa\n");
        byte[] payloadB = [0x00, 0xff, 0x10, 0x7f];
        byte[] archiveBytes = RpaFixture.Build(
            3,
            0x12345678,
            new RpaFixtureEntry { Name = "b.rpyc", Data = payloadB },
            new RpaFixtureEntry { Name = "a.rpy", Data = payloadA });
        string path = Path.Combine(folder.Root, "test.rpa");
        System.IO.File.WriteAllBytes(path, archiveBytes);

        using RpaArchive archive = RpaArchive.Open(path);

        Assert.Equal(RpaArchive.Version3, archive.Version);
        Assert.Equal(0x12345678L, archive.Key);
        Assert.Equal(archiveBytes.Length, archive.ArchiveLength);
        Assert.Equal(["a.rpy", "b.rpyc"], archive.Files.Select(entry => entry.Name));
        Assert.Equal(38L, archive.Files[0].Offset);
        Assert.Empty(archive.Files[0].Prefix);

        RpaFileEntry? foundA = archive.Find("a.rpy");
        Assert.NotNull(foundA);
        Assert.Equal(payloadA, archive.ReadFile(foundA));

        RpaFileEntry? foundB = archive.Find("b.rpyc");
        Assert.NotNull(foundB);
        Assert.Equal(payloadB, archive.ReadFile(foundB));
    }

    [Fact]
    public void OpenRpa2UsesZeroKey()
    {
        using TempFolder folder = new();
        byte[] payload = Encoding.UTF8.GetBytes("plain payload");
        string path = Path.Combine(folder.Root, "old.rpa");
        System.IO.File.WriteAllBytes(path, RpaFixture.Build(2, 0, new RpaFixtureEntry { Name = "x.txt", Data = payload }));

        using RpaArchive archive = RpaArchive.Open(path);

        Assert.Equal(RpaArchive.Version2, archive.Version);
        Assert.Equal(0L, archive.Key);
        RpaFileEntry? entry = archive.Find("x.txt");
        Assert.NotNull(entry);
        Assert.Equal(payload, archive.ReadFile(entry));
    }

    [Fact]
    public void PrefixBytesAreRestoredBeforeArchiveData()
    {
        using TempFolder folder = new();
        byte[] prefix = Encoding.UTF8.GetBytes("PFX:");
        byte[] payload = Encoding.UTF8.GetBytes("data");
        byte[] expected = [.. prefix, .. payload];
        string path = Path.Combine(folder.Root, "prefix.rpa");
        System.IO.File.WriteAllBytes(
            path,
            RpaFixture.Build(3, 0x42424242, new RpaFixtureEntry { Name = "prefixed.bin", Data = payload, Prefix = prefix }));

        using RpaArchive archive = RpaArchive.Open(path);

        RpaFileEntry? entry = archive.Find("prefixed.bin");
        Assert.NotNull(entry);
        Assert.Equal(prefix, entry.Prefix);
        Assert.Equal(expected.Length, entry.Length);
        Assert.Single(entry.Chunks);
        Assert.Equal(payload.Length, entry.Chunks[0].Length);
        Assert.Equal(prefix.Length, entry.Chunks[0].PrefixLength);
        Assert.Equal(expected, archive.ReadFile(entry));
    }

    [Fact]
    public void MultipleChunksAreConcatenated()
    {
        using TempFolder folder = new();
        byte[] payload = Encoding.UTF8.GetBytes("0123456789");
        string path = Path.Combine(folder.Root, "multi.rpa");
        System.IO.File.WriteAllBytes(
            path,
            RpaFixture.Build(3, 0x1111, new RpaFixtureEntry { Name = "split.bin", Data = payload, SplitAt = 4 }));

        using RpaArchive archive = RpaArchive.Open(path);

        RpaFileEntry? entry = archive.Find("split.bin");
        Assert.NotNull(entry);
        Assert.Equal(2, entry.Chunks.Count);
        Assert.Equal(payload.Length, entry.Length);
        Assert.Equal(payload, archive.ReadFile(entry));
    }

    [Fact]
    public void FilesAreSortedByOrdinalName()
    {
        using TempFolder folder = new();
        string path = Path.Combine(folder.Root, "sorted.rpa");
        System.IO.File.WriteAllBytes(
            path,
            RpaFixture.Build(
                3,
                0,
                new RpaFixtureEntry { Name = "b", Data = [1] },
                new RpaFixtureEntry { Name = "A", Data = [2] },
                new RpaFixtureEntry { Name = "a", Data = [3] }));

        using RpaArchive archive = RpaArchive.Open(path);

        Assert.Equal(["A", "a", "b"], archive.Files.Select(entry => entry.Name));
    }

    [Fact]
    public void FindUsesExactOrdinalMatch()
    {
        using TempFolder folder = new();
        string path = Path.Combine(folder.Root, "find.rpa");
        System.IO.File.WriteAllBytes(
            path,
            RpaFixture.Build(3, 0, new RpaFixtureEntry { Name = "Script.rpyc", Data = [1, 2] }));

        using RpaArchive archive = RpaArchive.Open(path);

        Assert.NotNull(archive.Find("Script.rpyc"));
        Assert.Null(archive.Find("script.rpyc"));
        Assert.Null(archive.Find(string.Empty));
        Assert.Null(archive.Find("missing"));
    }

    [Fact]
    public void ReadFileRejectsEntryFromAnotherArchive()
    {
        using TempFolder folder = new();
        string firstPath = Path.Combine(folder.Root, "first.rpa");
        string secondPath = Path.Combine(folder.Root, "second.rpa");
        System.IO.File.WriteAllBytes(firstPath, RpaFixture.Build(3, 0, new RpaFixtureEntry { Name = "same.bin", Data = [1] }));
        System.IO.File.WriteAllBytes(secondPath, RpaFixture.Build(3, 0, new RpaFixtureEntry { Name = "same.bin", Data = [2] }));

        using RpaArchive first = RpaArchive.Open(firstPath);
        using RpaArchive second = RpaArchive.Open(secondPath);
        RpaFileEntry? entry = first.Find("same.bin");
        Assert.NotNull(entry);

        RpaArchiveException exception = Assert.Throws<RpaArchiveException>(() => second.ReadFile(entry));
        Assert.Contains("不属于当前 RPA 归档", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadFileAfterDisposeThrowsObjectDisposed()
    {
        using TempFolder folder = new();
        string path = Path.Combine(folder.Root, "disposed.rpa");
        System.IO.File.WriteAllBytes(path, RpaFixture.Build(3, 0, new RpaFixtureEntry { Name = "a.bin", Data = [1, 2, 3] }));

        RpaArchive archive = RpaArchive.Open(path);
        RpaFileEntry? entry = archive.Find("a.bin");
        Assert.NotNull(entry);
        archive.Dispose();

        Assert.Throws<ObjectDisposedException>(() => archive.ReadFile(entry));
    }

    [Fact]
    public void UnsupportedMagicThrows()
    {
        using TempFolder folder = new();
        string path = Path.Combine(folder.Root, "wrong.rpa");
        System.IO.File.WriteAllBytes(path, Encoding.ASCII.GetBytes("RPA-9.0 0000000000000001 00000000\n"));

        RpaArchiveException exception = Assert.Throws<RpaArchiveException>(() => RpaArchive.Open(path).Dispose());
        Assert.Contains("不是受支持的 RPA 归档", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TruncatedHeaderThrows()
    {
        using TempFolder folder = new();
        string path = Path.Combine(folder.Root, "truncated.rpa");
        System.IO.File.WriteAllBytes(path, Encoding.ASCII.GetBytes("RPA-3.0 0000"));

        RpaArchiveException exception = Assert.Throws<RpaArchiveException>(() => RpaArchive.Open(path).Dispose());
        Assert.Contains("没有换行符", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IndexOffsetInsideHeaderThrows()
    {
        using TempFolder folder = new();
        string path = Path.Combine(folder.Root, "inside.rpa");
        byte[] header = Encoding.ASCII.GetBytes("RPA-3.0 000000000000000a 00000000\n");
        System.IO.File.WriteAllBytes(path, [.. header, .. new byte[40]]);

        RpaArchiveException exception = Assert.Throws<RpaArchiveException>(() => RpaArchive.Open(path).Dispose());
        Assert.Contains("头部内部", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IndexOffsetBeyondFileThrows()
    {
        using TempFolder folder = new();
        string path = Path.Combine(folder.Root, "beyond.rpa");
        System.IO.File.WriteAllBytes(path, Encoding.ASCII.GetBytes("RPA-3.0 0000000000001000 00000000\n"));

        RpaArchiveException exception = Assert.Throws<RpaArchiveException>(() => RpaArchive.Open(path).Dispose());
        Assert.Contains("超出归档长度", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CorruptIndexZlibThrows()
    {
        using TempFolder folder = new();
        string path = Path.Combine(folder.Root, "corrupt.rpa");
        byte[] garbage = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08];
        System.IO.File.WriteAllBytes(path, RpaFixture.BuildRaw(2, 0, [], garbage, indexCompressed: false));

        RpaArchiveException exception = Assert.Throws<RpaArchiveException>(() => RpaArchive.Open(path).Dispose());
        Assert.Contains("无法解压 RPA 索引", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IndexRootMustBeDictionary()
    {
        using TempFolder folder = new();
        string path = Path.Combine(folder.Root, "list-index.rpa");
        byte[] indexPickle = new PickleWriter().Proto(2).EmptyList().Stop().ToArray();
        System.IO.File.WriteAllBytes(path, RpaFixture.BuildRaw(2, 0, [], indexPickle));

        RpaArchiveException exception = Assert.Throws<RpaArchiveException>(() => RpaArchive.Open(path).Dispose());
        Assert.Contains("顶层应为字典", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyIndexThrows()
    {
        using TempFolder folder = new();
        string path = Path.Combine(folder.Root, "empty-index.rpa");
        byte[] indexPickle = new PickleWriter().Proto(2).EmptyDict().Stop().ToArray();
        System.IO.File.WriteAllBytes(path, RpaFixture.BuildRaw(2, 0, [], indexPickle));

        RpaArchiveException exception = Assert.Throws<RpaArchiveException>(() => RpaArchive.Open(path).Dispose());
        Assert.Contains("不包含任何文件条目", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateMappedEntryNamesThrow()
    {
        using TempFolder folder = new();
        string path = Path.Combine(folder.Root, "duplicate.rpa");
        byte[] indexPickle = new PickleWriter()
            .Proto(2)
            .EmptyDict()
            .Text("dup")
            .EmptyList()
            .Int(0)
            .Int(0)
            .Tuple2()
            .Append()
            .SetItem()
            .Bytes(Encoding.UTF8.GetBytes("dup"))
            .EmptyList()
            .SetItem()
            .Stop()
            .ToArray();
        System.IO.File.WriteAllBytes(path, RpaFixture.BuildRaw(2, 0, [1, 2, 3, 4], indexPickle));

        RpaArchiveException exception = Assert.Throws<RpaArchiveException>(() => RpaArchive.Open(path).Dispose());
        Assert.Contains("重复条目名", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ChunkOutsideArchiveBoundsThrows()
    {
        using TempFolder folder = new();
        string path = Path.Combine(folder.Root, "bounds.rpa");
        byte[] indexPickle = new PickleWriter()
            .Proto(2)
            .EmptyDict()
            .Text("big.bin")
            .EmptyList()
            .Int(0)
            .Int(1000)
            .Tuple2()
            .Append()
            .SetItem()
            .Stop()
            .ToArray();
        System.IO.File.WriteAllBytes(path, RpaFixture.BuildRaw(2, 0, [1, 2], indexPickle));

        RpaArchiveException exception = Assert.Throws<RpaArchiveException>(() => RpaArchive.Open(path).Dispose());
        Assert.Contains("超出归档边界", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("game/script.rpy", true)]
    [InlineData("script.rpyc", true)]
    [InlineData("a/b/c.txt", true)]
    [InlineData("a\\b.txt", true)]
    [InlineData("CAN YOU HEAR ME.txt", true)]
    [InlineData("a//b.txt", true)]
    [InlineData("a/./b.txt", true)]
    [InlineData("é.rpyc", true)]
    [InlineData("../evil.txt", false)]
    [InlineData("..", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("C:/Windows/x.txt", false)]
    [InlineData("a:b.txt", false)]
    [InlineData("CON", false)]
    [InlineData("con.txt", false)]
    [InlineData("NUL.log", false)]
    [InlineData("LPT9", false)]
    [InlineData("dir/ends.", false)]
    [InlineData("dir/ends ", false)]
    [InlineData("bad\u0000name", false)]
    [InlineData("what?.txt", false)]
    public void EntryNameSafetyIsValidated(string name, bool expected)
    {
        Assert.Equal(expected, RpaArchive.IsSafeEntryName(name));
        Assert.Equal(expected, RpaArchive.GetSafeRelativePath(name) is not null);
    }

    [Fact]
    public void EntryNameSafetyNormalizesBackslash()
    {
        Assert.Equal("a/b.txt", RpaArchive.GetSafeRelativePath("a\\b.txt"));
        Assert.Null(RpaArchive.GetSafeRelativePath("a\\..\\b.txt"));
        Assert.Null(RpaArchive.GetSafeRelativePath(null));
        Assert.Null(RpaArchive.GetSafeRelativePath("   "));
    }

    [Fact]
    public void OpenMissingFileThrowsClearError()
    {
        string missing = Path.Combine(Path.GetTempPath(), "gaforge-tests", Guid.NewGuid().ToString("N"), "missing.rpa");

        RpaArchiveException exception = Assert.Throws<RpaArchiveException>(() => RpaArchive.Open(missing));
        Assert.Contains("无法打开 RPA 归档", exception.Message, StringComparison.Ordinal);
    }

    // 回归：真实 DDLC 的 effects/gui/poems/screens.rpyc 里含负的 BININT（如 -500），
    // pickle 的 BININT 是有符号 int32，之前按非负校验导致这 4 个文件解析失败。
    [Theory]
    [InlineData(-500)]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void BinIntAcceptsSignedValues(int value)
    {
        byte[] payload = new PickleWriter().Proto(2).Int(value).Stop().ToArray();

        PickleDocument document = PickleReader.Load(payload);

        Assert.Equal((long)value, Assert.IsType<long>(document.Root));
    }
}

using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace GalA11yForge.Core.Archives;

/// <summary>
/// 打开或解析 RPA 归档失败时抛出的错误。消息面向使用者，包含具体文件与失败原因。
/// </summary>
public sealed class RpaArchiveException : Exception
{
    public RpaArchiveException(string message)
        : base(message)
    {
    }

    public RpaArchiveException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// 一个逻辑文件在归档中占用的连续数据块。RPA-3.0 允许同一逻辑文件由多个块拼接
/// （超大会话场景），也允许用 <see cref="PrefixLength"/> 个前缀字节伪造文件开头。
/// </summary>
public sealed class RpaChunk
{
    internal RpaChunk(long offset, long length, long prefixLength)
    {
        Offset = offset;
        Length = length;
        PrefixLength = prefixLength;
    }

    /// <summary>该块在归档文件中的字节偏移。</summary>
    public long Offset { get; }

    /// <summary>该块从归档文件读取的字节数（不含前缀）。</summary>
    public long Length { get; }

    /// <summary>该块逻辑开头使用的 <see cref="RpaFileEntry.Prefix"/> 字节数。</summary>
    public long PrefixLength { get; }
}

/// <summary>
/// RPA 索引中的一个文件条目。只描述数据位置，不持有文件内容。
/// </summary>
public sealed class RpaFileEntry
{
    internal RpaFileEntry(string name, long offset, long length, byte[] prefix, IReadOnlyList<RpaChunk> chunks)
    {
        Name = name;
        Offset = offset;
        Length = length;
        Prefix = prefix;
        Chunks = chunks;
    }

    /// <summary>归档内条目名（不使用本地路径语义）。</summary>
    public string Name { get; }

    /// <summary>第一个数据块在归档文件中的偏移；文件完全由前缀构成时为 0。</summary>
    public long Offset { get; }

    /// <summary>逻辑文件长度：前缀字节数 + 所有数据块读取字节数。</summary>
    public long Length { get; }

    /// <summary>RPA-3.0 三元素条目携带的前缀字节；普通条目为空数组。</summary>
    public byte[] Prefix { get; }

    /// <summary>数据块列表；普通文件恰好一个块。</summary>
    public IReadOnlyList<RpaChunk> Chunks { get; }

    /// <summary>
    /// 该条目可作为本地相对路径安全落盘时返回规范化路径，否则返回 <c>null</c>。
    /// 规则见 <see cref="RpaArchive.GetSafeRelativePath"/>。
    /// </summary>
    public string? GetSafeRelativePath() => RpaArchive.GetSafeRelativePath(Name);
}

/// <summary>
/// 只读 RPA-3.0 / RPA-2.0 归档读取器。
///
/// <para>输入一律按不可信数据处理：索引偏移、条目偏移、长度、前缀长度都做边界校验；
/// 索引 pickle 使用 <see cref="PickleReader"/> 的受限解析（不执行任何代码）。
/// 实例不是线程安全的；<see cref="ReadFile"/> 内部对底层流做了串行化，但多个调用
/// 也不应与 <see cref="Dispose"/> 并发。</para>
/// </summary>
public sealed class RpaArchive : IDisposable
{
    /// <summary>RPA-3.0 版本标识。</summary>
    public const string Version3 = "RPA-3.0";

    /// <summary>RPA-2.0 版本标识。</summary>
    public const string Version2 = "RPA-2.0";

    private const int MaxHeaderLineBytes = 256;
    private const int MaxIndexCompressedBytes = 64 * 1024 * 1024;
    private const int MaxIndexPlainBytes = 64 * 1024 * 1024;
    private const int MaxChunksPerEntry = 100_000;
    private const long MaxFileBytes = 256L * 1024 * 1024;

    private static readonly string[] ReservedWindowsNames =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];

    private readonly FileStream _stream;
    private readonly Dictionary<string, RpaFileEntry> _byName;
    private bool _disposed;

    private RpaArchive(FileStream stream, string filePath, string version, long key, IReadOnlyList<RpaFileEntry> files, Dictionary<string, RpaFileEntry> byName)
    {
        _stream = stream;
        FilePath = filePath;
        Version = version;
        Key = key;
        Files = files;
        _byName = byName;
    }

    /// <summary>打开时使用的本地文件路径。</summary>
    public string FilePath { get; }

    /// <summary>归档格式版本：<see cref="Version3"/> 或 <see cref="Version2"/>。</summary>
    public string Version { get; }

    /// <summary>RPA-3.0 索引混淆 key；RPA-2.0 恒为 0。</summary>
    public long Key { get; }

    /// <summary>按名称 ordinal 排序的条目列表。</summary>
    public IReadOnlyList<RpaFileEntry> Files { get; }

    /// <summary>归档文件总长度（字节）。</summary>
    public long ArchiveLength => _stream.Length;

    /// <summary>
    /// 以只读方式打开一个 RPA 归档并解析其索引。失败时抛出带清晰原因的
    /// <see cref="RpaArchiveException"/>（文件不存在等 I/O 失败同样包装）。
    /// </summary>
    public static RpaArchive Open(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("RPA 归档路径不能为空。", nameof(path));
        }

        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new RpaArchiveException($"无法打开 RPA 归档 '{path}'：{ex.Message}", ex);
        }

        try
        {
            return OpenCore(stream, path);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>按条目名精确查找（ordinal）。</summary>
    public RpaFileEntry? Find(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        return _byName.TryGetValue(name, out RpaFileEntry? entry) ? entry : null;
    }

    /// <summary>
    /// 读取一个条目的完整逻辑内容（含前缀还原）。条目必须来自本归档。
    /// </summary>
    public byte[] ReadFile(RpaFileEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_byName.TryGetValue(entry.Name, out RpaFileEntry? known) || !ReferenceEquals(known, entry))
        {
            throw new RpaArchiveException($"条目 '{entry.Name}' 不属于当前 RPA 归档 '{FilePath}'。");
        }

        if (entry.Length > MaxFileBytes)
        {
            throw new RpaArchiveException($"条目 '{entry.Name}' 长度为 {entry.Length} 字节，超过 {MaxFileBytes} 字节的读取上限。");
        }

        byte[] result = new byte[checked((int)entry.Length)];
        int written = 0;
        int prefixRead = 0;

        try
        {
            lock (_stream)
            {
                foreach (RpaChunk chunk in entry.Chunks)
                {
                    int prefixTake = checked((int)chunk.PrefixLength);
                    if (prefixTake > 0)
                    {
                        Buffer.BlockCopy(entry.Prefix, prefixRead, result, written, prefixTake);
                        prefixRead += prefixTake;
                        written += prefixTake;
                    }

                    int archiveTake = checked((int)chunk.Length);
                    if (archiveTake > 0)
                    {
                        _stream.Position = chunk.Offset;
                        _stream.ReadExactly(result.AsSpan(written, archiveTake));
                        written += archiveTake;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException)
        {
            throw new RpaArchiveException($"读取 RPA 条目 '{entry.Name}' 的数据失败：{ex.Message}", ex);
        }

        if (written != result.Length)
        {
            throw new RpaArchiveException($"RPA 条目 '{entry.Name}' 的索引不一致：实际读取 {written} 字节，索引声明 {result.Length} 字节。");
        }

        return result;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stream.Dispose();
    }

    /// <summary>
    /// 判断条目名是否可作为本地相对路径安全落盘（拒绝绝对路径、盘符、路径穿越、
    /// Windows 保留名/非法字符、末尾点或空格等）。
    /// </summary>
    public static bool IsSafeEntryName(string? name) => GetSafeRelativePath(name) is not null;

    /// <summary>
    /// 把归档条目名规范化为安全的本地相对路径（统一用 <c>/</c> 分隔）；不安全时返回
    /// <c>null</c>。这是只读策略方法，不接触文件系统。
    /// </summary>
    public static string? GetSafeRelativePath(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 1024)
        {
            return null;
        }

        if (name.IndexOf('\0') >= 0 || name.IndexOf(':') >= 0)
        {
            return null;
        }

        string normalized = name.Replace('\\', '/');
        if (normalized[0] == '/')
        {
            return null;
        }

        string[] segments = normalized.Split('/');
        List<string> safeSegments = new(segments.Length);
        char[] invalidChars = Path.GetInvalidFileNameChars();

        foreach (string segment in segments)
        {
            if (segment.Length == 0 || segment == ".")
            {
                continue;
            }

            if (segment == ".." || segment.Length > 255)
            {
                return null;
            }

            if (segment[^1] is '.' or ' ')
            {
                return null;
            }

            if (segment.IndexOfAny(invalidChars) >= 0)
            {
                return null;
            }

            int dot = segment.IndexOf('.');
            string stem = dot < 0 ? segment : segment[..dot];
            if (Array.Exists(ReservedWindowsNames, reserved => string.Equals(stem, reserved, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            safeSegments.Add(segment);
        }

        return safeSegments.Count == 0 ? null : string.Join('/', safeSegments);
    }

    private static RpaArchive OpenCore(FileStream stream, string path)
    {
        long archiveLength = stream.Length;
        if (archiveLength <= 0)
        {
            throw new RpaArchiveException($"RPA 归档为空文件：'{path}'。");
        }

        byte[] headerBytes = ReadLine(stream, MaxHeaderLineBytes, path);
        string header = Encoding.ASCII.GetString(headerBytes);

        string version;
        long indexOffset;
        long key;

        if (header.StartsWith("RPA-3.0 ", StringComparison.Ordinal))
        {
            version = Version3;
            const int headerLength = 33; // "RPA-3.0 " + 16 位十六进制偏移 + " " + 8 位十六进制 key
            if (header.Length != headerLength)
            {
                throw new RpaArchiveException($"RPA-3.0 头部应为 {headerLength + 1} 字节（含换行），实际为 {header.Length + 1} 字节：'{path}'。");
            }

            if (header[24] != ' ')
            {
                throw new RpaArchiveException($"RPA-3.0 头部第 25 个字符应为空格，实际为 '{header[24]}'：'{path}'。");
            }

            indexOffset = ParseHex(header[8..24], 16, "索引偏移", path);
            key = ParseHex(header[25..33], 8, "混淆 key", path);
        }
        else if (header.StartsWith("RPA-2.0 ", StringComparison.Ordinal))
        {
            version = Version2;
            const int headerLength = 24; // "RPA-2.0 " + 16 位十六进制偏移
            if (header.Length != headerLength)
            {
                throw new RpaArchiveException($"RPA-2.0 头部应为 {headerLength + 1} 字节（含换行），实际为 {header.Length + 1} 字节：'{path}'。");
            }

            indexOffset = ParseHex(header[8..24], 16, "索引偏移", path);
            key = 0;
        }
        else
        {
            throw new RpaArchiveException($"不是受支持的 RPA 归档（头部应为 'RPA-3.0 ' 或 'RPA-2.0 '）：'{path}'。");
        }

        long headerConsumed = stream.Position;
        if (indexOffset < headerConsumed)
        {
            throw new RpaArchiveException($"RPA 索引偏移 {indexOffset} 指向头部内部（头部结束于 {headerConsumed}）：'{path}'。");
        }

        if (indexOffset >= archiveLength)
        {
            throw new RpaArchiveException($"RPA 索引偏移 {indexOffset} 超出归档长度 {archiveLength}：'{path}'。");
        }

        long compressedLength = archiveLength - indexOffset;
        if (compressedLength > MaxIndexCompressedBytes)
        {
            throw new RpaArchiveException($"RPA 索引压缩数据长度为 {compressedLength} 字节，超过 {MaxIndexCompressedBytes} 字节上限：'{path}'。");
        }

        byte[] compressedIndex = new byte[checked((int)compressedLength)];
        stream.Position = indexOffset;
        stream.ReadExactly(compressedIndex);

        byte[] plainIndex;
        try
        {
            plainIndex = ZlibCodec.Decompress(compressedIndex, MaxIndexPlainBytes, "RPA 索引");
        }
        catch (InvalidDataException ex)
        {
            throw new RpaArchiveException($"无法解压 RPA 索引（可能偏移错误或文件损坏）：{ex.Message}：'{path}'。", ex);
        }

        PickleDocument document;
        try
        {
            document = PickleReader.Load(plainIndex);
        }
        catch (PickleFormatException ex)
        {
            throw new RpaArchiveException($"无法解析 RPA 索引 pickle：{ex.Message}：'{path}'。", ex);
        }

        if (document.Root is not Dictionary<object, object?> index)
        {
            throw new RpaArchiveException($"RPA 索引 pickle 顶层应为字典，实际为 {Describe(document.Root)}：'{path}'。");
        }

        List<RpaFileEntry> entries = new(index.Count);
        Dictionary<string, RpaFileEntry> byName = new(index.Count, StringComparer.Ordinal);

        foreach (KeyValuePair<object, object?> pair in index)
        {
            string? name = PickleValue.ToText(pair.Key);
            if (string.IsNullOrEmpty(name))
            {
                throw new RpaArchiveException($"RPA 索引包含名称不是文本或为空的条目（{Describe(pair.Key)}）：'{path}'。");
            }

            if (byName.ContainsKey(name))
            {
                throw new RpaArchiveException($"RPA 索引包含重复条目名 '{name}'：'{path}'。");
            }

            RpaFileEntry entry = ParseEntry(name, pair.Value, key, archiveLength, path);
            entries.Add(entry);
            byName.Add(name, entry);
        }

        if (entries.Count == 0)
        {
            throw new RpaArchiveException($"RPA 索引不包含任何文件条目：'{path}'。");
        }

        entries.Sort(static (left, right) => string.CompareOrdinal(left.Name, right.Name));
        return new RpaArchive(stream, path, version, key, entries.AsReadOnly(), byName);
    }

    private static RpaFileEntry ParseEntry(string name, object? value, long key, long archiveLength, string path)
    {
        IReadOnlyList<object?>? rawChunks = PickleValue.AsSequence(value);
        if (rawChunks is null || rawChunks.Count == 0)
        {
            throw new RpaArchiveException($"RPA 条目 '{name}' 缺少数据块列表（{Describe(value)}）：'{path}'。");
        }

        if (rawChunks.Count > MaxChunksPerEntry)
        {
            throw new RpaArchiveException($"RPA 条目 '{name}' 包含 {rawChunks.Count} 个数据块，超过 {MaxChunksPerEntry} 个上限：'{path}'。");
        }

        List<RpaChunk> chunks = new(rawChunks.Count);
        long logicalLength = 0;
        long firstOffset = 0;
        byte[] prefix = Array.Empty<byte>();
        long prefixRemaining = 0;

        for (int chunkIndex = 0; chunkIndex < rawChunks.Count; chunkIndex++)
        {
            IReadOnlyList<object?>? parts = PickleValue.AsSequence(rawChunks[chunkIndex]);
            if (parts is null || parts.Count is not (2 or 3))
            {
                throw new RpaArchiveException($"RPA 条目 '{name}' 的第 {chunkIndex} 个数据块格式错误（应为 2 或 3 元素元组）：'{path}'。");
            }

            long maskedOffset = RequireNonNegative(parts[0], name, "偏移", path);
            long maskedLength = RequireNonNegative(parts[1], name, "长度", path);
            long offset = maskedOffset ^ key;
            long storedLength = maskedLength ^ key;

            if (offset < 0 || storedLength < 0)
            {
                throw new RpaArchiveException($"RPA 条目 '{name}' 的第 {chunkIndex} 个数据块在解混淆后出现负值（偏移 {offset}，长度 {storedLength}）：'{path}'。");
            }

            if (parts.Count == 3)
            {
                if (chunkIndex == 0)
                {
                    prefix = ParsePrefix(parts[2], name, path);
                    prefixRemaining = prefix.Length;
                }
                else
                {
                    throw new RpaArchiveException($"RPA 条目 '{name}' 只有第一个数据块可以携带前缀：'{path}'。");
                }
            }

            int prefixTake = checked((int)Math.Min(prefixRemaining, storedLength));
            long archiveTake = storedLength - prefixTake;
            if (archiveTake > 0 && (offset > archiveLength - archiveTake))
            {
                throw new RpaArchiveException(
                    $"RPA 条目 '{name}' 的第 {chunkIndex} 个数据块超出归档边界（偏移 {offset} + 长度 {archiveTake} > 归档长度 {archiveLength}）：'{path}'。");
            }

            if (archiveTake == 0 && offset > archiveLength)
            {
                throw new RpaArchiveException($"RPA 条目 '{name}' 的第 {chunkIndex} 个数据块偏移 {offset} 超出归档长度 {archiveLength}：'{path}'。");
            }

            if (chunkIndex == 0)
            {
                firstOffset = offset;
            }

            prefixRemaining -= prefixTake;
            logicalLength = checked(logicalLength + storedLength);
            chunks.Add(new RpaChunk(offset, archiveTake, prefixTake));
        }

        return new RpaFileEntry(name, firstOffset, logicalLength, prefix, chunks.AsReadOnly());
    }

    private static byte[] ParsePrefix(object? value, string name, string path)
    {
        byte[]? prefix = PickleValue.ToBytes(value);
        if (prefix is null)
        {
            throw new RpaArchiveException($"RPA 条目 '{name}' 的三元素条目第三项（前缀）不是字节串或字符串（{Describe(value)}）：'{path}'。");
        }

        return prefix;
    }

    private static long RequireNonNegative(object? value, string name, string field, string path)
    {
        long? number = PickleValue.ToInt64(value);
        if (number is null || number < 0)
        {
            throw new RpaArchiveException($"RPA 条目 '{name}' 的{field}不是非负整数（{Describe(value)}）：'{path}'。");
        }

        return number.Value;
    }

    private static long ParseHex(string text, int expectedLength, string field, string path)
    {
        if (text.Length != expectedLength)
        {
            throw new RpaArchiveException($"RPA 头部{field}应为 {expectedLength} 位十六进制，实际为 '{text}'：'{path}'。");
        }

        foreach (char character in text)
        {
            if (!char.IsAsciiHexDigit(character))
            {
                throw new RpaArchiveException($"RPA 头部{field}包含非十六进制字符（'{text}'）：'{path}'。");
            }
        }

        if (!ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong value) || value > long.MaxValue)
        {
            throw new RpaArchiveException($"RPA 头部{field}无法解析（'{text}'）：'{path}'。");
        }

        return (long)value;
    }

    private static byte[] ReadLine(FileStream stream, int maxLength, string path)
    {
        byte[] buffer = new byte[maxLength];
        int count = 0;

        while (true)
        {
            int value = stream.ReadByte();
            if (value < 0)
            {
                throw new RpaArchiveException($"RPA 头部没有换行符（文件被截断？）：'{path}'。");
            }

            if (value == '\n')
            {
                break;
            }

            if (count >= maxLength)
            {
                throw new RpaArchiveException($"RPA 头部超过 {maxLength} 字节且没有换行符：'{path}'。");
            }

            buffer[count++] = (byte)value;
        }

        if (count > 0 && buffer[count - 1] == '\r')
        {
            count--;
        }

        byte[] line = new byte[count];
        Array.Copy(buffer, line, count);
        return line;
    }

    private static string Describe(object? value) => value switch
    {
        null => "None",
        string => "文本",
        byte[] => "字节串",
        long or int => "整数",
        PickleTuple => "元组",
        List<object?> => "列表",
        Dictionary<object, object?> => "字典",
        PickleInstance instance => $"pickle 实例 {instance.ClassName}",
        _ => value.GetType().Name,
    };
}

/// <summary>
/// 本文件内部使用的 zlib 解压封装：限制解压后大小，避免压缩炸弹拖垮进程。
/// </summary>
internal static class ZlibCodec
{
    private const int BufferSize = 81920;

    public static byte[] Decompress(byte[] data, int maxBytes, string description)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (maxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }

        try
        {
            using MemoryStream input = new(data, writable: false);
            using ZLibStream decompressor = new(input, CompressionMode.Decompress);
            using MemoryStream output = new(Math.Min(Math.Max(data.Length, 256), maxBytes));
            byte[] buffer = new byte[BufferSize];
            int total = 0;

            while (true)
            {
                int read = decompressor.Read(buffer, 0, buffer.Length);
                if (read == 0)
                {
                    break;
                }

                total += read;
                if (total > maxBytes)
                {
                    throw new InvalidDataException($"{description} 解压后超过 {maxBytes} 字节上限，已中止。");
                }

                output.Write(buffer, 0, read);
            }

            return output.ToArray();
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"{description} 不是有效的 zlib 数据（{ex.Message}）。", ex);
        }
    }
}

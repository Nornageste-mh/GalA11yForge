using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GalA11yForge.Verify;

/// <summary>
/// TyranoScript（NW.js）无台词朗读日志摘要。
/// 行格式固定为 <c>[A11ySpeech] t=&lt;毫秒时间戳&gt; len=&lt;int&gt; hash=&lt;hex8&gt; seq=&lt;n&gt;</c>；
/// 只解析字段、不保存也不依赖台词原文。
/// 与 RPG Maker 检查器刻意隔离（两者日志时间字段不同：Tyrano 是数字毫秒，RPG Maker 是 ISO8601）。
/// </summary>
public sealed class TyranoSpeechLogSummary
{
    /// <summary>日志路径（调用方传入形式）。只用于定位，不要写进验证报告。</summary>
    public string Path { get; init; } = string.Empty;

    public long FileSize { get; init; }

    /// <summary>日志超过读取上限时只读尾部，此时为 true。</summary>
    public bool Truncated { get; init; }

    /// <summary>非空行总数（含其它日志噪声）。</summary>
    public int TotalLines { get; init; }

    /// <summary>带 <c>[A11ySpeech]</c> 标记的行数（含格式坏行与 len=0 行）。</summary>
    public int A11ySpeechLines { get; init; }

    /// <summary>格式正确且 len&gt;0 的行数。</summary>
    public int ValidLines { get; init; }

    /// <summary>格式正确但 len=0 的行数（公告层收到空文本）。</summary>
    public int ZeroLengthLines { get; init; }

    /// <summary>有效行里不同的 hash 个数（大小写不敏感）。</summary>
    public int UniqueHashes { get; init; }

    /// <summary>相邻有效行 hash 相同的行数（疑似重复朗读）。</summary>
    public int ConsecutiveRepeats { get; init; }

    /// <summary>带 <c>[A11ySpeech]</c> 标记但不符合约定格式的行数。</summary>
    public int BadLines { get; init; }

    /// <summary>不带 <c>[A11ySpeech]</c> 标记的其它非空行数。</summary>
    public int OtherLines { get; init; }
}

/// <summary>
/// 只读的 TyranoScript 朗读日志检查器：只输出统计结果，不输出台词原文。
/// </summary>
public static class TyranoSpeechLogInspector
{
    /// <summary>Tyrano 插件默认写出的无台词日志（游戏根目录，设计契约 §7）。</summary>
    public const string LogFileName = "gala11y-speech.log";

    /// <summary>调试模式才写出的含原文日志（默认关闭，不能用于验收判定）。</summary>
    public const string DebugTextLogFileName = "gala11y-speech.text.log";

    public const int DefaultMaxBytes = 4 * 1024 * 1024;

    private const string Marker = "[A11ySpeech]";

    private static readonly Regex LineRx = new(
        @"^\[A11ySpeech\][ \t]+t=(?<t>\d+)[ \t]+len=(?<len>\d+)[ \t]+hash=(?<hash>[0-9a-fA-F]{8})[ \t]+seq=(?<seq>\d+)[ \t]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>游戏根目录下的默认日志路径。</summary>
    public static string GetDefaultLogPath(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory))
        {
            throw new ArgumentException("游戏目录不能为空。", nameof(gameDirectory));
        }

        return Path.Combine(gameDirectory, LogFileName);
    }

    /// <summary>
    /// 解析一份 Tyrano 朗读日志。文件读不出来时抛 IOException /
    /// UnauthorizedAccessException（由调用方决定是否记为“未验证”）。
    /// </summary>
    public static async Task<TyranoSpeechLogSummary> InspectAsync(
        string path,
        int maxBytes = DefaultMaxBytes,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("日志路径不能为空。", nameof(path));
        }

        maxBytes = Math.Clamp(maxBytes, 4 * 1024, 64 * 1024 * 1024);

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        var length = stream.Length;
        var truncated = length > maxBytes;
        if (truncated)
        {
            stream.Seek(length - maxBytes, SeekOrigin.Begin);
        }

        var buffer = new byte[truncated ? maxBytes : length];
        if (buffer.Length > 0)
        {
            await stream.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        var text = Encoding.UTF8.GetString(buffer);
        if (truncated)
        {
            // 丢掉从行中间开始的第一个片段。
            var firstNewline = text.IndexOf('\n');
            text = firstNewline >= 0 ? text[(firstNewline + 1)..] : string.Empty;
        }

        var lines = text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');

        var total = 0;
        var a11ySpeechLines = 0;
        var valid = 0;
        var zeroLength = 0;
        var bad = 0;
        var other = 0;
        var consecutiveRepeats = 0;
        var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? previousValidHash = null;

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            total++;

            if (!line.Contains(Marker, StringComparison.Ordinal))
            {
                other++;
                continue;
            }

            a11ySpeechLines++;

            var match = LineRx.Match(line);
            if (!match.Success)
            {
                bad++;
                continue;
            }

            if (!long.TryParse(
                    match.Groups["t"].Value,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var t)
                || t < 0)
            {
                bad++;
                continue;
            }

            if (!int.TryParse(
                    match.Groups["len"].Value,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var len)
                || len < 0)
            {
                bad++;
                continue;
            }

            if (!int.TryParse(
                    match.Groups["seq"].Value,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var seq)
                || seq < 0)
            {
                bad++;
                continue;
            }

            if (len == 0)
            {
                zeroLength++;
                continue;
            }

            valid++;
            var hash = match.Groups["hash"].Value;
            if (previousValidHash is not null
                && string.Equals(previousValidHash, hash, StringComparison.OrdinalIgnoreCase))
            {
                consecutiveRepeats++;
            }

            previousValidHash = hash;
            hashes.Add(hash);
        }

        return new TyranoSpeechLogSummary
        {
            Path = path,
            FileSize = length,
            Truncated = truncated,
            TotalLines = total,
            A11ySpeechLines = a11ySpeechLines,
            ValidLines = valid,
            ZeroLengthLines = zeroLength,
            UniqueHashes = hashes.Count,
            ConsecutiveRepeats = consecutiveRepeats,
            BadLines = bad,
            OtherLines = other,
        };
    }
}

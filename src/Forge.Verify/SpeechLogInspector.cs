using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GalA11yForge.Verify;

/// <summary>
/// 语音日志摘要。只统计数量与重复情况，不保存朗读文本——
/// 报告会被复制/发出去，台词不能写进报告。
/// </summary>
public sealed class SpeechLogSummary
{
    public string Path { get; init; } = string.Empty;

    public long FileSize { get; init; }

    /// <summary>日志超过上限时只读尾部（对话在尾部），此时为 true。</summary>
    public bool Truncated { get; init; }

    public int ScannedLines { get; init; }

    /// <summary>命中“朗读行”标记的总行数（含占位噪声）。</summary>
    public int SpeechLines { get; init; }

    /// <summary>去掉占位噪声后的有效朗读行数。</summary>
    public int ValidLines { get; init; }

    /// <summary>有效朗读文本按原文去重后的条数。</summary>
    public int UniqueLines { get; init; }

    /// <summary>被过滤掉的占位文本行数（Empty/None 等）。</summary>
    public int PlaceholderLines { get; init; }

    /// <summary>[朗读] 回声行：同一句已经由 [Speech]/[a11y-speech] 计过，不再重复计入有效行。</summary>
    public int EchoLines { get; init; }

    /// <summary>同一句最多连续/累计出现次数。</summary>
    public int MaxRepeat { get; init; }

    /// <summary>钩子命中行数（[Hook:...] 命中）。</summary>
    public int HookHitLines { get; init; }

    /// <summary>钩子成功挂载行数（[Hook] 已挂载），0.2.84。</summary>
    public int HookMountedLines { get; init; }

    /// <summary>钩子解析失败行数（Ambiguous match / 解析目标时出错），0.2.84。</summary>
    public int HookResolveErrorLines { get; init; }

    /// <summary>成功挂载的钩子目标（Type::Method），去重保序；0.2.86 用于列出没挂上的钩子。</summary>
    public IReadOnlyList<string> MountedHookTargets { get; init; } = Array.Empty<string>();

    /// <summary>兜底轮询读到行数（[Speech:watch] 兜底读到）。</summary>
    public int WatchLines { get; init; }

    /// <summary>Ren'Py 覆盖层播报行数（[A11y对话]/[A11y屏幕]/[A11y菜单]）。</summary>
    public int RenpyLines { get; init; }

    /// <summary>日志里的错误行数（[A11y错误] 或 Exception），0.2.78。</summary>
    public int ErrorLines { get; init; }

    /// <summary>
    /// 0.2.91 / B4：<c>[a11y] </c> 前缀的运行期日志行数（初始化、first-hit、朗读成功、stats）。
    /// 不含 <c>[a11y-speech]</c>（Tolk 不可用时的兜底朗读正文）。
    /// </summary>
    public int A11yRuntimeLines { get; init; }

    /// <summary>B4：<c>[a11y] first-hit &lt;通道&gt;</c> 行数——每个钩子/通道首次触发写一次。</summary>
    public int FirstHitLines { get; init; }

    /// <summary>B4：出现过 first-hit 的通道（去重保序）。</summary>
    public IReadOnlyList<string> FirstHitChannels { get; init; } = Array.Empty<string>();

    /// <summary>B4：<c>[a11y] stats ...</c> 行数（游戏退出/插件卸载时写；取最后一条做断言）。</summary>
    public int StatsLines { get; init; }

    /// <summary>B4：最后一条 stats 行的计数；日志里没有 stats 行时为 null。</summary>
    public A11yRuntimeStats? LastStats { get; init; }

    /// <summary>B4：Tolk 真正朗读成功行数（<c>[a11y] &lt;通道&gt; len=... sha=...</c>）。</summary>
    public int A11ySpeechSuccessLines { get; init; }
}

/// <summary>
/// 0.2.91 / B4：一条 <c>[a11y] stats ...</c> 行的解析结果。
/// 钩子被调用就计数，与 Tolk 是否朗读成功无关；缺的键按 0 处理。
/// </summary>
public sealed class A11yRuntimeStats
{
    public IReadOnlyDictionary<string, long> Values { get; init; } =
        new Dictionary<string, long>(StringComparer.Ordinal);

    public long Dialogue => Get("dialogue");

    public long Speaker => Get("speaker");

    public long Choice => Get("choice");

    public long Total => Values.TryGetValue("total", out var total) ? total : Dialogue + Speaker + Choice;

    public long Empty => Get("empty");

    public long Spoken => Get("spoken");

    public long Get(string key) => Values.TryGetValue(key, out var value) ? value : 0;
}

/// <summary>
/// 只读语音日志检查器。支持三类补丁日志：
/// - Unity Mono / IL2CPP：BepInEx 日志里的 <c>[Speech] …</c>、<c>[a11y-speech] …</c>；
/// - 旧版 Unity 框架：<c>[朗读] …</c>；
/// - Ren'Py 覆盖层：<c>… backend=SAPI …</c>。
/// 只输出统计，不输出文本。
/// </summary>
public static class SpeechLogInspector
{
    private const int DefaultMaxBytes = 4 * 1024 * 1024;

    private static readonly Regex SpeechLineRx = new(
        @"\[(?:a11y-speech|Speech|朗读)\][ ]+(?<text>.+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RenpyBackendRx = new(
        @"backend=SAPI[ ]+(?<text>.+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RenpyChannelRx = new(
        @"\[A11y(?:对话|屏幕|菜单)\][ ]+(?:(?:[+-]?\d+(?:\.\d+)?s)[ ]+)?(?:backend=\S+[ ]+)?(?<text>.+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex HookHitRx = new(
        @"\[Hook(?::[^\]]*)?\][ ]+命中",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // 0.2.84：插件启动时的挂载日志 `[Hook] 已挂载 Hook_hook_001 → …`。
    private static readonly Regex HookMountedRx = new(
        @"\[Hook\][ ]+已挂载",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // 0.2.86：挂载行里的目标，例如 `[Hook] 已挂载 Hook_hook_001 → UIText::AnimateText`。
    private static readonly Regex HookMountedTargetRx = new(
        @"\[Hook\][ ]+已挂载.*?→[ ]*(?<target>\S+::\S+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // 0.2.84：解析失败日志，例如 `[Hook] Hook_hook_002 解析目标时出错：Ambiguous match found.`。
    private static readonly Regex HookResolveErrorRx = new(
        @"(?:AmbiguousMatchException|Ambiguous match|解析目标时出错|无法解析目标)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ErrorRx = new(
        @"\[A11y错误\]|Exception[: ]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex WatchReadRx = new(
        @"\[Speech:watch\][ ]+兜底读到",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PlaceholderRx = new(
        @"^(?:\[\d+\][ ]*)?(?:empty|none|null|n/a|未设置|无内容)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // ---- 0.2.91 / B4：[a11y] 运行期日志（不含 [a11y-speech] 兜底朗读正文） ----

    private static readonly Regex A11yRuntimeLineRx = new(
        @"\[a11y\][ ]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // 每通道首触，例如 `[a11y] first-hit UIText::AnimateText`。
    private static readonly Regex A11yFirstHitRx = new(
        @"\[a11y\][ ]+first-hit[ ]+(?<channel>\S.*?)[ ]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // 退出/卸载计数行，例如 `[a11y] stats dialogue=12 speaker=3 choice=2 total=17 empty=0 spoken=12`。
    private static readonly Regex A11yStatsRx = new(
        @"\[a11y\][ ]+stats[ ]+(?<pairs>.+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex A11yStatPairRx = new(
        @"(?<key>[A-Za-z][A-Za-z0-9_]*)=(?<value>-?[0-9]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Tolk 真正朗读成功行，例如 `[a11y] UIText::AnimateText len=42 sha=deadbeef`。
    private static readonly Regex A11ySpeechSuccessRx = new(
        @"\[a11y\][ ]+(?<channel>\S+)[ ]+len=(?<len>[0-9]+)[ ]+sha=(?<sha>[0-9a-fA-F]{8,16})$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static async Task<SpeechLogSummary> InspectAsync(
        string path,
        int maxBytes = DefaultMaxBytes,
        CancellationToken cancellationToken = default)
    {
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

        var scanned = 0;
        var speech = 0;
        var valid = 0;
        var placeholders = 0;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var hookHits = 0;
        var hookMounted = 0;
        var mountedTargets = new List<string>();
        var hookResolveErrors = 0;
        var watchReads = 0;
        var echoes = 0;
        var renpyLines = 0;
        var errorLines = 0;
        var a11yRuntimeLines = 0;
        var firstHitLines = 0;
        var firstHitChannels = new List<string>();
        var statsLines = 0;
        A11yRuntimeStats? lastStats = null;
        var a11ySpeechSuccessLines = 0;
        var spoken = new HashSet<string>(StringComparer.Ordinal);

        foreach (var raw in lines)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            scanned++;

            if (A11yRuntimeLineRx.IsMatch(raw))
            {
                a11yRuntimeLines++;
                var firstHit = A11yFirstHitRx.Match(raw);
                if (firstHit.Success)
                {
                    firstHitLines++;
                    var hitChannel = firstHit.Groups["channel"].Value.Trim();
                    if (hitChannel.Length > 0
                        && !firstHitChannels.Contains(hitChannel, StringComparer.OrdinalIgnoreCase))
                    {
                        firstHitChannels.Add(hitChannel);
                    }
                }
                else
                {
                    var statsMatch = A11yStatsRx.Match(raw);
                    if (statsMatch.Success)
                    {
                        statsLines++;
                        var values = new Dictionary<string, long>(StringComparer.Ordinal);
                        foreach (Match pair in A11yStatPairRx.Matches(statsMatch.Groups["pairs"].Value))
                        {
                            if (long.TryParse(
                                    pair.Groups["value"].Value,
                                    NumberStyles.Integer,
                                    CultureInfo.InvariantCulture,
                                    out var number))
                            {
                                values[pair.Groups["key"].Value] = number;
                            }
                        }

                        lastStats = new A11yRuntimeStats { Values = values };
                    }
                    else if (A11ySpeechSuccessRx.IsMatch(raw))
                    {
                        a11ySpeechSuccessLines++;
                    }
                }
            }

            if (HookHitRx.IsMatch(raw))
            {
                hookHits++;
            }

            if (HookMountedRx.IsMatch(raw))
            {
                hookMounted++;

                // 0.2.86：把挂载目标的 Type::Method 也记下来，s-06 才能说出“少的是哪一个”。
                var hookTarget = HookMountedTargetRx.Match(raw);
                if (hookTarget.Success)
                {
                    var target = hookTarget.Groups["target"].Value.Trim();
                    if (target.Length > 0 && !mountedTargets.Contains(target, StringComparer.OrdinalIgnoreCase))
                    {
                        mountedTargets.Add(target);
                    }
                }
            }

            if (HookResolveErrorRx.IsMatch(raw))
            {
                hookResolveErrors++;
            }

            if (WatchReadRx.IsMatch(raw))
            {
                watchReads++;
            }

            if (ErrorRx.IsMatch(raw))
            {
                errorLines++;
            }

            var match = SpeechLineRx.Match(raw);
            var isRenpy = false;
            if (!match.Success)
            {
                // Ren'Py 的第二形态：带 backend= 的播报行，同样属于覆盖层通道（0.2.73 修正统计）。
                match = RenpyBackendRx.Match(raw);
                isRenpy = match.Success;
            }

            if (!match.Success)
            {
                match = RenpyChannelRx.Match(raw);
                isRenpy = match.Success;
            }

            if (!match.Success)
            {
                continue;
            }

            speech++;
            var value = match.Groups["text"].Value.Trim();
            if (value.Length == 0)
            {
                continue;
            }

            if (PlaceholderRx.IsMatch(value))
            {
                placeholders++;
                continue;
            }

            var isEcho = raw.Contains("[朗读]", StringComparison.Ordinal)
                || (isRenpy && raw.Contains("backend=", StringComparison.Ordinal));
            if (isEcho && spoken.Contains(value))
            {
                echoes++;
                continue;
            }

            valid++;
            if (isRenpy)
            {
                renpyLines++;
            }

            spoken.Add(value);
            counts.TryGetValue(value, out var times);
            counts[value] = times + 1;
        }

        return new SpeechLogSummary
        {
            Path = path,
            FileSize = length,
            Truncated = truncated,
            ScannedLines = scanned,
            SpeechLines = speech,
            ValidLines = valid,
            UniqueLines = counts.Count,
            PlaceholderLines = placeholders,
            EchoLines = echoes,
            MaxRepeat = counts.Count == 0 ? 0 : counts.Values.Max(),
            HookHitLines = hookHits,
            HookMountedLines = hookMounted,
            MountedHookTargets = mountedTargets,
            HookResolveErrorLines = hookResolveErrors,
            WatchLines = watchReads,
            RenpyLines = renpyLines,
            ErrorLines = errorLines,
            A11yRuntimeLines = a11yRuntimeLines,
            FirstHitLines = firstHitLines,
            FirstHitChannels = firstHitChannels,
            StatsLines = statsLines,
            LastStats = lastStats,
            A11ySpeechSuccessLines = a11ySpeechSuccessLines,
        };
    }
}

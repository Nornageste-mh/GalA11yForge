using GalA11yForge.Verify.Models;

namespace GalA11yForge.Verify;

/// <summary>RPG Maker 朗读日志的判定结论。</summary>
public enum RpgMakerSpeechVerdict
{
    /// <summary>日志可用，且确实有有效朗读记录。</summary>
    Pass = 0,

    /// <summary>日志可用，但公告层没有产生任何有效朗读（例如 len 全是 0）。</summary>
    Fail = 1,

    /// <summary>没有日志/日志为空/没有 [A11ySpeech] 行/格式坏：朗读未验证，不判通过。</summary>
    Unverified = 2,
}

/// <summary>
/// RPG Maker MV/MZ 朗读日志的检查结论，可直接并入 verify 的 Report/Unverified 段落
/// （见 <see cref="RpgMakerSpeechChecks.Apply"/>）。
/// </summary>
public sealed class RpgMakerSpeechLogResult
{
    public RpgMakerSpeechVerdict Verdict { get; init; }

    /// <summary>对应 verify.json 检查项的状态：pass/fail/skip（skip=没测，不是通过）。</summary>
    public VerifyCheckStatus Status => Verdict switch
    {
        RpgMakerSpeechVerdict.Pass => VerifyCheckStatus.Pass,
        RpgMakerSpeechVerdict.Fail => VerifyCheckStatus.Fail,
        _ => VerifyCheckStatus.Skip,
    };

    public string Priority { get; init; } = VerifyPriority.P1;

    public string Detail { get; init; } = string.Empty;

    public List<string> Evidence { get; init; } = new();

    /// <summary>需要并入 verify 报告 Unverified 段的说明（仅“未验证”时非空）。</summary>
    public List<string> Unverified { get; init; } = new();

    public Dictionary<string, double> Metrics { get; init; } = new(StringComparer.Ordinal);

    public RpgMakerSpeechLogSummary? Summary { get; init; }
}

/// <summary>
/// RPG Maker MV/MZ 朗读日志检查器（verify 检查项 id = <c>rm-speech</c>）。
/// <para>
/// 日志由游戏内插件写出，默认只有 <c>[A11ySpeech] t=… len=… hash=… seq=…</c> 字段、没有台词原文，
/// 所以判定逻辑天然不依赖文本；这里只做字段统计与结论归类。
/// </para>
/// <para>
/// 0 行 / 空文件 / 没有 [A11ySpeech] 行 / 格式坏 → 一律 Unverified（skip），不算通过；
/// 只有“有格式正确的行且全部 len=0”才判 Fail（公告层确实没读到文本）。
/// </para>
/// </summary>
public static class RpgMakerSpeechChecks
{
    public const string CheckId = "rm-speech";

    public const string CheckName = "RPG Maker 朗读日志";

    /// <summary>日志格式提示（不含台词）。</summary>
    public const string LogFormatHint =
        "[A11ySpeech] t=<ISO8601> len=<int> hash=<8 位 hex> seq=<n>";

    /// <summary>
    /// 从 <see cref="VerifyOptions.SpeechLogPath"/> 取日志路径并解析，再把结论并入
    /// <paramref name="report"/> 的 Checks/Metrics/Unverified。
    /// </summary>
    public static Task<RpgMakerSpeechLogResult> RunAsync(
        VerifyReport report,
        VerifyOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(options);
        return RunAsync(report, options.SpeechLogPath, cancellationToken);
    }

    /// <summary>
    /// 解析指定日志并把结论并入 <paramref name="report"/>；返回的结论可用于 JSON/日志输出。
    /// </summary>
    public static async Task<RpgMakerSpeechLogResult> RunAsync(
        VerifyReport report,
        string? speechLogPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);

        var result = await EvaluateAsync(speechLogPath, cancellationToken).ConfigureAwait(false);
        Apply(report, result);
        return result;
    }

    /// <summary>解析日志并给出结论；不修改报告。文件不存在/读不出来时返回 Unverified，不抛异常。</summary>
    public static async Task<RpgMakerSpeechLogResult> EvaluateAsync(
        string? speechLogPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(speechLogPath))
        {
            return Unverified(
                "未提供语音日志（--speech-log）：RPG Maker 朗读未验证，不判通过。",
                $"传 --speech-log \"<游戏目录>\\{RpgMakerSpeechLogInspector.LogFileName}\" 后重跑 verify。",
                new RpgMakerSpeechLogSummary());
        }

        var logName = GetLogName(speechLogPath);

        try
        {
            var summary = await RpgMakerSpeechLogInspector
                .InspectAsync(speechLogPath, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return Evaluate(summary, logName);
        }
        catch (FileNotFoundException)
        {
            return Unverified(
                $"语音日志不存在：{logName}；朗读未验证，不判通过。",
                "先启动游戏朗读几句，确认游戏目录下的 GalA11ySpeech.log 已生成后再重跑 verify。",
                new RpgMakerSpeechLogSummary());
        }
        catch (DirectoryNotFoundException)
        {
            return Unverified(
                $"语音日志所在目录不存在：{logName}；朗读未验证，不判通过。",
                "检查 --speech-log 路径是否指向游戏目录。",
                new RpgMakerSpeechLogSummary());
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unverified(
                $"语音日志读不出来（{ex.GetType().Name}）：朗读未验证，不判通过。",
                "确认日志没有被其它进程独占，且当前用户有读取权限。",
                new RpgMakerSpeechLogSummary());
        }
        catch (IOException ex)
        {
            return Unverified(
                $"语音日志读不出来（{ex.GetType().Name}）：朗读未验证，不判通过。",
                "确认日志没有被其它进程独占，且路径可读。",
                new RpgMakerSpeechLogSummary());
        }
        catch (ArgumentException ex)
        {
            return Unverified(
                $"语音日志路径无效（{ex.GetType().Name}）：朗读未验证，不判通过。",
                "检查 --speech-log 参数是否包含合法路径。",
                new RpgMakerSpeechLogSummary());
        }
        catch (NotSupportedException ex)
        {
            return Unverified(
                $"语音日志路径无效（{ex.GetType().Name}）：朗读未验证，不判通过。",
                "检查 --speech-log 参数是否包含合法路径。",
                new RpgMakerSpeechLogSummary());
        }
    }

    /// <summary>按日志摘要给出结论；纯函数，便于单测与复用。</summary>
    public static RpgMakerSpeechLogResult Evaluate(
        RpgMakerSpeechLogSummary summary,
        string? logName = null)
    {
        ArgumentNullException.ThrowIfNull(summary);

        var name = string.IsNullOrWhiteSpace(logName)
            ? RpgMakerSpeechLogInspector.LogFileName
            : logName!;
        var metrics = MetricsFor(summary);

        if (summary.TotalLines == 0)
        {
            return Unverified(
                "语音日志为空（0 行）：RPG Maker 朗读未验证，不判通过。",
                "空日志不能证明公告层在朗读；启动游戏朗读几句后重跑 verify。",
                summary,
                metrics);
        }

        if (summary.A11ySpeechLines == 0)
        {
            return Unverified(
                $"日志里没有 [A11ySpeech] 行（共 {summary.TotalLines} 行其它内容）：朗读未验证，不判通过。",
                $"RPG Maker 插件默认只写 {LogFormatHint}；没有这类行多半是插件没加载，或日志写到了别的文件（{name}）。",
                summary,
                metrics);
        }

        if (summary.ValidLines == 0)
        {
            if (summary.ZeroLengthLines > 0 && summary.BadLines == 0)
            {
                return new RpgMakerSpeechLogResult
                {
                    Verdict = RpgMakerSpeechVerdict.Fail,
                    Detail = $"有 {summary.ZeroLengthLines} 行 [A11ySpeech]，但 len 全是 0：公告层没有读到任何文本。",
                    Evidence =
                    {
                        $"len=0 行：{summary.ZeroLengthLines}",
                        "检查 Window_Message.startMessage 等钩子是否拿到对话文本，以及插件是否只对外发了空公告。",
                    },
                    Metrics = metrics,
                    Summary = summary,
                };
            }

            return Unverified(
                $"有 {summary.A11ySpeechLines} 行 [A11ySpeech]，但有效行 0（其中格式不符 {summary.BadLines} 行）：朗读未验证，不判通过。",
                $"日志格式应为 {LogFormatHint}；请确认插件版本与日志文件对应。",
                summary,
                metrics);
        }

        var evidence = new List<string>
        {
            $"日志格式：{LogFormatHint}；只解析字段，不读取台词原文。",
        };
        if (summary.Truncated)
        {
            evidence.Add($"日志较大（{summary.FileSize} 字节），只读取尾部，统计仅覆盖最后一段。");
        }

        if (summary.BadLines > 0)
        {
            evidence.Add($"另有 {summary.BadLines} 行 [A11ySpeech] 不符合约定格式（插件版本可能不一致）。");
        }

        if (summary.ZeroLengthLines > 0)
        {
            evidence.Add($"len=0 行：{summary.ZeroLengthLines}（公告层收到空文本，未计入有效朗读）。");
        }

        if (summary.ConsecutiveRepeats > 0)
        {
            evidence.Add($"连续重复：{summary.ConsecutiveRepeats} 行（相邻有效行 hash 相同），可能是重复朗读，需人耳确认。");
        }

        return new RpgMakerSpeechLogResult
        {
            Verdict = RpgMakerSpeechVerdict.Pass,
            Detail =
                $"解析 {summary.ValidLines} 行有效朗读记录：唯一 hash {summary.UniqueHashes}，连续重复 {summary.ConsecutiveRepeats} 行，len=0 行 {summary.ZeroLengthLines}。",
            Evidence = evidence,
            Metrics = metrics,
            Summary = summary,
        };
    }

    /// <summary>
    /// 把结论并入 verify 报告：新增一条 <c>rm-speech</c> 检查、写入 metrics，
    /// 并把“未验证”说明追加到 <see cref="VerifyReport.Unverified"/>。
    /// </summary>
    public static void Apply(VerifyReport report, RpgMakerSpeechLogResult result)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(result);

        var check = new VerifyCheck
        {
            Id = CheckId,
            Name = CheckName,
            Priority = result.Priority,
            Status = result.Status,
            Detail = result.Detail,
        };

        foreach (var item in result.Evidence)
        {
            if (!string.IsNullOrWhiteSpace(item) && !check.Evidence.Contains(item))
            {
                check.Evidence.Add(item);
            }
        }

        foreach (var pair in result.Metrics)
        {
            check.Metrics[pair.Key] = pair.Value;
            report.Metrics[pair.Key] = pair.Value;
        }

        report.Checks.Add(check);

        foreach (var text in result.Unverified)
        {
            if (!string.IsNullOrWhiteSpace(text) && !report.Unverified.Contains(text))
            {
                report.Unverified.Add(text);
            }
        }
    }

    private static RpgMakerSpeechLogResult Unverified(
        string detail,
        string guidance,
        RpgMakerSpeechLogSummary summary,
        Dictionary<string, double>? metrics = null)
    {
        var evidence = new List<string> { guidance };
        return new RpgMakerSpeechLogResult
        {
            Verdict = RpgMakerSpeechVerdict.Unverified,
            Detail = detail,
            Evidence = evidence,
            Unverified = { detail },
            Metrics = metrics ?? MetricsFor(summary),
            Summary = summary,
        };
    }

    private static Dictionary<string, double> MetricsFor(RpgMakerSpeechLogSummary summary) => new(StringComparer.Ordinal)
    {
        ["rmSpeechTotalLines"] = summary.TotalLines,
        ["rmSpeechA11yLines"] = summary.A11ySpeechLines,
        ["rmSpeechValidLines"] = summary.ValidLines,
        ["rmSpeechZeroLengthLines"] = summary.ZeroLengthLines,
        ["rmSpeechUniqueHashes"] = summary.UniqueHashes,
        ["rmSpeechConsecutiveRepeats"] = summary.ConsecutiveRepeats,
        ["rmSpeechBadLines"] = summary.BadLines,
        ["rmSpeechOtherLines"] = summary.OtherLines,
    };

    private static string GetLogName(string path)
    {
        try
        {
            var name = Path.GetFileName(path);
            return string.IsNullOrWhiteSpace(name)
                ? RpgMakerSpeechLogInspector.LogFileName
                : name;
        }
        catch (ArgumentException)
        {
            return RpgMakerSpeechLogInspector.LogFileName;
        }
    }
}

using System.Text.Json;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Workspaces;
using GalA11yForge.Verify.Models;

namespace GalA11yForge.Verify.Internal;

/// <summary>
/// 安装后的“到底有没有发声”检查：读运行日志里补丁写下的朗读行，只做统计。
/// 找不到日志时不是失败，而是写入未验证项——日志缺失不等于没出声。
/// </summary>
internal static class SpeechLogChecks
{
    public static async Task RunAsync(
        VerificationRun run,
        PreparedContext context,
        VerifyOptions options,
        CancellationToken cancellationToken)
    {
        var explicitPath = !string.IsNullOrWhiteSpace(options.SpeechLogPath);
        var logPath = ResolveLogPath(context, options);

        if (logPath is null)
        {
            if (explicitPath)
            {
                run.Fail(
                    "s-01",
                    "语音日志存在",
                    VerifyPriority.P1,
                    $"指定的语音日志不存在：{options.SpeechLogPath}",
                    null,
                    new Dictionary<string, double> { ["speechLogMissing"] = 1 });
            }
            else
            {
                run.Unverified(
                    "未找到运行日志（BepInEx/LogOutput.log 或 a11y_speech.log）：补丁是否真的发声未验证；"
                    + "启动游戏并推进几句对白后再运行 verify，或显式传 --speech-log <日志路径>。");
            }

            return;
        }

        string relative;
        try
        {
            relative = Path.GetRelativePath(context.GameDirectory, logPath);
        }
        catch (ArgumentException)
        {
            relative = logPath;
        }

        SpeechLogSummary summary;
        try
        {
            summary = await SpeechLogInspector
                .InspectAsync(logPath, options.SpeechLogMaxBytes, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            run.Fail(
                "s-01",
                "语音日志可读",
                VerifyPriority.P1,
                $"读取语音日志失败：{ex.Message}",
                new[] { relative });
            return;
        }

        run.Metric("speechLogBytes", summary.FileSize);
        run.Metric("speechLines", summary.SpeechLines);
        run.Metric("speechValidLines", summary.ValidLines);
        run.Metric("speechUniqueLines", summary.UniqueLines);
        run.Metric("speechPlaceholderLines", summary.PlaceholderLines);
    run.Metric("speechEchoLines", summary.EchoLines);
        run.Metric("speechErrorLines", summary.ErrorLines);
        run.Metric("speechRenpyLines", summary.RenpyLines);
        run.Metric("speechHookHitLines", summary.HookHitLines);
        run.Metric("speechHookMountedLines", summary.HookMountedLines);
        run.Metric("speechHookResolveErrorLines", summary.HookResolveErrorLines);
        run.Metric("speechWatchLines", summary.WatchLines);

        // 0.2.85：把「计划里有几个钩子」和「日志里挂载了几个」对齐。plan.json 读不到时返回 null，
        // 只按日志侧判断，不做对照（旧工作区/手工验证不受影响）。
        // 0.2.86：不再只数个数，还把计划里的 Target 与日志里的 Type::Method 对照，报出没挂上的具体钩子。
        var plannedHookTargets = TryReadPlannedHookTargets(context);
        var plannedHooks = plannedHookTargets?.Count;
        if (plannedHooks is int plannedHooksMetric)
        {
            run.Metric("speechPlannedHooks", plannedHooksMetric);
        }

        run.Pass(
            "s-01",
            "语音日志可读",
            VerifyPriority.P2,
            $"{relative}（{summary.FileSize:N0} B，{summary.ScannedLines} 行，{(summary.Truncated ? "只读了尾部" : "完整读取")}）",
            new[] { relative });

        // ---- 0.2.91 / B4：运行期钩子计数（stats）与每通道首触（first-hit） ----
        // 以前只有 Tolk 真朗读成功才有 [a11y] 行；钩子触发但收到空值/朗读失败时日志无痕。
        // 新运行时：钩子被调用就计数（与 Tolk 无关），退出/卸载时写 [a11y] stats。
        run.Metric("speechA11yRuntimeLines", summary.A11yRuntimeLines);
        run.Metric("speechA11yFirstHitLines", summary.FirstHitLines);
        run.Metric("speechA11yStatsLines", summary.StatsLines);
        run.Metric("speechA11ySpokenLines", summary.A11ySpeechSuccessLines);

        if (summary.LastStats is { } stats)
        {
            run.Metric("speechA11yDialogueCalls", stats.Dialogue);
            run.Metric("speechA11ySpeakerCalls", stats.Speaker);
            run.Metric("speechA11yChoiceCalls", stats.Choice);
            run.Metric("speechA11yTotalCalls", stats.Total);
            run.Metric("speechA11yEmptyCalls", stats.Empty);
            run.Metric("speechA11ySpokenCalls", stats.Spoken);

            var statsLine = "dialogue=" + stats.Dialogue
                + " speaker=" + stats.Speaker
                + " choice=" + stats.Choice
                + " total=" + stats.Total
                + " empty=" + stats.Empty
                + " spoken=" + stats.Spoken;

            // 安装模式、检测到 stats 时：dialogue>0 才 pass——这是无人值守判断钩子是否工作的硬证据。
            if (stats.Dialogue > 0)
            {
                run.Pass(
                    "s-07",
                    "运行期钩子有调用（stats）",
                    VerifyPriority.P1,
                    $"游戏退出时统计：{statsLine}（钩子被调用即计数，不依赖 Tolk 是否朗读成功）。",
                    new[] { relative });
            }
            else
            {
                run.Fail(
                    "s-07",
                    "运行期钩子有调用（stats）",
                    VerifyPriority.P1,
                    $"游戏退出时统计：{statsLine}——dialogue 为 0，台词钩子没有收到任何调用："
                    + "可能钩子没挂上，或本次只是停在标题画面没进对白；请推进几句对白后再运行一次。",
                    new[] { relative });
            }

            // speaker/choice 可能因为游戏本身没有对应通道而缺失：只 warning（Skip + Unverified），不判失败。
            if (stats.Speaker > 0 && stats.Choice > 0)
            {
                run.Pass(
                    "s-08",
                    "说话人/选项通道有调用",
                    VerifyPriority.P2,
                    $"stats：speaker={stats.Speaker}、choice={stats.Choice}，辅助通道至少被调用过。",
                    new[] { relative });
            }
            else
            {
                var missingChannels = DescribeMissingChannels(stats);
                run.Skip(
                    "s-08",
                    "说话人/选项通道有调用",
                    VerifyPriority.P2,
                    $"stats 里 {missingChannels} 为 0：这两个通道可能没有钩子或该游戏不触发，不影响台词朗读。",
                    new[] { relative });
                run.Unverified($"运行期辅助通道未触发（{missingChannels} 调用为 0），说话人/选项朗读无法确认。");
            }

            // first-hit：每个通道首触一次，用来确认“是哪个钩子接上了”。
            if (summary.FirstHitChannels.Count > 0)
            {
                run.Pass(
                    "s-09",
                    "每通道首触有日志（first-hit）",
                    VerifyPriority.P2,
                    $"first-hit 通道 {summary.FirstHitChannels.Count} 个：{DescribeFirstHitChannels(summary.FirstHitChannels)}。",
                    new[] { relative });
            }
            else
            {
                run.Skip(
                    "s-09",
                    "每通道首触有日志（first-hit）",
                    VerifyPriority.P2,
                    "有 stats 行但没有任何 [a11y] first-hit 行：日志可能被截断，或运行时不是本次版本。",
                    new[] { relative });
                run.Unverified("日志里没有 first-hit 行：无法确认每个钩子的首触情况（stats 说明钩子被调用过，但分不清是哪个通道）。");
            }
        }
        else if (summary.A11yRuntimeLines > 0 || summary.FirstHitLines > 0 || summary.A11ySpeechSuccessLines > 0)
        {
            // 旧行为保持：没有 stats 行不判失败（可能是旧版运行时/没正常退出），但要明确写进未验证项。
            run.Unverified(
                $"日志 {relative} 里有 {summary.A11yRuntimeLines} 行 [a11y] 运行期日志，但没有 [a11y] stats 行："
                + "补丁可能还是旧版运行时，或游戏没有正常退出（stats 只在退出/卸载时写）；"
                + "钩子是否真的被调用无法据此判断，本次不计失败。");
        }

        if (summary.ValidLines == 0)
        {
            if (summary.A11ySpeechSuccessLines > 0)
            {
                run.Unverified(
                    $"日志 {relative} 里有 {summary.A11ySpeechSuccessLines} 行 [a11y] 朗读成功记录（len=/sha=，Tolk 确实朗读过），"
                    + "但运行时只记长度/哈希、不写台词正文，无法解析出朗读文本；朗读内容未验证。");
                return;
            }

            // “日志里没读到台词”不等于“补丁坏了”：可能只是停在标题画面。
            // 只写未验证项，不新增失败/跳过检查，避免把正常安装判成异常。
            run.Unverified(
                summary.SpeechLines == 0
                    ? $"日志 {relative} 里没有找到朗读行：可能还没进到对白，或补丁没接上；请推进几句后再运行 verify。"
                    : $"日志 {relative} 里有 {summary.SpeechLines} 行朗读输出，但有效文本 0 行（占位/空白 {summary.PlaceholderLines} 行）：可能还停在标题画面。");
            return;
        }

        run.Pass(
            "s-02",
            "日志里有有效朗读输出",
            VerifyPriority.P1,
            $"有效朗读 {summary.ValidLines} 行，去重后 {summary.UniqueLines} 行，占位噪声 {summary.PlaceholderLines} 行。",
            new[] { relative });

        // 0.2.59：区分“钩子命中正文”和“全靠兜底轮询”。全体兜底时只写未验证，绝不判通过——
        // 兜底只能证明“读到了某个文本组件”，不能证明“读到的是剧情正文”。
        if (summary.HookHitLines > 0 || summary.WatchLines > 0)
        {
            if (summary.HookHitLines == 0)
            {
                run.Skip(
                    "s-04",
                    "朗读来自正文钩子",
                    VerifyPriority.P2,
                    $"有效朗读 {summary.ValidLines} 行，但钩子命中 0 行、兜底轮询读到 {summary.WatchLines} 行：可能全部来自兜底轮询。",
                    new[] { relative });
                run.Unverified(
                    "朗读通道：全部来自兜底轮询（钩子 0 命中）——可能只读到 UI/菜单文字，剧情正文未验证。");
            }
            else
            {
                run.Pass(
                    "s-04",
                    "朗读来自正文钩子",
                    VerifyPriority.P2,
                    $"钩子命中 {summary.HookHitLines} 行，兜底轮询读到 {summary.WatchLines} 行。",
                    new[] { relative });
            }
        }

        if (summary.ErrorLines > 0)
        {
            run.Fail(
                "s-05",
                "日志里没有错误行",
                VerifyPriority.P1,
                $"日志里有 {summary.ErrorLines} 条错误行（[A11y错误] 或 Exception）：补丁可能部分失败，朗读不一定可靠。",
                new[] { relative });
        }
        else
        {
            run.Pass(
                "s-05",
                "日志里没有错误行",
                VerifyPriority.P1,
                "没有发现 [A11y错误] 或 Exception 行。",
                new[] { relative });
        }

        // 0.2.84：钩子解析失败（Ambiguous match 等）会让整条钩子被跳过，日志里只剩别的钩子。
        // 这类问题以前只能靠人翻日志发现，现在单独判一条 P1。
        // 0.2.85：再把「计划里有几个钩子」和「日志里挂载了几个」对齐——静默少挂也要报出来。
        var planText = plannedHooks is int plannedCount && plannedCount > 0 ? $"计划 {plannedCount} 个钩子" : null;
        if (summary.HookMountedLines == 0 && summary.HookResolveErrorLines == 0)
        {
            run.Skip(
                "s-06",
                "钩子没有解析失败",
                VerifyPriority.P2,
                planText is null
                    ? "日志里没有 Unity 钩子的挂载/解析行（Ren'Py 覆盖层或纯兜底轮询）：不适用。"
                    : $"{planText}，但日志里没有任何 [Hook] 挂载行：可能是日志来自旧的一次运行、或插件没加载。请确认日志是本次安装后产生的。",
                new[] { relative });
        }
        else if (summary.HookResolveErrorLines > 0)
        {
            run.Fail(
                "s-06",
                "钩子没有解析失败",
                VerifyPriority.P1,
                $"日志里有 {summary.HookResolveErrorLines} 行钩子解析失败（Ambiguous match / 解析目标时出错），已挂载 {summary.HookMountedLines} 个"
                + (planText is null ? string.Empty : $"、{planText}")
                + "：可能有补丁点没挂上、对应文本读不到；0.2.83 起应看 [Hook:resolve] 行确认挑到了哪个重载。",
                new[] { relative });
        }
        else if (plannedHooks is int expected && expected > summary.HookMountedLines)
        {
            // 计划里更多、日志里更少，而且没有解析失败行：说明有钩子静默没挂上（或日志不是这次安装产生的）。
            // 0.2.86：能对上名字时把“少的是哪个”也写出来，省得用户自己翻 plan.json 比。
            var missing = DescribeMissingHooks(plannedHookTargets, summary.MountedHookTargets);
            run.Fail(
                "s-06",
                "钩子没有解析失败",
                VerifyPriority.P1,
                $"计划 {expected} 个钩子，日志只挂载 {summary.HookMountedLines} 个（少 {expected - summary.HookMountedLines} 个），而且没有解析失败行："
                + (missing is null ? string.Empty : $"日志里没看到的钩子：{missing}。")
                + "可能有钩子静默没挂上、对应文本读不到；若日志不是本次安装后产生的，请重跑一次验证。",
                new[] { relative });
        }
        else
        {
            run.Pass(
                "s-06",
                "钩子没有解析失败",
                VerifyPriority.P1,
                plannedHooks is int matched && matched > 0
                    ? $"钩子已挂载 {summary.HookMountedLines} 个（计划 {matched} 个），没有解析失败行。"
                    : $"钩子已挂载 {summary.HookMountedLines} 个，没有解析失败行。",
                new[] { relative });
        }

        if (summary.ValidLines < 2)
        {
            run.Skip(
                "s-03",
                "朗读文本没有明显重复",
                VerifyPriority.P2,
                "有效朗读行只有 1 行，样本不足，无法判断是否重复朗读。",
                new[] { relative });
            return;
        }

        if (summary.ValidLines >= 4 && summary.UniqueLines * 2 <= summary.ValidLines)
        {
            run.Fail(
                "s-03",
                "朗读文本没有明显重复",
                VerifyPriority.P2,
                $"有效朗读 {summary.ValidLines} 行，去重后只有 {summary.UniqueLines} 行（同一句最多重复 {summary.MaxRepeat} 次）：可能重复朗读同一句。",
                new[] { relative });
            return;
        }

        run.Pass(
            "s-03",
            "朗读文本没有明显重复",
            VerifyPriority.P2,
            $"有效朗读 {summary.ValidLines} 行，去重后 {summary.UniqueLines} 行（同一句最多重复 {summary.MaxRepeat} 次）。",
            new[] { relative });
    }

    /// <summary>读工作区里的 plan.json，取 Hook 类补丁点的 Target；读不到/解析失败返回 null（不据此判失败）。</summary>
    private static IReadOnlyList<string>? TryReadPlannedHookTargets(PreparedContext context)
    {
        try
        {
            var planDirectory = context.Workspace.StageDirectory(context.Slug, PipelineStage.Plan);
            var planPath = Path.Combine(planDirectory, "plan.json");
            if (!File.Exists(planPath))
            {
                return null;
            }

            var plan = ForgeJson.Deserialize<PatchPlan>(File.ReadAllText(planPath));
            if (plan is null)
            {
                return null;
            }

            return plan.PatchPoints
                .Where(point => point.Kind == PatchPointKind.Hook && !string.IsNullOrWhiteSpace(point.Target))
                .Select(point => point.Target!)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// 把计划里的 Target（形如 <c>Assembly-CSharp.dll!/Type:Method</c>）与日志里的 <c>Type::Method</c> 对照，
    /// 返回没挂上的前 3 个；对不上名字（旧日志没有 →）时返回 null，不猜。
    /// </summary>
    internal static string? DescribeMissingHooks(IReadOnlyList<string>? planned, IReadOnlyList<string> mounted)
    {
        var missing = FindMissingHookTargets(planned, mounted);
        if (missing.Count == 0)
        {
            return null;
        }

        var shown = string.Join("、", missing.Take(3));
        return missing.Count > 3 ? $"{shown} 等 {missing.Count} 个" : shown;
    }

    /// <summary>
    /// 返回「计划里有、日志里没挂上」的钩子（<c>Type::Method</c> 形式，按计划顺序去重）。
    /// 日志完全没有挂载行（旧日志/插件没加载）时返回空列表，不猜。
    /// </summary>
    internal static List<string> FindMissingHookTargets(IReadOnlyList<string>? planned, IReadOnlyList<string> mounted)
    {
        var missing = new List<string>();
        if (planned is null || planned.Count == 0 || mounted.Count == 0)
        {
            return missing;
        }

        var mountedFull = new HashSet<string>(mounted, StringComparer.OrdinalIgnoreCase);
        var mountedSimple = new HashSet<string>(mounted.Select(SimpleHookName), StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in planned)
        {
            var normalized = NormalizeHookTarget(raw);
            if (normalized.Length == 0)
            {
                continue;
            }

            if (mountedFull.Contains(normalized) || mountedSimple.Contains(SimpleHookName(normalized)))
            {
                continue;
            }

            if (seen.Add(normalized))
            {
                missing.Add(normalized);
            }
        }

        return missing;
    }

    internal static string NormalizeHookTarget(string raw)
    {
        var value = raw.Trim();
        var bang = value.LastIndexOf("!/", StringComparison.Ordinal);
        if (bang >= 0)
        {
            value = value[(bang + 2)..];
        }

        var colon = value.LastIndexOf(':');
        if (colon <= 0 || colon == value.Length - 1)
        {
            return string.Empty;
        }

        return value[..colon].Trim() + "::" + value[(colon + 1)..].Trim();
    }

    private static string SimpleHookName(string target)
    {
        var parts = target.Split("::", 2);
        if (parts.Length != 2)
        {
            return target;
        }

        var typeName = parts[0];
        var dot = typeName.LastIndexOf('.');
        var simpleType = dot >= 0 ? typeName[(dot + 1)..] : typeName;
        return simpleType + "::" + parts[1];
    }

    /// <summary>B4：stats 里 speaker/choice 哪些是 0，用于 warning 文案。</summary>
    private static string DescribeMissingChannels(A11yRuntimeStats stats)
    {
        var missing = new List<string>();
        if (stats.Speaker == 0)
        {
            missing.Add("speaker");
        }

        if (stats.Choice == 0)
        {
            missing.Add("choice");
        }

        return string.Join("/", missing);
    }

    /// <summary>B4：first-hit 通道列表，最多列 6 个，避免报告太长。</summary>
    private static string DescribeFirstHitChannels(IReadOnlyList<string> channels)
    {
        var shown = string.Join("、", channels.Take(6));
        return channels.Count > 6 ? shown + $" 等 {channels.Count} 个" : shown;
    }

    private static string? ResolveLogPath(PreparedContext context, VerifyOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.SpeechLogPath))
        {
            if (Path.IsPathRooted(options.SpeechLogPath))
            {
                var rooted = Path.GetFullPath(options.SpeechLogPath);
                return File.Exists(rooted) ? rooted : null;
            }

            // 0.2.82：相对路径先按当前工作目录找（命令行里 `--speech-log 文件名` 的常见用法），
            // 找不到再退回按游戏目录解析（旧行为），两者都不存在才判“日志不存在”。
            var fromWorkingDirectory = Path.GetFullPath(options.SpeechLogPath);
            if (File.Exists(fromWorkingDirectory))
            {
                return fromWorkingDirectory;
            }

            var fromGameDirectory = Path.GetFullPath(Path.Combine(context.GameDirectory, options.SpeechLogPath));
            return File.Exists(fromGameDirectory) ? fromGameDirectory : null;
        }

        var candidates = new[]
        {
            context.LogPath,
            Path.Combine(context.GameDirectory, "BepInEx", "LogOutput.log"),
            Path.Combine(context.GameDirectory, "a11y_speech.log"),
            Path.Combine(context.GameDirectory, "game", "a11y_speech.log"),
        };

        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}

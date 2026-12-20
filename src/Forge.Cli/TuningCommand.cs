using System.Text.Json;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Tuning;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Cli;

/// <summary>
/// 补丁微调管理命令（forge tuning show | apply | reset）：
/// 让 CLI、GUI 可视化「自定义补丁」界面和 MCP 共用同一套校验读写，不再要求玩家手写 tuning.json。
/// </summary>
internal static class TuningCommand
{
    public static async Task<int> RunAsync(
        CliOptions options,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sub = string.IsNullOrWhiteSpace(options.Subcommand)
            ? "show"
            : options.Subcommand.Trim().ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(options.GamePath))
        {
            var err = ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                "tuning 需要 --game <游戏目录>。",
                "例如：forge tuning show --game \"D:\\Games\\某游戏\"。");
            return await WriteErrorAsync(err, stdout, stderr, options.Json).ConfigureAwait(false);
        }

        string gameDirectory;
        try
        {
            gameDirectory = Path.GetFullPath(options.GamePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return await WriteErrorAsync(
                ForgeError.Create(ForgeErrorCodes.ArgumentInvalid, $"游戏目录不合法：{ex.Message}", "传入有效的绝对路径。"),
                stdout,
                stderr,
                options.Json).ConfigureAwait(false);
        }

        var workspaceRoot = string.IsNullOrWhiteSpace(options.WorkspacePath)
            ? ForgeWorkspace.DefaultRootPath
            : Path.GetFullPath(options.WorkspacePath);
        var slug = PipelineCommands.SlugFrom(gameDirectory);
        var tuningPath = TuningStore.DescribePath(workspaceRoot, slug);

        return sub switch
        {
            "show" => await RunShowAsync(gameDirectory, workspaceRoot, slug, tuningPath, options, stdout, stderr).ConfigureAwait(false),
            "apply" => await RunApplyAsync(gameDirectory, workspaceRoot, slug, tuningPath, options, stdout, stderr).ConfigureAwait(false),
            "reset" => await RunResetAsync(gameDirectory, workspaceRoot, slug, tuningPath, options, stdout, stderr).ConfigureAwait(false),
            _ => await WriteErrorAsync(
                ForgeError.Create(
                    ForgeErrorCodes.ArgumentInvalid,
                    $"未知的 tuning 子命令：{sub}。",
                    "可用子命令：show（查看）、apply --from <json>（校验并写入）、reset（删除恢复默认）。"),
                stdout,
                stderr,
                options.Json).ConfigureAwait(false),
        };
    }

    private static async Task<int> RunShowAsync(
        string gameDirectory,
        string workspaceRoot,
        string slug,
        string tuningPath,
        CliOptions options,
        TextWriter stdout,
        TextWriter stderr)
    {
        var loaded = TuningStore.LoadForSlug(workspaceRoot, slug);
        if (!loaded.Ok)
        {
            return await WriteErrorAsync(loaded.Error!, stdout, stderr, options.Json).ConfigureAwait(false);
        }

        var tuning = loaded.Value;
        var plan = TryReadJson<PatchPlan>(Path.Combine(workspaceRoot, "games", slug, PipelineStage.Plan.DirectoryName(), "plan.json"));
        var analysis = TryReadJson<AnalysisReport>(Path.Combine(workspaceRoot, "games", slug, PipelineStage.Analyze.DirectoryName(), "analysis.json"));

        var dropSet = new HashSet<string>(tuning?.DropPoints ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        var mainPointId = tuning?.MainHook?.PointId;

        var points = (plan?.PatchPoints ?? new List<PatchPoint>())
            .Select(p => new
            {
                id = p.Id,
                kind = p.Kind.ToString(),
                target = p.Target,
                description = p.Description,
                confidence = p.Confidence,
                candidateId = p.CandidateId,
                enabled = !dropSet.Contains(p.Id) && (string.IsNullOrWhiteSpace(p.CandidateId) || !dropSet.Contains(p.CandidateId)),
                isMain = !string.IsNullOrWhiteSpace(mainPointId) && string.Equals(mainPointId, p.Id, StringComparison.OrdinalIgnoreCase),
            })
            .ToList();

        var candidates = (analysis?.Candidates ?? new List<TextCandidate>())
            .OrderByDescending(c => c.Score)
            .Take(40)
            .Select(c => new
            {
                id = c.Id,
                kind = c.Kind.ToString(),
                source = c.Source,
                score = c.Score,
                evidence = c.Evidence.Take(2).ToList(),
            })
            .ToList();

        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["slug"] = slug,
            ["game"] = gameDirectory,
            ["workspace"] = workspaceRoot,
            ["tuningPath"] = tuningPath,
            ["exists"] = tuning is not null,
            ["tuning"] = tuning ?? new TuningDocument(),
            ["hasPlan"] = plan is not null,
            ["hasAnalysis"] = analysis is not null,
            ["patchPoints"] = points,
            ["candidates"] = candidates,
        };

        var message = tuning is null
            ? $"当前没有自定义微调（{slug}）；方案补丁点 {points.Count} 个，分析候选 {candidates.Count} 个。"
            : $"已加载自定义微调（{slug}）：屏蔽 {tuning.DropPoints.Count} 个，追加 {tuning.AddHooks.Count} 个，主钩子 {(tuning.MainHook?.PointId ?? tuning.MainHook?.Target ?? "默认")}。";

        if (options.Json)
        {
            var payload = new CliResponse { Ok = true, Command = "tuning", Message = message, Data = data };
            await stdout.WriteLineAsync(JsonSerializer.Serialize(payload, ForgeJson.Compact)).ConfigureAwait(false);
            return ExitCodes.Success;
        }

        await stdout.WriteLineAsync(message).ConfigureAwait(false);
        await stdout.WriteLineAsync($"  配置文件：{tuningPath}").ConfigureAwait(false);
        if (points.Count > 0)
        {
            await stdout.WriteLineAsync("  补丁点：").ConfigureAwait(false);
            foreach (var p in points)
            {
                var mark = p.enabled ? (p.isMain ? "[主]" : "[开]") : "[关]";
                await stdout.WriteLineAsync($"    {mark} {p.id}  {p.target}  ({p.confidence:P0})").ConfigureAwait(false);
            }
        }

        return ExitCodes.Success;
    }

    private static async Task<int> RunApplyAsync(
        string gameDirectory,
        string workspaceRoot,
        string slug,
        string tuningPath,
        CliOptions options,
        TextWriter stdout,
        TextWriter stderr)
    {
        var sourcePath = options.ToolSourcePath;
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return await WriteErrorAsync(
                ForgeError.Create(
                    ForgeErrorCodes.ArgumentInvalid,
                    "tuning apply 需要 --from <json文件路径>。",
                    "例如：forge tuning apply --game \"D:\\Games\\某游戏\" --from \"C:\\temp\\tuning.json\"。"),
                stdout,
                stderr,
                options.Json).ConfigureAwait(false);
        }

        if (!File.Exists(sourcePath))
        {
            return await WriteErrorAsync(
                ForgeError.Create(
                    ForgeErrorCodes.ArtifactMissing,
                    $"找不到微调源文件：{sourcePath}。",
                    "确认 --from 指向合法的 JSON 文件。"),
                stdout,
                stderr,
                options.Json).ConfigureAwait(false);
        }

        var loaded = TuningStore.Load(sourcePath);
        if (!loaded.Ok || loaded.Value is null)
        {
            return await WriteErrorAsync(
                loaded.Error ?? ForgeError.Create(ForgeErrorCodes.ProfileInvalid, "微调源文件无效。", "检查 JSON 结构。"),
                stdout,
                stderr,
                options.Json).ConfigureAwait(false);
        }

        var saved = TuningStore.SaveForSlug(workspaceRoot, slug, loaded.Value);
        if (!saved.Ok)
        {
            return await WriteErrorAsync(saved.Error!, stdout, stderr, options.Json).ConfigureAwait(false);
        }

        var message = $"已保存自定义微调到 {saved.Value}；重新运行一键流水线（或 plan→build→install）即可生效。";
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["slug"] = slug,
            ["game"] = gameDirectory,
            ["tuningPath"] = saved.Value,
            ["tuning"] = loaded.Value,
        };

        if (options.Json)
        {
            var payload = new CliResponse { Ok = true, Command = "tuning", Message = message, Data = data };
            await stdout.WriteLineAsync(JsonSerializer.Serialize(payload, ForgeJson.Compact)).ConfigureAwait(false);
            return ExitCodes.Success;
        }

        await stdout.WriteLineAsync(message).ConfigureAwait(false);
        return ExitCodes.Success;
    }

    private static async Task<int> RunResetAsync(
        string gameDirectory,
        string workspaceRoot,
        string slug,
        string tuningPath,
        CliOptions options,
        TextWriter stdout,
        TextWriter stderr)
    {
        var deleted = TuningStore.DeleteForSlug(workspaceRoot, slug);
        if (!deleted.Ok)
        {
            return await WriteErrorAsync(deleted.Error!, stdout, stderr, options.Json).ConfigureAwait(false);
        }

        var message = deleted.Value
            ? $"已清除自定义微调（{tuningPath}），恢复默认方案。"
            : $"当前本来就没有自定义微调（{tuningPath}）。";
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["slug"] = slug,
            ["game"] = gameDirectory,
            ["tuningPath"] = tuningPath,
            ["deleted"] = deleted.Value,
        };

        if (options.Json)
        {
            var payload = new CliResponse { Ok = true, Command = "tuning", Message = message, Data = data };
            await stdout.WriteLineAsync(JsonSerializer.Serialize(payload, ForgeJson.Compact)).ConfigureAwait(false);
            return ExitCodes.Success;
        }

        await stdout.WriteLineAsync(message).ConfigureAwait(false);
        return ExitCodes.Success;
    }

    private static T? TryReadJson<T>(string path) where T : class
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return ForgeJson.Deserialize<T>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static async Task<int> WriteErrorAsync(ForgeError error, TextWriter stdout, TextWriter stderr, bool json)
    {
        if (json)
        {
            var payload = new CliResponse
            {
                Ok = false,
                Command = "tuning",
                Code = error.Code,
                Message = error.Message,
                Suggestion = error.Suggestion,
            };
            await stdout.WriteLineAsync(JsonSerializer.Serialize(payload, ForgeJson.Compact)).ConfigureAwait(false);
        }
        else
        {
            await stderr.WriteLineAsync($"[{error.Code}] {error.Message}").ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(error.Suggestion))
            {
                await stderr.WriteLineAsync($"建议：{error.Suggestion}").ConfigureAwait(false);
            }
        }

        return ExitCodes.FromError(error);
    }
}

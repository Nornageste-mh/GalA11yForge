using System.Text;
using System.Text.Json;
using GalA11yForge.Core;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Workspaces;
using GalA11yForge.Verify;

namespace GalA11yForge.Cli;

/// <summary>
/// forge diagnose：把各阶段结果和语音日志汇总成“修复简报”（repair-brief.json + REPAIR.md）。
/// 只读各阶段文件、只写 reports/&lt;slug&gt;/；不改游戏目录，也不替用户自动改代码。
/// </summary>
internal static class DiagnoseCommand
{
    public static Task<int> RunAsync(CliOptions options, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken = default)
        => RunAsync(options, stdout, stderr, forgeExecutablePathOverride: null, cancellationToken: cancellationToken);

    /// <summary>
    /// 可注入 forge.exe 路径的重载：单测用来伪造发布环境里的 exe 位置（R6-04 前缀），
    /// 避免为了测试真的改名或复制二进制。
    /// </summary>
    internal static async Task<int> RunAsync(
        CliOptions options,
        TextWriter stdout,
        TextWriter stderr,
        string? forgeExecutablePathOverride,
        CancellationToken cancellationToken = default)
    {
        string workspaceRoot;
        string? gamePath = null;
        string slug;
        try
        {
            workspaceRoot = ResolveWorkspaceRoot(options);
            gamePath = ResolveGamePath(options);
            slug = gamePath is null ? ResolveSavedSlug(workspaceRoot) : PipelineCommands.SlugFrom(gamePath);
        }
        catch (InvalidOperationException ex)
        {
            return WriteFailure(options, stdout, stderr, ForgeError.Create(ForgeErrorCodes.ArgumentInvalid, ex.Message, "例如：forge diagnose --game <游戏安装目录> --json"));
        }

        var workspace = new ForgeWorkspace(workspaceRoot, gamePath);
        workspace.EnsureCreated();

        var input = new RepairBriefInput
        {
            WorkspaceRoot = workspaceRoot,
            Slug = slug,
            GamePath = gamePath,
            SpeechLogPath = options.SpeechLogPath,
            Advanced = options.Advanced,
            ForgeExecutablePath = forgeExecutablePathOverride ?? ResolveForgeExecutablePath(),
        };

        var built = RepairBriefBuilder.Build(input);
        if (!built.Ok || built.Value is null)
        {
            return WriteFailure(options, stdout, stderr, built.Error ?? ForgeError.Create(ForgeErrorCodes.Internal, "生成修复简报失败。"));
        }

        var brief = built.Value;
        var reportDirectory = workspace.ReportDirectory(slug);
        Directory.CreateDirectory(reportDirectory);
        var jsonPath = Path.Combine(reportDirectory, "repair-brief.json");
        var markdownPath = Path.Combine(reportDirectory, "REPAIR.md");
        File.WriteAllText(jsonPath, RepairBriefBuilder.ToJson(brief), new UTF8Encoding(false));
        File.WriteAllText(markdownPath, RepairBriefBuilder.ToMarkdown(brief), new UTF8Encoding(false));

        var blocking = brief.Problems.Any(p => string.Equals(p.Severity, "P0", StringComparison.OrdinalIgnoreCase));
        var p0 = brief.Problems.Count(p => string.Equals(p.Severity, "P0", StringComparison.OrdinalIgnoreCase));
        var p1 = brief.Problems.Count(p => string.Equals(p.Severity, "P1", StringComparison.OrdinalIgnoreCase));

        if (options.Json)
        {
            var response = new CliResponse
            {
                Ok = !blocking,
                Command = "diagnose",
                Code = blocking ? ForgeErrorCodes.Partial : null,
                Message = blocking
                    ? $"诊断发现 {p0} 个 P0 阻断问题，简报已写出。"
                    : "诊断完成，没有发现阻断问题。",
                Data = new
                {
                    blocking,
                    stage = brief.Stage,
                    problems = brief.Problems.Count,
                    p0,
                    p1,
                    jsonPath,
                    markdownPath,
                },
            };
            await stdout.WriteLineAsync(JsonSerializer.Serialize(response, ForgeJson.Compact)).ConfigureAwait(false);
            return blocking ? ExitCodes.PartialSuccess : ExitCodes.Success;
        }

        await stdout.WriteLineAsync(
            $"[完成] 修复简报：卡在 {StageText(brief.Stage)} 阶段，{brief.Problems.Count} 个问题（P0 {p0}、P1 {p1}）。").ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(brief.Summary))
        {
            await stdout.WriteLineAsync($"摘要：{brief.Summary}").ConfigureAwait(false);
        }

        foreach (var problem in brief.Problems.Take(5))
        {
            await stdout.WriteLineAsync($"- [{problem.Severity}] {problem.Title}").ConfigureAwait(false);
        }

        if (brief.Problems.Count > 5)
        {
            await stdout.WriteLineAsync($"- 其余 {brief.Problems.Count - 5} 条见简报。").ConfigureAwait(false);
        }

        foreach (var command in brief.NextCommands.Take(3))
        {
            await stdout.WriteLineAsync($"下一步：{command}").ConfigureAwait(false);
        }

        if (brief.Unverified.Count > 0)
        {
            await stdout.WriteLineAsync($"未能自动判断：{brief.Unverified.Count} 项（见简报“未验证”一节）。").ConfigureAwait(false);
        }

        await stdout.WriteLineAsync($"简报：{jsonPath}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"人读版：{markdownPath}").ConfigureAwait(false);
        if (blocking)
        {
            await stdout.WriteLineAsync("退出码 5：有 P0 阻断，按上面“下一步”处理后重跑 diagnose。").ConfigureAwait(false);
            return ExitCodes.PartialSuccess;
        }

        return ExitCodes.Success;
    }

    private static string ResolveWorkspaceRoot(CliOptions options) =>
        string.IsNullOrWhiteSpace(options.WorkspacePath)
            ? ForgeWorkspace.DefaultRootPath
            : Path.GetFullPath(options.WorkspacePath);

    /// <summary>
    /// 宿主 exe 名：这些进程加载的是我们托管程序集，不能当成 forge.exe 写进修复简报。
    /// </summary>
    private static readonly HashSet<string> HostExecutableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "dotnet", "pwsh", "powershell", "cmd", "wsl", "bash", "sh",
    };

    /// <summary>
    /// 找当前 forge.exe（R6-04）：Environment.ProcessPath 只要存在且是 .exe，
    /// 并且不是 dotnet.exe/pwsh.exe 等宿主进程，就用它——不论文件名是不是 forge；
    /// 否则退到 AppContext.BaseDirectory 下的 forge.exe；再不行返回 null（简报里退回 forge 并提示替换前缀）。
    /// </summary>
    internal static string? ResolveForgeExecutablePath()
        => ResolveForgeExecutablePath(Environment.ProcessPath, AppContext.BaseDirectory);

    /// <summary>可注入版本，供单测伪造进程路径与基础目录。</summary>
    internal static string? ResolveForgeExecutablePath(string? processPath, string baseDirectory)
    {
        if (LooksLikeForgeExecutable(processPath))
        {
            return processPath;
        }

        var candidate = Path.Combine(baseDirectory, "forge.exe");
        return File.Exists(candidate) ? candidate : null;
    }

    private static bool LooksLikeForgeExecutable(string? processPath)
    {
        if (string.IsNullOrWhiteSpace(processPath) || !File.Exists(processPath))
        {
            return false;
        }

        if (!string.Equals(Path.GetExtension(processPath), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var name = Path.GetFileNameWithoutExtension(processPath);
        return !HostExecutableNames.Contains(name);
    }

    private static string? ResolveGamePath(CliOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.GamePath))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(options.GamePath);
        if (!Directory.Exists(fullPath))
        {
            throw new InvalidOperationException($"游戏目录不存在：{fullPath}");
        }

        return fullPath;
    }

    private static string ResolveSavedSlug(string workspaceRoot)
    {
        var gamesRoot = Path.Combine(workspaceRoot, "games");
        if (!Directory.Exists(gamesRoot))
        {
            throw new InvalidOperationException("工作区里还没有保存的游戏；请用 --game 指定游戏安装目录。");
        }

        var slugs = Directory.EnumerateDirectories(gamesRoot).Select(Path.GetFileName).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        if (slugs.Count == 1)
        {
            return slugs[0]!;
        }

        if (slugs.Count == 0)
        {
            throw new InvalidOperationException("工作区里还没有保存的游戏；请用 --game 指定游戏安装目录。");
        }

        throw new InvalidOperationException($"工作区里有 {slugs.Count} 个游戏，请用 --game 指定要诊断的游戏目录。");
    }

    private static string StageText(string stage) => stage switch
    {
        "detect" => "识别",
        "analyze" => "分析",
        "generate" => "生成",
        "build" => "构建",
        "deploy" => "安装",
        "verify" => "验证",
        _ => "未知",
    };

    private static int WriteFailure(CliOptions options, TextWriter stdout, TextWriter stderr, ForgeError error)
    {
        if (options.Json)
        {
            var response = new CliResponse
            {
                Ok = false,
                Command = "diagnose",
                Code = error.Code,
                Message = error.Message,
                Suggestion = error.Suggestion,
                Details = error.Details,
            };
            stdout.WriteLine(JsonSerializer.Serialize(response, ForgeJson.Compact));
        }
        else
        {
            stderr.WriteLine($"错误 [{error.Code}]：{error.Message}");
            if (!string.IsNullOrWhiteSpace(error.Suggestion))
            {
                stderr.WriteLine($"建议：{error.Suggestion}");
            }
        }

        return ExitCodes.FromError(error);
    }
}

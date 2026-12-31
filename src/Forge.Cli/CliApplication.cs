using System.Text.Json;
using GalA11yForge.Adapters;
using GalA11yForge.Analyzers.Ghidra;
using GalA11yForge.Build;
using GalA11yForge.Cli.Mcp;
using GalA11yForge.Core;
using GalA11yForge.Core.Adapters;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Tools;
using GalA11yForge.Core.Workspaces;
using GalA11yForge.Detection;
using GalA11yForge.Detection.Fingerprints;
using GalA11yForge.Verify;
using GalA11yForge.Verify.Models;

namespace GalA11yForge.Cli;

/// <summary>统一的 CLI 返回信封；--json 时写到 stdout，便于脚本与后续 GUI 复用。</summary>
public sealed class CliResponse
{
    public bool Ok { get; set; }

    public string Command { get; set; } = string.Empty;

    public string? Code { get; set; }

    public string? Message { get; set; }

    public string? Suggestion { get; set; }

    /// <summary>结构化补充信息（例如回滚部分失败时每个文件的原因）；没有就不输出。</summary>
    public IReadOnlyDictionary<string, string>? Details { get; set; }

    public object? Data { get; set; }
}

public sealed class DoctorCheck
{
    public string Name { get; set; } = string.Empty;

    public bool Passed { get; set; }

    /// <summary>可选检查：未通过不影响 doctor 总体结论（例如未安装 Ghidra）。</summary>
    public bool Optional { get; set; }

    public string Detail { get; set; } = string.Empty;
}

public sealed class DoctorReport
{
    public bool Ok { get; set; }

    public string ToolVersion { get; set; } = ForgeInfo.Version;

    public string Workspace { get; set; } = string.Empty;

    public List<DoctorCheck> Checks { get; set; } = new();
}

/// <summary>
/// doctor 对 NVDA 客户端的判定状态（B6 实机反馈）。
/// 关键区分：「进程未运行」≠「进程在跑、但 nvdaControllerClient DLL/client 不可用」。
/// 后者不是“NVDA 未运行”，不能笼统报成 NVDA 缺失；它缺的是客户端 DLL，要直接给补齐路径。
/// </summary>
internal enum NvdaClientState
{
    /// <summary>没检测到 nvda.exe 进程，也没找到 nvdaControllerClient*.dll。</summary>
    ProcessNotRunning,

    /// <summary>nvda.exe 进程在跑，但任一搜索目录里都没有 nvdaControllerClient*.dll——B6 的误报场景。</summary>
    ProcessRunningClientMissing,

    /// <summary>找到了 nvdaControllerClient*.dll（进程是否在跑另行说明）。</summary>
    ClientPresent,

    /// <summary>进程探测失败，无法判断（不能降级成“未运行”去误导用户）。</summary>
    Unknown,
}

/// <summary>
/// 纯静态判定 + 文案：输入全部来自参数（进程在不在、DLL 路径、游戏目录），
/// 因此 doctor 的三态可以直接用静态断言覆盖，不依赖本机真的开没开 NVDA。
/// </summary>
internal static class NvdaDoctor
{
    internal const string CheckName = "nvda-client";

    internal const string ClientDllPattern = "nvdaControllerClient*.dll";

    internal static NvdaClientState Classify(bool? processRunning, string? clientDllPath)
    {
        if (!string.IsNullOrWhiteSpace(clientDllPath))
        {
            return NvdaClientState.ClientPresent;
        }

        return processRunning switch
        {
            true => NvdaClientState.ProcessRunningClientMissing,
            false => NvdaClientState.ProcessNotRunning,
            null => NvdaClientState.Unknown,
        };
    }

    /// <summary>构造 doctor 的 nvda-client 检查：只有“进程在跑但客户端 DLL 缺失”才算警告，其余不影响 doctor 总结果。</summary>
    internal static DoctorCheck BuildCheck(
        bool? processRunning,
        string? clientDllPath,
        string gameDirectory,
        bool processProbeFailed = false)
    {
        var state = processProbeFailed ? NvdaClientState.Unknown : Classify(processRunning, clientDllPath);
        return new DoctorCheck
        {
            Name = CheckName,
            Passed = state is NvdaClientState.ClientPresent or NvdaClientState.ProcessNotRunning,
            Optional = true,
            Detail = Describe(state, processRunning, clientDllPath, gameDirectory),
        };
    }

    internal static string Describe(NvdaClientState state, bool? processRunning, string? clientDllPath, string gameDirectory)
        => state switch
        {
            NvdaClientState.ClientPresent =>
                "已找到 NVDA 控制器 DLL：" + clientDllPath + "；NVDA 进程"
                + (processRunning == true ? "运行中。" : "当前没在跑，使用时先启动 NVDA。")
                + "（只读检查：只确认文件与进程，不加载 DLL、不实际发声。）",

            NvdaClientState.ProcessRunningClientMissing =>
                "⚠ 警告：检测到 nvda.exe 进程在运行，但 nvdaControllerClient*.dll 客户端不可用"
                + "（注意：这是缺客户端 DLL，不是没启动 NVDA）。补齐路径任选：① 从 NVDA 安装目录（如 C:\\Program Files\\NVDA）"
                + "把 nvdaControllerClient64.dll 复制到游戏目录（" + gameDirectory + "）；"
                + "② 或复制到 forge.exe 所在目录；③ 或用 --speech-runtime <目录> 指定目录后重跑 forge doctor。"
                + "DLL 就位后仍需 NVDA 正在运行才能发声。",

            NvdaClientState.Unknown =>
                "无法只读判断 NVDA 状态（进程探测失败）；手动确认：任务管理器里有没有 nvda.exe，"
                + "以及 nvdaControllerClient64.dll 是否在游戏目录（" + gameDirectory + "）、forge.exe 旁或 --speech-runtime 目录。",

            _ =>
                "未检测到 nvda.exe 进程，也没找到 nvdaControllerClient*.dll（这是“没检测到”，不是客户端配置问题）。"
                + "要用 NVDA 朗读：先启动 NVDA，并把 nvdaControllerClient64.dll 放到游戏目录（" + gameDirectory + "）"
                + "或 forge.exe 旁，或用 --speech-runtime <目录> 指定。只用 SAPI 朗读则不需要 NVDA。",
        };
}

/// <summary>
/// CLI 执行入口。W2-A 阶段除 doctor/help/version 外的命令一律返回明确的“未实现”，
/// 绝不创建假的报告或假的成功结果。
/// </summary>
public static class CliApplication
{
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        var parsed = CommandLineParser.Parse(args);
        if (parsed.HelpRequested || parsed.Options?.Command == CliCommand.Help)
        {
            WriteUsage(stdout);
            return ExitCodes.Success;
        }

        if (parsed.VersionRequested || parsed.Options?.Command == CliCommand.Version)
        {
            if (parsed.Options?.Json == true)
            {
                // R6-08：--json 不能被静默忽略；版本输出也用纯 JSON，脚本/读屏走同一套解析。
                var versionPayload = new
                {
                    ok = true,
                    product = "forge",
                    productName = ForgeInfo.ProductName,
                    version = ForgeInfo.Version,
                    chineseName = ForgeInfo.ProductNameChinese,
                };
                await stdout.WriteLineAsync(JsonSerializer.Serialize(versionPayload, ForgeJson.Compact)).ConfigureAwait(false);
            }
            else
            {
                await stdout.WriteLineAsync($"{ForgeInfo.ProductName} {ForgeInfo.Version}（{ForgeInfo.ProductNameChinese}）").ConfigureAwait(false);
            }

            return ExitCodes.Success;
        }

        if (parsed.Error is not null)
        {
            // 0.2.58：解析失败时 parsed.Options 可能为 null，但用户显式要求 --json 时仍要回 JSON。
            var jsonRequested = parsed.Options?.Json == true || Array.Exists(args, a => string.Equals(a, "--json", StringComparison.Ordinal));
            WriteError(parsed.Error, stdout, stderr, json: jsonRequested);
            return ExitCodes.ArgumentError;
        }

        var options = parsed.Options!;
        if (options.Reuse && options.Command is not (CliCommand.Build or CliCommand.Install))
        {
            WriteError(
                ForgeError.Create(
                    ForgeErrorCodes.ArgumentInvalid,
                    "--reuse 只能和 build 或 install 一起用。",
                    "例如：forge build --game <游戏目录> --reuse。"),
                stdout,
                stderr,
                options.Json);
            return ExitCodes.ArgumentError;
        }

        if (options.Reuse && options.Force)
        {
            WriteError(
                ForgeError.Create(
                    ForgeErrorCodes.ArgumentInvalid,
                    "--reuse 和 --force 不能同时用：一个要保留现有工程，一个要重新生成并覆盖。",
                    "想保留手改：只用 --reuse；想重新生成：只用 --force（会先备份被改文件）。"),
                stdout,
                stderr,
                options.Json);
            return ExitCodes.ArgumentError;
        }

        if (options.AllowMissingHook
            && options.Command is not (CliCommand.Plan or CliCommand.Generate or CliCommand.Build or CliCommand.Install))
        {
            WriteError(
                ForgeError.Create(
                    ForgeErrorCodes.ArgumentInvalid,
                    "--allow-missing-hook 只能和 plan、generate、build、install 一起用（这些命令才会应用 tuning.json）。",
                    "例如：forge plan --game <游戏目录> --allow-missing-hook。"),
                stdout,
                stderr,
                options.Json,
                CommandText(options.Command));
            return ExitCodes.ArgumentError;
        }

        if (options.Command != CliCommand.Auto
            && (options.Resume || options.Confirm || options.Launch || options.NoRollback))
        {
            WriteError(
                ForgeError.Create(
                    ForgeErrorCodes.ArgumentInvalid,
                    "--resume / --confirm / --launch / --no-rollback 只能和 auto 一起用。",
                    "例如：forge auto --game <游戏目录> --resume。"),
                stdout,
                stderr,
                options.Json,
                CommandText(options.Command));
            return ExitCodes.ArgumentError;
        }

        if (options.Rollback && options.Command != CliCommand.Verify)
        {            WriteError(
                ForgeError.Create(
                    ForgeErrorCodes.ArgumentInvalid,
                    "--rollback 只能和 verify 一起用：install 不会消费这个开关，静默忽略会让人以为已经回滚。",
                    "安装成功后回滚请运行：forge verify --rollback --game <游戏目录>。"),
                stdout,
                stderr,
                options.Json,
                CommandText(options.Command));
            return ExitCodes.ArgumentError;
        }

        if (options.Command != CliCommand.Serve && (options.ServePort is not null || options.ServeToken is not null))
        {
            WriteError(
                ForgeError.Create(
                    ForgeErrorCodes.ArgumentInvalid,
                    "--port 与 --token 只能和 serve 一起用。",
                    "例如：forge serve --port 30705 --workspace <工作区目录>。"),
                stdout,
                stderr,
                options.Json,
                CommandText(options.Command));
            return ExitCodes.ArgumentError;
        }

        try
        {
            return options.Command switch
            {
                CliCommand.Serve => await McpServerCommand.RunAsync(options, stdout, stderr, cancellationToken).ConfigureAwait(false),
                CliCommand.Doctor => await RunDoctorAsync(options, stdout, stderr, cancellationToken).ConfigureAwait(false),
                CliCommand.Diagnose => await DiagnoseCommand.RunAsync(options, stdout, stderr, cancellationToken).ConfigureAwait(false),
                CliCommand.Tools => await (string.IsNullOrWhiteSpace(options.Subcommand)
                        || string.Equals(options.Subcommand, "re", StringComparison.OrdinalIgnoreCase)
                    ? RunToolsAsync(options, stdout, stderr)
                    : ToolsCommand.RunAsync(options, stdout, stderr, cancellationToken)).ConfigureAwait(false),
                CliCommand.Detect => await RunDetectAsync(options, stdout, stderr, cancellationToken).ConfigureAwait(false),
                CliCommand.Auto => await PipelineCommands.RunAutoAsync(options, stdout, stderr, cancellationToken).ConfigureAwait(false),
                CliCommand.Scan => await ScanCommand.RunAsync(options, stdout, cancellationToken).ConfigureAwait(false),
                CliCommand.Tuning => await TuningCommand.RunAsync(options, stdout, stderr, cancellationToken).ConfigureAwait(false),
                CliCommand.Analyze or CliCommand.Plan or CliCommand.Generate
                    or CliCommand.Build or CliCommand.Install or CliCommand.Verify
                    or CliCommand.Report or CliCommand.Clarify
                    => await PipelineCommands.RunAsync(options, stdout, stderr, cancellationToken).ConfigureAwait(false),
                _ => await RunPipelinePlaceholderAsync(options, stdout, stderr).ConfigureAwait(false),
            };
        }
        catch (ForgePathException ex)
        {
            WriteError(ex.Error, stdout, stderr, options.Json);
            return ExitCodes.FromError(ex.Error);
        }
        catch (Exception ex)
        {
            var error = ForgeError.Create(
                ForgeErrorCodes.Internal,
                $"未预期的内部错误：{ex.Message}",
                "用 --verbose 复现并提交日志；这属于工具缺陷，不是游戏问题。");
            WriteError(error, stdout, stderr, options.Json);
            return ExitCodes.InternalError;
        }
    }

    private static async Task<int> RunPipelinePlaceholderAsync(
        CliOptions options,
        TextWriter stdout,
        TextWriter stderr)
    {
        if (string.IsNullOrWhiteSpace(options.GamePath))
        {
            var error = ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                $"命令 {CommandText(options.Command)} 需要 --game <游戏目录>。",
                "传入已安装游戏的目录；工具不会写入该目录。");
            WriteError(error, stdout, stderr, options.Json);
            return ExitCodes.ArgumentError;
        }

        string gameDirectory;
        try
        {
            gameDirectory = Path.GetFullPath(options.GamePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            var error = ForgeError.Create(ForgeErrorCodes.ArgumentInvalid, $"游戏目录不合法：{options.GamePath}。", "传入一个有效的绝对或相对目录。");
            WriteError(error, stdout, stderr, options.Json);
            return ExitCodes.ArgumentError;
        }

        if (!Directory.Exists(gameDirectory))
        {
            var error = ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                $"游戏目录不存在：{gameDirectory}。",
                "检查 --game 指向的安装目录，注意路径中的空格与引号。");
            WriteError(error, stdout, stderr, options.Json);
            return ExitCodes.ArgumentError;
        }

        var workspaceRoot = string.IsNullOrWhiteSpace(options.WorkspacePath)
            ? ForgeWorkspace.DefaultRootPath
            : Path.GetFullPath(options.WorkspacePath);

        var notImplemented = ForgeError.Create(
            ForgeErrorCodes.NotImplemented,
            $"命令 {CommandText(options.Command)} 尚未实现：当前版本只有契约层与 CLI 框架，尚未接入引擎适配器。",
            "这不是成功结果。等待适配器实现后重试；现在可运行 forge doctor 检查环境，或查看 docs/06-接口契约-v1.md。");

        var data = new Dictionary<string, object?>
        {
            ["game"] = gameDirectory,
            ["workspace"] = workspaceRoot,
            ["dryRun"] = options.DryRun,
            ["advanced"] = options.Advanced,
        };

        await WriteResultAsync(
            new CliResponse
            {
                Ok = false,
                Command = CommandText(options.Command),
                Code = notImplemented.Code,
                Message = notImplemented.Message,
                Suggestion = notImplemented.Suggestion,
                Details = notImplemented.Details,
                Data = data,
            },
            stdout,
            stderr,
            options.Json).ConfigureAwait(false);
        return ExitCodes.DependencyMissing;
    }

    private static async Task<int> RunDetectAsync(
        CliOptions options,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.GamePath))
        {
            var error = ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                "命令 detect 需要 --game <游戏目录>。",
                "传入已安装游戏的目录；本命令只读该目录，不会写入。");
            WriteError(error, stdout, stderr, options.Json);
            return ExitCodes.ArgumentError;
        }

        string gameDirectory;
        try
        {
            gameDirectory = Path.GetFullPath(options.GamePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            var error = ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                $"游戏目录不合法：{options.GamePath}。",
                "传入一个有效的绝对或相对目录。");
            WriteError(error, stdout, stderr, options.Json);
            return ExitCodes.ArgumentError;
        }

        if (!Directory.Exists(gameDirectory))
        {
            var error = ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                $"游戏目录不存在：{gameDirectory}。",
                "检查 --game 指向的安装目录，注意路径中的空格与引号。");
            WriteError(error, stdout, stderr, options.Json);
            return ExitCodes.ArgumentError;
        }

        DetectionResult result;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            result = new EngineDetector().Detect(gameDirectory);
        }
        catch (DirectoryNotFoundException)
        {
            var error = ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                $"检测时目录已不存在：{gameDirectory}。",
                "确认 --game 路径；本命令不会创建目录。");
            WriteError(error, stdout, stderr, options.Json);
            return ExitCodes.ArgumentError;
        }
        catch (FingerprintFormatException ex)
        {
            var error = ForgeError.Create(
                ForgeErrorCodes.DependencyMissing,
                $"内置指纹库损坏或版本不兼容：{ex.Message}",
                "重新安装工具或报告缺陷；这是工具自身问题，不是游戏问题。");
            WriteError(error, stdout, stderr, options.Json);
            return ExitCodes.DependencyMissing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var error = ForgeError.Create(
                ForgeErrorCodes.Io,
                $"读取游戏目录失败：{ex.Message}",
                "检查目录权限；游戏目录必须是可读的本地目录。");
            WriteError(error, stdout, stderr, options.Json);
            return ExitCodes.DependencyMissing;
        }

        var contractFamily = EngineAliasMap.ToContractId(result.Family);
        var loaderCompat = LoaderCompatProbe.Probe(gameDirectory);
        var message = result.IsKnown
            ? $"识别为 {contractFamily}（置信度 {result.Confidence:P0}，{result.Verdict}）。"
            : "未识别出已知引擎（unknown，置信度 0）；这不是失败，但后续只能走通用/人工路线。";

        if (!options.Json)
        {
            await stdout.WriteLineAsync($"[完成] {message}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"  游戏目录：{gameDirectory}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"  研究 id：{result.Family}　契约 id：{contractFamily}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"  版本：{result.Primary.Version ?? "未识别"}　位数：{(result.Primary.Bitness == 0 ? "未识别" : result.Primary.Bitness.ToString())}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"  扫描：{result.FilesScanned} 文件 / {result.DirectoriesScanned} 目录，耗时 {result.Elapsed.TotalMilliseconds:F0} ms{(result.Truncated ? "（已截断，结果可能不全）" : string.Empty)}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"  加载器兼容性：{loaderCompat.VerdictText}").ConfigureAwait(false);
            foreach (var todo in loaderCompat.ManualTodos)
            {
                await stdout.WriteLineAsync($"    人工待办：{todo}").ConfigureAwait(false);
            }
            if (loaderCompat.IsUnsupported)
            {
                await stderr.WriteLineAsync("注意：该游戏运行库被裁剪（mscorlib 缺 GetPEKind），BepInEx 无法加载；build/install 会明确拒绝，不会假装成功。").ConfigureAwait(false);
            }
            foreach (var evidence in result.Primary.Evidence.Take(8))
            {
                await stdout.WriteLineAsync($"  证据：{evidence}").ConfigureAwait(false);
            }

            if (result.Candidates.Count > 0)
            {
                await stdout.WriteLineAsync("  候选：").ConfigureAwait(false);
                foreach (var candidate in result.Candidates.Take(5))
                {
                    var suppressed = candidate.IsSuppressed ? $"（被 {candidate.SuppressedBy} 抑制）" : string.Empty;
                    await stdout.WriteLineAsync($"    {candidate.Engine} {candidate.Score} 分 {candidate.EngineName} {suppressed}").ConfigureAwait(false);
                }
            }

            if (result.IsSuspected)
            {
                await stderr.WriteLineAsync("注意：置信度低于 50%，只算疑似，不建议直接据此生成补丁。").ConfigureAwait(false);
            }

            return ExitCodes.Success;
        }

        var candidates = result.Candidates
            .Select(candidate => new
            {
                engine = candidate.Engine,
                contractId = EngineAliasMap.ToContractId(candidate.Engine),
                engineName = candidate.EngineName,
                engineFamily = candidate.EngineFamily,
                difficulty = candidate.Difficulty,
                ruleId = candidate.RuleId,
                score = candidate.Score,
                confidence = candidate.Confidence,
                suppressedBy = candidate.SuppressedBy,
                evidence = candidate.Evidence,
            })
            .ToList();

        var data = new Dictionary<string, object?>
        {
            ["game"] = gameDirectory,
            ["family"] = contractFamily,
            ["researchFamily"] = result.Family,
            ["version"] = result.Primary.Version,
            ["bitness"] = result.Primary.Bitness,
            ["confidence"] = result.Confidence,
            ["verdict"] = result.Verdict,
            ["known"] = result.IsKnown,
            ["suspected"] = result.IsSuspected,
            ["filesScanned"] = result.FilesScanned,
            ["directoriesScanned"] = result.DirectoriesScanned,
            ["truncated"] = result.Truncated,
            ["elapsedMs"] = Math.Round(result.Elapsed.TotalMilliseconds, 1),
            ["evidence"] = result.Primary.Evidence,
            ["candidates"] = candidates,
            ["loaderCompat"] = new
            {
                verdict = loaderCompat.Verdict,
                verdictText = loaderCompat.VerdictText,
                dataDirectory = loaderCompat.DataDirectory,
                mscorlibHasGetPEKind = loaderCompat.MscorlibHasGetPEKind,
                mscorlibSizeBytes = loaderCompat.MscorlibSizeBytes,
                inputHasAnyKeyDown = loaderCompat.InputHasAnyKeyDown,
                manualTodos = loaderCompat.ManualTodos,
                evidence = loaderCompat.Evidence,
            },
        };

        await WriteResultAsync(
            new CliResponse
            {
                Ok = true,
                Command = "detect",
                Message = message,
                Data = data,
            },
            stdout,
            stderr,
            options.Json).ConfigureAwait(false);
        return ExitCodes.Success;
    }

    private static async Task<int> RunDoctorAsync(
        CliOptions options,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var workspaceRoot = string.IsNullOrWhiteSpace(options.WorkspacePath)
            ? ForgeWorkspace.DefaultRootPath
            : Path.GetFullPath(options.WorkspacePath);

        ForgeWorkspace workspace;
        try
        {
            workspace = new ForgeWorkspace(workspaceRoot, options.GamePath);
        }
        catch (ForgePathException ex)
        {
            WriteError(ex.Error, stdout, stderr, options.Json);
            return ExitCodes.FromError(ex.Error);
        }

        var report = new DoctorReport { Workspace = workspace.RootPath };
        var runtimeOk = Environment.Version.Major >= 8;
        report.Checks.Add(new DoctorCheck
        {
            Name = "dotnet-runtime",
            Passed = runtimeOk,
            Detail = $"当前运行时 {Environment.Version}；要求 .NET 8 或更高。",
        });

        var ensure = workspace.EnsureCreated();
        var writable = false;
        string? writeError = null;
        if (ensure.Ok)
        {
            try
            {
                var probe = Path.Combine(workspace.RootPath, $".doctor-probe-{Guid.NewGuid():N}");
                await File.WriteAllTextAsync(probe, "probe", cancellationToken).ConfigureAwait(false);
                File.Delete(probe);
                writable = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                writeError = ex.Message;
            }
        }

        report.Checks.Add(new DoctorCheck
        {
            Name = "workspace",
            Passed = ensure.Ok && writable,
            Detail = ensure.Ok && writable
                ? $"工作区可写：{workspace.RootPath}"
                : $"工作区不可写：{(ensure.Error?.Message ?? writeError ?? "未知原因")}",
        });

        var registryResult = AdapterRegistry.LoadFromWorkspace(workspace);
        var builtInCount = BuiltInAdapters.Count;
        var registryDetail = registryResult.Ok
            ? $"外置注册表已加载，共 {registryResult.Value!.Adapters.Count} 个适配器。"
            : registryResult.Error!.Message;
        report.Checks.Add(new DoctorCheck
        {
            Name = "adapters",
            Passed = builtInCount > 0 || registryResult.Ok,
            Detail = builtInCount > 0
                ? $"内置适配器 {builtInCount} 个（{string.Join("、", BuiltInAdapters.EngineIds)}）；{registryDetail}"
                : registryDetail,
        });

        report.Checks.Add(new DoctorCheck
        {
            Name = "reports",
            Passed = Directory.Exists(workspace.ReportsRoot),
            Detail = $"报告目录：{workspace.ReportsRoot}；flow 日志：{workspace.FlowLogPath}",
        });

        var explicitGhidra = options.OptionOverrides.TryGetValue(GhidraLocator.OptionPathKey, out var configuredGhidra)
            ? configuredGhidra
            : null;
        var ghidra = GhidraLocator.Locate(new GhidraLocationRequest { ExplicitPath = explicitGhidra });
        report.Checks.Add(new DoctorCheck
        {
            Name = "ghidra",
            Passed = ghidra.Available,
            Optional = true,
            Detail = ghidra.Available
                ? $"可选：已找到 Ghidra {ghidra.Version ?? "(版本未知)"}（{ghidra.HomeDirectory}，来源 {ghidra.Source}）。"
                : "可选：未找到 Ghidra；analyze --advanced 会跳过原生分析并写入 unverified。可用 --option ghidra.path=<目录> 指定。",
        });

        var bepInExRoots = new List<string> { workspace.RootPath, AppContext.BaseDirectory };
        var processDirectory = Path.GetDirectoryName(Environment.ProcessPath);
        if (!string.IsNullOrWhiteSpace(processDirectory))
        {
            bepInExRoots.Add(processDirectory!);
        }

        var bepInExCandidates = BepInExLocator.FindCandidates(bepInExRoots);
        var bepInExArchive = bepInExCandidates.Ok && bepInExCandidates.Value!.Count > 0
            ? bepInExCandidates.Value[0]
            : null;
        report.Checks.Add(new DoctorCheck
        {
            Name = "bepinex-bundle",
            Passed = bepInExArchive is not null,
            Optional = true,
            Detail = bepInExArchive is not null
                ? $"可选：已找到 BepInEx 包 {bepInExArchive}；Mono 的 build/install 会自动使用它。"
                : "可选：未找到 BepInEx 5.4.23.5 zip；Mono 的 build/install 需要它。把它放到工作区、forge.exe 旁的 bepinex\\ 目录，或用 --bepinex <zip> 指定。",
        });

        var bepInEx6Candidates = BepInEx6Locator.FindCandidates(bepInExRoots);
        var bepInEx6Archive = bepInEx6Candidates.Ok && bepInEx6Candidates.Value!.Count > 0
            ? bepInEx6Candidates.Value[0]
            : null;
        report.Checks.Add(new DoctorCheck
        {
            Name = "bepinex6-bundle",
            Passed = bepInEx6Archive is not null,
            Optional = true,
            Detail = bepInEx6Archive is not null
                ? $"可选：已找到 BepInEx 6 包 {bepInEx6Archive}；IL2CPP 的 install 会自动使用它。"
                : "可选：未找到 BepInEx 6.0.0-be.788 zip；IL2CPP 的 install 需要它。把它放到工作区、forge.exe 旁的 bepinex6\\ 目录，或用 --bepinex <zip> 指定。",
        });

        var voices = VoiceProbe.Probe();
        report.Checks.Add(new DoctorCheck
        {
            Name = "japanese-voice",
            Passed = voices.HasJapanese,
            Optional = true,
            Detail = voices.HasJapanese
                ? $"可选：已找到 {voices.JapaneseVoices.Count} 个日语语音（{string.Join("、", voices.JapaneseVoices.Take(3))}）。"
                : "可选：系统没有日语语音；日语台词会被按中文/英文念，或读不出来。可在 Windows 设置里的“时间和语言 → 语音”安装日语语音后重试。",
        });

        // 0.2.87 round5：doctor 与 verify 统一用 WindowsEnvironmentProbe（进程 + DLL + 注册表），
        // 避免 doctor 报“争渡：没有”而 verify e-01 报“争渡：可用”。
        var probeDirectory = !string.IsNullOrWhiteSpace(options.GamePath)
            ? options.GamePath!
            : workspace.RootPath;
        EnvironmentSnapshot? speechSnapshot = null;
        try
        {
            speechSnapshot = new WindowsEnvironmentProbe()
                .ProbeAsync(probeDirectory)
                .GetAwaiter()
                .GetResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            speechSnapshot = null;
        }

        string speechDetail;
        bool speechBackendAvailable;
        if (speechSnapshot is not null)
        {
            speechBackendAvailable = speechSnapshot.AnyAvailable;
            speechDetail = string.Join(
                "；",
                speechSnapshot.Backends.Select(backend =>
                    backend.DisplayName + "："
                    + (backend.Available == true ? "可用" : backend.Available == false ? "没有" : "无法判断")
                    + (string.IsNullOrWhiteSpace(backend.Fact) ? string.Empty : "（" + backend.Fact + "）")))
                + "（只读探测：进程、DLL 与注册表；不加载、不实际发声。与 forge verify 的 e-01 口径一致。）";
        }
        else
        {
            var speechRoots = new List<string> { workspace.RootPath, AppContext.BaseDirectory };
            var speechProcessDirectory = Path.GetDirectoryName(Environment.ProcessPath);
            if (!string.IsNullOrWhiteSpace(speechProcessDirectory))
            {
                speechRoots.Add(speechProcessDirectory!);
            }

            if (!string.IsNullOrWhiteSpace(options.SpeechRuntimePath))
            {
                try
                {
                    speechRoots.Add(Path.GetFullPath(options.SpeechRuntimePath));
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    speechRoots.Add(options.SpeechRuntimePath!);
                }
            }

            var tolk = FindFirstFile(speechRoots, "Tolk.dll");
            var nvda = FindFirstFile(speechRoots, "nvdaControllerClient*.dll");
            var zdsr = FindFirstFile(speechRoots, "ZDSRAPI*.dll");
            var sapiCount = voices.AllVoices.Count;
            speechBackendAvailable = tolk is not null || nvda is not null || zdsr is not null || sapiCount > 0;
            speechDetail = DescribeSpeechBackends(tolk, nvda, zdsr, sapiCount)
                + "（只查文件是否在场，未加载、未实际发声验证。）";
        }

        report.Checks.Add(new DoctorCheck
        {
            Name = "speech-backend",
            Passed = speechBackendAvailable,
            Detail = speechDetail
                + (speechBackendAvailable
                    ? string.Empty
                    : " 都没有：先装 NVDA（或争渡），或把 Tolk.dll / nvdaControllerClient64.dll 放进 --speech-runtime 目录。"),
        });

        // B6 实机反馈：旧输出只有「NVDA：没有」，NVDA 进程明明在跑却被读成“NVDA 未运行”。
        // 这里单独给 nvda-client 检查，把「进程未运行」和「进程在跑但客户端 DLL 缺失」分开，
        // 后者给显式警告 + 可直接照做的补齐路径；它是可选检查，不改变 doctor 总体结论。
        var nvdaRoots = new List<string> { probeDirectory, workspace.RootPath, AppContext.BaseDirectory };
        var nvdaProcessDirectory = Path.GetDirectoryName(Environment.ProcessPath);
        if (!string.IsNullOrWhiteSpace(nvdaProcessDirectory))
        {
            nvdaRoots.Add(nvdaProcessDirectory!);
        }

        if (!string.IsNullOrWhiteSpace(options.SpeechRuntimePath))
        {
            try
            {
                nvdaRoots.Add(Path.GetFullPath(options.SpeechRuntimePath));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                nvdaRoots.Add(options.SpeechRuntimePath!);
            }
        }

        // NVDA 安装目录：WindowsEnvironmentProbe 也在这里找客户端 DLL，doctor 的诊断口径保持一致。
        nvdaRoots.Add(@"C:\Program Files\NVDA");
        nvdaRoots.Add(@"C:\Program Files (x86)\NVDA");

        var nvdaClientDll = FindFirstFile(nvdaRoots, NvdaDoctor.ClientDllPattern);
        var nvdaProcessRunning = TryNvdaProcessRunning();
        report.Checks.Add(NvdaDoctor.BuildCheck(nvdaProcessRunning, nvdaClientDll, probeDirectory));

        var frameworkDirectory = LocateFramework(workspace.RootPath);
        var speechSource = frameworkDirectory is null ? null : FindFileRecursive(frameworkDirectory, "Speech.cs");
        report.Checks.Add(new DoctorCheck
        {
            Name = "framework-source",
            Passed = frameworkDirectory is not null && speechSource is not null,
            Optional = true,
            Detail = frameworkDirectory is not null
                ? speechSource is not null
                    ? $"可选：已找到 Framework 源（{frameworkDirectory}，Speech.cs={speechSource}）；从源码运行生成器的测试会用到它。"
                    : $"可选：找到 Framework 目录（{frameworkDirectory}），但里面没有 Speech.cs；生成器可能无法复制语音平台代码。"
                : "可选：没有找到 Framework 源；发布包用户不需要它（Framework 已随发布 zip 分发）。源码开发时可用 GALA11Y_FRAMEWORK_DIR 指定。",
        });

        // 「工具」段：清单是唯一事实来源；只发现、不联网、不自动装。缺失时给一条可复制的安装命令。
        report.Checks.Add(ToolsCommand.BuildDoctorCheck(
            options,
            workspace.RootPath,
            ghidra.HomeDirectory,
            bepInExArchive,
            bepInEx6Archive));

        // 「工具自检」段：doctor 里做一次快速自检（不启动可执行文件、不算大文件哈希），
        // 把路径/版本/运行时/IL2CPP 输入的异常提前暴露出来；完整自检用 forge tools selfcheck。
        report.Checks.Add(ToolsCommand.BuildSelfCheckDoctorCheck(options, workspace.RootPath));

        report.Ok = report.Checks.All(c => c.Passed || c.Optional);
        var data = new Dictionary<string, object?>
        {
            ["workspace"] = report.Workspace,
            ["toolVersion"] = report.ToolVersion,
            ["checks"] = report.Checks,
        };

        if (report.Ok)
        {
            await WriteResultAsync(
                new CliResponse
                {
                    Ok = true,
                    Command = "doctor",
                    Message = "环境检查通过。",
                    Data = data,
                },
                stdout,
                stderr,
                options.Json).ConfigureAwait(false);
            return ExitCodes.Success;
        }

        var failed = report.Checks.Where(c => !c.Passed && !c.Optional).Select(c => c.Name).ToArray();
        var error = ForgeError.Create(
            ForgeErrorCodes.DependencyMissing,
            $"环境检查未通过：{string.Join("、", failed)}。",
            "按上方每项 Detail 修复；适配器缺失时先放置 adapters/adapter.json。");
        await WriteResultAsync(
            new CliResponse
            {
                Ok = false,
                Command = "doctor",
                Code = error.Code,
                Message = error.Message,
                Suggestion = error.Suggestion,
                Data = data,
            },
            stdout,
            stderr,
            options.Json).ConfigureAwait(false);
        return ExitCodes.DependencyMissing;
    }

    private static async Task<int> RunToolsAsync(
        CliOptions options,
        TextWriter stdout,
        TextWriter stderr)
    {
        var workspaceRoot = string.IsNullOrWhiteSpace(options.WorkspacePath)
            ? ForgeWorkspace.DefaultRootPath
            : Path.GetFullPath(options.WorkspacePath);

        var searchRoots = new List<string> { workspaceRoot, AppContext.BaseDirectory };
        var processDirectory = Path.GetDirectoryName(Environment.ProcessPath);
        if (!string.IsNullOrWhiteSpace(processDirectory))
        {
            searchRoots.Add(processDirectory!);
        }

        var tools = ReToolLocator.Locate(searchRoots, options.OptionOverrides);
        var found = tools.Count(static tool => tool.Found);
        var data = new Dictionary<string, object?>
        {
            ["workspace"] = workspaceRoot,
            ["found"] = found,
            ["total"] = tools.Count,
            ["searchRoots"] = searchRoots,
            ["tools"] = tools,
        };

        await WriteResultAsync(
            new CliResponse
            {
                Ok = true,
                Command = "tools",
                Message = $"RE 工具检查完成：找到 {found}/{tools.Count}。缺少的工具不影响已有引擎的补丁流程。",
                Data = data,
            },
            stdout,
            stderr,
            options.Json).ConfigureAwait(false);
        return ExitCodes.Success;
    }

    private static async Task WriteResultAsync(CliResponse response, TextWriter stdout, TextWriter stderr, bool json)
    {
        if (json)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(response, ForgeJson.Compact)).ConfigureAwait(false);
            return;
        }

        if (response.Ok)
        {
            await stdout.WriteLineAsync($"[完成] {response.Message}").ConfigureAwait(false);
            if (response.Data is Dictionary<string, object?> data)
            {
                foreach (var pair in data)
                {
                    if (pair.Value is IEnumerable<DoctorCheck> checks)
                    {
                        foreach (var check in checks)
                        {
                            await stdout.WriteLineAsync($"  {(check.Passed ? "通过" : check.Optional ? "未检出" : "未通过")} {check.Name}：{check.Detail}").ConfigureAwait(false);
                        }
                    }
                    else if (pair.Value is IEnumerable<ReToolStatus> tools)
                    {
                        foreach (var tool in tools)
                        {
                            var state = tool.Found ? "已找到" : "未找到";
                            var version = string.IsNullOrWhiteSpace(tool.Version) ? string.Empty : $"（版本 {tool.Version}）";
                            await stdout.WriteLineAsync($"  {state} {tool.DisplayName}{version}：{(tool.Found ? tool.Path : tool.Note)}").ConfigureAwait(false);
                            // 许可证必须跟工具一起显示：用户要能一眼看出哪些是 GPL、哪些不进发行包。
                            if (!string.IsNullOrWhiteSpace(tool.License))
                            {
                                await stdout.WriteLineAsync($"      许可：{tool.License}").ConfigureAwait(false);
                            }
                            if (!tool.Found)
                            {
                                await stdout.WriteLineAsync($"      下载：{tool.DownloadUrl}；放置：{tool.PlacementHint}").ConfigureAwait(false);
                            }
                        }
                    }
                    else if (pair.Value is IEnumerable<string> texts)
                    {
                        await stdout.WriteLineAsync($"  {pair.Key}: {string.Join("；", texts)}").ConfigureAwait(false);
                    }
                    else
                    {
                        await stdout.WriteLineAsync($"  {pair.Key}: {pair.Value}").ConfigureAwait(false);
                    }
                }
            }

            return;
        }

        await stderr.WriteLineAsync($"未完成：{response.Message}").ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(response.Suggestion))
        {
            await stderr.WriteLineAsync($"建议：{response.Suggestion}").ConfigureAwait(false);
        }

        if (response.Details is { Count: > 0 } details)
        {
            foreach (var pair in details)
            {
                await stderr.WriteLineAsync($"详情 {pair.Key}：{pair.Value}").ConfigureAwait(false);
            }
        }

        if (response.Data is Dictionary<string, object?> failureData)
        {
            foreach (var pair in failureData)
            {
                if (pair.Value is IEnumerable<DoctorCheck> checks)
                {
                    foreach (var check in checks)
                    {
                        await stderr.WriteLineAsync($"  {(check.Passed ? "通过" : check.Optional ? "未检出" : "未通过")} {check.Name}：{check.Detail}").ConfigureAwait(false);
                    }
                }
            }
        }
    }

    private static void WriteError(ForgeError error, TextWriter stdout, TextWriter stderr, bool json, string? command = null)
    {
        if (json)
        {
            var response = new CliResponse
            {
                Ok = false,
                Command = command ?? string.Empty,
                Code = error.Code,
                Message = error.Message,
                Suggestion = error.Suggestion,
                Details = error.Details,
            };
            stdout.WriteLine(JsonSerializer.Serialize(response, ForgeJson.Compact));
            return;
        }

        stderr.WriteLine($"错误 [{error.Code}]：{error.Message}");
        if (!string.IsNullOrWhiteSpace(error.Suggestion))
        {
            stderr.WriteLine($"建议：{error.Suggestion}");
        }

        if (error.Details is { Count: > 0 } errorDetails)
        {
            foreach (var pair in errorDetails)
            {
                stderr.WriteLine($"详情 {pair.Key}：{pair.Value}");
            }
        }
    }

    private static string CommandText(CliCommand command) => command.ToString().ToLowerInvariant();

    /// <summary>
    /// 只读探测 nvda.exe 进程（只列进程名，不加载 DLL、不连接客户端）。
    /// 探测失败返回 null：doctor 会显示“无法判断”，而不是误报「NVDA 未运行」。
    /// </summary>
    private static bool? TryNvdaProcessRunning()
    {
        System.Diagnostics.Process[] processes;
        try
        {
            processes = System.Diagnostics.Process.GetProcessesByName("nvda");
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return null;
        }

        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    private static string DescribeSpeechBackends(string? tolk, string? nvda, string? zdsr, int sapiCount)
    {
        static string State(string name, string? path) => path is null ? $"{name}：没有" : $"{name}：有（{path}）";

        var parts = new List<string>
        {
            State("Tolk", tolk),
            State("NVDA 客户端", nvda),
            State("争渡", zdsr),
            sapiCount > 0 ? $"SAPI：{sapiCount} 个语音" : "SAPI：没有",
        };
        return string.Join("；", parts);
    }

    private static string? FindFirstFile(IEnumerable<string> roots, string pattern)
    {
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                continue;
            }

            try
            {
                var match = Directory.EnumerateFiles(root, pattern, SearchOption.TopDirectoryOnly).FirstOrDefault();
                if (match is not null)
                {
                    return match;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
            {
                // doctor 是体检，不是审计：某个目录读不了就继续看下一个根。
            }
        }

        return null;
    }

    private static string? FindFileRecursive(string root, string fileName)
    {
        try
        {
            return Directory.EnumerateFiles(root, fileName, SearchOption.AllDirectories).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// 找 Framework 源目录：先看 GALA11Y_FRAMEWORK_DIR，再看 exe 所在目录及其上一级的 Framework/，
    /// 最后看工作区里的 Framework/。发布包用户没有源码，所以 doctor 里是可选检查。
    /// </summary>
    private static string? LocateFramework(string workspaceRoot)
    {
        var explicitPath = Environment.GetEnvironmentVariable("GALA11Y_FRAMEWORK_DIR");
        if (!string.IsNullOrWhiteSpace(explicitPath) && Directory.Exists(explicitPath))
        {
            return Path.GetFullPath(explicitPath);
        }

        var bases = new List<string> { AppContext.BaseDirectory };
        var processDirectory = Path.GetDirectoryName(Environment.ProcessPath);
        if (!string.IsNullOrWhiteSpace(processDirectory))
        {
            bases.Add(processDirectory!);
        }

        bases.Add(workspaceRoot);
        foreach (var baseDirectory in bases)
        {
            if (string.IsNullOrWhiteSpace(baseDirectory))
            {
                continue;
            }

            var candidate = Path.Combine(baseDirectory, "Framework");
            if (!Directory.Exists(candidate))
            {
                var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(baseDirectory));
                if (!string.IsNullOrWhiteSpace(parent))
                {
                    candidate = Path.Combine(parent, "Framework");
                }
            }

            if (Directory.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }


    private static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine($"{ForgeInfo.ProductName} {ForgeInfo.Version} — {ForgeInfo.ProductNameChinese}");
        writer.WriteLine();
        writer.WriteLine("用法： forge <命令> [选项]");
        writer.WriteLine();
        writer.WriteLine("命令：");
        writer.WriteLine("  auto     一键流水线：识别→分析→能力评估→策略选择→依赖解析→方案→生成→构建→安装前检查→备份→安装→运行期验证→报告；");
        writer.WriteLine("           默认自动安装；失败会诊断、在安全范围内重试、必要时回滚。可加 --resume 从断点继续，--dry-run 只到方案，--confirm 要求安装前确认");
        writer.WriteLine("  scan     只读扫描本机游戏库（自动发现 Steam 库 + --root 自定义目录 + 工作区历史），逐一识别引擎与安装状态");
        writer.WriteLine("  tuning   管理自定义补丁微调（show 查看补丁点与 tuning.json；apply --from <json> 校验写入；reset 恢复默认）");
        writer.WriteLine("  detect   识别游戏引擎（内置指纹库；只读）");
        writer.WriteLine("  analyze  分析文本管线，产出候选与覆盖声明（只读游戏目录）");
        writer.WriteLine("  clarify  生成/更新澄清表 games/<slug>/clarify.json：列出只有玩家/AI 才知道的问题、自动探测值与保守默认；");
        writer.WriteLine("          用 --answer id=值 记录答案（可重复），或 --interactive 逐题询问；答案会合并进后续 analyze/plan");
        writer.WriteLine("  plan     把分析结果变成补丁方案（含风险与人工待办）");
        writer.WriteLine("  generate 生成补丁工程 Demo（默认写工作区 03-generate/；生成工程被手改时默认拒绝覆盖）");
        writer.WriteLine("  build    构建补丁（生成工程 Demo→dotnet build；只写工作区；加 --reuse 复用已改好的生成工程）；RPG Maker 与 TyranoScript 是纯 JS 插件/注入，会成功跳过并标 skipped: js-plugin-no-build");
        writer.WriteLine("  install  安装补丁（写游戏目录前逐文件备份，可回滚；加 --reuse 同上）；RPG Maker 走 JS 插件安装与 .gala11y 账本；TyranoScript 备份并改写 index.html 注入脚本");
        writer.WriteLine("  verify   安装后初检与回滚；--rollback 先按清单还原；--speech-log 检查“有没有真的读出来”；未安装时报 E_NOT_INSTALLED（退出码 3）：先 forge install");
        writer.WriteLine("  report   汇总报告（JSON + Markdown + 人工待办）");
        writer.WriteLine("  doctor   检查运行时、工作区、适配器注册表与语音后端");
        writer.WriteLine("  diagnose 生成修复简报（reports/<slug>/repair-brief.json + REPAIR.md）；有 P0 时退出码 5");
        writer.WriteLine("  tools    管理随包/可下载工具：list 看清单与就绪状态；install <id> 校验随包工具（--yes 才联网、--from 可离线）；prune 清理缓存（默认只报告，--apply 才删，同内容哈希只存一份）；裸 forge tools 仍做旧 RE 工具检查");
        writer.WriteLine("  serve    启动本机 MCP 服务器：默认 http://127.0.0.1:30705/mcp（GET /health 健康检查；只监听 loopback，可用 --token 加 Bearer 鉴权）");
        writer.WriteLine("  version  打印版本；加 --json 输出纯 JSON（ok/product/productName/version/chineseName）");
        writer.WriteLine();
        writer.WriteLine("选项：");
        writer.WriteLine("  --game <目录>       游戏安装目录（只读）");
        writer.WriteLine("  --out <目录>        输出目录（默认工作区 reports/<slug>）");
        writer.WriteLine("  --workspace <目录>  工作区根目录（默认 $env:LOCALAPPDATA\\GalA11yForge，PowerShell 写法）");
        writer.WriteLine("  --bepinex <zip>     BepInEx 离线包（Mono 5.4.23.5 / IL2CPP 6.0.0-be.788；默认在工作区里找）");
        writer.WriteLine("  --speech-runtime <目录>  IL2CPP 安装用：Tolk.dll 等语音运行期 DLL 所在目录（用户自备，不随产品分发）");
        writer.WriteLine("  --speech-log <日志>  verify 用：检查运行日志里有没有真实朗读行（不含台词文本）；相对路径先按当前目录、再按游戏目录解析；不传则自动找默认日志");
        writer.WriteLine("  --option key=value  覆盖 profile.options 的运行时选项（可重复，例如 --option il2cpp.dumpPath=D:\\dump.cs）");
        writer.WriteLine("  --rollback          verify 时先按安装清单回滚");
        writer.WriteLine("  --reuse             build/install 时复用 03-generate 里已改好的工程，不重新生成；");
        writer.WriteLine("                      要求现有工程带 forge.manifest.json 且计划指纹一致，否则报 E_GENERATE_STALE（退出码 5）");
        writer.WriteLine("  --allow-missing-hook  plan/generate/build/install 时允许 tuning.json 的 addHooks 指向分析没发现的方法；");
        writer.WriteLine("                      默认直接拒绝（E_PROFILE_INVALID），放行后该点会标“存在性未校验”，运行期可能被跳过");
        writer.WriteLine("  --force             generate/build/install 时允许覆盖：被改动的生成工程先备份到");
        writer.WriteLine("                      <工作区>/backup/generate-edits/<时间戳>/（在生成工程外，避免被 csproj 通配编译），");
        writer.WriteLine("                      并移走被改文件，再重新生成（没有账本时整个目录移入备份）；");
        writer.WriteLine("                      verify 时强制回滚。不能和 --reuse 同用");
        writer.WriteLine("  --json              输出机器可读 JSON");
        writer.WriteLine("  --manifest <文件>   tools 用：指定 tools-manifest.json（默认程序目录 tools/ 或逐级向上找）");
        writer.WriteLine("  --cache-root <目录> tools 用：工具缓存根（默认 $env:LOCALAPPDATA\\GalA11yForge\\cache\\tools；与 --workspace 无关）");
        writer.WriteLine("  --from <zip|url>    tools install 用：离线包或直链来源（默认只校验随包资产，不联网）");
        writer.WriteLine("  --yes               tools install 用：允许联网下载（不加时宁可报错也不偷偷联网）");
        writer.WriteLine("  --apply             tools prune 用：真正删除可清理版本（不加时只报告）");
        writer.WriteLine("  --answer <id=值>    clarify 用：记录一个答案（可重复，例如 --answer full-keyboard=是）");
        writer.WriteLine("  --interactive       clarify 用：在终端里逐题询问（空行跳过，s 跳过）");
        writer.WriteLine("  --port <端口>       serve 用：监听端口（默认 30705；只绑定 127.0.0.1，不对外网开放）");
        writer.WriteLine("  --token <令牌>      serve 用：启用 Bearer 鉴权（请求需带 Authorization: Bearer <令牌>）");
        writer.WriteLine("  --dry-run           只做检查，不写盘（auto 只做到方案，不生成/构建/安装）");
        writer.WriteLine("  --verbose           输出更多诊断");
        writer.WriteLine("  --advanced          允许调用 Ghidra 等高级后端");
        writer.WriteLine("  --resume            auto 用：从 games/<slug>/auto/state.json 的断点继续");
        writer.WriteLine("  --confirm           auto 用：安装前要求确认；未同时给 --yes 时停在“等待人工”，不写游戏目录");
        writer.WriteLine("  --launch            auto 用：验证阶段自动启动游戏并等待语音日志（试验性；默认不启动）");
        writer.WriteLine("  --no-rollback       auto 用：失败后不自动回滚（默认自动回滚）");
        writer.WriteLine("  --help, --version   帮助 / 版本（version 加 --json 输出纯 JSON，不混人读文本）");
        writer.WriteLine();
        writer.WriteLine("退出码：0 成功，2 参数错误，3 依赖或能力缺失，4 引擎不支持，5 部分成功（含 E_GENERATE_EDITS /");
        writer.WriteLine("        E_GENERATE_STALE / diagnose 发现 P0 阻断），1 内部错误。");
        writer.WriteLine("说明：未实现的命令返回 3 与 E_NOT_IMPLEMENTED，绝不假成功。");
        writer.WriteLine("      生成工程被手改时默认拒绝覆盖；要保留改动用 --reuse（计划没变；generate 没有 --reuse，请用 build/install --reuse）");
        writer.WriteLine("      或加 --force（先备份并移走被改文件再重新生成）。");
        writer.WriteLine("      生成工程账本（forge.manifest.json）由生成器写出：Unity Mono 与 Ren'Py 都支持；旧/未知引擎没有账本时 --reuse 会报 E_GENERATE_STALE。");
        writer.WriteLine("      RPG Maker MV/MZ（rpgmaker_mv / rpgmaker_mz）：JS 插件，不用 BepInEx、不需要 dotnet 构建；");
        writer.WriteLine("      build 会成功跳过（skipped: js-plugin-no-build），install 写游戏目录 .gala11y/install-manifest.json，");
        writer.WriteLine("      verify 检查 rm-installed / rm-registered / rm-backup / rm-speech；朗读必须用 --speech-log 才能验证。");
        writer.WriteLine("      TyranoScript（tyranoscript）：纯 JS 注入（aria-live），不用 BepInEx、不需要 dotnet 构建；");
        writer.WriteLine("      build 会成功跳过（skipped: js-plugin-no-build），install 备份并改写 index.html、写游戏目录 .gala11y/install-manifest.json，");
        writer.WriteLine("      verify 检查 ts-installed / ts-registered / ts-backup / ts-speech；朗读日志默认读 <游戏目录>\\gala11y-speech.log。");
        writer.WriteLine("      TyranoScript 目前是 L1 demo 级：生成/安装/回滚只在合成夹具上验证，真机朗读未验证。");
    }
}

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Tuning;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Cli.Mcp;

/// <summary>
/// 工具执行器：所有工具都在进程内调用 <see cref="CliApplication.RunAsync(string[], TextWriter, TextWriter, CancellationToken)"/>，
/// 不启动子进程；解析 stdout 最后一行的 JSON envelope 返回给模型。
/// 为了不并发写同一份工作区产物，全部工具调用串行执行（forge_run 在同一个闸门内链式执行）。
/// </summary>
internal sealed class McpToolExecutor
{
    private const string AnalyzeDir = "01-analyze";
    private const string PlanDir = "02-decide";
    private const string GenerateDir = "03-generate";
    private const string VerifyDir = "06-verify";

    private const int StdoutLimit = 40000;
    private const int StderrLimit = 20000;
    private const int StepDataLimit = 2000;
    private const int ReconSectionLimit = 8000;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly Regex EvidencePattern = new(
        @"tier=([A-Za-z0-9]+);\s*confidence=([A-Za-z0-9]+)",
        RegexOptions.Compiled);

    private static readonly Regex CallersPattern = new(
        @"程序集内调用者 (\d+) 个",
        RegexOptions.Compiled);

    private readonly McpServerOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public McpToolExecutor(McpServerOptions options)
    {
        _options = options;
    }

    public async Task<McpToolResult> InvokeAsync(string toolName, JsonObject? arguments, CancellationToken cancellationToken)
    {
        if (McpToolCatalog.Find(toolName) is null)
        {
            return UnknownTool(toolName);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ExecuteCoreAsync(toolName, arguments, cancellationToken).ConfigureAwait(false);
        }
        catch (McpToolException ex)
        {
            return McpToolResult.Error(ErrorPayload(toolName, ex.Code, ex.Message, ex.Suggestion));
        }
        catch (ForgePathException ex)
        {
            return McpToolResult.Error(ErrorPayload(toolName, ex.Error.Code, ex.Error.Message, ex.Error.Suggestion));
        }
        catch (OperationCanceledException)
        {
            return McpToolResult.Error(ErrorPayload(
                toolName,
                "E_CANCELLED",
                "工具执行被取消。",
                "如需继续，重新调用该工具；长流程可用 forge_run 并带 step 结果。",
                status: "cancelled"));
        }
        catch (Exception ex)
        {
            return McpToolResult.Error(ErrorPayload(
                toolName,
                ForgeErrorCodes.Internal,
                $"MCP 工具内部错误：{ex.Message}",
                "这是工具缺陷而非游戏问题；可把完整参数发给开发者排查。"));
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<McpToolResult> ExecuteCoreAsync(string toolName, JsonObject? arguments, CancellationToken cancellationToken)
    {
        var definition = McpToolCatalog.Find(toolName)
                         ?? throw new McpToolException(ForgeErrorCodes.ArgumentInvalid, $"未知工具：{toolName}。", $"可用工具：{string.Join("、", McpToolCatalog.Names)}。");
        var args = new McpToolArguments(definition, arguments);

        switch (toolName)
        {
            case "forge_detect":
                return await RunPipelineAsync(toolName, args, "detect", requireGame: true, cancellationToken,
                    (argv, _) => AddFlag(argv, args, "advanced", "--advanced")).ConfigureAwait(false);
            case "forge_analyze":
                return await RunPipelineAsync(toolName, args, "analyze", requireGame: true, cancellationToken,
                    (argv, _) => AddFlag(argv, args, "advanced", "--advanced")).ConfigureAwait(false);
            case "forge_plan":
                return await RunPipelineAsync(toolName, args, "plan", requireGame: true, cancellationToken,
                    (argv, _) => AddFlag(argv, args, "allowMissingHook", "--allow-missing-hook")).ConfigureAwait(false);
            case "forge_generate":
                return await RunPipelineAsync(toolName, args, "generate", requireGame: true, cancellationToken, (argv, _) =>
                {
                    AddFlag(argv, args, "allowMissingHook", "--allow-missing-hook");
                    AddFlag(argv, args, "force", "--force");
                }).ConfigureAwait(false);
            case "forge_build":
                return await RunPipelineAsync(toolName, args, "build", requireGame: true, cancellationToken, (argv, _) =>
                {
                    AddFlag(argv, args, "allowMissingHook", "--allow-missing-hook");
                    AddFlag(argv, args, "reuse", "--reuse");
                    AddFlag(argv, args, "force", "--force");
                    AddPathOption(argv, args, "bepInEx", "--bepinex");
                }).ConfigureAwait(false);
            case "forge_install":
                return await RunPipelineAsync(toolName, args, "install", requireGame: true, cancellationToken, (argv, _) =>
                {
                    AddFlag(argv, args, "allowMissingHook", "--allow-missing-hook");
                    AddFlag(argv, args, "reuse", "--reuse");
                    AddFlag(argv, args, "force", "--force");
                    AddPathOption(argv, args, "bepInEx", "--bepinex");
                    AddPathOption(argv, args, "speechRuntime", "--speech-runtime");
                }).ConfigureAwait(false);
            case "forge_verify":
                return await RunPipelineAsync(toolName, args, "verify", requireGame: true, cancellationToken, (argv, _) =>
                {
                    AddFlag(argv, args, "rollback", "--rollback");
                    AddFlag(argv, args, "force", "--force");
                    AddPathOption(argv, args, "speechLog", "--speech-log");
                    AddPathOption(argv, args, "speechRuntime", "--speech-runtime");
                }).ConfigureAwait(false);
            case "forge_rollback":
                return await RunPipelineAsync(toolName, args, "verify", requireGame: true, cancellationToken, (argv, _) =>
                {
                    argv.Add("--rollback");
                    AddFlag(argv, args, "force", "--force");
                    AddPathOption(argv, args, "speechLog", "--speech-log");
                }).ConfigureAwait(false);
            case "forge_auto":
                return await RunPipelineAsync(toolName, args, "auto", requireGame: true, cancellationToken, (argv, _) =>
                {
                    AddFlag(argv, args, "resume", "--resume");
                    AddFlag(argv, args, "confirm", "--confirm");
                    AddFlag(argv, args, "yes", "--yes");
                    AddFlag(argv, args, "launch", "--launch");
                    AddFlag(argv, args, "force", "--force");
                    AddFlag(argv, args, "dryRun", "--dry-run");
                    AddFlag(argv, args, "advanced", "--advanced");
                    if (args.OptionalBool("rollbackOnFailure") == false)
                    {
                        argv.Add("--no-rollback");
                    }

                    AddPathOption(argv, args, "speechLog", "--speech-log");
                    AddPathOption(argv, args, "speechRuntime", "--speech-runtime");
                    AddPathOption(argv, args, "bepInEx", "--bepinex");
                }).ConfigureAwait(false);
            case "forge_diagnose":
                return await RunPipelineAsync(toolName, args, "diagnose", requireGame: true, cancellationToken,
                    configure: null).ConfigureAwait(false);
            case "forge_doctor":
                return await HandleDoctorAsync(args, cancellationToken).ConfigureAwait(false);
            case "forge_run":
                return await HandleRunAsync(args, cancellationToken).ConfigureAwait(false);
            case "forge_brief":
                return HandleBrief(args);
            case "forge_candidates":
                return HandleCandidates(args);
            case "forge_clarify":
                return await RunPipelineAsync(toolName, args, "clarify", requireGame: true, cancellationToken,
                    configure: null).ConfigureAwait(false);
            case "forge_clarify_answer":
                return await RunPipelineAsync(toolName, args, "clarify", requireGame: true, cancellationToken,
                    (argv, _) =>
                    {
                        var id = args.RequiredString("id", "传问题 id，例如 full-keyboard 或 occupied-keys-list。");
                        var value = args.RequiredString("value", "传用户答案文字；可直接传选项文字或补充的键名列表。");
                        argv.Add("--answer");
                        argv.Add($"{id}={value}");
                    }).ConfigureAwait(false);
            case "forge_tuning_get":
                return HandleTuningGet(args);
            case "forge_override":
                return HandleOverride(args);
            case "forge_recon":
                return await HandleReconAsync(args, cancellationToken).ConfigureAwait(false);
            case "forge_tools_list":
                return await HandleToolsListAsync(args, cancellationToken).ConfigureAwait(false);
            case "forge_tools_selfcheck":
                return await HandleToolsSelfCheckAsync(args, cancellationToken).ConfigureAwait(false);
            case "forge_scan":
                return await RunPipelineAsync(toolName, args, "scan", requireGame: false, cancellationToken,
                    (argv, _) =>
                    {
                        AddPathOption(argv, args, "roots", "--roots");
                        AddFlag(argv, args, "noSteam", "--no-steam");
                    }).ConfigureAwait(false);
            default:
                throw new McpToolException(ForgeErrorCodes.ArgumentInvalid, $"未知工具：{toolName}。", $"可用工具：{string.Join("、", McpToolCatalog.Names)}。");
        }
    }

    // ---------------------------------------------------------------- argv helpers

    /// <summary>给 CLI 参数追加布尔开关（仅当模型显式传 true）。</summary>
    private static void AddFlag(List<string> argv, McpToolArguments args, string name, string option)
    {
        if (args.OptionalBool(name) == true)
        {
            argv.Add(option);
        }
    }

    /// <summary>给 CLI 参数追加路径类选项（仅当模型显式传了非空值）。</summary>
    private static void AddPathOption(List<string> argv, McpToolArguments args, string name, string option)
    {
        var value = args.OptionalString(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (value.Contains("..", StringComparison.Ordinal))
        {
            throw new McpToolException(
                ForgeErrorCodes.ArgumentInvalid,
                $"参数 {name} 不允许包含 .. 路径段：{value}",
                "请传规范化的绝对路径。");
        }

        argv.Add(option);
        argv.Add(value.Trim());
    }

    // ---------------------------------------------------------------- pipeline

    private async Task<McpToolResult> RunPipelineAsync(
        string toolName,
        McpToolArguments args,
        string cliCommand,
        bool requireGame,
        CancellationToken cancellationToken,
        Action<List<string>, McpToolArguments>? configure)
    {
        var context = ResolveContext(args, requireGame);
        var argv = BuildBaseArgv(cliCommand, context);
        configure?.Invoke(argv, args);
        return await RunCliToolAsync(toolName, args, argv, _options.ToolTimeoutSeconds, cancellationToken).ConfigureAwait(false);
    }

    private async Task<McpToolResult> HandleDoctorAsync(McpToolArguments args, CancellationToken cancellationToken)
    {
        var context = ResolveContext(args, requireGame: false);
        var argv = BuildBaseArgv("doctor", context);
        AddPathOption(argv, args, "speechRuntime", "--speech-runtime");
        return await RunCliToolAsync("forge_doctor", args, argv, _options.ToolTimeoutSeconds, cancellationToken).ConfigureAwait(false);
    }

    private async Task<McpToolResult> HandleToolsListAsync(McpToolArguments args, CancellationToken cancellationToken)
    {
        var context = ResolveContext(args, requireGame: false);
        var argv = new List<string> { "tools", "list", "--json", "--workspace", context.Workspace };
        var result = await RunCliToolAsync("forge_tools_list", args, argv, _options.ToolTimeoutSeconds, cancellationToken).ConfigureAwait(false);
        if (args.OptionalBool("includeProbes") == false)
        {
            StripProbes(result.Payload);
        }

        return result;
    }

    private async Task<McpToolResult> HandleToolsSelfCheckAsync(McpToolArguments args, CancellationToken cancellationToken)
    {
        var context = ResolveContext(args, requireGame: false);
        var id = args.OptionalString("id");
        var argv = new List<string> { "tools", "selfcheck" };
        if (!string.IsNullOrWhiteSpace(id))
        {
            argv.Add(id.Trim());
        }

        argv.Add("--json");
        argv.Add("--workspace");
        argv.Add(context.Workspace);
        var result = await RunCliToolAsync("forge_tools_selfcheck", args, argv, _options.ToolTimeoutSeconds, cancellationToken).ConfigureAwait(false);
        if (!IsUnknownToolsSubcommand(result.Payload))
        {
            return result;
        }

        var fallbackArgv = new List<string> { "tools", "list", "--json", "--workspace", context.Workspace };
        var fallback = await RunCliToolAsync("forge_tools_selfcheck", args, fallbackArgv, _options.ToolTimeoutSeconds, cancellationToken).ConfigureAwait(false);
        fallback.Payload["fallback"] = true;
        fallback.Payload["fallbackReason"] = "当前 forge.exe 还没有 tools selfcheck 子命令，已回退到 tools list（结果仅供参考）。";
        return fallback;
    }

    private static bool IsUnknownToolsSubcommand(JsonObject payload)
    {
        if (McpJson.Bool(payload, "ok") != false)
        {
            return false;
        }

        var code = McpJson.String(payload, "code");
        var message = McpJson.String(payload, "message") ?? "";
        return string.Equals(code, ForgeErrorCodes.ArgumentInvalid, StringComparison.Ordinal)
               && message.Contains("tools 子命令", StringComparison.Ordinal);
    }

    private static void StripProbes(JsonObject payload)
    {
        if (payload["data"] is not JsonObject data || data["tools"] is not JsonArray tools)
        {
            return;
        }

        foreach (var tool in tools)
        {
            if (tool is JsonObject obj)
            {
                obj.Remove("probes");
            }
        }
    }

    // ---------------------------------------------------------------- run

    private async Task<McpToolResult> HandleRunAsync(McpToolArguments args, CancellationToken cancellationToken)
    {
        var steps = args.OptionalObjectArray("steps", maxItems: 32);
        if (steps is null || steps.Count == 0)
        {
            throw new McpToolException(
                ForgeErrorCodes.ArgumentInvalid,
                "forge_run 需要 steps（1–32 个）。",
                "例如 steps=[{\"tool\":\"forge_analyze\",\"arguments\":{\"game\":\"D:\\\\Games\\\\MyGame\"}}]。");
        }

        var stopOnError = args.OptionalBool("stopOnError") ?? true;
        var overallTimeout = args.OptionalInt("timeoutSeconds", 1, _options.MaxTimeoutSeconds) ?? _options.RunTimeoutSeconds;
        var runWorkspace = args.OptionalString("workspace") ?? _options.ResolvedWorkspace;
        var runGame = args.OptionalString("game") ?? _options.ResolvedGame;

        var started = Stopwatch.StartNew();
        var stepResults = new JsonArray();
        var status = "completed";
        var executed = 0;
        var failedStep = -1;

        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        runCts.CancelAfter(TimeSpan.FromSeconds(overallTimeout));

        for (var index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            var stepTool = McpJson.String(step, "tool");
            if (string.IsNullOrWhiteSpace(stepTool))
            {
                throw new McpToolException(ForgeErrorCodes.ArgumentInvalid, $"steps[{index}] 缺少 tool。", $"可用工具：{string.Join("、", McpToolCatalog.StepToolNames)}。");
            }

            if (string.Equals(stepTool, "forge_run", StringComparison.OrdinalIgnoreCase))
            {
                throw new McpToolException(ForgeErrorCodes.ArgumentInvalid, "steps 里不能再嵌套 forge_run。", "把嵌套的步骤摊平到当前 steps 里。");
            }

            var definition = McpToolCatalog.Find(stepTool);
            if (definition is null)
            {
                throw new McpToolException(ForgeErrorCodes.ArgumentInvalid, $"steps[{index}] 的工具不存在：{stepTool}。", $"可用工具：{string.Join("、", McpToolCatalog.StepToolNames)}。");
            }

            var stepArguments = BuildStepArguments(step, index, runWorkspace, runGame);
            executed++;
            var stepStarted = Stopwatch.StartNew();
            McpToolResult stepResult;
            try
            {
                stepResult = await ExecuteCoreAsync(definition.Name, stepArguments, runCts.Token).ConfigureAwait(false);
            }
            catch (McpToolException ex)
            {
                stepResult = McpToolResult.Error(ErrorPayload(definition.Name, ex.Code, ex.Message, ex.Suggestion));
            }
            catch (OperationCanceledException)
            {
                stepResult = McpToolResult.Error(ErrorPayload(definition.Name, "E_CANCELLED", "步骤被取消。", null, status: "cancelled"));
            }

            stepStarted.Stop();
            var payload = stepResult.Payload;
            var stepOk = McpJson.Bool(payload, "ok") ?? !stepResult.IsError;
            var summary = new JsonObject
            {
                ["index"] = index,
                ["tool"] = definition.Name,
                ["ok"] = stepOk,
                ["isError"] = stepResult.IsError,
                ["durationMs"] = (int)stepStarted.ElapsedMilliseconds,
            };
            CopyIfPresent(payload, summary, "exitCode", "code", "message", "suggestion", "status");
            if (payload["data"] is JsonNode data)
            {
                var serialized = data.ToJsonString(McpJson.Compact);
                if (serialized.Length <= StepDataLimit)
                {
                    summary["data"] = data.DeepClone();
                }
                else
                {
                    summary["dataOmitted"] = true;
                    summary["dataChars"] = serialized.Length;
                }
            }

            stepResults.Add(summary);
            if (!stepOk)
            {
                if (stopOnError)
                {
                    status = runCts.IsCancellationRequested ? "cancelled" : "failed";
                    failedStep = index;
                    break;
                }
            }

            if (runCts.IsCancellationRequested)
            {
                status = "cancelled";
                failedStep = index;
                break;
            }
        }

        started.Stop();
        if (cancellationToken.IsCancellationRequested)
        {
            status = "cancelled";
        }

        var overallOk = status == "completed";
        var result = new JsonObject
        {
            ["ok"] = overallOk,
            ["tool"] = "forge_run",
            ["status"] = status,
            ["stopOnError"] = stopOnError,
            ["totalSteps"] = steps.Count,
            ["executed"] = executed,
            ["durationMs"] = (int)started.ElapsedMilliseconds,
            ["steps"] = stepResults,
        };
        if (failedStep >= 0)
        {
            result["failedStep"] = failedStep;
        }

        if (overallOk)
        {
            result["message"] = "全部步骤执行成功。";
            result["nextSteps"] = new JsonArray
            {
                "核对各步 data；如果生成结果不符合预期，用 forge_override 改 tuning.json 后重跑 plan/generate。",
                "需要逐候选确认时调用 forge_candidates。",
            };
        }
        else if (status == "cancelled")
        {
            result["message"] = $"执行在 {executed} 步后取消（整体超时 {overallTimeout} 秒或请求被取消）。";
            result["suggestion"] = "调大 timeoutSeconds，或把长流程拆成多次调用。";
        }
        else
        {
            result["message"] = $"第 {failedStep + 1} 步（{steps[failedStep]["tool"]}）失败，已按 stopOnError 停止。";
            result["suggestion"] = "看 steps 里该步的 code/message；修正参数或 tuning.json 后重试。";
        }

        return overallOk ? McpToolResult.Ok(result) : McpToolResult.Error(result);
    }

    private static JsonObject BuildStepArguments(JsonObject step, int index, string runWorkspace, string? runGame)
    {
        var node = step["arguments"];
        JsonObject arguments;
        if (node is null)
        {
            arguments = new JsonObject();
        }
        else if (node is JsonObject obj)
        {
            arguments = (JsonObject)obj.DeepClone();
        }
        else
        {
            throw new McpToolException(ForgeErrorCodes.ArgumentInvalid, $"steps[{index}].arguments 必须是 JSON 对象。", "例如 \"arguments\": {\"game\":\"D:\\\\Games\\\\MyGame\"}。");
        }

        if (!arguments.ContainsKey("workspace") && !string.IsNullOrWhiteSpace(runWorkspace))
        {
            arguments["workspace"] = runWorkspace;
        }

        if (!arguments.ContainsKey("game") && !string.IsNullOrWhiteSpace(runGame))
        {
            arguments["game"] = runGame;
        }

        if (McpJson.Int(step, "timeoutSeconds") is int stepTimeout && !arguments.ContainsKey("timeoutSeconds"))
        {
            arguments["timeoutSeconds"] = Math.Clamp(stepTimeout, 1, McpServerOptions.DefaultMaxTimeoutSeconds);
        }

        return arguments;
    }

    // ---------------------------------------------------------------- brief / candidates / tuning

    private McpToolResult HandleBrief(McpToolArguments args)
    {
        var context = ResolveContext(args, requireGame: false);
        var slug = ResolveSlug(args, context);
        var analyzeDir = Path.Combine(context.Workspace, "games", slug, AnalyzeDir);
        var markdownPath = Path.Combine(analyzeDir, "a11y-brief.md");
        var jsonPath = Path.Combine(analyzeDir, "a11y-brief.json");
        var format = (args.OptionalString("format") ?? "both").Trim().ToLowerInvariant();
        if (format is not ("both" or "markdown" or "json"))
        {
            throw new McpToolException(ForgeErrorCodes.ArgumentInvalid, $"format 只支持 both、markdown、json（收到 {format}）。", "例如 format=\"markdown\"。");
        }

        var maxChars = args.OptionalInt("maxChars", 1000, 200000) ?? 24000;
        var markdown = format is "both" or "markdown" ? ReadTextIfExists(markdownPath) : null;
        var brief = format is "both" or "json" ? ReadJsonIfExists(jsonPath) : null;

        var payload = new JsonObject
        {
            ["ok"] = true,
            ["tool"] = "forge_brief",
            ["workspace"] = context.Workspace,
            ["game"] = context.Game,
            ["slug"] = slug,
            ["paths"] = new JsonObject { ["markdown"] = markdownPath, ["json"] = jsonPath },
            ["exists"] = new JsonObject { ["markdown"] = markdown is not null || File.Exists(markdownPath), ["json"] = brief is not null || File.Exists(jsonPath) },
        };
        if (markdown is not null)
        {
            payload["markdown"] = Truncate(markdown, maxChars, out var truncated);
            if (truncated)
            {
                payload["markdownTruncated"] = true;
            }
        }

        if (brief is not null)
        {
            payload["brief"] = brief;
        }

        var missing = new JsonArray();
        if (markdown is null && format is "both" or "markdown")
        {
            missing.Add("markdown");
        }

        if (brief is null && format is "both" or "json")
        {
            missing.Add("json");
        }

        payload["missing"] = missing;
        payload["nextSteps"] = markdown is null && brief is null
            ? new JsonArray { "先运行 forge_analyze 生成 01-analyze/a11y-brief.md|json。", "然后 forge_candidates 看候选、forge_plan 出方案。" }
            : new JsonArray { "要看正文候选与补丁点：forge_candidates。要干预主朗读出口：forge_override。" };
        return McpToolResult.Ok(payload);
    }

    private McpToolResult HandleCandidates(McpToolArguments args)
    {
        var context = ResolveContext(args, requireGame: false);
        var slug = ResolveSlug(args, context);
        var analyzeDir = Path.Combine(context.Workspace, "games", slug, AnalyzeDir);
        var planPath = Path.Combine(context.Workspace, "games", slug, PlanDir, "plan.json");
        var briefPath = Path.Combine(analyzeDir, "a11y-brief.json");
        var analysisPath = Path.Combine(analyzeDir, "analysis.json");
        var tuningPath = Path.Combine(context.Workspace, "games", slug, TuningStore.FileName);

        var minConfidence = args.OptionalDouble("minConfidence", 0, 1) ?? 0;
        var limit = args.OptionalInt("limit", 1, 500) ?? 200;
        var kindFilter = (args.OptionalString("kind") ?? "all").Trim().ToLowerInvariant();
        var warnings = new List<string>();

        var textItems = new List<JsonObject>();
        var brief = ReadJsonIfExists(briefPath);
        if (brief?["textCandidates"] is JsonArray briefCandidates)
        {
            foreach (var candidate in briefCandidates)
            {
                if (candidate is not JsonObject obj)
                {
                    continue;
                }

                var id = McpJson.String(obj, "id");
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                var score = McpJson.Double(obj, "score") ?? 0;
                var confidenceText = McpJson.String(obj, "confidence");
                var confidence = NormalizeConfidence(confidenceText, score);
                textItems.Add(new JsonObject
                {
                    ["id"] = id,
                    ["kind"] = "text_candidate",
                    ["textKind"] = McpJson.String(obj, "kind"),
                    ["target"] = McpJson.String(obj, "source"),
                    ["signature"] = McpJson.String(obj, "signature"),
                    ["score"] = score,
                    ["confidence"] = Math.Round(confidence, 4),
                    ["confidenceLabel"] = confidenceText,
                    ["tier"] = McpJson.String(obj, "tier"),
                    ["callers"] = McpJson.Int(obj, "callers"),
                    ["note"] = McpJson.String(obj, "note"),
                });
            }
        }
        else
        {
            var analysis = ReadJsonIfExists(analysisPath);
            if (analysis?["candidates"] is JsonArray analysisCandidates)
            {
                warnings.Add("没有可用的 a11y-brief.json（或它没有 textCandidates），已回退读 analysis.json。");
                foreach (var candidate in analysisCandidates)
                {
                    if (candidate is not JsonObject obj)
                    {
                        continue;
                    }

                    var id = McpJson.String(obj, "id");
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        continue;
                    }

                    var score = McpJson.Double(obj, "score") ?? 0;
                    var evidence = obj["evidence"] as JsonArray;
                    var (tier, confidenceText, signature, callers) = ParseEvidence(evidence);
                    textItems.Add(new JsonObject
                    {
                        ["id"] = id,
                        ["kind"] = "text_candidate",
                        ["textKind"] = McpJson.String(obj, "kind"),
                        ["target"] = McpJson.String(obj, "source"),
                        ["signature"] = signature,
                        ["score"] = score,
                        ["confidence"] = Math.Round(NormalizeConfidence(confidenceText, score), 4),
                        ["confidenceLabel"] = confidenceText,
                        ["tier"] = tier,
                        ["callers"] = callers,
                    });
                }
            }
        }

        var plan = ReadJsonIfExists(planPath);
        var patchItems = new List<JsonObject>();
        if (plan?["patchPoints"] is JsonArray patchPoints)
        {
            foreach (var point in patchPoints)
            {
                if (point is not JsonObject obj)
                {
                    continue;
                }

                var id = McpJson.String(obj, "id");
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                var description = McpJson.String(obj, "description");
                var target = McpJson.String(obj, "target");
                var confidence = McpJson.Double(obj, "confidence") ?? 0;
                patchItems.Add(new JsonObject
                {
                    ["id"] = id,
                    ["kind"] = "patch_point",
                    ["patchKind"] = McpJson.String(obj, "kind") ?? "other",
                    ["target"] = target,
                    ["signature"] = ExtractSignature(description) ?? target,
                    ["confidence"] = Math.Round(confidence, 4),
                    ["isPrimary"] = McpJson.Bool(obj, "isPrimary") ?? false,
                    ["candidateId"] = McpJson.String(obj, "candidateId"),
                    ["description"] = description,
                });
            }
        }

        foreach (var item in textItems)
        {
            var candidateId = McpJson.String(item, "id");
            foreach (var point in patchItems)
            {
                if (!string.Equals(McpJson.String(point, "candidateId"), candidateId, StringComparison.Ordinal))
                {
                    continue;
                }

                item["planPointId"] = McpJson.String(point, "id");
                item["isPrimary"] = McpJson.Bool(point, "isPrimary") ?? false;
                break;
            }
        }

        var all = new List<JsonObject>();
        all.AddRange(textItems);
        all.AddRange(patchItems);
        var filtered = all
            .Where(item => MatchesFilter(item, kindFilter, minConfidence))
            .OrderByDescending(item => McpJson.Double(item, "confidence") ?? 0)
            .Take(limit)
            .ToList();

        var itemsArray = new JsonArray();
        foreach (var item in filtered)
        {
            itemsArray.Add(item);
        }

        var planPrimary = patchItems.FirstOrDefault(item => McpJson.Bool(item, "isPrimary") == true);
        var highest = textItems.OrderByDescending(item => McpJson.Double(item, "confidence") ?? 0).FirstOrDefault();
        var tuningDoc = ReadJsonIfExists(tuningPath);

        var payload = new JsonObject
        {
            ["ok"] = true,
            ["tool"] = "forge_candidates",
            ["workspace"] = context.Workspace,
            ["game"] = context.Game,
            ["slug"] = slug,
            ["paths"] = new JsonObject
            {
                ["brief"] = briefPath,
                ["analysis"] = analysisPath,
                ["plan"] = planPath,
                ["tuning"] = tuningPath,
            },
            ["counts"] = new JsonObject
            {
                ["textCandidates"] = textItems.Count,
                ["patchPoints"] = patchItems.Count,
                ["returned"] = filtered.Count,
            },
            ["defaults"] = new JsonObject
            {
                ["planPrimaryPointId"] = McpJson.String(planPrimary, "id"),
                ["highestConfidenceCandidateId"] = McpJson.String(highest, "id"),
                ["currentMainHook"] = tuningDoc?["mainHook"]?.DeepClone(),
                ["note"] = "默认生成会接 plan.json 里 isPrimary=true 的主补丁点；想改成第二候选就取它的 planPointId（或 patch_point 的 id）传给 forge_override 的 mainHook。",
            },
            ["items"] = itemsArray,
        };
        if (warnings.Count > 0)
        {
            payload["warnings"] = ToJsonArray(warnings);
        }

        payload["nextSteps"] = new JsonArray
        {
            "要改主朗读出口：forge_override {mainHook: {\"pointId\": \"<选择的 id>\"}}（可先 dryRun 看 diff）。",
            "改完 tuning.json 后运行 forge_plan 重新出方案（或 forge_run 链式 plan→generate→build→install）。",
        };
        return McpToolResult.Ok(payload);
    }

    private static bool MatchesFilter(JsonObject item, string kindFilter, double minConfidence)
    {
        var confidence = McpJson.Double(item, "confidence") ?? 0;
        if (confidence < minConfidence)
        {
            return false;
        }

        if (kindFilter is "" or "all")
        {
            return true;
        }

        return string.Equals(McpJson.String(item, "kind"), kindFilter, StringComparison.OrdinalIgnoreCase)
               || string.Equals(McpJson.String(item, "textKind"), kindFilter, StringComparison.OrdinalIgnoreCase)
               || string.Equals(McpJson.String(item, "patchKind"), kindFilter, StringComparison.OrdinalIgnoreCase);
    }

    private McpToolResult HandleTuningGet(McpToolArguments args)
    {
        var context = ResolveContext(args, requireGame: false);
        var slug = ResolveSlug(args, context);
        var gameRoot = McpPathGuard.GameRoot(context.Workspace, slug);
        var tuningPath = Path.Combine(gameRoot, TuningStore.FileName);
        var exists = File.Exists(tuningPath);
        var raw = exists ? ReadTextIfExists(tuningPath) : null;
        var document = McpJson.TryParse(raw);
        var validation = new JsonObject { ["ok"] = true };
        if (exists)
        {
            var load = TuningStore.Load(tuningPath);
            validation["ok"] = load.Ok;
            if (!load.Ok && load.Error is not null)
            {
                validation["code"] = load.Error.Code;
                validation["message"] = load.Error.Message;
                validation["suggestion"] = load.Error.Suggestion;
            }
        }

        var payload = new JsonObject
        {
            ["ok"] = true,
            ["tool"] = "forge_tuning_get",
            ["workspace"] = context.Workspace,
            ["game"] = context.Game,
            ["slug"] = slug,
            ["path"] = tuningPath,
            ["exists"] = exists,
            ["validation"] = validation,
            ["example"] = McpJson.TryParse("{\"schemaVersion\":1,\"mainHook\":{\"pointId\":\"hook-001\"}}"),
        };
        if (raw is not null)
        {
            payload["raw"] = raw;
        }

        if (document is not null)
        {
            payload["document"] = document;
        }

        if (document is JsonObject doc && doc["mainHook"] is JsonNode mainHook)
        {
            payload["mainHook"] = mainHook.DeepClone();
        }

        var plan = ReadJsonIfExists(Path.Combine(context.Workspace, "games", slug, PlanDir, "plan.json"));
        if (plan is JsonObject planObject)
        {
            payload["plan"] = BuildPlanSummary(planObject);
        }

        payload["nextSteps"] = new JsonArray
        {
            "要改主朗读出口：forge_override {mainHook:{\"pointId\":\"hook-002\"}}（支持 dryRun 先看 diff）。",
            "要加钩子：forge_override {addHooks:[{\"target\":\"Game.Text:Show\",\"signature\":\"System.Void Game.Text:Show(System.String)\"}]}。",
        };
        return McpToolResult.Ok(payload);
    }

    private McpToolResult HandleOverride(McpToolArguments args)
    {
        var context = ResolveContext(args, requireGame: false);
        var slug = ResolveSlug(args, context);
        var gameRoot = McpPathGuard.GameRoot(context.Workspace, slug);
        var tuningPath = Path.Combine(gameRoot, TuningStore.FileName);
        var dryRun = args.OptionalBool("dryRun") ?? false;
        var mode = (args.OptionalString("mode") ?? "merge").Trim().ToLowerInvariant();
        if (mode is not ("merge" or "replace"))
        {
            throw new McpToolException(ForgeErrorCodes.ArgumentInvalid, $"mode 只支持 merge 或 replace（收到 {mode}）。", "默认 merge；replace 会用传入数组整体替换 addHooks/dropPoints。");
        }

        var strict = args.OptionalBool("strict") ?? false;
        var warnings = new List<(string Code, string Message)>();

        var beforeRaw = File.Exists(tuningPath) ? ReadTextIfExists(tuningPath) : null;
        JsonObject? beforeObj = null;
        if (beforeRaw is not null)
        {
            beforeObj = McpJson.TryParseObject(beforeRaw);
            if (beforeObj is null)
            {
                throw new McpToolException(
                    ForgeErrorCodes.ProfileInvalid,
                    $"现有 tuning.json 不是合法 JSON 对象，拒绝覆盖：{tuningPath}",
                    "先修好该文件（或备份后删除）再重试；MCP 不会悄悄丢掉你的手写内容。");
            }
        }

        var after = beforeObj is null
            ? new JsonObject { ["schemaVersion"] = 1 }
            : (JsonObject)beforeObj.DeepClone();
        var schemaVersion = McpJson.Int(after, "schemaVersion");
        if (schemaVersion is not null && schemaVersion.Value != 1)
        {
            throw new McpToolException(ForgeErrorCodes.ProfileInvalid, $"tuning.json 的 schemaVersion 只支持 1（当前 {schemaVersion}）。", "删掉该字段或改成 1。");
        }

        if (args.Raw.ContainsKey("mainHook"))
        {
            var normalized = NormalizeMainHook(args.Node("mainHook"));
            if (normalized is null)
            {
                after.Remove("mainHook");
            }
            else
            {
                after["mainHook"] = normalized;
            }
        }

        if (args.Raw.ContainsKey("addHooks"))
        {
            var incoming = args.OptionalObjectArray("addHooks", maxItems: 32) ?? new List<JsonObject>();
            var newHooks = new JsonArray();
            for (var i = 0; i < incoming.Count; i++)
            {
                newHooks.Add(NormalizeHook(incoming[i], i));
            }

            after["addHooks"] = mode == "replace" ? newHooks : MergeHooks(after["addHooks"], newHooks);
        }

        var dropProvided = args.Raw.ContainsKey("dropPoints");
        var disabledProvided = args.Raw.ContainsKey("disabledPoints");
        if (dropProvided || disabledProvided)
        {
            var incomingDrop = args.OptionalStringArray("dropPoints", maxItems: 128) ?? new List<string>();
            var incomingDisabled = args.OptionalStringArray("disabledPoints", maxItems: 128) ?? new List<string>();
            if (disabledProvided)
            {
                warnings.Add(("W_DISABLED_POINTS_MERGED", "disabledPoints 已合并进 dropPoints；当前 Core v1 只消费 dropPoints，disabledPoints 仅作为说明字段保留。"));
            }

            var desired = new List<string>();
            if (mode == "merge")
            {
                desired.AddRange(StringList(after["dropPoints"]));
            }

            desired.AddRange(incomingDrop);
            desired.AddRange(incomingDisabled);
            after["dropPoints"] = ToJsonArray(desired.Distinct(StringComparer.Ordinal));
            if (disabledProvided)
            {
                after["disabledPoints"] = ToJsonArray(incomingDisabled.Distinct(StringComparer.Ordinal));
            }
        }

        if (args.Raw.ContainsKey("allowMissingHook"))
        {
            var flag = args.OptionalBool("allowMissingHook") ?? false;
            after["allowMissingHook"] = flag;
            if (flag)
            {
                warnings.Add(("W_ALLOW_MISSING_HOOK_NOT_CONSUMED", "allowMissingHook 已写入 tuning.json；当前 Core 还不消费该字段，真正生效要在 plan/generate/build/install 传 allowMissingHook=true。"));
            }
        }

        if (args.Raw.ContainsKey("extra"))
        {
            var extra = args.OptionalObject("extra");
            if (extra is not null)
            {
                foreach (var (key, value) in extra)
                {
                    if (value is null)
                    {
                        after.Remove(key);
                    }
                    else
                    {
                        after[key] = value.DeepClone();
                    }
                }
            }
        }

        after["schemaVersion"] = 1;

        var plan = ReadJsonIfExists(Path.Combine(context.Workspace, "games", slug, PlanDir, "plan.json"));
        var planIds = new HashSet<string>(StringComparer.Ordinal);
        var planTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (plan?["patchPoints"] is JsonArray planPoints)
        {
            foreach (var point in planPoints)
            {
                var pointId = McpJson.String(point, "id");
                var target = McpJson.String(point, "target");
                if (!string.IsNullOrWhiteSpace(pointId))
                {
                    planIds.Add(pointId);
                }

                if (!string.IsNullOrWhiteSpace(target))
                {
                    planTargets.Add(target);
                }
            }
        }

        if (after["mainHook"] is JsonObject mainHook)
        {
            var pointId = McpJson.String(mainHook, "pointId");
            var target = McpJson.String(mainHook, "target");
            if (!string.IsNullOrWhiteSpace(pointId) && plan is not null && !planIds.Contains(pointId))
            {
                warnings.Add(("W_MAINHOOK_UNKNOWN", $"mainHook.pointId={pointId} 不在 plan.json 的补丁点里；生成时可能报错或被忽略。"));
            }

            if (!string.IsNullOrWhiteSpace(target) && plan is not null && !planTargets.Contains(target))
            {
                warnings.Add(("W_MAINHOOK_TARGET_UNKNOWN", $"mainHook.target={target} 不在 plan.json 的补丁点 target 里。"));
            }
        }

        if (after["addHooks"] is JsonArray addHooks)
        {
            var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var hook in addHooks)
            {
                var target = McpJson.String(hook, "target");
                if (string.IsNullOrWhiteSpace(target))
                {
                    continue;
                }

                if (!seenTargets.Add(target))
                {
                    warnings.Add(("W_ADDHOOK_DUP_TARGET", $"addHooks 里有重复 target：{target}。"));
                }
                else if (plan is not null && !planTargets.Contains(target))
                {
                    warnings.Add(("W_ADDHOOK_TARGET_UNKNOWN", $"addHooks.target={target} 不在 plan.json 的补丁点里（可能需要 allowMissingHook=true）。"));
                }
            }
        }

        if (after["dropPoints"] is JsonArray dropPoints)
        {
            foreach (var item in dropPoints)
            {
                if (item is JsonValue value && value.TryGetValue<string>(out var pointId) && plan is not null && !planIds.Contains(pointId))
                {
                    warnings.Add(("W_DROP_UNKNOWN", $"dropPoints 里的 {pointId} 不在 plan.json 的补丁点里（删除时会被忽略）。"));
                }
            }
        }

        if (strict && warnings.Count > 0)
        {
            throw new McpToolException(
                ForgeErrorCodes.ProfileInvalid,
                "严格模式：tuning.json 有语义告警，未写入。",
                string.Join("；", warnings.Select(w => $"{w.Code} {w.Message}")));
        }

        var afterJson = after.ToJsonString(McpJson.Indented);
        ValidateTuningShape(afterJson);

        var changed = !JsonNode.DeepEquals(beforeObj, after);
        var diff = BuildDiff(beforeObj, after);
        string? backup = null;
        var applied = false;
        var created = beforeObj is null;

        if (changed && !dryRun)
        {
            Directory.CreateDirectory(gameRoot);
            McpPathGuard.EnsureWritable(context.Workspace, tuningPath, "tuning.json");
            if (File.Exists(tuningPath))
            {
                backup = CreateBackup(tuningPath);
            }

            var tempPath = Path.Combine(gameRoot, $".{TuningStore.FileName}.tmp-{Guid.NewGuid():N}");
            File.WriteAllText(tempPath, afterJson, Utf8NoBom);
            File.Move(tempPath, tuningPath, overwrite: true);
            applied = true;
        }

        var payload = new JsonObject
        {
            ["ok"] = true,
            ["tool"] = "forge_override",
            ["workspace"] = context.Workspace,
            ["game"] = context.Game,
            ["slug"] = slug,
            ["path"] = tuningPath,
            ["dryRun"] = dryRun,
            ["mode"] = mode,
            ["strict"] = strict,
            ["changed"] = changed,
            ["created"] = created,
            ["applied"] = applied,
            ["validation"] = new JsonObject { ["ok"] = true, ["message"] = "Core 形状校验通过（TuningStore.Load）。" },
            ["warnings"] = BuildWarnings(warnings),
            ["diff"] = diff,
            ["after"] = after,
        };
        if (backup is not null)
        {
            payload["backup"] = backup;
        }

        if (beforeObj is not null)
        {
            payload["before"] = beforeObj.DeepClone();
        }

        payload["nextSteps"] = dryRun
            ? new JsonArray { "确认 diff 后，去掉 dryRun 再调用一次以真正写入。" }
            : changed
                ? new JsonArray
                {
                    "运行 forge_plan 让新 tuning.json 生效（或 forge_run 链式 plan→generate→build→install）。",
                    "如果 plan 报 mainHook 找不到目标，用 forge_candidates / forge_tuning_get 核对 pointId。",
                }
                : new JsonArray { "tuning.json 内容没有变化，未写盘；如要改字段先确认参数名。" };

        return McpToolResult.Ok(payload);
    }

    // ---------------------------------------------------------------- recon

    private async Task<McpToolResult> HandleReconAsync(McpToolArguments args, CancellationToken cancellationToken)
    {
        var context = ResolveContext(args, requireGame: false);
        var slug = TryResolveSlug(args, context);
        var sections = new JsonObject();

        if (context.Game is not null)
        {
            var detect = await RunCliAsync("forge_detect", BuildBaseArgv("detect", context), _options.ToolTimeoutSeconds, cancellationToken).ConfigureAwait(false);
            sections["detection"] = CompactSection(detect.Payload);
        }
        else
        {
            sections["detection"] = new JsonObject { ["ok"] = false, ["skipped"] = true, ["message"] = "没有 game 参数，跳过引擎识别。" };
        }

        var doctor = await RunCliAsync("forge_doctor", BuildBaseArgv("doctor", context), _options.ToolTimeoutSeconds, cancellationToken).ConfigureAwait(false);
        sections["doctor"] = CompactSection(doctor.Payload);

        var tools = await RunCliAsync("forge_tools_list", new List<string> { "tools", "list", "--json", "--workspace", context.Workspace }, _options.ToolTimeoutSeconds, cancellationToken).ConfigureAwait(false);
        sections["tools"] = CompactSection(tools.Payload);

        sections["workspace"] = ScanWorkspace(context, slug);

        var payload = new JsonObject
        {
            ["ok"] = true,
            ["tool"] = "forge_recon",
            ["workspace"] = context.Workspace,
            ["game"] = context.Game,
            ["slug"] = slug,
            ["sections"] = sections,
            ["nextSteps"] = new JsonArray
            {
                "缺分析产物时：forge_analyze → forge_candidates → forge_plan。",
                "要干预生成：forge_override 改 tuning.json（mainHook/addHooks/dropPoints）后重跑 forge_plan。",
                "要一条龙：forge_run {steps:[...], stopOnError:true}。",
            },
        };
        payload["notes"] = new JsonArray
        {
            "这个工具只读，不会改任何文件。",
            "detect 需要 game；没有 game 时 detection 段会说明跳过原因。",
        };
        return McpToolResult.Ok(payload);
    }

    private static JsonObject ScanWorkspace(ToolContext context, string? slug)
    {
        var workspace = context.Workspace;
        var gamesRoot = Path.Combine(workspace, "games");
        var slugs = new List<string>();
        if (Directory.Exists(gamesRoot))
        {
            slugs.AddRange(Directory.GetDirectories(gamesRoot)
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrWhiteSpace(name) && PathSafety.IsValidSlug(name))
                .Select(name => name!)
                .OrderBy(name => name, StringComparer.Ordinal));
        }

        var result = new JsonObject
        {
            ["workspace"] = workspace,
            ["games"] = ToJsonArray(slugs),
            ["gamesRootExists"] = Directory.Exists(gamesRoot),
        };

        var chosen = slug ?? (slugs.Count == 1 ? slugs[0] : null);
        if (chosen is null)
        {
            result["note"] = slugs.Count == 0
                ? "工作区还没有 games/<slug>/：先 forge_analyze。"
                : "工作区有多个游戏，无法自动选择；在工具参数里传 slug。";
            return result;
        }

        var gameRoot = Path.Combine(gamesRoot, chosen);
        var stages = new JsonObject();
        foreach (var stage in new[] { "00-detect", AnalyzeDir, PlanDir, GenerateDir, "04-build", "05-deploy", VerifyDir })
        {
            var directory = Path.Combine(gameRoot, stage);
            var files = Directory.Exists(directory)
                ? Directory.GetFiles(directory, "*", SearchOption.TopDirectoryOnly).Select(Path.GetFileName).Where(n => n is not null).Select(n => n!).OrderBy(n => n, StringComparer.Ordinal).ToList()
                : new List<string>();
            stages[stage] = new JsonObject { ["exists"] = Directory.Exists(directory), ["files"] = ToJsonArray(files) };
        }

        var analysis = ReadJsonIfExists(Path.Combine(gameRoot, AnalyzeDir, "analysis.json"));
        var plan = ReadJsonIfExists(Path.Combine(gameRoot, PlanDir, "plan.json"));
        var tuning = ReadJsonIfExists(Path.Combine(gameRoot, TuningStore.FileName));
        var analysisSummary = new JsonObject { ["exists"] = analysis is not null };
        if (analysis?["candidates"] is JsonArray candidates)
        {
            analysisSummary["candidates"] = candidates.Count;
        }

        var planSummary = new JsonObject { ["exists"] = plan is not null };
        if (plan is not null)
        {
            if (plan["route"] is JsonNode route)
            {
                planSummary["route"] = route.DeepClone();
            }

            if (plan["patchPoints"] is JsonArray patchPoints)
            {
                planSummary["patchPoints"] = patchPoints.Count;
            }

            if (plan["manualTodo"] is JsonArray manualTodo)
            {
                planSummary["manualTodo"] = manualTodo.Count;
            }
        }

        var tuningSummary = new JsonObject { ["exists"] = tuning is not null };
        if (tuning?["mainHook"] is JsonNode mainHook)
        {
            tuningSummary["mainHook"] = mainHook.DeepClone();
        }

        result["slug"] = chosen;
        result["gameRoot"] = gameRoot;
        result["stages"] = stages;
        result["analysis"] = analysisSummary;
        result["plan"] = planSummary;
        result["tuning"] = tuningSummary;
        result["briefExists"] = File.Exists(Path.Combine(gameRoot, AnalyzeDir, "a11y-brief.json"));
        result["generationExists"] = File.Exists(Path.Combine(gameRoot, GenerateDir, "generation.json"));
        return result;
    }

    // ---------------------------------------------------------------- CLI bridge

    private async Task<McpToolResult> RunCliToolAsync(string toolName, McpToolArguments args, List<string> argv, int defaultTimeoutSeconds, CancellationToken cancellationToken)
    {
        var timeout = ResolveTimeout(args, defaultTimeoutSeconds);
        foreach (var extra in args.BuildExtraArgs())
        {
            argv.Add(extra);
        }

        return await RunCliAsync(toolName, argv, timeout, cancellationToken).ConfigureAwait(false);
    }

    private async Task<McpToolResult> RunCliAsync(string toolName, List<string> argv, int timeoutSeconds, CancellationToken cancellationToken)
    {
        var timeout = Math.Clamp(timeoutSeconds, 1, _options.MaxTimeoutSeconds);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var started = Stopwatch.StartNew();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(TimeSpan.FromSeconds(timeout));
        int exitCode;
        try
        {
            // 进程内执行，不 spawn 子进程；CLI 的单行 JSON envelope 直接从 stdout 解析。
            exitCode = await CliApplication.RunAsync(argv.ToArray(), stdout, stderr, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            var timedOut = !cancellationToken.IsCancellationRequested;
            return CancelledResult(toolName, argv, timeout, started, timedOut);
        }

        started.Stop();
        var stdoutText = stdout.ToString();
        var stderrText = stderr.ToString();
        var envelope = ParseLastJsonLine(stdoutText);
        var ok = envelope is not null
            ? McpJson.Bool(envelope, "ok") == true
            : exitCode == 0;
        var payload = new JsonObject
        {
            ["ok"] = ok,
            ["tool"] = toolName,
            ["command"] = McpJson.String(envelope, "command") ?? (argv.Count > 0 ? argv[0] : ""),
            ["exitCode"] = exitCode,
            ["durationMs"] = (int)started.ElapsedMilliseconds,
            ["argv"] = JsonSerializer.SerializeToNode(argv, McpJson.Compact),
        };
        if (envelope is not null)
        {
            CopyIfPresent(envelope, payload, "code", "message", "suggestion", "details", "data");
        }
        else
        {
            payload["rawOutput"] = true;
            if (payload["message"] is null)
            {
                payload["message"] = exitCode == 0
                    ? "CLI 没有返回 JSON envelope；下面是原始输出。"
                    : "CLI 失败且没有返回 JSON envelope；下面是原始输出。";
            }

            payload["stdout"] = Truncate(stdoutText, StdoutLimit, out var stdoutTruncated);
            if (stdoutTruncated)
            {
                payload["stdoutTruncated"] = true;
            }
        }

        if (!string.IsNullOrWhiteSpace(stderrText))
        {
            payload["stderr"] = Truncate(stderrText, StderrLimit, out var stderrTruncated);
            if (stderrTruncated)
            {
                payload["stderrTruncated"] = true;
            }
        }

        if (_options.Verbose && envelope is not null && !string.IsNullOrWhiteSpace(stderrText))
        {
            payload["stdout"] = Truncate(stdoutText, StdoutLimit, out _);
        }

        return ok ? McpToolResult.Ok(payload) : McpToolResult.Error(payload);
    }

    private static JsonObject? ParseLastJsonLine(string stdoutText)
    {
        var lines = stdoutText.Split('\n');
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var line = lines[i].Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (!line.StartsWith('{'))
            {
                return null;
            }

            return McpJson.TryParseObject(line);
        }

        return null;
    }

    private McpToolResult CancelledResult(string toolName, List<string> argv, int timeoutSeconds, Stopwatch started, bool timedOut)
    {
        started.Stop();
        var payload = new JsonObject
        {
            ["ok"] = false,
            ["tool"] = toolName,
            ["status"] = "cancelled",
            ["command"] = argv.Count > 0 ? argv[0] : "",
            ["timeoutSeconds"] = timeoutSeconds,
            ["durationMs"] = (int)started.ElapsedMilliseconds,
            ["argv"] = JsonSerializer.SerializeToNode(argv, McpJson.Compact),
            ["message"] = timedOut
                ? $"工具执行超时（{timeoutSeconds} 秒），已停止等待。"
                : "工具执行被取消。",
            ["suggestion"] = timedOut
                ? "调大 timeoutSeconds（1–3600），或把长流程拆成多次调用；forge_run 默认 1800 秒。"
                : "如需继续，重新调用该工具。",
        };
        return McpToolResult.Error(payload);
    }

    // ---------------------------------------------------------------- context

    private sealed record ToolContext(string Workspace, string? Game);

    private ToolContext ResolveContext(McpToolArguments args, bool requireGame)
    {
        var workspaceValue = args.OptionalString("workspace") ?? _options.ResolvedWorkspace;
        var workspace = McpPathGuard.ResolveWorkspace(workspaceValue);
        var gameValue = args.OptionalString("game") ?? _options.ResolvedGame;
        string? game = null;
        if (!string.IsNullOrWhiteSpace(gameValue))
        {
            game = McpPathGuard.ResolveGame(gameValue);
            if (!Directory.Exists(game))
            {
                throw new McpToolException(
                    ForgeErrorCodes.ArgumentInvalid,
                    $"游戏目录不存在：{game}",
                    "确认游戏安装目录；也可以重启 serve 时用 --game 指定。");
            }
        }

        if (requireGame && game is null)
        {
            throw new McpToolException(
                ForgeErrorCodes.ArgumentInvalid,
                "缺少 game 参数：这个工具需要游戏安装目录。",
                "传 game=<绝对路径>，或重启 serve 时加 --game <目录>。");
        }

        return new ToolContext(workspace, game);
    }

    private static string ResolveSlug(McpToolArguments args, ToolContext context)
    {
        var slug = TryResolveSlug(args, context);
        if (slug is not null)
        {
            return slug;
        }

        throw new McpToolException(
            ForgeErrorCodes.ArgumentInvalid,
            "无法推断游戏 slug：没有 game 参数，工作区里也没有唯一的 games/<slug>/。",
            "显式传 slug 或 game；或先运行 forge_analyze 生成工作区目录。");
    }

    private static string? TryResolveSlug(McpToolArguments args, ToolContext context)
    {
        var explicitSlug = args.OptionalString("slug");
        if (!string.IsNullOrWhiteSpace(explicitSlug))
        {
            var slug = explicitSlug.Trim();
            if (!PathSafety.IsValidSlug(slug))
            {
                throw new McpToolException(
                    ForgeErrorCodes.ArgumentInvalid,
                    $"非法的 slug：{slug}",
                    "slug 只允许小写字母、数字、点、下划线、短横线，例如 my-game。");
            }

            return slug;
        }

        if (context.Game is not null)
        {
            return PipelineCommands.SlugFrom(context.Game);
        }

        var gamesRoot = Path.Combine(context.Workspace, "games");
        if (Directory.Exists(gamesRoot))
        {
            var slugs = Directory.GetDirectories(gamesRoot)
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrWhiteSpace(name) && PathSafety.IsValidSlug(name))
                .Select(name => name!)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();
            if (slugs.Count == 1)
            {
                return slugs[0];
            }

            if (slugs.Count > 1)
            {
                throw new McpToolException(
                    ForgeErrorCodes.ArgumentInvalid,
                    $"工作区里有多个游戏，无法推断 slug：{string.Join("、", slugs)}",
                    "显式传 slug 或 game 参数。");
            }
        }

        return null;
    }

    private static List<string> BuildBaseArgv(string cliCommand, ToolContext context)
    {
        var argv = new List<string> { cliCommand, "--json", "--workspace", context.Workspace };
        if (context.Game is not null)
        {
            argv.Add("--game");
            argv.Add(context.Game);
        }

        return argv;
    }

    private int ResolveTimeout(McpToolArguments args, int fallbackSeconds) =>
        args.OptionalInt("timeoutSeconds", 1, _options.MaxTimeoutSeconds) ?? fallbackSeconds;

    // ---------------------------------------------------------------- tuning helpers

    private static void ValidateTuningShape(string json)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "gala11y-mcp-validation", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        var tempPath = Path.Combine(tempRoot, TuningStore.FileName);
        try
        {
            File.WriteAllText(tempPath, json, Utf8NoBom);
            var result = TuningStore.Load(tempPath);
            if (!result.Ok)
            {
                throw new McpToolException(
                    ForgeErrorCodes.ProfileInvalid,
                    $"生成的 tuning.json 不能被 Core 接受：{result.Error?.Message}",
                    result.Error?.Suggestion ?? "调整 mainHook/addHooks/dropPoints 后重试。");
            }
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
            catch (IOException)
            {
                // 临时目录清理失败不影响结果。
            }
        }
    }

    private static JsonObject? NormalizeMainHook(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        if (node is JsonValue value)
        {
            if (value.GetValueKind() == JsonValueKind.Null)
            {
                return null;
            }

            if (!value.TryGetValue<string>(out var text))
            {
                throw new McpToolException(ForgeErrorCodes.ArgumentInvalid, "mainHook 必须是字符串或对象。", "例如 \"hook-007\" 或 {\"pointId\":\"hook-007\"}。");
            }

            var trimmed = text.Trim();
            if (trimmed.Length == 0)
            {
                return null;
            }

            return trimmed.Contains(':', StringComparison.Ordinal) || trimmed.Contains('(', StringComparison.Ordinal)
                ? new JsonObject { ["target"] = trimmed }
                : new JsonObject { ["pointId"] = trimmed };
        }

        if (node is JsonObject obj)
        {
            foreach (var (key, _) in obj)
            {
                if (key is not ("pointId" or "target"))
                {
                    throw new McpToolException(ForgeErrorCodes.ArgumentInvalid, $"mainHook 对象只支持 pointId / target（发现 {key}）。", "例如 {\"pointId\":\"hook-007\"} 或 {\"target\":\"Game.Text:Show\"}。");
                }
            }

            var pointId = McpJson.String(obj, "pointId");
            var target = McpJson.String(obj, "target");
            var result = new JsonObject();
            if (!string.IsNullOrWhiteSpace(pointId))
            {
                result["pointId"] = pointId.Trim();
            }

            if (!string.IsNullOrWhiteSpace(target))
            {
                result["target"] = target.Trim();
            }

            return result.Count == 0 ? null : result;
        }

        throw new McpToolException(ForgeErrorCodes.ArgumentInvalid, "mainHook 必须是字符串、对象或 null。", "例如 \"hook-007\" 或 {\"pointId\":\"hook-007\"}。");
    }

    private static JsonObject NormalizeHook(JsonObject item, int index)
    {
        var target = McpJson.String(item, "target");
        var signature = McpJson.String(item, "signature");
        var description = McpJson.String(item, "description");
        if (string.IsNullOrWhiteSpace(target))
        {
            throw new McpToolException(ForgeErrorCodes.ArgumentInvalid, $"addHooks[{index}] 缺少 target。", "target 形如 Game.Text:Show。");
        }

        if (string.IsNullOrWhiteSpace(signature))
        {
            throw new McpToolException(ForgeErrorCodes.ArgumentInvalid, $"addHooks[{index}] 缺少 signature。", "signature 形如 System.Void Game.Text:Show(System.String)。");
        }

        var result = new JsonObject
        {
            ["target"] = target.Trim(),
            ["signature"] = signature.Trim(),
        };
        if (!string.IsNullOrWhiteSpace(description))
        {
            result["description"] = description;
        }

        return result;
    }

    private static JsonArray MergeHooks(JsonNode? existing, JsonArray incoming)
    {
        var merged = new JsonArray();
        if (existing is JsonArray array)
        {
            foreach (var item in array)
            {
                merged.Add(item?.DeepClone());
            }
        }

        foreach (var item in incoming)
        {
            var target = McpJson.String(item, "target");
            var replaced = false;
            for (var i = 0; i < merged.Count; i++)
            {
                var existingTarget = McpJson.String(merged[i], "target");
                if (!string.IsNullOrWhiteSpace(existingTarget) && !string.IsNullOrWhiteSpace(target)
                    && string.Equals(existingTarget, target, StringComparison.OrdinalIgnoreCase))
                {
                    merged[i] = item?.DeepClone();
                    replaced = true;
                    break;
                }
            }

            if (!replaced)
            {
                merged.Add(item?.DeepClone());
            }
        }

        return merged;
    }

    private static JsonObject BuildDiff(JsonNode? beforeNode, JsonObject after)
    {
        var before = beforeNode as JsonObject;
        var added = new JsonArray();
        var removed = new JsonArray();
        var changedFields = new JsonArray();
        foreach (var (key, value) in after)
        {
            if (before is null || !before.TryGetPropertyValue(key, out var oldValue))
            {
                added.Add(key);
            }
            else if (!JsonNode.DeepEquals(oldValue, value))
            {
                changedFields.Add(key);
            }
        }

        if (before is not null)
        {
            foreach (var (key, _) in before)
            {
                if (!after.ContainsKey(key))
                {
                    removed.Add(key);
                }
            }
        }

        var beforeHook = before?["mainHook"];
        var afterHook = after["mainHook"];
        var mainHook = new JsonObject { ["changed"] = !JsonNode.DeepEquals(beforeHook, afterHook) };
        if (beforeHook is not null)
        {
            mainHook["before"] = beforeHook.DeepClone();
        }

        if (afterHook is not null)
        {
            mainHook["after"] = afterHook.DeepClone();
        }

        var beforeTargets = HookTargets(before?["addHooks"]);
        var afterTargets = HookTargets(after["addHooks"]);
        var beforeDrop = StringList(before?["dropPoints"]);
        var afterDrop = StringList(after["dropPoints"]);

        return new JsonObject
        {
            ["changed"] = !JsonNode.DeepEquals(beforeNode, after),
            ["fields"] = new JsonObject
            {
                ["added"] = added,
                ["removed"] = removed,
                ["changedFields"] = changedFields,
            },
            ["mainHook"] = mainHook,
            ["addHooks"] = new JsonObject
            {
                ["before"] = ToJsonArray(beforeTargets),
                ["after"] = ToJsonArray(afterTargets),
                ["added"] = ToJsonArray(afterTargets.Except(beforeTargets, StringComparer.OrdinalIgnoreCase)),
                ["removed"] = ToJsonArray(beforeTargets.Except(afterTargets, StringComparer.OrdinalIgnoreCase)),
            },
            ["dropPoints"] = new JsonObject
            {
                ["before"] = ToJsonArray(beforeDrop),
                ["after"] = ToJsonArray(afterDrop),
                ["added"] = ToJsonArray(afterDrop.Except(beforeDrop, StringComparer.Ordinal)),
                ["removed"] = ToJsonArray(beforeDrop.Except(afterDrop, StringComparer.Ordinal)),
            },
        };
    }

    private static List<string> HookTargets(JsonNode? node)
    {
        var targets = new List<string>();
        if (node is not JsonArray array)
        {
            return targets;
        }

        foreach (var item in array)
        {
            var target = McpJson.String(item, "target");
            if (!string.IsNullOrWhiteSpace(target))
            {
                targets.Add(target);
            }
        }

        return targets;
    }

    private static List<string> StringList(JsonNode? node)
    {
        var values = new List<string>();
        if (node is not JsonArray array)
        {
            return values;
        }

        foreach (var item in array)
        {
            if (item is JsonValue value && value.TryGetValue<string>(out var text) && text is not null)
            {
                values.Add(text);
            }
        }

        return values;
    }

    private static JsonObject BuildWarnings(List<(string Code, string Message)> warnings)
    {
        var array = new JsonArray();
        foreach (var (code, message) in warnings)
        {
            array.Add(new JsonObject { ["code"] = code, ["message"] = message });
        }

        return new JsonObject { ["count"] = warnings.Count, ["items"] = array };
    }

    private static JsonObject BuildPlanSummary(JsonObject plan)
    {
        var summary = new JsonObject();
        if (plan["route"] is JsonNode route)
        {
            summary["route"] = route.DeepClone();
        }

        if (McpJson.Double(plan, "confidence") is double confidence)
        {
            summary["confidence"] = confidence;
        }

        var ids = new JsonArray();
        string? primaryPointId = null;
        if (plan["patchPoints"] is JsonArray patchPoints)
        {
            summary["patchPointCount"] = patchPoints.Count;
            foreach (var point in patchPoints)
            {
                var id = McpJson.String(point, "id");
                if (id is not null)
                {
                    ids.Add(id);
                }

                if (primaryPointId is null && McpJson.Bool(point, "isPrimary") == true)
                {
                    primaryPointId = id;
                }
            }
        }

        summary["availablePointIds"] = ids;
        summary["primaryPointId"] = primaryPointId;
        return summary;
    }

    private static (string? Tier, string? Confidence, string? Signature, int? Callers) ParseEvidence(JsonArray? evidence)
    {
        if (evidence is null)
        {
            return (null, null, null, null);
        }

        var lines = new List<string>();
        foreach (var item in evidence)
        {
            if (item is JsonValue value && value.TryGetValue<string>(out var text))
            {
                lines.Add(text);
            }
        }

        var joined = string.Join('\n', lines);
        string? tier = null;
        string? confidence = null;
        int? callers = null;
        var match = EvidencePattern.Match(joined);
        if (match.Success)
        {
            tier = match.Groups[1].Value;
            confidence = match.Groups[2].Value;
        }

        var callerMatch = CallersPattern.Match(joined);
        if (callerMatch.Success && int.TryParse(callerMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
        {
            callers = count;
        }

        return (tier, confidence, ExtractSignature(joined), callers);
    }

    private static string? ExtractSignature(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        foreach (var line in text.Split('\n'))
        {
            var marker = line.IndexOf("完整签名（Cecil）：", StringComparison.Ordinal);
            var prefixLength = "完整签名（Cecil）：".Length;
            if (marker < 0)
            {
                marker = line.IndexOf("签名：", StringComparison.Ordinal);
                prefixLength = "签名：".Length;
            }

            if (marker < 0)
            {
                continue;
            }

            var signature = line[(marker + prefixLength)..].Trim();
            if (signature.StartsWith('['))
            {
                var bracket = signature.IndexOf(']');
                if (bracket > 0)
                {
                    signature = signature[(bracket + 1)..].Trim();
                }
            }

            if (signature.Length > 0)
            {
                return signature;
            }
        }

        return null;
    }

    private static double NormalizeConfidence(string? confidenceText, double score)
    {
        if (!string.IsNullOrWhiteSpace(confidenceText))
        {
            if (double.TryParse(confidenceText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            {
                return Math.Clamp(parsed, 0, 1);
            }

            var lower = confidenceText.Trim().ToLowerInvariant();
            if (lower.StartsWith("high", StringComparison.Ordinal))
            {
                return 0.85;
            }

            if (lower.StartsWith("medium", StringComparison.Ordinal))
            {
                return 0.6;
            }

            if (lower.StartsWith("low", StringComparison.Ordinal))
            {
                return 0.35;
            }
        }

        return Math.Clamp(score / 100.0, 0, 1);
    }

    private static string CreateBackup(string tuningPath)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var candidate = $"{tuningPath}.bak-{stamp}";
        var index = 1;
        while (File.Exists(candidate))
        {
            candidate = $"{tuningPath}.bak-{stamp}-{index++}";
        }

        File.Copy(tuningPath, candidate, overwrite: false);
        return candidate;
    }

    // ---------------------------------------------------------------- io helpers

    private static string? ReadTextIfExists(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return File.ReadAllText(path, Encoding.UTF8);
        }
        catch (IOException ex)
        {
            throw new McpToolException(ForgeErrorCodes.Io, $"读取文件失败：{path}（{ex.Message}）", "检查文件是否被占用或权限不足。");
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new McpToolException(ForgeErrorCodes.Io, $"没有权限读取文件：{path}（{ex.Message}）", "换一个可读的工作区路径。");
        }
    }

    private static JsonNode? ReadJsonIfExists(string path)
    {
        var raw = ReadTextIfExists(path);
        if (raw is null)
        {
            return null;
        }

        var node = McpJson.TryParse(raw);
        return node;
    }

    private static JsonObject? ReadJsonObjectIfExists(string path) => ReadJsonIfExists(path) as JsonObject;

    private static string Truncate(string text, int limit, out bool truncated)
    {
        if (text.Length <= limit)
        {
            truncated = false;
            return text;
        }

        truncated = true;
        return text[..limit] + $"\n…（已截断，原文共 {text.Length} 字符）";
    }

    private static void CopyIfPresent(JsonObject source, JsonObject target, params string[] properties)
    {
        foreach (var property in properties)
        {
            if (source[property] is JsonNode node)
            {
                target[property] = node.DeepClone();
            }
        }
    }

    private static JsonObject CompactSection(JsonObject payload)
    {
        var section = new JsonObject
        {
            ["ok"] = McpJson.Bool(payload, "ok"),
        };
        CopyIfPresent(payload, section, "exitCode", "code", "message", "suggestion");
        if (payload["data"] is JsonNode data)
        {
            var serialized = data.ToJsonString(McpJson.Compact);
            if (serialized.Length <= ReconSectionLimit)
            {
                section["data"] = data.DeepClone();
            }
            else
            {
                section["dataOmitted"] = true;
                section["dataChars"] = serialized.Length;
            }
        }

        return section;
    }

    private static JsonArray ToJsonArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add(value);
        }

        return array;
    }

    private static JsonObject ErrorPayload(string toolName, string code, string message, string? suggestion = null, string? status = null)
    {
        var payload = new JsonObject
        {
            ["ok"] = false,
            ["tool"] = toolName,
            ["code"] = code,
            ["message"] = message,
        };
        if (!string.IsNullOrWhiteSpace(suggestion))
        {
            payload["suggestion"] = suggestion;
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            payload["status"] = status;
        }

        return payload;
    }

    private static McpToolResult UnknownTool(string toolName) =>
        McpToolResult.Error(ErrorPayload(
            toolName,
            ForgeErrorCodes.ArgumentInvalid,
            $"未知工具：{toolName}。",
            $"可用工具：{string.Join("、", McpToolCatalog.Names)}。"));
}

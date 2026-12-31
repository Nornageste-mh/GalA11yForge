using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GalA11yForge.Adapters;
using GalA11yForge.Build;
using GalA11yForge.Core;
using GalA11yForge.Core.Abstractions;
using GalA11yForge.Core.Generation;
using GalA11yForge.Core.Logging;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Profiles;
using GalA11yForge.Core.Reports;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Tuning;
using GalA11yForge.Core.Transactions;
using GalA11yForge.Core.Workspaces;
using GalA11yForge.Detection;
using GalA11yForge.Detection.Fingerprints;
using GalA11yForge.Detection.RpgMaker;
using GalA11yForge.Detection.Tyrano;
using GalA11yForge.Generators;
using GalA11yForge.Verify;
using GalA11yForge.Verify.Models;
using GalA11yForge.Verify.Reporting;

namespace GalA11yForge.Cli;

/// <summary>
/// analyze / plan / generate 的真实流水线编排。
///
/// <para>
/// 只读游戏目录；只写工作区；未接线的阶段返回明确的 E_NOT_IMPLEMENTED，绝不假成功。
/// 每一步都把结果落到 games/&lt;slug&gt;/0X-stage/*.json，供 GUI 与报告复用。
/// </para>
/// </summary>
internal static partial class PipelineCommands
{
    private sealed class CliFailure : Exception
    {
        public CliFailure(ForgeError error)
            : base(error.Message)
            => Error = error;

        public ForgeError Error { get; }

        public int ExitCode => ExitCodes.FromError(Error);
    }

    private sealed class Resolved
    {
        public required string GameDirectory { get; init; }

        public required string WorkspaceRoot { get; init; }

        public required string Slug { get; init; }

        public required ForgeWorkspace Workspace { get; init; }

        public required GameContext Context { get; init; }

        public required DetectionResult RawDetection { get; init; }

        public required EngineDetection Detection { get; init; }

        public required BuiltInAdapter Adapter { get; init; }

        /// <summary>没有内置适配器的已知引擎，analyze 自动改走 Ghidra 高级分析。</summary>
        public bool AutoAdvanced { get; init; }
    }

    /// <summary>
    /// 0.2.58：--json 模式下 stdout 必须是纯 JSON。
    /// 先把整段输出收进缓冲，再把人类可读行转到 stderr、只把最后一行 JSON 信封写回 stdout。
    /// </summary>
    public static async Task<int> RunAsync(
        CliOptions options,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (!options.Json)
        {
            return await RunCoreAsync(options, stdout, stderr, cancellationToken).ConfigureAwait(false);
        }

        var buffer = new StringWriter();
        var code = await RunCoreAsync(options, buffer, stderr, cancellationToken).ConfigureAwait(false);
        var text = buffer.ToString();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var jsonIndex = -1;
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            if (lines[i].TrimStart().StartsWith("{", StringComparison.Ordinal))
            {
                jsonIndex = i;
                break;
            }
        }

        if (jsonIndex < 0)
        {
            await stdout.WriteAsync(text).ConfigureAwait(false);
            return code;
        }

        for (var i = 0; i < lines.Length; i++)
        {
            if (i == jsonIndex || lines[i].Length == 0)
            {
                continue;
            }

            await stderr.WriteLineAsync(lines[i]).ConfigureAwait(false);
        }

        await stdout.WriteLineAsync(lines[jsonIndex]).ConfigureAwait(false);
        return code;
    }

    private static async Task<int> RunCoreAsync(
        CliOptions options,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var commandText = CommandText(options.Command);

        // --reuse-build 是 install 专属逃生门：先把非法组合挡在 Resolve 之前（不依赖 --game），
        // 保证与 CliApplication 里 --reuse 的校验一样返回 E_ARG_INVALID（退出码 2）。
        var reuseBuildError = ValidateReuseBuild(options);
        if (reuseBuildError is not null)
        {
            return await WriteFailureAsync(reuseBuildError, commandText, stdout, stderr, options.Json).ConfigureAwait(false);
        }

        try
        {
            var resolved = Resolve(options);
            return options.Command switch
            {
                CliCommand.Analyze => await RunAnalyzeAsync(resolved, options, commandText, stdout, stderr, cancellationToken).ConfigureAwait(false),
                CliCommand.Clarify => await RunClarifyAsync(resolved, options, commandText, stdout, stderr, cancellationToken).ConfigureAwait(false),
                CliCommand.Plan => await RunPlanAsync(resolved, options, commandText, stdout, stderr, cancellationToken).ConfigureAwait(false),
                CliCommand.Generate => await RunGenerateAsync(resolved, options, commandText, stdout, stderr, cancellationToken).ConfigureAwait(false),
                CliCommand.Build => await RunBuildAsync(resolved, options, commandText, stdout, stderr, cancellationToken).ConfigureAwait(false),
                CliCommand.Install => await RunInstallAsync(resolved, options, commandText, stdout, stderr, cancellationToken).ConfigureAwait(false),
                CliCommand.Verify => await RunVerifyAsync(resolved, options, commandText, stdout, stderr, cancellationToken).ConfigureAwait(false),
                CliCommand.Report => await RunReportAsync(resolved, options, commandText, stdout, stderr, cancellationToken).ConfigureAwait(false),
                _ => await WriteFailureAsync(
                    ForgeError.Create(
                        ForgeErrorCodes.NotImplemented,
                        $"命令 {commandText} 尚未接线：当前已接通 detect / analyze / plan / generate / build / install / verify / report。",
                        "GUI 在后续里程碑接线。"),
                    commandText,
                    stdout,
                    stderr,
                    options.Json).ConfigureAwait(false),
            };
        }
        catch (CliFailure failure)
        {
            return await WriteFailureAsync(failure.Error, commandText, stdout, stderr, options.Json).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// --reuse-build（别名 --no-regenerate）的用法校验：只给 install 用，且不能和 --reuse 同给
    /// （前者跳过构建直接装已有产物，后者复用生成工程但仍要构建）。返回 null 表示合法。
    /// </summary>
    private static ForgeError? ValidateReuseBuild(CliOptions options)
    {
        if (!options.ReuseBuild)
        {
            return null;
        }

        if (options.Command != CliCommand.Install)
        {
            return ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                $"--reuse-build（--no-regenerate）只能和 install 一起用：{CommandText(options.Command)} 不部署。",
                "直接装已有构建产物：forge install --game <游戏目录> --reuse-build；想让 build 复用已改代码的生成工程：forge build --reuse。");
        }

        if (options.Reuse)
        {
            return ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                "--reuse-build 和 --reuse 不能同时用：前者跳过生成与构建、直接装 04-build 里的产物；后者复用生成工程但仍会重新构建。",
                "只想把已有 DLL 装进游戏：只用 --reuse-build；改完 C# 想重新编译：只用 --reuse。");
        }

        return null;
    }

    private static Resolved Resolve(CliOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.GamePath))
        {
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                $"命令 {CommandText(options.Command)} 需要 --game <游戏目录>。",
                "传入已安装游戏的目录；工具只读该目录，不会写入。"));
        }

        string gameDirectory;
        try
        {
            gameDirectory = Path.GetFullPath(options.GamePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                $"游戏目录不合法：{options.GamePath}。",
                "传入一个有效的目录路径。"));
        }

        if (!Directory.Exists(gameDirectory))
        {
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                $"游戏目录不存在：{gameDirectory}。",
                "检查 --game 指向的安装目录，注意空格与引号。"));
        }

        var workspaceRoot = string.IsNullOrWhiteSpace(options.WorkspacePath)
            ? ForgeWorkspace.DefaultRootPath
            : Path.GetFullPath(options.WorkspacePath);

        var slug = SlugFrom(gameDirectory);
        var workspace = new ForgeWorkspace(workspaceRoot, gameDirectory);

        var ensure = workspace.EnsureCreated();
        if (!ensure.Ok)
        {
            throw new CliFailure(ensure.Error!);
        }

        var layout = workspace.EnsureGameLayout(slug);
        if (!layout.Ok)
        {
            throw new CliFailure(layout.Error!);
        }

        var loadProfile = ProfileStore.LoadPair(workspace.ProfilePath(slug), workspace.OverridesPath(slug));
        if (!loadProfile.Ok)
        {
            throw new CliFailure(loadProfile.Error!);
        }

        var profile = loadProfile.Value ?? new ProfileDocument();
        profile.Slug ??= slug;
        profile.GamePath ??= gameDirectory;
        if (!options.DryRun && !File.Exists(workspace.ProfilePath(slug)))
        {
            ProfileStore.Save(workspace.ProfilePath(slug), profile);
        }

        if (options.OptionOverrides.Count > 0)
        {
            foreach (var pair in options.OptionOverrides)
            {
                profile.Options[pair.Key] = JsonSerializer.SerializeToElement(pair.Value);
            }
        }

        var context = new GameContext
        {
            GameDirectory = gameDirectory,
            Slug = slug,
            WorkspaceRoot = workspaceRoot,
            Profile = profile,
            Advanced = options.Advanced,
            DryRun = options.DryRun,
        };

        DetectionResult raw;
        try
        {
            raw = new EngineDetector().Detect(gameDirectory);
        }
        catch (DirectoryNotFoundException)
        {
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                $"检测时目录已不存在：{gameDirectory}。",
                "确认 --game 路径；本命令不会创建目录。"));
        }
        catch (FingerprintFormatException ex)
        {
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.DependencyMissing,
                $"内置指纹库损坏或版本不兼容：{ex.Message}",
                "重新安装工具或报告缺陷；这是工具自身问题。"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.Io,
                $"读取游戏目录失败：{ex.Message}",
                "检查目录权限；游戏目录必须是可读的本地目录。"));
        }

        var engineId = EngineAliasMap.ToContractId(raw.Family);
        var detection = new EngineDetection
        {
            Family = engineId,
            Version = raw.Primary.Version,
            Bitness = raw.Primary.Bitness,
            Confidence = raw.Confidence,
            Evidence = BuildDetectionEvidence(raw, engineId),
        };

        var autoAdvanced = false;
        var adapter = BuiltInAdapters.Find(engineId);
        if (adapter is null)
        {
            // 没有内置适配器时，analyze --advanced 允许 Ghidra 原生兜底：
            //   - 已识别但没有适配器的引擎（如 kirikiriz）；
            //   - 未识别但根目录确实有 exe 的目录（空目录仍按 E_ENGINE_UNSUPPORTED 处理）。
            var hasRootExecutable = Directory.EnumerateFiles(gameDirectory, "*.exe", SearchOption.TopDirectoryOnly).Any();
            // report 允许无适配器解析：只要有之前 analyze --advanced 留下的产物，就能导出报告。
            // auto 恒允许无适配器解析：它要在能力评估阶段如实报告“没有适配器”，不能在这里直接失败。
            var allowAdapterless = (options.Command == CliCommand.Analyze && options.Advanced)
                || options.Command == CliCommand.Report
                || options.Command == CliCommand.Auto;
            // 已识别的引擎但没有适配器：analyze 不必让用户先知道 --advanced，
            // 直接自动改走 Ghidra 高级分析（只读、诚实产出报告），并在 stderr 说明改道。
            if (!options.Advanced
                && options.Command is CliCommand.Analyze or CliCommand.Report
                && hasRootExecutable)
            {
                autoAdvanced = true;
            }

            if (options.Command == CliCommand.Auto
                || (allowAdapterless && (raw.IsKnown || hasRootExecutable))
                || autoAdvanced)
            {
                adapter = new BuiltInAdapter
                {
                    EngineId = engineId,
                    Name = "Ghidra 原生兜底",
                    Version = "ghidra",
                };
            }
            else
            {
                throw new CliFailure(ForgeError.Create(
                    raw.IsKnown ? ForgeErrorCodes.NotImplemented : ForgeErrorCodes.EngineUnsupported,
                    raw.IsKnown
                        ? $"识别为 {engineId}，但该引擎的适配器尚未接线（当前已内置：{string.Join("、", BuiltInAdapters.EngineIds)}）。"
                        : "未能识别引擎（unknown）；没有可用的分析适配器。",
                    raw.IsKnown
                        ? "该引擎暂无内置适配器：可先用 `analyze --advanced` 跑 Ghidra 静态分析，再用 `report` 导出报告；真正可玩仍需运行时方案或人工分析。也可用 detect --json 查看证据。"
                        : "确认 --game 指向游戏根目录；可运行 detect --json 查看扫描统计与候选。"));
            }
        }

        return new Resolved
        {
            GameDirectory = gameDirectory,
            WorkspaceRoot = workspaceRoot,
            Slug = slug,
            Workspace = workspace,
            Context = context,
            RawDetection = raw,
            Detection = detection,
            Adapter = adapter,
            AutoAdvanced = autoAdvanced,
        };
    }

    private static async Task<int> RunAnalyzeAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var hasAdapterAnalyzer = resolved.Adapter.Analyzer is not null;
        if (resolved.AutoAdvanced && !options.Advanced)
        {
            await stderr.WriteLineAsync(
                "该引擎没有内置适配器，已自动改用 Ghidra 高级分析（只读静态分析；加 --advanced 可显式指定，用 --option ghidra.timeoutSeconds 调整超时）。").ConfigureAwait(false);
        }

        var (analysis, ghidra) = await AnalyzeWithOptionalGhidraAsync(
            resolved,
            options,
            cancellationToken).ConfigureAwait(false);

        var data = new Dictionary<string, object?>
        {
            ["game"] = resolved.GameDirectory,
            ["workspace"] = resolved.Workspace.RootPath,
            ["slug"] = resolved.Slug,
            ["engine"] = resolved.Detection.Family,
            ["engineVersion"] = resolved.Detection.Version,
            ["bitness"] = resolved.Detection.Bitness,
            ["confidence"] = resolved.Detection.Confidence,
            ["candidates"] = DescribeCandidates(analysis),
            ["coverage"] = DescribeCoverage(analysis.Coverage),
            ["risks"] = analysis.Risks,
            ["unverified"] = analysis.Unverified,
            ["controlSurface"] = new
            {
                controls = analysis.ControlSurface.Controls.Count,
                bindings = analysis.ControlSurface.Bindings.Count,
                include = analysis.ControlSurface.Navigation.Count(n => n.Suggest == "include"),
                review = analysis.ControlSurface.Navigation.Count(n => n.Suggest == "review"),
                record = analysis.ControlSurface.Navigation.Count(n => n.Suggest == "record"),
            },
            ["keyboard"] = new
            {
                bindings = analysis.Keyboard.Bindings.Count,
                occupiedKeys = analysis.Keyboard.OccupiedKeys.Count,
                engineDefaults = analysis.Keyboard.EngineDefaults.Count,
                unscannable = analysis.Keyboard.Unscannable.Count,
            },
            ["brief"] = options.DryRun
                ? null
                : Path.Combine(resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Analyze), A11yBriefWriter.MarkdownFileName),
            ["autoAdvanced"] = resolved.AutoAdvanced,
            ["dryRun"] = options.DryRun,
        };

        if (ghidra is not null)
        {
            data["ghidra"] = ghidra.Section;
        }

        var high = analysis.Candidates.Count(c => c.Score >= 70);
        var medium = analysis.Candidates.Count(c => c.Score is >= 50 and < 70);
        var low = analysis.Candidates.Count(c => c.Score < 50);
        var analyzeSummary = ghidra is { HardFailure: true } && !hasAdapterAnalyzer
            ? $"[部分完成] 分析未完成：{analysis.Candidates.Count} 个文本候选（Ghidra 高级分析失败，结果不完整）。"
            : $"[完成] 分析完成：{analysis.Candidates.Count} 个文本候选（高 {high} / 中 {medium} / 低 {low}）。";
        await stdout.WriteLineAsync(analyzeSummary).ConfigureAwait(false);
        await stdout.WriteLineAsync(
            $"  引擎：{resolved.Detection.Family} {resolved.Detection.Version ?? "版本未识别"}（{DescribeBitness(resolved.Detection.Bitness)}，置信度 {resolved.Detection.Confidence:P0}）").ConfigureAwait(false);
        if (ghidra is not null)
        {
            await stdout.WriteLineAsync($"  [高级分析] {ghidra.HumanLine}").ConfigureAwait(false);
        }

        await stdout.WriteLineAsync(
            $"  覆盖：{analysis.Coverage.Covered.Count} 条 / 未覆盖 {analysis.Coverage.NotCovered.Count} 条 / 人工待办 {analysis.Coverage.ManualTodo.Count} 条 / 未验证 {analysis.Unverified.Count} 条").ConfigureAwait(false);
        if (analysis.ControlSurface.Controls.Count > 0)
        {
            var includeCount = analysis.ControlSurface.Navigation.Count(n => n.Suggest == "include");
            var reviewCount = analysis.ControlSurface.Navigation.Count(n => n.Suggest == "review");
            await stdout.WriteLineAsync(
                $"  控件面：{analysis.ControlSurface.Controls.Count} 个控件 / {analysis.ControlSurface.Bindings.Count} 条绑定（导航建议 include {includeCount}、review {reviewCount}）").ConfigureAwait(false);
        }
        if (analysis.Keyboard.Bindings.Count > 0 || analysis.Keyboard.Unscannable.Count > 0)
        {
            await stdout.WriteLineAsync(
                $"  键盘占用：{analysis.Keyboard.Bindings.Count} 条绑定 / {analysis.Keyboard.OccupiedKeys.Count} 个键（引擎默认 {analysis.Keyboard.EngineDefaults.Count} 个、静态不可读 {analysis.Keyboard.Unscannable.Count} 处）").ConfigureAwait(false);
        }
        foreach (var candidate in analysis.Candidates.OrderByDescending(c => c.Score).Take(8))
        {
            await stdout.WriteLineAsync($"    {candidate.Id} {candidate.Kind.ToString().ToLowerInvariant()} {candidate.Score:F0} 分  {candidate.Source}").ConfigureAwait(false);
        }

        if (!options.DryRun)
        {
            var analyzeDir = resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Analyze);
            await stdout.WriteLineAsync($"  输出：{Path.Combine(analyzeDir, "analysis.json")}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"  简报：{Path.Combine(analyzeDir, A11yBriefWriter.MarkdownFileName)}（其它候选/控件/绑定/导航建议，给 AI 与人工用）").ConfigureAwait(false);
        }

        if (ghidra is { HardFailure: true })
        {
            if (!hasAdapterAnalyzer)
            {
                var error = ForgeError.Create(
                    ghidra.ErrorCode ?? ForgeErrorCodes.Partial,
                    ghidra.ErrorMessage ?? "Ghidra 高级分析失败。",
                    ghidra.Suggestion);
                return await WriteFailureAsync(error, commandText, stdout, stderr, options.Json, data).ConfigureAwait(false);
            }

            await stderr.WriteLineAsync(
                $"[警告] 高级分析未完成：{ghidra.ErrorMessage} 适配器结果仍然有效，但原生候选缺失。").ConfigureAwait(false);
        }

        return await WriteSuccessAsync(commandText, $"分析完成：{analysis.Candidates.Count} 个候选。", data, stdout, stderr, options.Json).ConfigureAwait(false);
    }

    /// <summary>
    /// clarify：生成/更新澄清表。问题目录由本次分析结果生成（带自动探测值与保守默认），
    /// 答案存 games/&lt;slug&gt;/clarify.json；AffectsAnalysis 的答案会合并进本次 analysis 并立即重写，
    /// 这样同一轮的 brief 也不会给出互相矛盾的键盘面。
    /// </summary>
    private static async Task<int> RunClarifyAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var analysis = await AnalyzeAsync(resolved, options, cancellationToken).ConfigureAwait(false);

        var existing = ClarificationStore.TryLoad(resolved.Workspace, resolved.Slug, out var loadWarning);
        if (loadWarning is not null)
        {
            await stderr.WriteLineAsync("[注意] " + loadWarning).ConfigureAwait(false);
        }

        var sheet = ClarificationCatalog.Build(analysis, resolved.Slug);
        if (existing is not null)
        {
            foreach (var pair in existing.Answers)
            {
                if (pair.Value.Confirmed)
                {
                    sheet.Answers[pair.Key] = pair.Value;
                }
            }
        }

        foreach (var raw in options.ClarificationAnswers)
        {
            var eq = raw.IndexOf('=');
            if (eq <= 0 || eq == raw.Length - 1)
            {
                throw new CliFailure(ForgeError.Create(
                    ForgeErrorCodes.ArgumentInvalid,
                    $"澄清答案格式错误：{raw}。",
                    "用 --answer id=值，例如 --answer full-keyboard=是。"));
            }

            ApplyClarificationAnswer(sheet, raw[..eq].Trim(), raw[(eq + 1)..].Trim());
        }

        if (options.Interactive && !options.Json)
        {
            await stdout.WriteLineAsync("逐题澄清：输入答案回车；空行或 s 跳过，q 结束。答案会立即保存。").ConfigureAwait(false);
            foreach (var question in sheet.Questions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!question.NeedsUser)
                {
                    continue;
                }

                await stdout.WriteLineAsync($"[{question.Id}] {question.Text}").ConfigureAwait(false);
                if (question.DetectedValue is not null)
                {
                    await stdout.WriteLineAsync($"  探测值：{question.DetectedValue}").ConfigureAwait(false);
                }

                if (question.Options.Count > 0)
                {
                    await stdout.WriteLineAsync($"  可选：{string.Join(" / ", question.Options)}").ConfigureAwait(false);
                }

                var line = Console.ReadLine();
                if (line is null || string.Equals(line.Trim(), "q", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line) || string.Equals(line.Trim(), "s", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                ApplyClarificationAnswer(sheet, question.Id, line.Trim());
                var interactiveSave = ClarificationStore.Save(resolved.Workspace, resolved.Slug, sheet);
                if (!interactiveSave.Ok)
                {
                    throw new CliFailure(interactiveSave.Error!);
                }
            }
        }

        ClarificationMerger.ApplyToAnalysis(analysis, sheet);
        if (!options.DryRun)
        {
            WriteStage(resolved, PipelineStage.Analyze, "analysis.json", analysis, false);
            A11yBriefWriter.Write(analysis, resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Analyze));
        }

        sheet.DerivedNotes = BuildClarificationNotes(sheet);
        var save = ClarificationStore.Save(resolved.Workspace, resolved.Slug, sheet);
        if (!save.Ok)
        {
            throw new CliFailure(save.Error!);
        }

        var path = ClarificationStore.PathFor(resolved.Workspace, resolved.Slug);
        var answered = sheet.Questions.Count(question => sheet.IsAnswered(question.Id));
        var unanswered = sheet.Questions.Where(question => !sheet.IsAnswered(question.Id)).Select(question => question.Id).ToList();
        var data = new Dictionary<string, object?>
        {
            ["game"] = resolved.GameDirectory,
            ["workspace"] = resolved.Workspace.RootPath,
            ["slug"] = resolved.Slug,
            ["path"] = path,
            ["total"] = sheet.Questions.Count,
            ["answered"] = answered,
            ["unanswered"] = unanswered,
            ["questions"] = sheet.Questions.Select(question => new
            {
                id = question.Id,
                text = question.Text,
                options = question.Options,
                detectedValue = question.DetectedValue,
                defaultValue = question.DefaultValue,
                effect = question.Effect.ToString(),
                impact = question.Impact,
                answered = sheet.IsAnswered(question.Id),
                answer = sheet.Answers.TryGetValue(question.Id, out var answer) ? answer.Value : null,
            }).ToList(),
            ["derivedNotes"] = sheet.DerivedNotes,
            ["dryRun"] = options.DryRun,
        };

        await stdout.WriteLineAsync($"[完成] 澄清表：{path}（{answered}/{sheet.Questions.Count} 已确认）。").ConfigureAwait(false);
        foreach (var question in sheet.Questions)
        {
            var mark = sheet.IsAnswered(question.Id) ? "✓" : "…";
            await stdout.WriteLineAsync($"  {mark} [{question.Id}] {question.Text}").ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(question.DetectedValue))
            {
                await stdout.WriteLineAsync($"      探测值：{question.DetectedValue}").ConfigureAwait(false);
            }

            if (question.Options.Count > 0)
            {
                await stdout.WriteLineAsync($"      可选：{string.Join(" / ", question.Options)}").ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(question.Impact))
            {
                await stdout.WriteLineAsync($"      影响：{question.Impact}").ConfigureAwait(false);
            }
        }

        await stdout.WriteLineAsync("  记录答案：forge clarify --game <目录> --answer <id>=<值>（可重复）；或 --interactive 逐题询问。").ConfigureAwait(false);
        return await WriteSuccessAsync(
            commandText,
            $"澄清表就绪：{answered}/{sheet.Questions.Count} 已确认。",
            data,
            stdout,
            stderr,
            options.Json).ConfigureAwait(false);
    }

    private static void ApplyClarificationAnswer(ClarificationSheet sheet, string questionId, string value)
    {
        var applied = ClarificationStore.ApplyAnswer(sheet, questionId, value);
        if (!applied.Ok)
        {
            throw new CliFailure(applied.Error!);
        }
    }

    private static List<string> BuildClarificationNotes(ClarificationSheet sheet)
    {
        var notes = new List<string>
        {
            "答案存在 games/<slug>/clarify.json；不确定的答案不会被当成确认。",
            "标 AffectsAnalysis 的答案会在下次 analyze 时合并；标 ManualTodo 的会出现在 plan 的人工待办里。",
        };
        notes.AddRange(ClarificationMerger.BuildDerivedNotes(sheet));
        return notes;
    }

    private static async Task<int> RunPlanAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var analysis = await AnalyzeAsync(resolved, options, cancellationToken).ConfigureAwait(false);
        var (plan, tuning) = await PlanAsync(resolved, options, analysis, stdout, cancellationToken).ConfigureAwait(false);
        await WarnIfNoTextHooksAsync(plan, stderr).ConfigureAwait(false);
        await WarnIfNoDialogueEntryAsync(plan, stderr).ConfigureAwait(false);

        var voiceWarning = JapaneseVoiceNotice.ShouldWarn(
            GalA11yForge.Core.Tools.VoiceProbe.Probe().HasJapanese,
            analysis.Candidates.SelectMany(candidate => candidate.Evidence));
        if (voiceWarning)
        {
            await stderr.WriteLineAsync("[注意] " + JapaneseVoiceNotice.Text).ConfigureAwait(false);
        }

        var data = new Dictionary<string, object?>
        {
            ["japaneseVoiceMissing"] = voiceWarning,
            ["engine"] = resolved.Detection.Family,
            ["slug"] = resolved.Slug,
            ["route"] = RouteWire(plan.Route),
            ["confidence"] = plan.Confidence,
            ["patchPoints"] = plan.PatchPoints,
            ["artifacts"] = plan.Artifacts,
            ["risks"] = plan.Risks,
            ["manualTodo"] = plan.ManualTodo,
            ["noDialogueEntry"] = PlanQualityInspector.HasNoDialogueEntryRisk(plan),
            ["tuning"] = tuning,
            ["dryRun"] = options.DryRun,
        };

        await stdout.WriteLineAsync(
            $"[完成] 补丁方案：route={RouteWire(plan.Route)}，{plan.PatchPoints.Count} 个补丁点，{plan.Artifacts.Count} 个生成物。").ConfigureAwait(false);
        await stdout.WriteLineAsync(
            $"  目标：{plan.Target.Engine} {plan.Target.EngineVersion ?? "版本未识别"}（{DescribeBitness(plan.Target.Bitness)}），规划置信度 {plan.Confidence:P0}").ConfigureAwait(false);
        foreach (var point in plan.PatchPoints.Take(8))
        {
            await stdout.WriteLineAsync($"    {point.Id} {point.Kind.ToString().ToLowerInvariant()} {point.Confidence:P0}  {point.Target}").ConfigureAwait(false);
        }

        if (plan.ManualTodo.Count > 0)
        {
            await stdout.WriteLineAsync($"  人工待办：{plan.ManualTodo.Count} 条（阻断 {plan.ManualTodo.Count(t => t.Blocking)} 条）").ConfigureAwait(false);
        }

        if (plan.Risks.Count > 0)
        {
            await stdout.WriteLineAsync($"  风险：{plan.Risks.Count} 条（高风险 {plan.Risks.Count(r => r.Severity == RiskSeverity.High)} 条）").ConfigureAwait(false);
            foreach (var risk in plan.Risks.Where(r => r.Severity == RiskSeverity.High).Take(3))
            {
                await stdout.WriteLineAsync($"    [{risk.Id}] {risk.Description}").ConfigureAwait(false);
            }
        }

        if (!options.DryRun)
        {
            await stdout.WriteLineAsync($"  输出：{Path.Combine(resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Plan), "plan.json")}").ConfigureAwait(false);
        }

        return await WriteSuccessAsync(commandText, $"方案完成：{plan.PatchPoints.Count} 个补丁点。", data, stdout, stderr, options.Json).ConfigureAwait(false);
    }

    private static async Task<int> RunGenerateAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var analysis = await AnalyzeAsync(resolved, options, cancellationToken).ConfigureAwait(false);
        var (plan, _) = await PlanAsync(resolved, options, analysis, stdout, cancellationToken).ConfigureAwait(false);
        await WarnIfNoTextHooksAsync(plan, stderr).ConfigureAwait(false);
        await WarnIfNoDialogueEntryAsync(plan, stderr).ConfigureAwait(false);

        var outputDirectory = ResolveGenerationDirectory(resolved, options);

        if (options.DryRun)
        {
            var dryData = new Dictionary<string, object?>
            {
                ["engine"] = resolved.Detection.Family,
                ["route"] = RouteWire(plan.Route),
                ["outputDirectory"] = outputDirectory,
                ["artifacts"] = plan.Artifacts,
                ["dryRun"] = true,
            };
            await stdout.WriteLineAsync($"[完成] dry-run：已得到方案，未写任何文件（计划 {plan.Artifacts.Count} 个生成物）。").ConfigureAwait(false);
            return await WriteSuccessAsync(commandText, "dry-run 完成，未写文件。", dryData, stdout, stderr, options.Json).ConfigureAwait(false);
        }

        // generate 也会覆盖 03-generate：和 build/install 一样，手改必须有明确交代。
        // generate 没有 --reuse，提示语会引导到 build --reuse / install --reuse。
        // A1：先快照 Hooks/User/（用户钩子），生成后原样恢复，重新生成不会丢掉它们。
        var generation = await GenerateFreshAsync(
            resolved,
            options,
            plan,
            outputDirectory,
            generateCommand: true,
            stdout,
            cancellationToken).ConfigureAwait(false);
        WriteStage(resolved, PipelineStage.Generate, "generation.json", generation, options.DryRun);

        var files = CountGeneratedFiles(generation);
        // F-3：generation.json 是生成记录、不在 artifacts 里，但目录里确实多这一个文件；
        // 输出口径改成“补丁文件数 + generation.json”，避免用户数目录时发现少算一个。
        var artifactFiles = generation.Artifacts.Count;
        var totalFiles = artifactFiles > 0 ? artifactFiles + 1 : files;
        var data = new Dictionary<string, object?>
        {
            ["engine"] = resolved.Detection.Family,
            ["route"] = RouteWire(plan.Route),
            ["projectDirectory"] = generation.ProjectDirectory,
            ["artifacts"] = generation.Artifacts,
            ["artifactFiles"] = artifactFiles,
            ["files"] = totalFiles,
            ["metadata"] = generation.Metadata,
        };

        await stdout.WriteLineAsync(
            $"[完成] 已生成补丁工程 Demo：{generation.ProjectDirectory}（{artifactFiles} 个补丁文件 + generation.json，共 {totalFiles} 个文件）。").ConfigureAwait(false);
        foreach (var artifact in generation.Artifacts.Take(10))
        {
            await stdout.WriteLineAsync($"    {artifact.RelativePath}  {artifact.Description ?? string.Empty}").ConfigureAwait(false);
        }

        if (IsRpgMaker(resolved))
        {
            await stdout.WriteLineAsync("  下一步：forge install（RPG Maker 是 JS 插件，不需要 build）→ forge verify。").ConfigureAwait(false);
        }
        else if (IsTyrano(resolved))
        {
            await stdout.WriteLineAsync("  下一步：forge install（TyranoScript 是 JS 注入，不需要 build）→ forge verify。").ConfigureAwait(false);
        }
        else if (IsHtmlScriptEngine(resolved))
        {
            await stdout.WriteLineAsync($"  下一步：forge install（{resolved.Detection.Family} 是纯 JS 注入，不需要 build）→ forge verify。").ConfigureAwait(false);
        }
        else
        {
            await stdout.WriteLineAsync("  下一步：forge build（Unity Mono 需要 BepInEx 离线包）→ forge install → forge verify。").ConfigureAwait(false);
        }

        return await WriteSuccessAsync(
            commandText,
            $"生成完成：{artifactFiles} 个补丁文件 + generation.json（共 {totalFiles} 个文件）。",
            data,
            stdout,
            stderr,
            options.Json).ConfigureAwait(false);
    }

    private static string ResolveGenerationDirectory(Resolved resolved, CliOptions options)
        => string.IsNullOrWhiteSpace(options.OutputPath)
            ? resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Generate)
            : Path.GetFullPath(options.OutputPath);

    private static async Task<GenerationResult> GenerateProjectAsync(
        Resolved resolved,
        CliOptions options,
        PatchPlan plan,
        string outputDirectory,
        CancellationToken cancellationToken)
    {
        var generator = resolved.Adapter.Generator ?? throw new CliFailure(ForgeError.Create(
            ForgeErrorCodes.NotImplemented,
            $"引擎 {resolved.Detection.Family} 的生成器尚未接线。",
            "当前可用：Ren'Py。"));

        var generated = await generator.GenerateAsync(resolved.Context, plan, outputDirectory, cancellationToken).ConfigureAwait(false);
        if (!generated.Ok || generated.Value is null)
        {
            throw new CliFailure(generated.Error ?? ForgeError.Create(
                ForgeErrorCodes.Internal,
                "生成失败但没有错误信息。",
                null));
        }

        return generated.Value;
    }

    private static int CountGeneratedFiles(GenerationResult generation)
        => generation.Artifacts.Count > 0
            ? generation.Artifacts.Count
            : (Directory.Exists(generation.ProjectDirectory)
                ? Directory.GetFiles(generation.ProjectDirectory, "*", SearchOption.AllDirectories).Length
                : 0);

    private static async Task<int> RunBuildAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var analysis = await AnalyzeAsync(resolved, options, cancellationToken).ConfigureAwait(false);
        var (plan, _) = await PlanAsync(resolved, options, analysis, stdout, cancellationToken).ConfigureAwait(false);
        await WarnIfNoTextHooksAsync(plan, stderr).ConfigureAwait(false);
        await WarnIfNoDialogueEntryAsync(plan, stderr).ConfigureAwait(false);
        EnsureLoaderCompat(resolved, stderr);

        if (options.DryRun)
        {
            var dryData = new Dictionary<string, object?>
            {
                ["engine"] = resolved.Detection.Family,
                ["route"] = RouteWire(plan.Route),
                ["artifacts"] = plan.Artifacts,
                ["reuse"] = options.Reuse,
                ["dryRun"] = true,
            };
            await stdout.WriteLineAsync("[完成] dry-run：分析与方案已完成；未生成、未构建。").ConfigureAwait(false);
            return await WriteSuccessAsync(commandText, "dry-run 完成，未构建。", dryData, stdout, stderr, options.Json).ConfigureAwait(false);
        }

        if (IsRpgMaker(resolved))
        {
            // RPG Maker 是纯 JS 插件：没有 dotnet 构建步骤。这里必须“成功跳过”而不是报未实现，
            // 也不能静默——阶段文件、stdout 与 --json 都要写清楚 skipped=js-plugin-no-build。
            var rpgGeneration = await PrepareGenerationAsync(resolved, options, plan, stdout, cancellationToken).ConfigureAwait(false);
            var skippedBuild = CreateRpgMakerSkippedBuild(rpgGeneration);
            WriteStage(resolved, PipelineStage.Build, "build.json", skippedBuild, options.DryRun);

            var rpgBuildData = new Dictionary<string, object?>
            {
                ["engine"] = resolved.Detection.Family,
                ["reused"] = options.Reuse,
                ["skipped"] = "js-plugin-no-build",
                ["buildMode"] = RpgMakerGenerator.BuildMode,
                ["outputDirectory"] = skippedBuild.OutputDirectory,
                ["artifacts"] = skippedBuild.Artifacts,
                ["note"] = "RPG Maker 是纯 JS 插件：没有 dotnet 构建步骤，直接 forge install。",
            };
            await stdout.WriteLineAsync("[完成] 构建已跳过（skipped: js-plugin-no-build）：RPG Maker 是纯 JS 插件，不需要 dotnet 构建。").ConfigureAwait(false);
            foreach (var artifact in skippedBuild.Artifacts.Take(10))
            {
                await stdout.WriteLineAsync($"    {artifact}").ConfigureAwait(false);
            }

            await stdout.WriteLineAsync("  下一步：forge install → forge verify（朗读要用 --speech-log 验证）。").ConfigureAwait(false);
            return await WriteSuccessAsync(commandText, "构建已跳过（skipped: js-plugin-no-build）：JS 插件无需构建。", rpgBuildData, stdout, stderr, options.Json).ConfigureAwait(false);
        }

        if (IsTyrano(resolved))
        {
            // TyranoScript 是 NW.js 纯 JS 注入：同样没有 dotnet 构建步骤，必须显式“成功跳过”。
            var tyranoGeneration = await PrepareGenerationAsync(resolved, options, plan, stdout, cancellationToken).ConfigureAwait(false);
            var tyranoSkippedBuild = CreateTyranoSkippedBuild(tyranoGeneration);
            WriteStage(resolved, PipelineStage.Build, "build.json", tyranoSkippedBuild, options.DryRun);

            var tyranoBuildData = new Dictionary<string, object?>
            {
                ["engine"] = resolved.Detection.Family,
                ["reused"] = options.Reuse,
                ["skipped"] = "js-plugin-no-build",
                ["buildMode"] = TyranoGenerator.BuildMode,
                ["outputDirectory"] = tyranoSkippedBuild.OutputDirectory,
                ["artifacts"] = tyranoSkippedBuild.Artifacts,
                ["note"] = "TyranoScript 是纯 JS 注入：没有 dotnet 构建步骤，直接 forge install。",
            };
            await stdout.WriteLineAsync("[完成] 构建已跳过（skipped: js-plugin-no-build）：TyranoScript 是纯 JS 注入，不需要 dotnet 构建。").ConfigureAwait(false);
            foreach (var artifact in tyranoSkippedBuild.Artifacts.Take(10))
            {
                await stdout.WriteLineAsync($"    {artifact}").ConfigureAwait(false);
            }

            await stdout.WriteLineAsync("  下一步：forge install → forge verify（朗读要用 --speech-log 验证）。").ConfigureAwait(false);
            return await WriteSuccessAsync(commandText, "构建已跳过（skipped: js-plugin-no-build）：JS 插件无需构建。", tyranoBuildData, stdout, stderr, options.Json).ConfigureAwait(false);
        }

        if (IsHtmlScriptEngine(resolved))
        {
            var htmlGen = await PrepareGenerationAsync(resolved, options, plan, stdout, cancellationToken).ConfigureAwait(false);
            var htmlSkippedBuild = CreateHtmlScriptSkippedBuild(resolved, htmlGen);
            WriteStage(resolved, PipelineStage.Build, "build.json", htmlSkippedBuild, options.DryRun);
            var htmlBuildData = new Dictionary<string, object?>
            {
                ["engine"] = resolved.Detection.Family,
                ["reused"] = options.Reuse,
                ["skipped"] = "js-plugin-no-build",
                ["outputDirectory"] = htmlSkippedBuild.OutputDirectory,
                ["artifacts"] = htmlSkippedBuild.Artifacts,
                ["note"] = $"{resolved.Detection.Family} 是纯 JS 注入：没有 dotnet 构建步骤，直接 forge install。",
            };
            await stdout.WriteLineAsync($"[完成] 构建已跳过（skipped: js-plugin-no-build）：{resolved.Detection.Family} 是纯 JS 注入，不需要 dotnet 构建。").ConfigureAwait(false);
            return await WriteSuccessAsync(commandText, "构建已跳过（skipped: js-plugin-no-build）：JS 插件无需构建。", htmlBuildData, stdout, stderr, options.Json).ConfigureAwait(false);
        }

        var isIl2Cpp = IsUnityIl2Cpp(resolved);
        if (resolved.Adapter.Builder is null && !IsUnityMono(resolved) && !isIl2Cpp)
        {
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.NotImplemented,
                $"引擎 {resolved.Detection.Family} 没有 dotnet 构建器（Ren'Py 走覆盖层部署，不需要编译）。",
                "Ren'Py 路线请用 install（覆盖层安装已接）；Unity Mono 用 build。"));
        }

        if (isIl2Cpp && resolved.Adapter.RequiresIl2CppInterop)
        {
            // 前置闸门：没有 BepInEx/interop 就没有 Il2CppInterop 引用，构建必失败；
            // 与其让 dotnet 报一堆 CS0246，不如在这里给可执行指引（E_DEPENDENCY_MISSING）。
            var interop = Il2CppInteropProbe.RequireForBuild(resolved.GameDirectory);
            if (!interop.Ok || interop.Value is null)
            {
                throw new CliFailure(interop.Error!);
            }

            await stdout.WriteLineAsync(
                $"[准备] IL2CPP interop 就绪：{interop.Value.InteropAssemblyCount} 个 DLL / {interop.Value.InteropTotalBytes:N0} B（{interop.Value.InteropDirectory}）。").ConfigureAwait(false);
        }

        var buildGeneration = await PrepareGenerationAsync(resolved, options, plan, stdout, cancellationToken).ConfigureAwait(false);
        var build = await BuildOnceAsync(resolved, options, buildGeneration, cancellationToken).ConfigureAwait(false);
        WriteStage(resolved, PipelineStage.Build, "build.json", build, options.DryRun);

        var data = new Dictionary<string, object?>
        {
            ["engine"] = resolved.Detection.Family,
            ["reused"] = options.Reuse,
            ["outputDirectory"] = build.OutputDirectory,
            ["artifacts"] = build.Artifacts,
            ["logPath"] = build.LogPath,
            ["metadata"] = build.Metadata,
        };

        await stdout.WriteLineAsync($"[完成] 构建完成：{build.OutputDirectory}（{build.Artifacts.Count} 个产物）。").ConfigureAwait(false);
        foreach (var artifact in build.Artifacts.Take(10))
        {
            await stdout.WriteLineAsync($"    {artifact}").ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(build.LogPath))
        {
            await stdout.WriteLineAsync($"  日志：{build.LogPath}").ConfigureAwait(false);
        }

        await stdout.WriteLineAsync("  下一步：forge install（需要 BepInEx 离线包）→ forge verify。").ConfigureAwait(false);
        return await WriteSuccessAsync(commandText, $"构建完成：{build.Artifacts.Count} 个产物。", data, stdout, stderr, options.Json).ConfigureAwait(false);
    }

    private static async Task<int> RunInstallAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        // --reuse-build 逃生门：完全跳过 analyze/plan/generate/build，直接部署已有构建产物。
        // 放在最前面，连 detect/profile 写入都省掉；只依赖 04-build/build.json（或 work/build-*）。
        if (options.ReuseBuild)
        {
            return await RunInstallReusedBuildAsync(resolved, options, commandText, stdout, stderr, cancellationToken).ConfigureAwait(false);
        }

        var analysis = await AnalyzeAsync(resolved, options, cancellationToken).ConfigureAwait(false);
        var (plan, _) = await PlanAsync(resolved, options, analysis, stdout, cancellationToken).ConfigureAwait(false);
        await WarnIfNoTextHooksAsync(plan, stderr).ConfigureAwait(false);
        await WarnIfNoDialogueEntryAsync(plan, stderr).ConfigureAwait(false);
        EnsureLoaderCompat(resolved, stderr);

        if (options.DryRun)
        {
            var dryData = new Dictionary<string, object?>
            {
                ["engine"] = resolved.Detection.Family,
                ["route"] = RouteWire(plan.Route),
                ["reuse"] = options.Reuse,
                ["dryRun"] = true,
                ["note"] = "dry-run 不生成、不构建、不写游戏目录。",
            };
            await stdout.WriteLineAsync("[完成] dry-run：只做到方案；未生成、未构建、未写游戏目录。").ConfigureAwait(false);
            return await WriteSuccessAsync(commandText, "dry-run 完成，未部署。", dryData, stdout, stderr, options.Json).ConfigureAwait(false);
        }

        // 上次安装如果中断，先用 WAL 事务恢复，再继续新的安装（否则会叠写半装现场）。
        if (!TryRecoverOpenInstallTransactions(resolved, stdout, stderr))
        {
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.RollbackConflict,
                "上次未完成安装事务恢复存在冲突，需要人工确认后才能安装。",
                "按事务目录 recovery.json 与 backup/ 人工核对后重试。"));
        }

        if (IsRpgMaker(resolved))
        {
            return await RunRpgMakerInstallAsync(resolved, options, plan, commandText, stdout, stderr, cancellationToken).ConfigureAwait(false);
        }

        if (IsTyrano(resolved))
        {
            return await RunTyranoInstallAsync(resolved, options, plan, commandText, stdout, stderr, cancellationToken).ConfigureAwait(false);
        }

        if (IsHtmlScriptEngine(resolved))
        {
            return await RunHtmlScriptInstallAsync(resolved, options, plan, commandText, stdout, stderr, cancellationToken).ConfigureAwait(false);
        }

        // 0.2.49 闸门：计划里没有任何正文入口时不装（否则就是“安装成功但一句台词都不读”，
        // 用户已经踩过一次）。确认要冒险时加 --force。
        if (PlanQualityInspector.HasNoDialogueEntryRisk(plan) && !options.Force)
        {
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.Partial,
                "这个游戏的计划里没有识别出正文入口（台词管线）：现在安装大概率读不到剧情，为免误导先不装。",
                "看 plan 里的 R-106 与人工待办；确认要冒险安装时加 --force，并在装完后核对 BepInEx\\LogOutput.log 里的 [Speech] 行。"));
        }

        var isRenpy = IsRenpy(resolved);
        var isIl2Cpp = IsUnityIl2Cpp(resolved);
        var hasDeployer = resolved.Adapter.Deployer is not null || resolved.Adapter.DeployerFactory is not null;
        if (!isRenpy
            && (resolved.Adapter.Builder is null || !hasDeployer)
            && !IsUnityMono(resolved)
            && !isIl2Cpp)
        {
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.NotImplemented,
                $"引擎 {resolved.Detection.Family} 的构建/部署链路尚未接线（Ren'Py 走文件覆盖层，当前生成物在 03-generate，可按 README 手工复制并保留基线备份）。",
                "先检查生成的 README-A11Y.txt；Unity Mono / IL2CPP 的 build/install 已接 CLI。"));
        }

        var generation = await PrepareGenerationAsync(resolved, options, plan, stdout, cancellationToken).ConfigureAwait(false);

        // Ren'Py 覆盖层不需要编译：跳过 build，直接把生成物当部署来源。
        var build = isRenpy
            ? new BuildResult
            {
                OutputDirectory = generation.ProjectDirectory,
                Metadata = generation.Metadata,
            }
            : await BuildOnceAsync(resolved, options, generation, cancellationToken).ConfigureAwait(false);
        WriteStage(resolved, PipelineStage.Build, "build.json", build, options.DryRun);

        return await DeployAndReportAsync(
            resolved,
            options,
            commandText,
            generation,
            build,
            reusedBuild: false,
            stdout,
            stderr,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 部署阶段（install 与 install --reuse-build 共用）：解析 BepInEx/部署器、写部署账本、输出安装提示。
    /// 调用方负责准备 generation/build；<paramref name="reusedBuild"/> 为 true 时 --reuse-build 的 JSON data 会带 reusedBuild 标记。
    /// </summary>
    private static async Task<int> DeployAndReportAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        GenerationResult generation,
        BuildResult build,
        bool reusedBuild,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var isRenpy = IsRenpy(resolved);
        var isIl2Cpp = IsUnityIl2Cpp(resolved);
        var isKiriKiriZ = IsKiriKiriZ(resolved);

        var deploymentOptions = new DeploymentOptions
        {
            AllowRedeploy = options.Force,
            PluginVersion = build.Metadata.TryGetValue("version", out var version) ? version : null,
            SpeechRuntimeDirectory = options.SpeechRuntimePath,
        };
        if (isIl2Cpp)
        {
            // IL2CPP 用 BepInEx 6：显式 --bepinex 最优先；没给就按“工作区 + forge.exe 旁
            // bepinex6\”自动发现。发布包自带 app\bepinex6\ 时用户不必再指定路径。
            deploymentOptions.BepInExPackagePath = ResolveBepInEx6Package(resolved, options);
        }
        else if (!isRenpy && !isKiriKiriZ)
        {
            // 与 build 阶段共用同一套“工作区 + exe 旁 bepinex/”查找逻辑，
            // 这样发布包里自带 app\bepinex\ 时 install 不必再传 --bepinex。
            var package = ResolveBepInExPackage(resolved, options);
            if (!package.Ok || string.IsNullOrWhiteSpace(package.Value))
            {
                throw new CliFailure(package.Error ?? ForgeError.Create(
                    ForgeErrorCodes.DependencyMissing,
                    "找不到 BepInEx 离线包，无法部署。",
                    "把 BepInEx_win_x64_5.4.23.5.zip 放进工作区缓存或 forge.exe 旁边的 bepinex\\ 目录，或用 --bepinex <zip> 指定路径。"));
            }

            deploymentOptions.BepInExPackagePath = package.Value;
        }

        if (isIl2Cpp)
        {
            // IL2CPP 固定 BepInEx 6.0.0-be.788（含 Il2CppInterop 与 dotnet/ 运行时），
            // 与 Mono 的 BepInEx 5 包是两条独立链路，哈希也各自 pin。
            deploymentOptions.BepInExVersion = BepInEx6Package.Version;
            deploymentOptions.BepInExSha256 = BepInEx6Package.PinnedSha256;
        }
        IDeployer deployer;
        if (isRenpy)
        {
            deployer = new OverlayDeployer(
                resolved.Workspace,
                new OverlayDeployOptions
                {
                    AllowRedeploy = options.Force,
                    GenerationDirectory = generation.ProjectDirectory,
                    SpeechRuntimeDirectory = options.SpeechRuntimePath,
                });
        }
        else
        {
            var adapterDeployer = resolved.Adapter.Deployer;
            if (adapterDeployer is null)
            {
                if (resolved.Adapter.DeployerFactory is not null)
                {
                    adapterDeployer = resolved.Adapter.DeployerFactory(resolved.Workspace, deploymentOptions);
                }
                else if (IsUnityMono(resolved))
                {
                    adapterDeployer = new PluginDeployer(resolved.Workspace, deploymentOptions);
                }
                else
                {
                    throw new CliFailure(ForgeError.Create(
                        ForgeErrorCodes.NotImplemented,
                        $"引擎 {resolved.Detection.Family} 没有部署器。",
                        "目前只有 Unity Mono / IL2CPP / Ren'Py 有内置部署器。"));
                }
            }

            deployer = adapterDeployer;
        }

        var deployed = await deployer.DeployAsync(resolved.Context, build, cancellationToken).ConfigureAwait(false);
        if (!deployed.Ok || deployed.Value is null)
        {
            throw new CliFailure(deployed.Error ?? ForgeError.Create(ForgeErrorCodes.Internal, "部署失败但没有错误信息。", null));
        }

        WriteStage(resolved, PipelineStage.Deploy, "deploy.json", deployed.Value, options.DryRun);

        var deployedManifest = deployed.Value.Manifest;
        var manifestPath = InstallManifestStore.DefaultPath(resolved.Workspace, resolved.Slug);
        var data = new Dictionary<string, object?>
        {
            ["engine"] = resolved.Detection.Family,
            ["reused"] = options.Reuse,
            ["deploymentId"] = deployedManifest.DeploymentId,
            ["manifestPath"] = manifestPath,
            ["backupDirectory"] = deployed.Value.BackupDirectory,
            ["installedFiles"] = deployedManifest.Files.Count,
            ["dryRun"] = false,
        };

        if (reusedBuild)
        {
            data["reusedBuild"] = true;
        }

        await stdout.WriteLineAsync($"[完成] 已安装：{deployedManifest.Files.Count} 个文件操作，备份在 {deployed.Value.BackupDirectory}。").ConfigureAwait(false);
        await stdout.WriteLineAsync($"  安装清单：{manifestPath}").ConfigureAwait(false);
        await stdout.WriteLineAsync("  下一步：启动游戏人工确认能读；然后 forge verify；出问题用 forge verify --rollback 回滚。").ConfigureAwait(false);
        var cachedPlan = TryReadStage<PatchPlan>(resolved, PipelineStage.Plan, "plan.json");
        var hookCount = cachedPlan?.PatchPoints.Count(point => point.Kind == PatchPointKind.Hook) ?? 0;
        var hasWatcherFallback = string.Equals(resolved.Detection.Family, "unity_mono", StringComparison.Ordinal);
        var message = InstallNotice.Compose(isIl2Cpp, options.SpeechRuntimePath, data, hookCount, hasWatcherFallback, resolved.GameDirectory, resolved.Detection.Family);
        var cachedAnalysis = TryReadStage<AnalysisReport>(resolved, PipelineStage.Analyze, "analysis.json");
        if (cachedAnalysis is not null)
        {
            var evidence = cachedAnalysis.Candidates.SelectMany(candidate => candidate.Evidence);
            if (JapaneseVoiceNotice.ShouldWarn(GalA11yForge.Core.Tools.VoiceProbe.Probe().HasJapanese, evidence))
            {
                data["japaneseVoiceMissing"] = true;
                await stderr.WriteLineAsync("[注意] " + JapaneseVoiceNotice.Text).ConfigureAwait(false);
            }
        }

        return await WriteSuccessAsync(commandText, message, data, stdout, stderr, options.Json).ConfigureAwait(false);
    }

    /// <summary>
    /// install --reuse-build：完全跳过 analyze/plan/generate/build，直接部署已有构建产物。
    /// 先读 04-build/build.json；缺失或产物不在了就退到 work/build-* 找最新的含 DLL 目录。
    /// 找不到产物则 E_ARTIFACT_INVALID（退出码 5），并提示先 forge build。
    /// </summary>
    private static async Task<int> RunInstallReusedBuildAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (IsRpgMaker(resolved) || IsTyrano(resolved) || IsHtmlScriptEngine(resolved) || IsRenpy(resolved))
        {
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                $"引擎 {resolved.Detection.Family} 的 install 本来就不做 dotnet 构建，不需要 --reuse-build。",
                "直接 forge install 即可；只有 Unity Mono / IL2CPP 的 install 才会先构建。"));
        }

        var generationDirectory = ResolveGenerationDirectory(resolved, options);
        var stageBuildJson = Path.Combine(
            resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Build),
            "build.json");
        var located = GenerationReuse.LocateReusedBuild(
            stageBuildJson,
            generationDirectory,
            resolved.Workspace.WorkRoot);
        if (!located.Ok || located.Value is null)
        {
            throw new CliFailure(located.Error ?? ForgeError.Create(
                ForgeErrorCodes.ArtifactInvalid,
                "--reuse-build 找不到可安装的构建产物。",
                "先跑一次 forge build。"));
        }

        var build = located.Value.Build;
        if (located.Value.FromFallback)
        {
            await stdout.WriteLineAsync($"[复用] 没有可用的 04-build/build.json，改用最新的构建目录：{build.OutputDirectory}").ConfigureAwait(false);
        }
        else
        {
            await stdout.WriteLineAsync($"[复用] 跳过生成与构建，直接安装已有构建产物：{build.OutputDirectory}").ConfigureAwait(false);
        }

        await stdout.WriteLineAsync($"  产物：{string.Join(", ", build.Artifacts.Select(Path.GetFileName))}").ConfigureAwait(false);
        var userHooksDirectory = Path.Combine(generationDirectory, "Hooks", "User");
        if (Directory.Exists(userHooksDirectory))
        {
            await stdout.WriteLineAsync("[提示] 用户钩子（Hooks/User/）在上次构建时已一起编译；--reuse-build 不会重新生成，因此也不会改动它们。").ConfigureAwait(false);
        }

        var generation = new GenerationResult
        {
            ProjectDirectory = generationDirectory,
            Metadata = build.Metadata,
        };

        if (options.DryRun)
        {
            var dryData = new Dictionary<string, object?>
            {
                ["engine"] = resolved.Detection.Family,
                ["reusedBuild"] = true,
                ["reused"] = options.Reuse,
                ["outputDirectory"] = build.OutputDirectory,
                ["artifacts"] = build.Artifacts,
                ["dryRun"] = true,
                ["note"] = "--reuse-build 跳过 analyze/plan/generate/build；dry-run 不写游戏目录。",
            };
            await stdout.WriteLineAsync("[完成] dry-run：只复核已有构建产物；未部署。").ConfigureAwait(false);
            return await WriteSuccessAsync(commandText, "dry-run 完成（--reuse-build），未部署。", dryData, stdout, stderr, options.Json).ConfigureAwait(false);
        }

        // 部署前把构建结果补写回阶段文件：之后 verify/失败重试与正常 install 走同一套账本。
        WriteStage(resolved, PipelineStage.Build, "build.json", build, options.DryRun);

        return await DeployAndReportAsync(
            resolved,
            options,
            commandText,
            generation,
            build,
            reusedBuild: true,
            stdout,
            stderr,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>账本存在不等于补丁还在：核对清单里“本工具新增”的文件是否还存在且哈希一致。</summary>
    private static bool IsPatchInstalled(Resolved resolved, string manifestPath)
    {
        if (!File.Exists(manifestPath))
        {
            return false;
        }

        var loaded = InstallManifestStore.Load(resolved.Workspace, manifestPath);
        if (!loaded.Ok || loaded.Value is null || loaded.Value.Files.Count == 0)
        {
            return false;
        }

        foreach (var entry in loaded.Value.Files)
        {
            if (entry.Action != DeployFileAction.Add)
            {
                continue;
            }

            var path = Path.Combine(resolved.GameDirectory, entry.RelativePath);
            if (!File.Exists(path))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(entry.Sha256After)
                || FileHashes.MatchesFile(path, entry.Sha256After))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<int> RunVerifyAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        // verify 也要先识别“上次安装中途崩溃”：事务日志能恢复时先恢复；dry-run 则只报错不写盘。
        if (InstallTransaction.FindOpenForGame(resolved.Workspace, resolved.GameDirectory).Count > 0)
        {
            if (options.DryRun)
            {
                throw new CliFailure(ForgeError.Create(
                    ForgeErrorCodes.TransactionOpen,
                    "检测到上次未完成的安装事务；dry-run 不写盘，无法自动恢复。",
                    "去掉 --dry-run 重新运行 verify（或 forge auto）以先用事务日志恢复。"));
            }

            if (!TryRecoverOpenInstallTransactions(resolved, stdout, stderr))
            {
                throw new CliFailure(ForgeError.Create(
                    ForgeErrorCodes.RollbackConflict,
                    "上次未完成安装事务恢复存在冲突，需要人工确认。",
                    "按事务目录 recovery.json 与 backup/ 人工核对后重试。"));
            }
        }

        var manifestPath = InstallManifestStore.DefaultPath(resolved.Workspace, resolved.Slug);
        var mode = options.Rollback ? VerifyMode.Rollback : VerifyMode.Install;
        var isRenpy = IsRenpy(resolved);

        if (IsRpgMaker(resolved))
        {
            return await RunRpgMakerVerifyAsync(resolved, options, commandText, stdout, stderr, cancellationToken).ConfigureAwait(false);
        }

        if (IsTyrano(resolved))
        {
            return await RunTyranoVerifyAsync(resolved, options, commandText, stdout, stderr, cancellationToken).ConfigureAwait(false);
        }

        if (IsHtmlScriptEngine(resolved))
        {
            return await RunHtmlScriptVerifyAsync(resolved, options, commandText, stdout, stderr, cancellationToken).ConfigureAwait(false);
        }

        if (mode == VerifyMode.Install && !IsPatchInstalled(resolved, manifestPath))
        {
            // 回滚后账本文件仍保留（用于追溯），所以不能只看清单存在与否；
            // 这里核对“清单中本工具新增的文件是否还在、且哈希一致”，再决定是否跑安装后自检。
            // 没安装不是“通过”，也不能当“跳过”：必须以非 0 退出，否则脚本和 AI 会把空跑当成验收成功。
            var notInstalled = new Dictionary<string, object?>
            {
                ["engine"] = resolved.Detection.Family,
                ["mode"] = "install",
                ["installed"] = false,
                ["manifestPath"] = manifestPath,
            };
            var error = ForgeError.Create(
                CliErrorCodes.NotInstalled,
                $"补丁尚未安装，无法验收（未安装不等于通过）：先运行 forge install 再跑 verify。清单：{manifestPath}",
                "先运行一次 forge install（参数与本条 verify 相同）；如果刚刚回滚过，同样需要重新安装。未安装时 verify 不解析语音日志，也不会以 0 退出。",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["manifestPath"] = manifestPath });
            return await WriteFailureAsync(error, commandText, stdout, stderr, options.Json, notInstalled).ConfigureAwait(false);
        }

        if (options.Rollback)
        {
            if (!File.Exists(manifestPath))
            {
                throw new CliFailure(ForgeError.Create(
                    ForgeErrorCodes.ArgumentInvalid,
                    $"找不到安装清单，无法回滚：{manifestPath}",
                    "先运行一次 forge install；或确认工作区指向了正确的 --workspace。"));
            }

            var rollbackOptions = new RollbackOptions { Force = options.Force };
            var isIl2Cpp = IsUnityIl2Cpp(resolved);
            DeploymentOptions RollbackDeploymentOptions()
            {
                var options2 = new DeploymentOptions
                {
                    BepInExPackagePath = options.BepInExPath,
                    SpeechRuntimeDirectory = options.SpeechRuntimePath,
                };
                if (isIl2Cpp)
                {
                    options2.BepInExVersion = BepInEx6Package.Version;
                    options2.BepInExSha256 = BepInEx6Package.PinnedSha256;
                }

                return options2;
            }

            if (IsKiriKiriZ(resolved))
            {
                var kkzManifestPath = Path.Combine(resolved.Workspace.RootPath, "games", resolved.Slug, "05-deploy", "deploy.json");
                var kkzRolled = await new GalA11yForge.Adapters.KiriKiriZ.Deploy.KiriKiriZDeployer(resolved.Workspace)
                    .RollbackFromManifestFileAsync(resolved.Context, kkzManifestPath, cancellationToken)
                    .ConfigureAwait(false);
                if (!kkzRolled.Ok || kkzRolled.Value is null)
                {
                    throw new CliFailure(kkzRolled.Error ?? ForgeError.Create(ForgeErrorCodes.Internal, "KiriKiri Z 回滚失败。", null));
                }

                WriteStage(resolved, PipelineStage.Verify, "rollback.json", kkzRolled.Value, options.DryRun);
                await stdout.WriteLineAsync(
                    $"[完成] KiriKiri Z 回滚：还原 {kkzRolled.Value.RestoredFiles.Count} / 删除 {kkzRolled.Value.DeletedFiles.Count}。").ConfigureAwait(false);
            }
            else
            {
                var rolledBack = isRenpy
                    ? await new OverlayDeployer(resolved.Workspace)
                        .RollbackFromFileAsync(resolved.Context, manifestPath, rollbackOptions, cancellationToken)
                        .ConfigureAwait(false)
                    : isIl2Cpp
                        ? await new Il2CppPluginDeployer(resolved.Workspace, RollbackDeploymentOptions())
                            .RollbackFromFileAsync(resolved.Context, manifestPath, rollbackOptions, cancellationToken)
                            .ConfigureAwait(false)
                        : await new PluginDeployer(resolved.Workspace, RollbackDeploymentOptions())
                            .RollbackFromFileAsync(resolved.Context, manifestPath, rollbackOptions, cancellationToken)
                            .ConfigureAwait(false);
                if (!rolledBack.Ok || rolledBack.Value is null)
                {
                    throw new CliFailure(rolledBack.Error ?? ForgeError.Create(ForgeErrorCodes.Internal, "回滚失败但没有错误信息。", null));
                }

                var report = rolledBack.Value;
                WriteStage(resolved, PipelineStage.Verify, "rollback.json", report, options.DryRun);
                await stdout.WriteLineAsync(
                    $"[完成] 回滚：还原 {report.RestoredFiles.Count} / 删除 {report.DeletedFiles.Count} / 清理目录 {report.CleanedDirectories.Count}，哈希不一致 {report.HashMismatches.Count}。").ConfigureAwait(false);
            }
        }

        var service = new VerificationService();
        var verify = await service.VerifyAsync(
            new VerifyOptions
            {
                GameDirectory = resolved.GameDirectory,
                WorkspaceRoot = resolved.WorkspaceRoot,
                Slug = resolved.Slug,
                ManifestPath = manifestPath,
                Mode = mode,
                InstallerKind = isRenpy ? VerifyInstallerKind.Overlay : VerifyInstallerKind.Auto,
                ProbeEnvironment = true,
                SpeechLogPath = options.SpeechLogPath,
            },
            cancellationToken).ConfigureAwait(false);
        if (!verify.Ok || verify.Value is null)
        {
            throw new CliFailure(verify.Error ?? ForgeError.Create(ForgeErrorCodes.Internal, "初检失败但没有错误信息。", null));
        }

        var verifyReport = verify.Value;
        var writer = new VerifyReportWriter(resolved.GameDirectory);
        var write = await writer.WriteAsync(
            verifyReport,
            resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Verify),
            cancellationToken).ConfigureAwait(false);
        if (!write.Ok || write.Value is null)
        {
            throw new CliFailure(write.Error ?? ForgeError.Create(ForgeErrorCodes.Io, "初检报告写入失败。", null));
        }

        string? archivedMarkdown = null;
        try
        {
            var directory = Path.GetDirectoryName(write.Value.MarkdownPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                var stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                archivedMarkdown = Path.Combine(directory, $"verify-{stamp}.md");
                File.Copy(write.Value.MarkdownPath, archivedMarkdown, overwrite: false);
            }
        }
        catch (IOException)
        {
            // 存档失败不影响主报告；数据里如实留 null。
            archivedMarkdown = null;
        }

        var failed = verifyReport.FailCount;
        var data = new Dictionary<string, object?>
        {
            ["engine"] = resolved.Detection.Family,
            ["mode"] = mode.ToString().ToLowerInvariant(),
            ["installer"] = isRenpy ? "overlay" : "bepinex",
            ["overall"] = verifyReport.Overall,
            ["checks"] = verifyReport.Checks.Count,
            ["failed"] = failed,
            ["skipped"] = verifyReport.SkipCount,
            ["unverified"] = verifyReport.Unverified,
            ["engineInfo"] = EngineInfo.FromDetection(resolved.Detection),
            ["jsonPath"] = write.Value.JsonPath,
            ["markdownPath"] = write.Value.MarkdownPath,
            ["archivedMarkdownPath"] = archivedMarkdown,
        };

        // 语音证据：把 s-01..s-04 全部抬出来（0.2.70 起；以前只回显 s-02），GUI/脚本能看到完整语音块。
        var speechCheck = verifyReport.Checks.FirstOrDefault(
            static check => string.Equals(check.Id, "s-02", StringComparison.OrdinalIgnoreCase));
        var speechChecks = verifyReport.Checks
            .Where(static check => check.Id is not null && check.Id.StartsWith("s-", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (speechCheck is not null || speechChecks.Count > 0)
        {
            var speechMetrics = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var check in speechChecks)
            {
                if (check.Metrics is null)
                {
                    continue;
                }

                foreach (var metric in check.Metrics)
                {
                    speechMetrics[metric.Key] = metric.Value;
                }
            }

            // 指标实际挂在报告层（VerificationRun.Metric 写 Report.Metrics），这里把 speech* 的指标并进来。
            foreach (var metric in verifyReport.Metrics)
            {
                if (metric.Key.StartsWith("speech", StringComparison.OrdinalIgnoreCase))
                {
                    speechMetrics[metric.Key] = metric.Value;
                }
            }

            data["speech"] = new Dictionary<string, object?>
            {
                ["check"] = speechCheck?.Id,
                ["name"] = speechCheck?.Name,
                ["status"] = speechCheck?.Status.ToString().ToLowerInvariant(),
                ["detail"] = speechCheck?.Detail,
                ["metrics"] = speechMetrics,
                ["allChecks"] = speechChecks.Select(static check => new Dictionary<string, object?>
                {
                    ["check"] = check.Id,
                    ["name"] = check.Name,
                    ["status"] = check.Status.ToString().ToLowerInvariant(),
                    ["detail"] = check.Detail,
                }).ToList(),
            };
        }

        await stdout.WriteLineAsync(
            $"[完成] 初检（{mode}）：overall={verifyReport.Overall}，{verifyReport.Checks.Count} 项检查，失败 {failed} 项，"
            + $"跳过 {verifyReport.SkipCount} 项，运行期未验证 {verifyReport.Unverified.Count} 项。").ConfigureAwait(false);
        await stdout.WriteLineAsync($"  报告：{write.Value.MarkdownPath}").ConfigureAwait(false);
        if (speechCheck is not null)
        {
            await stdout.WriteLineAsync($"  语音证据：{speechCheck.Detail}").ConfigureAwait(false);
        }

        // 用词纪律：pass_with_skips 不等于“通过”；只有全部检查通过才说“通过”。
        var message = verifyReport.Overall switch
        {
            VerifyOverall.Pass => "初检通过（全部检查通过）。",
            VerifyOverall.PassWithSkips => $"初检完成但有 {verifyReport.SkipCount} 项跳过、{verifyReport.Unverified.Count} 项运行期未验证，不等于通过；见报告。",
            VerifyOverall.Partial => "初检部分通过：存在非阻断失败项，见报告。",
            _ => "初检未通过：存在阻断失败项，见报告与未验证项。",
        };
        var ok = verifyReport.Overall is VerifyOverall.Pass or VerifyOverall.PassWithSkips;
        var exit = ok ? ExitCodes.Success : ExitCodes.PartialSuccess;
        if (options.Json)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(
                new CliResponse
                {
                    Ok = ok,
                    Command = commandText,
                    Code = ok ? null : ForgeErrorCodes.Partial,
                    Message = message,
                    Data = data,
                },
                ForgeJson.Compact)).ConfigureAwait(false);
        }

        return exit;
    }

    private static async Task<BuildResult> BuildOnceAsync(
        Resolved resolved,
        CliOptions options,
        GenerationResult generation,
        CancellationToken cancellationToken)
    {
        var isIl2Cpp = IsUnityIl2Cpp(resolved);
        var isKiriKiriZ = IsKiriKiriZ(resolved);
        var buildOptions = new BuildOptions
        {
            Configuration = "Release",
            OutputDirectory = resolved.Workspace.WorkDirectory(resolved.Workspace.NewWorkId("build")),
            LogDirectory = resolved.Workspace.LogsRoot,
            Version = "0.1.0.0",
        };

        if (isKiriKiriZ)
        {
            // D2：KiriKiri Z 独立插件路线完全脱离 Unity BepInEx 暂存与依赖检查。
        }
        else if (isIl2Cpp)
        {
            // IL2CPP 的 BepInEx 6 核心与 interop 都在游戏目录里（首次启动生成），
            // 不走 BepInEx 5 的核心暂存；把 GameDir 显式传给生成工程（csproj 里的默认值只是生成时提示）。
            buildOptions.Properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["GameDir"] = resolved.GameDirectory,
            };
        }
        else
        {
            var staging = StageBepInExCore(resolved, options);
            if (staging.Ok && staging.Value is not null)
            {
                buildOptions.Properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["BepInExDir"] = staging.Value,
                    ["GameDir"] = resolved.GameDirectory,
                };
            }
            else
            {
                // 暂存失败时唯一还能编译的前提：游戏目录里本来就有 BepInEx core（生成工程默认指向 $(GameDir)\BepInEx\core）。
                // 否则必须诚实失败——硬着头皮编译只会得到一堆 CS0246，让用户误以为是补丁代码坏了。
                var coreInGame = Path.Combine(resolved.GameDirectory, "BepInEx", "core", "BepInEx.dll");
                if (!File.Exists(coreInGame))
                {
                    throw new CliFailure(staging.Error ?? ForgeError.Create(
                        ForgeErrorCodes.DependencyMissing,
                        "找不到 BepInEx 5.4.23.5 离线包，而且游戏目录里也没有可用的 BepInEx core，无法构建补丁。",
                        "把 BepInEx_win_x64_5.4.23.5.zip 放进工作区缓存或 forge.exe 旁边的 bepinex\\ 目录，或用 --bepinex <zip> 指定路径。"));
                }

                buildOptions.Properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["GameDir"] = resolved.GameDirectory,
                };
            }
        }

        var builder = resolved.Adapter.Builder;
        if (builder is null)
        {
            if (!IsUnityMono(resolved) && !isIl2Cpp)
            {
                throw new CliFailure(ForgeError.Create(
                    ForgeErrorCodes.NotImplemented,
                    $"引擎 {resolved.Detection.Family} 没有构建器。",
                    "当前只有 Unity Mono / IL2CPP 需要构建；Ren'Py 走覆盖层安装。"));
            }

            builder = new PluginBuilder(resolved.Workspace, buildOptions);
        }

        var built = await builder.BuildAsync(resolved.Context, generation, cancellationToken).ConfigureAwait(false);
        if (!built.Ok || built.Value is null)
        {
            throw new CliFailure(built.Error ?? ForgeError.Create(ForgeErrorCodes.Internal, "构建失败但没有错误信息。", null));
        }

        return built.Value;
    }

    private static bool IsUnityMono(Resolved resolved)
        => string.Equals(resolved.Detection.Family, "unity_mono", StringComparison.OrdinalIgnoreCase);

    private static bool IsUnityIl2Cpp(Resolved resolved)
        => string.Equals(resolved.Detection.Family, "unity_il2cpp", StringComparison.OrdinalIgnoreCase)
           || string.Equals(resolved.Adapter.EngineId, "unity_il2cpp", StringComparison.OrdinalIgnoreCase);

    private static bool IsRenpy(Resolved resolved)
        => string.Equals(resolved.Adapter.EngineId, "renpy", StringComparison.OrdinalIgnoreCase);

    private static bool IsKiriKiriZ(Resolved resolved)
        => string.Equals(resolved.Adapter.EngineId, "kirikiriz", StringComparison.OrdinalIgnoreCase)
           || string.Equals(resolved.Detection.Family, "kirikiriz", StringComparison.OrdinalIgnoreCase)
           || string.Equals(resolved.Detection.Family, "kirikiri_z", StringComparison.OrdinalIgnoreCase);

    private static bool IsRpgMaker(Resolved resolved)
        => string.Equals(resolved.Adapter.EngineId, RpgMakerHookCatalog.MvEngine, StringComparison.OrdinalIgnoreCase)
           || string.Equals(resolved.Adapter.EngineId, RpgMakerHookCatalog.MzEngine, StringComparison.OrdinalIgnoreCase);

    /// <summary>JSON/DOM 引擎：没有 Cecil 方法证据，tuning 的 addHooks 不适用（只有内置钩子目录）。</summary>
    private static bool IsJavaScriptEngine(Resolved resolved)
        => IsHtmlScriptEngine(resolved) || IsTyrano(resolved)
           || RpgMakerHookCatalog.TryNormalizeFamily(resolved.Detection.Family, out _, out _);

    private static string RpgMakerFamily(Resolved resolved)
        => RpgMakerHookCatalog.TryNormalizeFamily(resolved.Detection.Family, out var family, out _)
            ? family
            : resolved.Detection.Family;

    /// <summary>
    /// RPG Maker 的 build 阶段没有 dotnet 构建：统一造一个“已跳过”的 BuildResult，
    /// 阶段文件里的 Metadata.skipped 固定为 js-plugin-no-build（JSON 与 stdout 都据此说明）。
    /// </summary>
    private static BuildResult CreateRpgMakerSkippedBuild(GenerationResult generation)
        => new()
        {
            OutputDirectory = generation.ProjectDirectory,
            Artifacts = generation.Artifacts.Select(static artifact => artifact.RelativePath).ToList(),
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["skipped"] = "js-plugin-no-build",
                ["buildMode"] = RpgMakerGenerator.BuildMode,
                ["note"] = "RPG Maker 是纯 JS 插件：没有 dotnet 构建步骤，直接 forge install。",
            },
        };

    private static async Task<int> RunRpgMakerInstallAsync(
        Resolved resolved,
        CliOptions options,
        PatchPlan plan,
        string commandText,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var generation = await PrepareGenerationAsync(resolved, options, plan, stdout, cancellationToken).ConfigureAwait(false);
        var build = CreateRpgMakerSkippedBuild(generation);
        WriteStage(resolved, PipelineStage.Build, "build.json", build, options.DryRun);

        var family = RpgMakerFamily(resolved);
        var pluginSource = Path.Combine(generation.ProjectDirectory, RpgMakerGenerator.PluginFileName);
        if (!File.Exists(pluginSource))
        {
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.ArtifactMissing,
                $"生成的插件文件不存在，无法安装：{pluginSource}",
                "先运行 forge generate；若生成失败按错误码处理，不要手工伪造插件。"));
        }

        var deployed = new RpgMakerDeployer().Deploy(
            resolved.Context,
            family,
            pluginSource,
            new RpgMakerDeployOptions
            {
                Force = options.Force,
                DeploymentId = resolved.Workspace.NewWorkId("deploy"),
                PluginVersion = generation.Metadata.TryGetValue("generatorVersion", out var version) ? version : ForgeInfo.Version,
            });
        if (!deployed.Ok || deployed.Value is null)
        {
            throw new CliFailure(deployed.Error ?? ForgeError.Create(ForgeErrorCodes.Internal, "RPG Maker 安装失败但没有错误信息。", null));
        }

        var outcome = deployed.Value;
        WriteStage(resolved, PipelineStage.Deploy, "deploy.json", outcome, options.DryRun);

        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["engine"] = resolved.Detection.Family,
            ["family"] = family,
            ["reused"] = options.Reuse,
            ["skipped"] = RpgMakerGenerator.BuildMode,
            ["manifestPath"] = outcome.ManifestPath,
            ["pluginPath"] = outcome.PluginPath,
            ["pluginsPath"] = outcome.PluginsPath,
            ["backupPath"] = outcome.BackupPath,
            ["alreadyInstalled"] = outcome.AlreadyInstalled,
            ["installedFiles"] = outcome.Manifest.Files.Count,
            ["warnings"] = outcome.Warnings,
            ["dryRun"] = false,
        };

        await stdout.WriteLineAsync($"[完成] 已安装 RPG Maker JS 插件：{outcome.PluginPath}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"  注册文件：{outcome.PluginsPath}（$plugins 已追加 {RpgMakerDeployer.PluginName}）").ConfigureAwait(false);
        await stdout.WriteLineAsync($"  安装清单：{outcome.ManifestPath}").ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(outcome.BackupPath))
        {
            await stdout.WriteLineAsync($"  备份：{outcome.BackupPath}").ConfigureAwait(false);
        }

        foreach (var warning in outcome.Warnings)
        {
            await stdout.WriteLineAsync($"  [注意] {warning}").ConfigureAwait(false);
        }

        await stdout.WriteLineAsync(
            "  下一步：启动游戏听第一句；然后 forge verify（没有 --speech-log 时朗读只能标未验证；"
            + "游戏目录下的 GalA11ySpeech.log 会自动读取）。").ConfigureAwait(false);
        return await WriteSuccessAsync(
            commandText,
            $"安装完成：{outcome.Manifest.Files.Count} 个文件操作，清单在 {outcome.ManifestPath}。",
            data,
            stdout,
            stderr,
            options.Json).ConfigureAwait(false);
    }

    private static async Task<int> RunRpgMakerVerifyAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var manifestPath = RpgMakerDeployer.DefaultManifestPath(resolved.GameDirectory);
        var mode = options.Rollback ? VerifyMode.Rollback : VerifyMode.Install;
        var manifest = TryLoadRpgMakerManifest(manifestPath);

        if (mode == VerifyMode.Rollback)
        {
            if (manifest is null && File.Exists(manifestPath))
            {
                // 账本存在但解析不了：这是“真损坏”，不能当成已干净吞掉；明确报错并给人工处理路径。
                throw new CliFailure(ForgeError.Create(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"RPG Maker 安装清单损坏，无法安全回滚：{manifestPath}",
                    "人工检查/移走 .gala11y\\install-manifest.json；如需从备份恢复 plugins.js，请先确认备份存在再操作；可用 forge diagnose 生成修复简报。",
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["manifestPath"] = manifestPath }));
            }

            if (manifest is null)
            {
                var family = RpgMakerFamily(resolved);
                var residuals = RpgMakerDeployer.FindResiduals(resolved.GameDirectory, family);
                if (residuals.Count > 0)
                {
                    if (!options.Force)
                    {
                        throw new CliFailure(ForgeError.Create(
                            ForgeErrorCodes.ArtifactInvalid,
                            $"检测到 RPG Maker 补丁残留，但缺少 .gala11y/install-manifest.json 账本，无法确认安装前状态：{string.Join("、", residuals)}",
                            "如需自动接管，运行 forge verify --rollback --force：会用 plugins.js.gala11y.bak 还原注册文件（覆盖前另存当前 plugins.js），并删除本工具新增的插件文件；也可手动用备份还原后删掉插件文件。",
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["manifestPath"] = manifestPath,
                                ["residuals"] = string.Join(",", residuals),
                            }));
                    }

                    var takeover = RpgMakerDeployer.TakeoverResiduals(
                        resolved.Context,
                        family,
                        new RollbackOptions { Force = true });
                    if (!takeover.Ok || takeover.Value is null)
                    {
                        throw new CliFailure(takeover.Error ?? ForgeError.Create(ForgeErrorCodes.Internal, "残留接管失败但没有错误信息。", null));
                    }

                    WriteStage(resolved, PipelineStage.Verify, "rollback.json", takeover.Value, options.DryRun);
                    return await WriteRpgMakerResidualRollbackAsync(
                        resolved, options, commandText, manifestPath, takeover.Value, stdout, stderr, cancellationToken).ConfigureAwait(false);
                }
            }
            return await RunRpgMakerRollbackAsync(resolved, options, commandText, manifestPath, manifest, stdout, stderr, cancellationToken).ConfigureAwait(false);
        }

        if (manifest is null && File.Exists(manifestPath))
        {
            // 账本存在但解析不了：这是“真损坏”，不能误报成“尚未安装”。
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.ArtifactInvalid,
                $"RPG Maker 安装清单损坏，无法验收：{manifestPath}",
                "人工检查/移走 .gala11y\\install-manifest.json；如需从备份恢复 plugins.js，请先确认备份存在再操作；可用 forge diagnose 生成修复简报。",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["manifestPath"] = manifestPath }));
        }

        if (manifest is null)
        {
            var residuals = RpgMakerDeployer.FindResiduals(resolved.GameDirectory, RpgMakerFamily(resolved));
            if (residuals.Count > 0)
            {
                throw new CliFailure(ForgeError.Create(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"检测到 RPG Maker 补丁残留，但缺少 .gala11y/install-manifest.json 账本，无法验收：{string.Join("、", residuals)}",
                    "先运行 forge verify --rollback --force 接管清理，或手动用 plugins.js.gala11y.bak 还原 plugins.js 并删除 GalA11y_RPGMaker.js；然后重新 install，再用 forge diagnose 复查。",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["manifestPath"] = manifestPath,
                        ["residuals"] = string.Join(",", residuals),
                    }));
            }
        }
        if (!IsRpgMakerInstalled(resolved, manifest))
        {
            // 与其它引擎一致：没安装不是“通过”，也不是“跳过”，必须以非 0 退出。
            var notInstalled = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["engine"] = resolved.Detection.Family,
                ["mode"] = "install",
                ["installed"] = false,
                ["manifestPath"] = manifestPath,
            };
            var error = ForgeError.Create(
                CliErrorCodes.NotInstalled,
                $"RPG Maker 插件尚未安装，无法验收（未安装不等于通过）：先运行 forge install。清单：{manifestPath}",
                "先运行一次 forge install（参数与本条 verify 相同）；如果刚刚回滚过，同样需要重新安装。未安装时 verify 不解析语音日志，也不会以 0 退出。",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["manifestPath"] = manifestPath });
            return await WriteFailureAsync(error, commandText, stdout, stderr, options.Json, notInstalled).ConfigureAwait(false);
        }

        var report = new VerifyReport
        {
            GeneratedAt = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Slug = resolved.Slug,
            GamePath = resolved.GameDirectory,
            DeploymentId = manifest!.DeploymentId,
            ManifestPath = manifestPath,
            Mode = VerifyMode.Install,
        };
        report.Checks.Add(BuildRpgMakerInstalledCheck(resolved, manifest));
        report.Checks.Add(BuildRpgMakerRegisteredCheck(resolved));
        report.Checks.Add(BuildRpgMakerBackupCheck(resolved, manifest));

        var speechPath = options.SpeechLogPath;
        if (string.IsNullOrWhiteSpace(speechPath))
        {
            var defaultLog = RpgMakerSpeechLogInspector.GetDefaultLogPath(resolved.GameDirectory);
            if (File.Exists(defaultLog))
            {
                speechPath = defaultLog;
            }
        }

        var speech = await RpgMakerSpeechChecks.RunAsync(report, speechPath, cancellationToken).ConfigureAwait(false);
        report.Overall = VerifyReport.ComputeOverall(report.Checks);

        var write = await new VerifyReportWriter(resolved.GameDirectory)
            .WriteAsync(report, resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Verify), cancellationToken)
            .ConfigureAwait(false);
        if (!write.Ok || write.Value is null)
        {
            throw new CliFailure(write.Error ?? ForgeError.Create(ForgeErrorCodes.Io, "初检报告写入失败。", null));
        }

        var extra = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["family"] = manifest.Family,
            ["pluginPath"] = ResolveGamePath(resolved.GameDirectory, manifest.PluginRelativePath),
            ["pluginsPath"] = ResolveGamePath(resolved.GameDirectory, manifest.PluginsRelativePath),
            ["manifestPath"] = manifestPath,
        };
        return await WriteRpgMakerVerifyOutcomeAsync(resolved, options, commandText, report, write.Value, speech, extra, stdout, stderr, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// D-1（E2E 发现的 P1）：RPG Maker 回滚要幂等。账本不存在（可能已回滚/从未安装）
    /// 或账本已标记为已回滚时，不报 E_ARG_INVALID，而是写一份「已是干净状态」的报告并 exit 0。
    /// 只有账本存在且损坏时才报错（见 RunRpgMakerVerifyAsync 的前置判断）。
    /// </summary>
    private static async Task<int> WriteRpgMakerResidualRollbackAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        string manifestPath,
        RollbackReport rollbackReport,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var report = new VerifyReport
        {
            GeneratedAt = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Slug = resolved.Slug,
            GamePath = resolved.GameDirectory,
            ManifestPath = manifestPath,
            Mode = VerifyMode.Rollback,
        };
        var ok = rollbackReport.Ok && rollbackReport.HashMismatches.Count == 0 && rollbackReport.Errors.Count == 0;
        report.Checks.Add(new VerifyCheck
        {
            Id = "r-rm-rollback",
            Name = "RPG Maker 回滚",
            Priority = VerifyPriority.P0,
            Status = ok ? VerifyCheckStatus.Pass : VerifyCheckStatus.Fail,
            Detail = $"账本缺失，--force 按残留接管：还原 {rollbackReport.RestoredFiles.Count} / 删除 {rollbackReport.DeletedFiles.Count} / "
                + $"清理目录 {rollbackReport.CleanedDirectories.Count} / 哈希不一致 {rollbackReport.HashMismatches.Count}",
            Evidence = rollbackReport.Warnings.Take(5).ToList(),
        });
        report.Checks.Add(new VerifyCheck
        {
            Id = RpgMakerSpeechChecks.CheckId,
            Name = RpgMakerSpeechChecks.CheckName,
            Priority = VerifyPriority.P1,
            Status = VerifyCheckStatus.Skip,
            Detail = "回滚后不再验证朗读。",
        });
        report.Unverified.Add("回滚后不再验证朗读（插件已移除）。");
        report.Overall = VerifyReport.ComputeOverall(report.Checks);

        var write = await new VerifyReportWriter(resolved.GameDirectory)
            .WriteAsync(report, resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Verify), cancellationToken)
            .ConfigureAwait(false);
        if (!write.Ok || write.Value is null)
        {
            throw new CliFailure(write.Error ?? ForgeError.Create(ForgeErrorCodes.Io, "回滚报告写入失败。", null));
        }

        var message = $"RPG Maker 账本缺失，已按残留文件接管回滚（--force）：还原 {rollbackReport.RestoredFiles.Count} / "
            + $"删除 {rollbackReport.DeletedFiles.Count} / 清理目录 {rollbackReport.CleanedDirectories.Count}。";
        await stdout.WriteLineAsync($"[完成] {message}").ConfigureAwait(false);

        var extra = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["manifestPath"] = manifestPath,
            ["alreadyClean"] = false,
            ["residualTakeover"] = true,
            ["restoredFiles"] = rollbackReport.RestoredFiles.Count,
            ["deletedFiles"] = rollbackReport.DeletedFiles.Count,
        };
        return await WriteRpgMakerVerifyOutcomeAsync(
            resolved, options, commandText, report, write.Value, null, extra, stdout, stderr, cancellationToken, message).ConfigureAwait(false);
    }
    private static async Task<int> RunRpgMakerAlreadyCleanAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        string manifestPath,
        bool ledgerExists,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var rollbackReport = new RollbackReport
        {
            GameDirectory = resolved.GameDirectory,
            WorkspaceRoot = resolved.WorkspaceRoot,
            ManifestPath = manifestPath,
            DryRun = options.DryRun,
            AlreadyClean = true,
            Ok = true,
        };
        rollbackReport.Warnings.Add(ledgerExists
            ? "该部署账本已标记为已回滚，跳过重复回滚，未写入任何文件。"
            : "未找到 RPG Maker 部署账本（可能已回滚过或从未安装），已是干净状态，未写入任何文件。");
        WriteStage(resolved, PipelineStage.Verify, "rollback.json", rollbackReport, options.DryRun);

        var report = new VerifyReport
        {
            GeneratedAt = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Slug = resolved.Slug,
            GamePath = resolved.GameDirectory,
            ManifestPath = manifestPath,
            Mode = VerifyMode.Rollback,
        };
        report.Checks.Add(new VerifyCheck
        {
            Id = "r-rm-rollback",
            Name = "RPG Maker 回滚",
            Priority = VerifyPriority.P0,
            Status = VerifyCheckStatus.Pass,
            Detail = ledgerExists
                ? "账本已标记为已回滚，已是干净状态，无需重复回滚。"
                : "未找到安装账本（可能已回滚过或从未安装），已是干净状态，无需回滚。",
        });
        report.Checks.Add(new VerifyCheck
        {
            Id = RpgMakerSpeechChecks.CheckId,
            Name = RpgMakerSpeechChecks.CheckName,
            Priority = VerifyPriority.P1,
            Status = VerifyCheckStatus.Skip,
            Detail = "回滚后不再验证朗读。",
        });
        report.Unverified.Add("回滚后不再验证朗读（插件已移除）。");
        report.Overall = VerifyReport.ComputeOverall(report.Checks);

        var write = await new VerifyReportWriter(resolved.GameDirectory)
            .WriteAsync(report, resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Verify), cancellationToken)
            .ConfigureAwait(false);
        if (!write.Ok || write.Value is null)
        {
            throw new CliFailure(write.Error ?? ForgeError.Create(ForgeErrorCodes.Io, "初检报告写入失败。", null));
        }

        const string message = "RPG Maker 已是干净状态，无需回滚（未写入任何文件）。";
        await stdout.WriteLineAsync($"[完成] {message}").ConfigureAwait(false);

        var extra = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["manifestPath"] = manifestPath,
            ["alreadyClean"] = true,
            ["restoredFiles"] = 0,
            ["deletedFiles"] = 0,
        };
        return await WriteRpgMakerVerifyOutcomeAsync(
            resolved, options, commandText, report, write.Value, null, extra, stdout, stderr, cancellationToken, message).ConfigureAwait(false);
    }

    private static async Task<int> RunRpgMakerRollbackAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        string manifestPath,
        RpgMakerManifest? manifest,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (manifest is null || manifest.RolledBack)
        {
            // 设计契约（22-rpgmaker-adapter-design.md §7）：二次回滚必须幂等。
            // 账本不存在 = 可能已回滚或从未安装；账本已标记回滚 = 已干净。两种情况都 exit 0。
            return await RunRpgMakerAlreadyCleanAsync(
                resolved, options, commandText, manifestPath, manifest is not null, stdout, stderr, cancellationToken).ConfigureAwait(false);
        }

        var rolledBack = new RpgMakerDeployer().Rollback(
            resolved.Context,
            new RollbackOptions { Force = options.Force });
        if (!rolledBack.Ok || rolledBack.Value is null)
        {
            throw new CliFailure(rolledBack.Error ?? ForgeError.Create(ForgeErrorCodes.Internal, "回滚失败但没有错误信息。", null));
        }

        if (rolledBack.Value.AlreadyClean)
        {
            return await RunRpgMakerAlreadyCleanAsync(
                resolved, options, commandText, manifestPath, ledgerExists: true, stdout, stderr, cancellationToken).ConfigureAwait(false);
        }

        var rollbackReport = rolledBack.Value;
        WriteStage(resolved, PipelineStage.Verify, "rollback.json", rollbackReport, options.DryRun);

        var report = new VerifyReport
        {
            GeneratedAt = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Slug = resolved.Slug,
            GamePath = resolved.GameDirectory,
            DeploymentId = manifest.DeploymentId,
            ManifestPath = manifestPath,
            Mode = VerifyMode.Rollback,
        };
        report.Checks.Add(new VerifyCheck
        {
            Id = "r-rm-rollback",
            Name = "RPG Maker 回滚",
            Priority = VerifyPriority.P0,
            Status = rollbackReport.Ok && rollbackReport.HashMismatches.Count == 0 && rollbackReport.Errors.Count == 0
                ? VerifyCheckStatus.Pass
                : VerifyCheckStatus.Fail,
            Detail = $"还原 {rollbackReport.RestoredFiles.Count} / 删除 {rollbackReport.DeletedFiles.Count} / "
                + $"清理目录 {rollbackReport.CleanedDirectories.Count} / 哈希不一致 {rollbackReport.HashMismatches.Count}",
            Evidence = rollbackReport.Warnings.Take(5).ToList(),
        });
        report.Checks.Add(BuildRpgMakerUnregisteredCheck(resolved));
        report.Checks.Add(new VerifyCheck
        {
            Id = RpgMakerSpeechChecks.CheckId,
            Name = RpgMakerSpeechChecks.CheckName,
            Priority = VerifyPriority.P1,
            Status = VerifyCheckStatus.Skip,
            Detail = "回滚后不再验证朗读。",
        });
        report.Unverified.Add("回滚后不再验证朗读（插件已移除）。");
        report.Overall = VerifyReport.ComputeOverall(report.Checks);

        var write = await new VerifyReportWriter(resolved.GameDirectory)
            .WriteAsync(report, resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Verify), cancellationToken)
            .ConfigureAwait(false);
        if (!write.Ok || write.Value is null)
        {
            throw new CliFailure(write.Error ?? ForgeError.Create(ForgeErrorCodes.Io, "初检报告写入失败。", null));
        }

        await stdout.WriteLineAsync(
            $"[完成] 回滚：还原 {rollbackReport.RestoredFiles.Count} / 删除 {rollbackReport.DeletedFiles.Count} / "
            + $"清理目录 {rollbackReport.CleanedDirectories.Count}，哈希不一致 {rollbackReport.HashMismatches.Count}。").ConfigureAwait(false);
        foreach (var warning in rollbackReport.Warnings)
        {
            await stdout.WriteLineAsync($"  [注意] {warning}").ConfigureAwait(false);
        }

        var extra = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["manifestPath"] = manifestPath,
            ["restoredFiles"] = rollbackReport.RestoredFiles.Count,
            ["deletedFiles"] = rollbackReport.DeletedFiles.Count,
        };
        return await WriteRpgMakerVerifyOutcomeAsync(resolved, options, commandText, report, write.Value, null, extra, stdout, stderr, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> WriteRpgMakerVerifyOutcomeAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        VerifyReport report,
        VerifyReportOutput write,
        RpgMakerSpeechLogResult? speech,
        Dictionary<string, object?> extra,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken,
        string? messageOverride = null)
    {
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["engine"] = resolved.Detection.Family,
            ["mode"] = report.Mode.ToString().ToLowerInvariant(),
            ["installer"] = "rpgmaker-js",
            ["overall"] = report.Overall,
            ["checks"] = report.Checks.Count,
            ["failed"] = report.FailCount,
            ["skipped"] = report.SkipCount,
            ["unverified"] = report.Unverified,
            ["jsonPath"] = write.JsonPath,
            ["markdownPath"] = write.MarkdownPath,
        };
        foreach (var pair in extra)
        {
            data[pair.Key] = pair.Value;
        }

        if (speech is not null)
        {
            data["speech"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["check"] = RpgMakerSpeechChecks.CheckId,
                ["name"] = RpgMakerSpeechChecks.CheckName,
                ["status"] = speech.Status,
                ["detail"] = speech.Detail,
                ["metrics"] = speech.Metrics,
            };
        }

        await stdout.WriteLineAsync(
            $"[完成] 初检（{report.Mode}）：overall={report.Overall}，{report.Checks.Count} 项检查，失败 {report.FailCount} 项，"
            + $"跳过 {report.SkipCount} 项，运行期未验证 {report.Unverified.Count} 项。").ConfigureAwait(false);
        await stdout.WriteLineAsync($"  报告：{write.MarkdownPath}").ConfigureAwait(false);
        if (speech is not null)
        {
            await stdout.WriteLineAsync($"  语音证据：{speech.Detail}").ConfigureAwait(false);
        }

        var message = messageOverride ?? report.Overall switch
        {
            VerifyOverall.Pass => "初检通过（全部检查通过）。",
            VerifyOverall.PassWithSkips => $"初检完成但有 {report.SkipCount} 项跳过、{report.Unverified.Count} 项运行期未验证，不等于通过；见报告。",
            VerifyOverall.Partial => "初检部分通过：存在非阻断失败项，见报告。",
            _ => "初检未通过：存在阻断失败项，见报告与未验证项。",
        };
        var ok = report.Overall is VerifyOverall.Pass or VerifyOverall.PassWithSkips;
        var exit = ok ? ExitCodes.Success : ExitCodes.PartialSuccess;
        if (options.Json)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(
                new CliResponse
                {
                    Ok = ok,
                    Command = commandText,
                    Code = ok ? null : ForgeErrorCodes.Partial,
                    Message = message,
                    Data = data,
                },
                ForgeJson.Compact)).ConfigureAwait(false);
        }

        return exit;
    }

    private static RpgMakerManifest? TryLoadRpgMakerManifest(string manifestPath)
    {
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        try
        {
            return ForgeJson.Deserialize<RpgMakerManifest>(File.ReadAllText(manifestPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static bool IsRpgMakerInstalled(Resolved resolved, RpgMakerManifest? manifest)
    {
        // 只判断“账本存在且未回滚”。插件文件被改/缺失由 rm-installed 检查报 Fail（exit 5），
        // 不能当成“未安装”报 E_NOT_INSTALLED——否则安装后篡改会被误导成“还没装”。
        return manifest is not null && !manifest.RolledBack;
    }

    private static VerifyCheck BuildRpgMakerInstalledCheck(Resolved resolved, RpgMakerManifest manifest)
    {
        var pluginPath = ResolveGamePath(resolved.GameDirectory, manifest.PluginRelativePath);
        var pluginsPath = ResolveGamePath(resolved.GameDirectory, manifest.PluginsRelativePath);
        var details = new List<string>();
        var passed = true;

        var pluginEntry = FindRpgMakerManifestEntry(manifest, manifest.PluginRelativePath);
        if (!File.Exists(pluginPath))
        {
            passed = false;
            details.Add($"插件文件缺失：{manifest.PluginRelativePath}");
        }
        else if (pluginEntry?.Sha256After is { Length: > 0 } pluginSha && !FileHashes.MatchesFile(pluginPath, pluginSha))
        {
            passed = false;
            details.Add("插件文件哈希与安装时不一致（被改过或被替换）");
        }
        else
        {
            details.Add($"插件存在且哈希一致：{manifest.PluginRelativePath}");
        }

        if (!File.Exists(pluginsPath))
        {
            passed = false;
            details.Add($"注册文件缺失：{manifest.PluginsRelativePath}");
        }

        return new VerifyCheck
        {
            Id = "rm-installed",
            Name = "RPG Maker 插件文件",
            Priority = VerifyPriority.P0,
            Status = passed ? VerifyCheckStatus.Pass : VerifyCheckStatus.Fail,
            Detail = string.Join("；", details),
        };
    }

    private static VerifyCheck BuildRpgMakerRegisteredCheck(Resolved resolved)
    {
        var path = Path.GetDirectoryName(Path.GetDirectoryName(resolved.GameDirectory)) ?? resolved.GameDirectory;
        _ = path; // 仅用于说明：注册文件位置由账本给出，下面按两种布局兜底。
        var found = TryReadRpgMakerRegistration(resolved.GameDirectory, out var registrationCount, out var pluginsPath);
        return new VerifyCheck
        {
            Id = "rm-registered",
            Name = "RPG Maker $plugins 注册项",
            Priority = VerifyPriority.P0,
            Status = found && registrationCount == 1 ? VerifyCheckStatus.Pass : VerifyCheckStatus.Fail,
            Detail = found
                ? registrationCount == 1
                    ? $"{pluginsPath} 中注册项恰好 1 处"
                    : $"{pluginsPath} 中注册项出现 {registrationCount} 次（应为 1 次）"
                : $"找不到 plugins.js（{pluginsPath}），无法确认注册项",
            Evidence = found ? new List<string> { pluginsPath! } : new List<string>(),
        };
    }

    private static VerifyCheck BuildRpgMakerUnregisteredCheck(Resolved resolved)
    {
        var found = TryReadRpgMakerRegistration(resolved.GameDirectory, out var registrationCount, out var pluginsPath);
        return new VerifyCheck
        {
            Id = "rm-registered",
            Name = "RPG Maker $plugins 注册项",
            Priority = VerifyPriority.P0,
            Status = !found || registrationCount == 0 ? VerifyCheckStatus.Pass : VerifyCheckStatus.Fail,
            Detail = !found
                ? "plugins.js 不存在或已恢复为安装前状态（没有注册项记录）"
                : registrationCount == 0
                    ? $"{pluginsPath} 中已无本工具注册项"
                    : $"{pluginsPath} 中仍有 {registrationCount} 处本工具注册项（回滚未清干净）",
        };
    }

    private static VerifyCheck BuildRpgMakerBackupCheck(Resolved resolved, RpgMakerManifest manifest)
    {
        var entries = manifest.Files
            .Where(file => !string.IsNullOrWhiteSpace(file.BackupPath) && !string.IsNullOrWhiteSpace(file.Sha256Before))
            .ToList();
        if (entries.Count == 0)
        {
            return new VerifyCheck
            {
                Id = "rm-backup",
                Name = "RPG Maker 安装前备份",
                Priority = VerifyPriority.P1,
                Status = VerifyCheckStatus.Skip,
                Detail = "账本里没有需要备份的既有文件（或备份信息不完整）。",
            };
        }

        var details = new List<string>();
        var passed = true;
        foreach (var entry in entries)
        {
            var backupPath = ResolveGamePath(resolved.GameDirectory, entry.BackupPath!);
            if (!File.Exists(backupPath))
            {
                passed = false;
                details.Add($"备份缺失：{entry.BackupPath}");
                continue;
            }

            if (!FileHashes.MatchesFile(backupPath, entry.Sha256Before!))
            {
                passed = false;
                details.Add($"备份哈希不一致：{entry.BackupPath}");
            }
        }

        return new VerifyCheck
        {
            Id = "rm-backup",
            Name = "RPG Maker 安装前备份",
            Priority = VerifyPriority.P1,
            Status = passed ? VerifyCheckStatus.Pass : VerifyCheckStatus.Fail,
            Detail = passed ? $"{entries.Count} 个备份文件存在且哈希一致" : string.Join("；", details),
        };
    }

    private static bool TryReadRpgMakerRegistration(string gameDirectory, out int registrationCount, out string? pluginsPath)
    {
        registrationCount = 0;
        pluginsPath = null;
        foreach (var relative in new[] { RpgMakerGenerator.MvRegisterFile, RpgMakerGenerator.MzRegisterFile })
        {
            var candidate = ResolveGamePath(gameDirectory, relative);
            if (!File.Exists(candidate))
            {
                continue;
            }

            pluginsPath = candidate;
            try
            {
                var text = File.ReadAllText(candidate);
                var index = 0;
                while (true)
                {
                    var next = text.IndexOf(RpgMakerDeployer.PluginName, index, StringComparison.Ordinal);
                    if (next < 0)
                    {
                        break;
                    }

                    registrationCount++;
                    index = next + RpgMakerDeployer.PluginName.Length;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }

            return true;
        }

        return false;
    }

    private static RpgMakerManifestFile? FindRpgMakerManifestEntry(RpgMakerManifest manifest, string relativePath)
        => manifest.Files.FirstOrDefault(file =>
            string.Equals(NormalizeRelative(file.RelativePath), NormalizeRelative(relativePath), StringComparison.OrdinalIgnoreCase));

    private static string ResolveGamePath(string gameDirectory, string relativePath)
        => Path.IsPathRooted(relativePath)
            ? relativePath
            : Path.Combine(gameDirectory, NormalizeRelative(relativePath));

    private static string NormalizeRelative(string relativePath)
        => relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);

    // ===== HTML5/JS 引擎（0.2.92：GameCreator / WebGAL）=====

    private static bool IsHtmlScriptEngine(Resolved resolved)
        => string.Equals(resolved.Adapter.EngineId, GalA11yForge.Detection.GameCreator.GameCreatorHookCatalog.EngineId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(resolved.Adapter.EngineId, GalA11yForge.Detection.WebGal.WebGalHookCatalog.EngineId, StringComparison.OrdinalIgnoreCase);

    private static HtmlScriptDeploySpec GetHtmlScriptSpec(Resolved resolved)
        => string.Equals(resolved.Adapter.EngineId, GalA11yForge.Detection.WebGal.WebGalHookCatalog.EngineId, StringComparison.OrdinalIgnoreCase)
            ? HtmlScriptDeploySpec.WebGal
            : HtmlScriptDeploySpec.GameCreator;

    private static BuildResult CreateHtmlScriptSkippedBuild(Resolved resolved, GenerationResult generation)
        => new()
        {
            OutputDirectory = generation.ProjectDirectory,
            Artifacts = generation.Artifacts.Select(static artifact => artifact.RelativePath).ToList(),
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["skipped"] = "js-plugin-no-build",
                ["note"] = $"{resolved.Detection.Family} 是纯 JS 注入：没有 dotnet 构建步骤，直接 forge install。",
            },
        };

    private static async Task<int> RunHtmlScriptInstallAsync(
        Resolved resolved,
        CliOptions options,
        PatchPlan plan,
        string commandText,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var generation = await PrepareGenerationAsync(resolved, options, plan, stdout, cancellationToken).ConfigureAwait(false);
        var build = CreateHtmlScriptSkippedBuild(resolved, generation);
        WriteStage(resolved, PipelineStage.Build, "build.json", build, options.DryRun);

        var spec = GetHtmlScriptSpec(resolved);
        var deployed = HtmlScriptDeployer.Deploy(spec, resolved.GameDirectory, generation.ProjectDirectory, resolved.Workspace, options.Force, options.DryRun);
        if (!deployed.Ok || deployed.Value is null)
        {
            throw new CliFailure(deployed.Error ?? ForgeError.Create(ForgeErrorCodes.Internal, $"{spec.Family} 安装失败。", null));
        }

        var outcome = deployed.Value;
        WriteStage(resolved, PipelineStage.Deploy, "deploy.json", outcome, options.DryRun);
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["engine"] = resolved.Detection.Family,
            ["manifestPath"] = outcome.ManifestPath,
            ["indexHtmlPath"] = outcome.IndexHtmlPath,
            ["pluginPath"] = outcome.PluginPath,
            ["backupPath"] = outcome.BackupPath,
            ["alreadyInstalled"] = outcome.AlreadyInstalled,
        };
        await stdout.WriteLineAsync($"[完成] {spec.Family} 无障碍脚本已安装：{outcome.PluginPath}（index.html 已备份为 {spec.BackupRelativePath}）。").ConfigureAwait(false);
        return await WriteSuccessAsync(commandText, $"{spec.Family} 安装完成。", data, stdout, stderr, options.Json).ConfigureAwait(false);
    }

    private static async Task<int> RunHtmlScriptVerifyAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var spec = GetHtmlScriptSpec(resolved);
        if (options.Rollback)
        {
            var rolled = HtmlScriptDeployer.Rollback(spec, resolved.GameDirectory);
            if (!rolled.Ok || rolled.Value is null)
            {
                throw new CliFailure(rolled.Error ?? ForgeError.Create(ForgeErrorCodes.Internal, $"{spec.Family} 回滚失败。", null));
            }

            await stdout.WriteLineAsync($"[完成] {spec.Family} 已回滚：{spec.IndexHtmlRelativePath} 已恢复，新增脚本与账本已清理。").ConfigureAwait(false);
            return await WriteSuccessAsync(
                commandText,
                $"{spec.Family} 回滚完成。",
                new Dictionary<string, object?> { ["engine"] = spec.Family, ["mode"] = "rollback", ["rolledBack"] = true },
                stdout, stderr, options.Json).ConfigureAwait(false);
        }

        var manifestPath = HtmlScriptDeployer.GetManifestPath(resolved.GameDirectory);
        if (!File.Exists(manifestPath))
        {
            throw new CliFailure(ForgeError.Create(
                CliErrorCodes.NotInstalled,
                $"未找到 {spec.Family} 安装账本：{manifestPath}",
                "先运行 forge install 或 forge auto。"));
        }

        var manifest = ForgeJson.Deserialize<HtmlScriptManifest>(File.ReadAllText(manifestPath, Encoding.UTF8));
        var indexPath = Path.Combine(resolved.GameDirectory, spec.IndexHtmlRelativePath);
        var pluginPath = Path.Combine(resolved.GameDirectory, spec.PluginRelativePath.Replace('/', Path.DirectorySeparatorChar));
        var ok = manifest is not null
            && !manifest.RolledBack
            && File.Exists(pluginPath)
            && File.Exists(indexPath)
            && File.ReadAllText(indexPath, Encoding.UTF8).Contains(spec.InjectedLine, StringComparison.OrdinalIgnoreCase);

        if (!ok)
        {
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.ArtifactInvalid,
                $"{spec.Family} 安装完整性校验未通过（脚本缺失或 index.html 注入行缺失）。",
                "重新运行 forge install --force，或用 forge verify --rollback 还原。"));
        }

        await stdout.WriteLineAsync($"[完成] {spec.Family} 安装完整性检查通过（账本、注入行、脚本均完整；真机朗读需人工复核）。").ConfigureAwait(false);
        return await WriteSuccessAsync(
            commandText,
            $"{spec.Family} 初检通过（真机朗读仍需人工复核）。",
            new Dictionary<string, object?> { ["engine"] = spec.Family, ["mode"] = "install", ["overall"] = "pass_with_skips" },
            stdout, stderr, options.Json).ConfigureAwait(false);
    }

    // ===== TyranoScript（0.2.89 引擎扩展）=====

    private static bool IsTyrano(Resolved resolved)
        => string.Equals(resolved.Adapter.EngineId, TyranoHookCatalog.EngineId, StringComparison.OrdinalIgnoreCase);

    private static string TyranoFamily(Resolved resolved)
        => TyranoHookCatalog.TryNormalizeFamily(resolved.Detection.Family, out var family)
            ? family
            : resolved.Detection.Family;

    /// <summary>TyranoScript 的 build 阶段没有 dotnet 构建：造一个“已跳过”的 BuildResult。</summary>
    private static BuildResult CreateTyranoSkippedBuild(GenerationResult generation)
        => new()
        {
            OutputDirectory = generation.ProjectDirectory,
            Artifacts = generation.Artifacts.Select(static artifact => artifact.RelativePath).ToList(),
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["skipped"] = "js-plugin-no-build",
                ["buildMode"] = TyranoGenerator.BuildMode,
                ["note"] = "TyranoScript 是纯 JS 注入：没有 dotnet 构建步骤，直接 forge install。",
            },
        };

    private static async Task<int> RunTyranoInstallAsync(
        Resolved resolved,
        CliOptions options,
        PatchPlan plan,
        string commandText,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var generation = await PrepareGenerationAsync(resolved, options, plan, stdout, cancellationToken).ConfigureAwait(false);
        var build = CreateTyranoSkippedBuild(generation);
        WriteStage(resolved, PipelineStage.Build, "build.json", build, options.DryRun);

        var pluginSource = Path.Combine(generation.ProjectDirectory, TyranoGenerator.PluginFileName);
        if (!File.Exists(pluginSource))
        {
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.ArtifactMissing,
                $"生成的 Tyrano 注入脚本不存在，无法安装：{pluginSource}",
                "先运行 forge generate；若生成失败按错误码处理，不要手工伪造插件。"));
        }

        var deployed = TyranoDeployer.Deploy(
            resolved.Context,
            pluginSource,
            new TyranoDeployOptions
            {
                Force = options.Force,
                DeploymentId = resolved.Workspace.NewWorkId("deploy"),
                PluginVersion = generation.Metadata.TryGetValue("generatorVersion", out var version) ? version : ForgeInfo.Version,
            });
        if (!deployed.Ok || deployed.Value is null)
        {
            throw new CliFailure(deployed.Error ?? ForgeError.Create(ForgeErrorCodes.Internal, "TyranoScript 安装失败但没有错误信息。", null));
        }

        var outcome = deployed.Value;
        WriteStage(resolved, PipelineStage.Deploy, "deploy.json", outcome, options.DryRun);

        var pluginPath = ResolveGamePath(resolved.GameDirectory, TyranoDeployer.PluginRelativePath);
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["engine"] = resolved.Detection.Family,
            ["family"] = TyranoFamily(resolved),
            ["reused"] = options.Reuse,
            ["skipped"] = TyranoGenerator.BuildMode,
            ["manifestPath"] = outcome.ManifestPath,
            ["indexHtmlPath"] = outcome.IndexHtmlPath,
            ["pluginPath"] = pluginPath,
            ["backupPath"] = outcome.BackupPath,
            ["alreadyInstalled"] = outcome.AlreadyInstalled,
            ["installedFiles"] = outcome.Manifest.NewFiles.Count,
            ["warnings"] = outcome.Warnings,
            ["dryRun"] = false,
        };

        await stdout.WriteLineAsync($"[完成] 已安装 TyranoScript 注入：{outcome.IndexHtmlPath}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"  插件：{pluginPath}").ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(outcome.Manifest.InjectedLine))
        {
            await stdout.WriteLineAsync($"  注入行：{outcome.Manifest.InjectedLine}").ConfigureAwait(false);
        }

        await stdout.WriteLineAsync($"  安装清单：{outcome.ManifestPath}").ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(outcome.BackupPath))
        {
            await stdout.WriteLineAsync($"  备份：{outcome.BackupPath}").ConfigureAwait(false);
        }

        foreach (var warning in outcome.Warnings)
        {
            await stdout.WriteLineAsync($"  [注意] {warning}").ConfigureAwait(false);
        }

        await stdout.WriteLineAsync(
            "  下一步：启动游戏听第一句；然后 forge verify（没有 --speech-log 时默认读取游戏目录下的 "
            + "gala11y-speech.log；没有日志时朗读只能标未验证）。").ConfigureAwait(false);
        return await WriteSuccessAsync(
            commandText,
            $"安装完成：{outcome.Manifest.NewFiles.Count} 个新增文件、{((!string.IsNullOrEmpty(outcome.Manifest.IndexHtmlShaBefore) && !string.IsNullOrEmpty(outcome.Manifest.IndexHtmlShaAfter) && !string.Equals(outcome.Manifest.IndexHtmlShaBefore, outcome.Manifest.IndexHtmlShaAfter, StringComparison.OrdinalIgnoreCase)) ? 1 : 0)} 个改写文件，清单在 {outcome.ManifestPath}。",
            data,
            stdout,
            stderr,
            options.Json).ConfigureAwait(false);
    }

    private static async Task<int> RunTyranoVerifyAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var manifestPath = TyranoDeployer.DefaultManifestPath(resolved.GameDirectory);
        var mode = options.Rollback ? VerifyMode.Rollback : VerifyMode.Install;
        var manifest = TryLoadTyranoManifest(manifestPath);

        if (mode == VerifyMode.Rollback)
        {
            if (manifest is null && File.Exists(manifestPath))
            {
                throw new CliFailure(ForgeError.Create(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"TyranoScript 安装清单损坏，无法安全回滚：{manifestPath}",
                    "人工检查/移走 .gala11y\\install-manifest.json；如需从备份恢复 index.html，请先确认备份存在再操作；可用 forge diagnose 生成修复简报。",
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["manifestPath"] = manifestPath }));
            }

            if (manifest is null)
            {
                var residuals = TyranoDeployer.FindResiduals(resolved.GameDirectory);
                if (residuals.Count > 0)
                {
                    if (!options.Force)
                    {
                        throw new CliFailure(ForgeError.Create(
                            ForgeErrorCodes.ArtifactInvalid,
                            $"检测到 TyranoScript 补丁残留，但缺少 .gala11y/install-manifest.json 账本，无法确认安装前状态：{string.Join("、", residuals)}",
                            "如需自动接管，运行 forge verify --rollback --force：会用 index.html.gala11y.bak 还原 index.html（覆盖前另存当前文件），并删除本工具新增的插件文件；也可手动用备份还原后删掉插件文件。",
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["manifestPath"] = manifestPath,
                                ["residuals"] = string.Join(",", residuals),
                            }));
                    }

                    var takeover = TyranoDeployer.TakeoverResiduals(
                        resolved.Context,
                        new RollbackOptions { Force = true });
                    if (!takeover.Ok || takeover.Value is null)
                    {
                        throw new CliFailure(takeover.Error ?? ForgeError.Create(ForgeErrorCodes.Internal, "残留接管失败但没有错误信息。", null));
                    }

                    WriteStage(resolved, PipelineStage.Verify, "rollback.json", takeover.Value, options.DryRun);
                    return await WriteTyranoResidualRollbackAsync(
                        resolved, options, commandText, manifestPath, takeover.Value, stdout, stderr, cancellationToken).ConfigureAwait(false);
                }
            }
            return await RunTyranoRollbackAsync(resolved, options, commandText, manifestPath, manifest, stdout, stderr, cancellationToken).ConfigureAwait(false);
        }

        if (manifest is null)
        {
            var residuals = TyranoDeployer.FindResiduals(resolved.GameDirectory);
            if (residuals.Count > 0)
            {
                throw new CliFailure(ForgeError.Create(
                    ForgeErrorCodes.ArtifactInvalid,
                    $"检测到 TyranoScript 补丁残留，但缺少 .gala11y/install-manifest.json 账本，无法验收：{string.Join("、", residuals)}",
                    "先运行 forge verify --rollback --force 接管清理，或手动用 index.html.gala11y.bak 还原 index.html 并删除 GalA11y_Tyrano.js；然后重新 install，再用 forge diagnose 复查。",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["manifestPath"] = manifestPath,
                        ["residuals"] = string.Join(",", residuals),
                    }));
            }
        }
        if (!IsTyranoInstalled(resolved, manifest))
        {
            var notInstalled = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["engine"] = resolved.Detection.Family,
                ["mode"] = "install",
                ["installed"] = false,
                ["manifestPath"] = manifestPath,
            };
            var error = ForgeError.Create(
                CliErrorCodes.NotInstalled,
                $"TyranoScript 插件尚未安装，无法验收（未安装不等于通过）：先运行 forge install。清单：{manifestPath}",
                "先运行一次 forge install（参数与本条 verify 相同）；如果刚刚回滚过，同样需要重新安装。未安装时 verify 不解析语音日志，也不会以 0 退出。",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["manifestPath"] = manifestPath });
            return await WriteFailureAsync(error, commandText, stdout, stderr, options.Json, notInstalled).ConfigureAwait(false);
        }

        var report = new VerifyReport
        {
            GeneratedAt = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Slug = resolved.Slug,
            GamePath = resolved.GameDirectory,
            DeploymentId = manifest!.DeploymentId,
            ManifestPath = manifestPath,
            Mode = VerifyMode.Install,
        };

        var verifyOptions = new VerifyOptions
        {
            GameDirectory = resolved.GameDirectory,
            WorkspaceRoot = resolved.WorkspaceRoot,
            Slug = resolved.Slug,
            ManifestPath = manifestPath,
            Mode = VerifyMode.Install,
            ProbeEnvironment = true,
            SpeechLogPath = options.SpeechLogPath,
        };
        var tyranoChecks = await TyranoSpeechChecks.RunAsync(report, verifyOptions, cancellationToken).ConfigureAwait(false);
        report.Overall = VerifyReport.ComputeOverall(report.Checks);

        var write = await new VerifyReportWriter(resolved.GameDirectory)
            .WriteAsync(report, resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Verify), cancellationToken)
            .ConfigureAwait(false);
        if (!write.Ok || write.Value is null)
        {
            throw new CliFailure(write.Error ?? ForgeError.Create(ForgeErrorCodes.Io, "初检报告写入失败。", null));
        }

        var extra = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["family"] = manifest.Family,
            ["manifestPath"] = manifestPath,
            ["indexHtmlPath"] = ResolveGamePath(resolved.GameDirectory, manifest.IndexHtmlRelativePath),
            ["pluginPath"] = ResolveGamePath(resolved.GameDirectory, TyranoDeployer.PluginRelativePath),
            ["backupPath"] = ResolveGamePath(resolved.GameDirectory, manifest.BackupRelativePath),
        };
        return await WriteTyranoVerifyOutcomeAsync(
            resolved,
            options,
            commandText,
            report,
            write.Value,
            tyranoChecks.Find(TyranoSpeechChecks.CheckSpeechId),
            extra,
            stdout,
            stderr,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> RunTyranoRollbackAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        string manifestPath,
        TyranoManifest? manifest,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (manifest is null || manifest.RolledBack)
        {
            return await RunTyranoAlreadyCleanAsync(
                resolved, options, commandText, manifestPath, manifest is not null, stdout, stderr, cancellationToken).ConfigureAwait(false);
        }

        var rolledBack = TyranoDeployer.Rollback(
            resolved.Context,
            new RollbackOptions { Force = options.Force });
        if (!rolledBack.Ok || rolledBack.Value is null)
        {
            throw new CliFailure(rolledBack.Error ?? ForgeError.Create(ForgeErrorCodes.Internal, "回滚失败但没有错误信息。", null));
        }

        if (rolledBack.Value.AlreadyClean)
        {
            return await RunTyranoAlreadyCleanAsync(
                resolved, options, commandText, manifestPath, ledgerExists: true, stdout, stderr, cancellationToken).ConfigureAwait(false);
        }

        var rollbackReport = rolledBack.Value;
        WriteStage(resolved, PipelineStage.Verify, "rollback.json", rollbackReport, options.DryRun);

        var report = new VerifyReport
        {
            GeneratedAt = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Slug = resolved.Slug,
            GamePath = resolved.GameDirectory,
            DeploymentId = manifest.DeploymentId,
            ManifestPath = manifestPath,
            Mode = VerifyMode.Rollback,
        };
        report.Checks.Add(new VerifyCheck
        {
            Id = "r-ts-rollback",
            Name = "TyranoScript 回滚",
            Priority = VerifyPriority.P0,
            Status = rollbackReport.Ok && rollbackReport.HashMismatches.Count == 0 && rollbackReport.Errors.Count == 0
                ? VerifyCheckStatus.Pass
                : VerifyCheckStatus.Fail,
            Detail = $"还原 {rollbackReport.RestoredFiles.Count} / 删除 {rollbackReport.DeletedFiles.Count} / "
                + $"清理目录 {rollbackReport.CleanedDirectories.Count} / 哈希不一致 {rollbackReport.HashMismatches.Count}",
            Evidence = rollbackReport.Warnings.Take(5).ToList(),
        });
        report.Checks.Add(BuildTyranoRollbackRegisteredCheck(resolved, manifest, rollbackReport));
        report.Unverified.Add("回滚后 ts-registered 不再判定：index.html 已按账本还原（已还原=不再适用，不判通过）。");
        report.Checks.Add(new VerifyCheck
        {
            Id = TyranoSpeechChecks.CheckSpeechId,
            Name = "TyranoScript 朗读日志",
            Priority = VerifyPriority.P1,
            Status = VerifyCheckStatus.Skip,
            Detail = "回滚后不再验证朗读。",
        });
        report.Unverified.Add("回滚后不再验证朗读（注入已移除）。");
        report.Overall = VerifyReport.ComputeOverall(report.Checks);

        var write = await new VerifyReportWriter(resolved.GameDirectory)
            .WriteAsync(report, resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Verify), cancellationToken)
            .ConfigureAwait(false);
        if (!write.Ok || write.Value is null)
        {
            throw new CliFailure(write.Error ?? ForgeError.Create(ForgeErrorCodes.Io, "初检报告写入失败。", null));
        }

        await stdout.WriteLineAsync(
            $"[完成] 回滚：还原 {rollbackReport.RestoredFiles.Count} / 删除 {rollbackReport.DeletedFiles.Count} / "
            + $"清理目录 {rollbackReport.CleanedDirectories.Count}，哈希不一致 {rollbackReport.HashMismatches.Count}。").ConfigureAwait(false);
        foreach (var warning in rollbackReport.Warnings)
        {
            await stdout.WriteLineAsync($"  [注意] {warning}").ConfigureAwait(false);
        }

        var extra = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["manifestPath"] = manifestPath,
            ["indexHtmlPath"] = ResolveGamePath(resolved.GameDirectory, manifest.IndexHtmlRelativePath),
            ["restoredFiles"] = rollbackReport.RestoredFiles.Count,
            ["deletedFiles"] = rollbackReport.DeletedFiles.Count,
        };
        return await WriteTyranoVerifyOutcomeAsync(
            resolved, options, commandText, report, write.Value, null, extra, stdout, stderr, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 与 RPG Maker 对齐：账本不存在（从未安装/已回滚）或已标记回滚时，二次回滚必须幂等 exit 0。
    /// 只有账本存在且损坏时才报错（见 RunTyranoVerifyAsync 的前置判断）。
    /// </summary>
    private static async Task<int> WriteTyranoResidualRollbackAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        string manifestPath,
        RollbackReport rollbackReport,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var report = new VerifyReport
        {
            GeneratedAt = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Slug = resolved.Slug,
            GamePath = resolved.GameDirectory,
            ManifestPath = manifestPath,
            Mode = VerifyMode.Rollback,
        };
        var ok = rollbackReport.Ok && rollbackReport.HashMismatches.Count == 0 && rollbackReport.Errors.Count == 0;
        report.Checks.Add(new VerifyCheck
        {
            Id = "r-ts-rollback",
            Name = "TyranoScript 回滚",
            Priority = VerifyPriority.P0,
            Status = ok ? VerifyCheckStatus.Pass : VerifyCheckStatus.Fail,
            Detail = $"账本缺失，--force 按残留接管：还原 {rollbackReport.RestoredFiles.Count} / 删除 {rollbackReport.DeletedFiles.Count} / "
                + $"清理目录 {rollbackReport.CleanedDirectories.Count} / 哈希不一致 {rollbackReport.HashMismatches.Count}",
            Evidence = rollbackReport.Warnings.Take(5).ToList(),
        });
        report.Checks.Add(new VerifyCheck
        {
            Id = TyranoSpeechChecks.CheckSpeechId,
            Name = "TyranoScript 朗读日志",
            Priority = VerifyPriority.P1,
            Status = VerifyCheckStatus.Skip,
            Detail = "回滚后不再验证朗读。",
        });
        report.Unverified.Add("回滚后不再验证朗读（注入已移除）。");
        report.Overall = VerifyReport.ComputeOverall(report.Checks);

        var write = await new VerifyReportWriter(resolved.GameDirectory)
            .WriteAsync(report, resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Verify), cancellationToken)
            .ConfigureAwait(false);
        if (!write.Ok || write.Value is null)
        {
            throw new CliFailure(write.Error ?? ForgeError.Create(ForgeErrorCodes.Io, "回滚报告写入失败。", null));
        }

        var message = $"TyranoScript 账本缺失，已按残留文件接管回滚（--force）：还原 {rollbackReport.RestoredFiles.Count} / "
            + $"删除 {rollbackReport.DeletedFiles.Count} / 清理目录 {rollbackReport.CleanedDirectories.Count}。";
        await stdout.WriteLineAsync($"[完成] {message}").ConfigureAwait(false);

        var extra = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["manifestPath"] = manifestPath,
            ["alreadyClean"] = false,
            ["residualTakeover"] = true,
            ["restoredFiles"] = rollbackReport.RestoredFiles.Count,
            ["deletedFiles"] = rollbackReport.DeletedFiles.Count,
        };
        return await WriteTyranoVerifyOutcomeAsync(
            resolved, options, commandText, report, write.Value, null, extra, stdout, stderr, cancellationToken, message).ConfigureAwait(false);
    }
    private static async Task<int> RunTyranoAlreadyCleanAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        string manifestPath,
        bool ledgerExists,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var rollbackReport = new RollbackReport
        {
            GameDirectory = resolved.GameDirectory,
            WorkspaceRoot = resolved.WorkspaceRoot,
            ManifestPath = manifestPath,
            DryRun = options.DryRun,
            AlreadyClean = true,
            Ok = true,
        };
        rollbackReport.Warnings.Add(ledgerExists
            ? "该 TyranoScript 部署账本已标记为已回滚，跳过重复回滚，未写入任何文件。"
            : "未找到 TyranoScript 部署账本（可能已回滚过或从未安装），已是干净状态，未写入任何文件。");
        WriteStage(resolved, PipelineStage.Verify, "rollback.json", rollbackReport, options.DryRun);

        var report = new VerifyReport
        {
            GeneratedAt = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Slug = resolved.Slug,
            GamePath = resolved.GameDirectory,
            ManifestPath = manifestPath,
            Mode = VerifyMode.Rollback,
        };
        report.Checks.Add(new VerifyCheck
        {
            Id = "r-ts-rollback",
            Name = "TyranoScript 回滚",
            Priority = VerifyPriority.P0,
            Status = VerifyCheckStatus.Pass,
            Detail = ledgerExists
                ? "账本已标记为已回滚，已是干净状态，无需重复回滚。"
                : "未找到安装账本（可能已回滚过或从未安装），已是干净状态，无需回滚。",
        });
        report.Checks.Add(new VerifyCheck
        {
            Id = TyranoSpeechChecks.CheckSpeechId,
            Name = "TyranoScript 朗读日志",
            Priority = VerifyPriority.P1,
            Status = VerifyCheckStatus.Skip,
            Detail = "回滚后不再验证朗读。",
        });
        report.Unverified.Add("回滚后不再验证朗读（注入已移除）。");
        report.Overall = VerifyReport.ComputeOverall(report.Checks);

        var write = await new VerifyReportWriter(resolved.GameDirectory)
            .WriteAsync(report, resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Verify), cancellationToken)
            .ConfigureAwait(false);
        if (!write.Ok || write.Value is null)
        {
            throw new CliFailure(write.Error ?? ForgeError.Create(ForgeErrorCodes.Io, "初检报告写入失败。", null));
        }

        const string message = "TyranoScript 已是干净状态，无需回滚（未写入任何文件）。";
        await stdout.WriteLineAsync($"[完成] {message}").ConfigureAwait(false);

        var extra = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["manifestPath"] = manifestPath,
            ["alreadyClean"] = true,
            ["restoredFiles"] = 0,
            ["deletedFiles"] = 0,
        };
        return await WriteTyranoVerifyOutcomeAsync(
            resolved, options, commandText, report, write.Value, null, extra, stdout, stderr, cancellationToken, message).ConfigureAwait(false);
    }

    private static async Task<int> WriteTyranoVerifyOutcomeAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        VerifyReport report,
        VerifyReportOutput write,
        VerifyCheck? speech,
        Dictionary<string, object?> extra,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken,
        string? messageOverride = null)
    {
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["engine"] = resolved.Detection.Family,
            ["mode"] = report.Mode.ToString().ToLowerInvariant(),
            ["installer"] = "tyrano-js",
            ["overall"] = report.Overall,
            ["checks"] = report.Checks.Count,
            ["failed"] = report.FailCount,
            ["skipped"] = report.SkipCount,
            ["unverified"] = report.Unverified,
            ["jsonPath"] = write.JsonPath,
            ["markdownPath"] = write.MarkdownPath,
        };
        foreach (var pair in extra)
        {
            data[pair.Key] = pair.Value;
        }

        if (speech is not null)
        {
            data["speech"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["check"] = TyranoSpeechChecks.CheckSpeechId,
                ["name"] = speech.Name,
                ["status"] = speech.Status.ToString(),
                ["detail"] = speech.Detail,
                ["metrics"] = speech.Metrics,
            };
        }

        await stdout.WriteLineAsync(
            $"[完成] 初检（{report.Mode}）：overall={report.Overall}，{report.Checks.Count} 项检查，失败 {report.FailCount} 项，"
            + $"跳过 {report.SkipCount} 项，运行期未验证 {report.Unverified.Count} 项。").ConfigureAwait(false);
        await stdout.WriteLineAsync($"  报告：{write.MarkdownPath}").ConfigureAwait(false);
        if (speech is not null)
        {
            await stdout.WriteLineAsync($"  语音证据：{speech.Detail}").ConfigureAwait(false);
        }

        var message = messageOverride ?? report.Overall switch
        {
            VerifyOverall.Pass => "初检通过（全部检查通过）。",
            VerifyOverall.PassWithSkips => $"初检完成但有 {report.SkipCount} 项跳过、{report.Unverified.Count} 项运行期未验证，不等于通过；见报告。",
            VerifyOverall.Partial => "初检部分通过：存在非阻断失败项，见报告。",
            _ => "初检未通过：存在阻断失败项，见报告与未验证项。",
        };
        var ok = report.Overall is VerifyOverall.Pass or VerifyOverall.PassWithSkips;
        var exit = ok ? ExitCodes.Success : ExitCodes.PartialSuccess;
        if (options.Json)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(
                new CliResponse
                {
                    Ok = ok,
                    Command = commandText,
                    Code = ok ? null : ForgeErrorCodes.Partial,
                    Message = message,
                    Data = data,
                },
                ForgeJson.Compact)).ConfigureAwait(false);
        }

        return exit;
    }

    private static TyranoManifest? TryLoadTyranoManifest(string manifestPath)
    {
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        try
        {
            return ForgeJson.Deserialize<TyranoManifest>(File.ReadAllText(manifestPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static bool IsTyranoInstalled(Resolved resolved, TyranoManifest? manifest)
    {
        if (manifest is null || manifest.RolledBack)
        {
            return false;
        }

        var pluginPath = ResolveGamePath(resolved.GameDirectory, TyranoDeployer.PluginRelativePath);
        if (!File.Exists(pluginPath))
        {
            return false;
        }

        var index = ResolveGamePath(resolved.GameDirectory, manifest.IndexHtmlRelativePath);
        return File.Exists(index) && IndexContains(index, TyranoSpeechChecks.InjectionMarker);
    }

    /// <summary>
    /// F-4：回滚后的 ts-registered 不能按“index.html 里还有没有注入标记”判 Fail。
    /// 账本还原会回到安装前状态；如果安装前本来就有外部注入（--force 接管场景），
    /// 标记仍存在是正确结果，不是“回滚未清干净”。回滚动作与哈希一致性由 r-ts-rollback 判定，
    /// 这里明确“已还原=不再适用，不判通过”。
    /// </summary>
    private static VerifyCheck BuildTyranoRollbackRegisteredCheck(
        Resolved resolved,
        TyranoManifest manifest,
        RollbackReport rollbackReport)
    {
        var restored = rollbackReport.Ok
            && rollbackReport.HashMismatches.Count == 0
            && rollbackReport.Errors.Count == 0;
        var index = ResolveGamePath(resolved.GameDirectory, manifest.IndexHtmlRelativePath);
        var detail = restored
            ? "回滚后不再检查注入项：index.html 已按账本还原到安装前状态（已还原=不再适用，不判通过）。"
                + "安装前若已有外部注入，它属于安装前历史，不是本工具未清干净。"
            : "回滚未完全成功：注入项不单独判定，见 r-ts-rollback（已还原=不再适用，不判通过）。";
        return new VerifyCheck
        {
            Id = TyranoSpeechChecks.CheckRegisteredId,
            Name = "TyranoScript index.html 注入",
            Priority = VerifyPriority.P0,
            Status = VerifyCheckStatus.Skip,
            Detail = detail,
            Evidence = File.Exists(index)
                ? new List<string> { $"index.html：{Path.GetFileName(index)}" }
                : new List<string>(),
        };
    }

    private static bool IndexContains(string path, string marker)
    {
        try
        {
            return File.ReadAllText(path).Contains(marker, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static int CountOccurrences(string text, string marker)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(marker, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += marker.Length;
        }

        return count;
    }


    /// <summary>
    /// 生成/构建/安装前的加载器兼容性闸门（只对 Unity Mono 生效）。
    /// 背景：R20 实测，厂商裁剪 mscorlib 会缺 Module.GetPEKind，BepInEx 5/6 预加载器必崩，
    /// 换 MelonLoader 也不可用；这种游戏不能假装能自动注入，必须明确拒绝并给人工建议。
    /// </summary>
    private static void EnsureLoaderCompat(Resolved resolved, TextWriter stderr)
    {
        if (!IsUnityMono(resolved))
        {
            return;
        }

        var compat = LoaderCompatProbe.Probe(resolved.GameDirectory);
        if (compat.IsUnsupported)
        {
            var detail = string.Join("；", compat.Evidence.Take(3));
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.EngineUnsupported,
                $"该游戏裁剪了 .NET 基础库（mscorlib 缺 Module.GetPEKind），BepInEx 5/6 预加载器都会崩溃，无法自动注入。{detail}",
                "这不是工具缺陷，是游戏方裁剪运行库导致；换 BepInEx 6 或 MelonLoader 也已实测不可行。"
                + "请把游戏名/版本反馈给我们；当前版本会拒绝对它生成可安装补丁。详见 research/26-loader-compat/REPORT.md。"));
        }

        if (compat.IsDegraded)
        {
            stderr.WriteLine("[警告] 该游戏裁剪了 Unity API Input.anyKeyDown，生成的键位读取代码可能编译失败（CS0117）；若失败请按生成物 README 的人工待办处理。");
            foreach (var todo in compat.ManualTodos)
            {
                stderr.WriteLine($"[警告] {todo}");
            }
        }
    }

    /// <summary>
    /// 在工作区、exe 所在目录（含单文件发布的真实 exe 目录）和 exe 旁的 bepinex6\ 里
    /// 查找 BepInEx 6 离线包。找不到返回 null，由部署器给出带官方下载地址的诚实错误。
    /// </summary>
    private static string? ResolveBepInEx6Package(Resolved resolved, CliOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.BepInExPath))
        {
            return options.BepInExPath;
        }

        var searchRoots = new List<string> { resolved.Workspace.RootPath };
        void AddRoot(string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                return;
            }

            foreach (var existing in searchRoots)
            {
                if (string.Equals(existing, directory, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            searchRoots.Add(directory);
        }

        AddRoot(AppContext.BaseDirectory);
        AddRoot(Path.GetDirectoryName(Environment.ProcessPath));

        var found = BepInEx6Locator.FindCandidates(searchRoots);
        return found.Ok && found.Value is { Count: > 0 } ? found.Value[0] : null;
    }

    /// <summary>
    /// 在工作区、exe 所在目录（含单文件发布的真实 exe 目录）和 exe 旁的 bepinex\ 里查找 BepInEx 离线包。
    /// build 与 install 共用，避免“构建能找到、安装找不到”的不一致。
    /// </summary>
    private static ForgeResult<string> ResolveBepInExPackage(Resolved resolved, CliOptions options)
    {
        var searchRoots = new List<string> { resolved.Workspace.RootPath };
        void AddRoot(string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                return;
            }

            foreach (var existing in searchRoots)
            {
                if (string.Equals(existing, directory, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            searchRoots.Add(directory);
        }

        AddRoot(AppContext.BaseDirectory);
        AddRoot(Path.GetDirectoryName(Environment.ProcessPath));

        var found = BepInExLocator.FindCandidates(searchRoots, options.BepInExPath);
        if (!found.Ok || found.Value is null || found.Value.Count == 0)
        {
            return ForgeResult<string>.Failure(found.Error ?? ForgeError.Create(
                ForgeErrorCodes.DependencyMissing,
                "找不到 BepInEx 5.4.23.5 离线包。",
                "把 BepInEx_win_x64_5.4.23.5.zip 放进工作区缓存或 forge.exe 旁边的 bepinex\\ 目录，或用 --bepinex <zip> 指定路径。"));
        }

        return ForgeResult<string>.Success(found.Value[0]);
    }

    /// <summary>把 BepInEx 离线包解到工作区暂存目录，返回 BepInEx\core 路径；找不到包时返回失败（调用方可决定是否继续）。</summary>
    private static ForgeResult<string> StageBepInExCore(Resolved resolved, CliOptions options)
    {
        var packagePath = ResolveBepInExPackage(resolved, options);
        if (!packagePath.Ok || string.IsNullOrWhiteSpace(packagePath.Value))
        {
            return ForgeResult<string>.Failure(packagePath.Error ?? ForgeError.Create(
                ForgeErrorCodes.DependencyMissing,
                "找不到 BepInEx 5.4.23.5 离线包，无法准备构建依赖。",
                "把 BepInEx_win_x64_5.4.23.5.zip 放进工作区缓存或 forge.exe 旁边的 bepinex\\ 目录，或用 --bepinex <zip> 指定路径。"));
        }

        var package = BepInExPackage.Open(packagePath.Value);
        if (!package.Ok || package.Value is null)
        {
            return ForgeResult<string>.Failure(package.Error ?? ForgeError.Create(
                ForgeErrorCodes.DependencyMissing,
                "BepInEx 离线包无法读取。",
                "重新下载官方 5.4.23.5 win x64 包并校验 SHA-256。"));
        }

        var stagingRoot = resolved.Workspace.WorkDirectory(resolved.Workspace.NewWorkId("bepinex-core"));
        var coreDirectory = Path.Combine(stagingRoot, "BepInEx", "core");
        if (File.Exists(Path.Combine(coreDirectory, "BepInEx.dll")))
        {
            return ForgeResult<string>.Success(coreDirectory);
        }

        try
        {
            Directory.CreateDirectory(stagingRoot);
            foreach (var entry in package.Value.Entries)
            {
                if (!entry.RelativePath.StartsWith("BepInEx/", StringComparison.OrdinalIgnoreCase)
                    && !entry.RelativePath.StartsWith("BepInEx\\", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var target = Path.GetFullPath(Path.Combine(stagingRoot, entry.RelativePath.Replace('\\', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(stagingRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    return ForgeResult<string>.Failure(ForgeError.Create(
                        ForgeErrorCodes.PathUnsafe,
                        $"BepInEx 包里的路径越界：{entry.RelativePath}",
                        "离线包可能损坏或被篡改，重新下载官方包。"));
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, package.Value.ReadBytes(entry.RelativePath));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return ForgeResult<string>.Failure(ForgeError.Create(
                ForgeErrorCodes.Io,
                $"解压 BepInEx 失败：{ex.Message}",
                "检查工作区磁盘空间与杀软拦截；也可手工解压后把 --bepinex 指向 zip。"));
        }

        if (!File.Exists(Path.Combine(coreDirectory, "BepInEx.dll")))
        {
            return ForgeResult<string>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArtifactMissing,
                "BepInEx 包里没有 BepInEx/core/BepInEx.dll。",
                "确认下载的是 win x64 发行包，不是源码包。"));
        }

        return ForgeResult<string>.Success(coreDirectory);
    }

    private static async Task<int> RunReportAsync(
        Resolved resolved,
        CliOptions options,
        string commandText,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        // 优先复用工作区里的分析/方案产物：既能给无适配器引擎导出报告（Ghidra 兜底），
        // 也能让 report 不必每次重跑 Ghidra。
        var analysis = TryReadStage<AnalysisReport>(resolved, PipelineStage.Analyze, "analysis.json");
        var plan = TryReadStage<PatchPlan>(resolved, PipelineStage.Plan, "plan.json");

        if (analysis is null)
        {
            if (resolved.AutoAdvanced)
            {
                await stderr.WriteLineAsync(
                    "报告需要先分析：该引擎没有内置适配器，已自动改用 Ghidra 高级分析（只读，可能较慢）。").ConfigureAwait(false);
            }

            (analysis, _) = await AnalyzeWithOptionalGhidraAsync(
                resolved,
                options,
                cancellationToken).ConfigureAwait(false);
        }

        if (plan is null)
        {
            plan = resolved.Adapter.Planner is null
                ? BuildAdapterlessPlan(resolved, analysis)
                : (await PlanAsync(resolved, options, analysis, stdout, cancellationToken).ConfigureAwait(false)).Plan;
        }

        await WarnIfNoTextHooksAsync(plan, stderr).ConfigureAwait(false);
        await WarnIfNoDialogueEntryAsync(plan, stderr).ConfigureAwait(false);

        var report = ReportDocument.FromAnalysis(analysis, plan);
        report.GameSlug = resolved.Slug;
        report.GamePath = resolved.GameDirectory;
        report.GeneratedAt = DateTimeOffset.Now.ToString("O");

        var outputDirectory = string.IsNullOrWhiteSpace(options.OutputPath)
            ? resolved.Workspace.ReportDirectory(resolved.Slug)
            : Path.GetFullPath(options.OutputPath);

        if (options.DryRun)
        {
            var dryData = new Dictionary<string, object?>
            {
                ["engine"] = resolved.Detection.Family,
                ["route"] = RouteWire(plan.Route),
                ["outputDirectory"] = outputDirectory,
                ["dryRun"] = true,
            };
            await stdout.WriteLineAsync($"[完成] dry-run：报告将写到 {outputDirectory}，未写文件。").ConfigureAwait(false);
            return await WriteSuccessAsync(commandText, "dry-run 完成，未写报告。", dryData, stdout, stderr, options.Json).ConfigureAwait(false);
        }

        Directory.CreateDirectory(outputDirectory);
        var writer = new JsonMarkdownReportWriter(gameDirectory: resolved.GameDirectory);
        var written = await writer.WriteAsync(report, outputDirectory, cancellationToken).ConfigureAwait(false);
        if (!written.Ok || written.Value is null)
        {
            throw new CliFailure(written.Error ?? ForgeError.Create(ForgeErrorCodes.Internal, "报告写出失败但没有错误信息。", null));
        }

        var humanTodosPath = Path.Combine(outputDirectory, "human-todos.md");
        var todos = new StringBuilder();
        todos.AppendLine("# 人工待办（human todos）").AppendLine();
        if (plan.ManualTodo.Count == 0)
        {
            todos.AppendLine("（无显式人工待办；这不等于全部已验证）");
        }
        else
        {
            foreach (var todo in plan.ManualTodo.OrderByDescending(todo => todo.Blocking).ThenBy(todo => todo.Id, StringComparer.Ordinal))
            {
                var detail = string.IsNullOrWhiteSpace(todo.Detail) ? string.Empty : $"：{todo.Detail}";
                todos.AppendLine($"- [{(todo.Blocking ? "阻断" : "建议")}] {todo.Id} {todo.Title}{detail}");
            }
        }

        await File.WriteAllTextAsync(humanTodosPath, todos.ToString(), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);

        var data = new Dictionary<string, object?>
        {
            ["engine"] = resolved.Detection.Family,
            ["route"] = RouteWire(plan.Route),
            ["jsonPath"] = written.Value.JsonPath,
            ["markdownPath"] = written.Value.MarkdownPath,
            ["humanTodosPath"] = humanTodosPath,
            ["humanTodoCount"] = plan.ManualTodo.Count,
            ["blockingCount"] = plan.ManualTodo.Count(todo => todo.Blocking),
            ["blockingTodos"] = plan.ManualTodo
                .Where(todo => todo.Blocking)
                .Take(5)
                .Select(todo => todo.Id + " " + todo.Title)
                .ToList(),
            ["suggestedTodos"] = plan.ManualTodo
                .Where(todo => !todo.Blocking)
                .Take(3)
                .Select(todo => todo.Id + " " + todo.Title)
                .ToList(),
            ["dryRun"] = false,
        };

        await stdout.WriteLineAsync($"[完成] 报告已写出：{written.Value.MarkdownPath}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"  人工待办：{humanTodosPath}（{plan.ManualTodo.Count} 条，其中阻断 {data["blockingCount"]} 条）").ConfigureAwait(false);
        return await WriteSuccessAsync(commandText, "报告已写出。", data, stdout, stderr, options.Json).ConfigureAwait(false);
    }

    private static async Task<(AnalysisReport Analysis, GhidraStepResult? Ghidra)> AnalyzeWithOptionalGhidraAsync(
        Resolved resolved,
        CliOptions options,
        CancellationToken cancellationToken)
    {
        var analysis = await AnalyzeAsync(resolved, options, cancellationToken).ConfigureAwait(false);
        GhidraStepResult? ghidra = null;

        var advancedEnabled = options.Advanced || resolved.AutoAdvanced;
        if (advancedEnabled)
        {
            ghidra = await GhidraAdvanced.RunAsync(
                resolved.GameDirectory,
                resolved.Workspace.RootPath,
                resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Analyze),
                resolved.Detection.Family,
                analysis,
                resolved.Context.Profile?.Options,
                options.DryRun,
                cancellationToken).ConfigureAwait(false);
            analysis = ghidra.Analysis;
            WriteStage(resolved, PipelineStage.Analyze, "analysis.json", analysis, options.DryRun);
        }

        return (analysis, ghidra);
    }

    private static async Task<AnalysisReport> AnalyzeAsync(Resolved resolved, CliOptions options, CancellationToken cancellationToken)
    {
        var analyzer = resolved.Adapter.Analyzer;

        if (analyzer is null)
        {
            if (options.Command is CliCommand.Analyze or CliCommand.Report
                && (options.Advanced || resolved.AutoAdvanced))
            {
                // 无适配器、--advanced：先给一个诚实的空结果；合并 Ghidra 结果后再统一写 analysis.json。
                WriteStage(resolved, PipelineStage.Detect, "detect.json", resolved.Detection, options.DryRun);
                return BuildAdapterlessAnalysis(resolved);
            }

            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.NotImplemented,
                $"引擎 {resolved.Detection.Family} 的分析器尚未接线。",
                "当前可用：Ren'Py；没有适配器时请加 --advanced 用 Ghidra 做原生兜底。"));
        }

        var result = await analyzer.AnalyzeAsync(resolved.Context, resolved.Detection, cancellationToken).ConfigureAwait(false);
        if (!result.Ok || result.Value is null)
        {
            throw new CliFailure(result.Error ?? ForgeError.Create(
                ForgeErrorCodes.Internal,
                "分析失败但没有错误信息。",
                null));
        }

        var analysis = result.Value;

        // 澄清表答案（如果用户/AI 回答过）在每次分析后合并：补充按键、全键盘确认等直接进键盘面；
        // 文件损坏只忽略，不影响分析本身（clarify 命令会给出明确提示）。
        var clarification = ClarificationStore.TryLoad(resolved.Workspace, resolved.Slug, out _);
        if (clarification is not null)
        {
            ClarificationMerger.ApplyToAnalysis(analysis, clarification);
        }

        WriteStage(resolved, PipelineStage.Detect, "detect.json", resolved.Detection, options.DryRun);
        WriteStage(resolved, PipelineStage.Analyze, "analysis.json", analysis, options.DryRun);
        if (!options.DryRun)
        {
            // 协作简报：给 AI 与人工摊开其它候选/控件/绑定/置信度，减少下一轮逆向成本。
            A11yBriefWriter.Write(analysis, resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Analyze));
        }

        return analysis;
    }

    private static AnalysisReport BuildAdapterlessAnalysis(Resolved resolved)
    {
        var report = new AnalysisReport
        {
            GamePath = resolved.GameDirectory,
            Detection = resolved.Detection,
        };
        report.Coverage.NotCovered.Add($"引擎 {resolved.Detection.Family} 没有内置分析适配器，未执行适配器分析。");
        report.Coverage.ManualTodo.Add("安装 Ghidra 后运行 analyze --advanced，走原生代码兜底（静态文本 API 候选）。");
        report.Unverified.Add("未执行适配器分析：该引擎没有内置分析器，本次结果只可能来自 Ghidra 高级分析。");
        return report;
    }

    /// <summary>
    /// 规划 + 应用 tuning.json。返回实际用于后续生成的新 plan（tuning 的 addHooks/dropPoints/mainHook 已生效），
    /// 以及可写进 plan.json/--json 的 tuning 摘要（没有 tuning.json 时为 null）。
    /// </summary>
    private static async Task<(PatchPlan Plan, TuningApplication? Tuning)> PlanAsync(
        Resolved resolved,
        CliOptions options,
        AnalysisReport analysis,
        TextWriter stdout,
        CancellationToken cancellationToken)
    {
        var planner = resolved.Adapter.Planner ?? throw new CliFailure(ForgeError.Create(
            ForgeErrorCodes.NotImplemented,
            $"引擎 {resolved.Detection.Family} 的规划器尚未接线。",
            "当前可用：Ren'Py。"));

        var result = await planner.PlanAsync(resolved.Context, analysis, cancellationToken).ConfigureAwait(false);
        if (!result.Ok || result.Value is null)
        {
            throw new CliFailure(result.Error ?? ForgeError.Create(
                ForgeErrorCodes.Internal,
                "规划失败但没有错误信息。",
                null));
        }

        var applied = ApplyTuning(resolved, result.Value, analysis, options.AllowMissingHook);
        var plan = applied?.AppliedPlan ?? result.Value;
        if (applied is not null)
        {
            await stdout.WriteLineAsync(
                $"tuning 已应用：主钩子 {applied.MainHookPointId ?? "未改"}、新增 {applied.AddedPointIds.Count}、删除 {applied.DroppedPointIds.Count}。").ConfigureAwait(false);
            foreach (var warning in applied.Warnings)
            {
                await stdout.WriteLineAsync($"  [tuning 提示] {warning}").ConfigureAwait(false);
            }
        }

        // clarify 的答案里，无法自动处理的项（QTE/避开配音/不能全键盘等）如实写进人工待办；
        // 未回答的重要问题也在这里提示，避免“静默不知道”。
        var clarificationSheet = ClarificationStore.TryLoad(resolved.Workspace, resolved.Slug, out _);
        ClarificationMerger.AddToPlan(plan, clarificationSheet);

        WritePlanStage(resolved, options, plan, applied);
        return (plan, applied);
    }

    /// <summary>读取并应用 tuning.json；没有该文件返回 null。任何解析/校验错误都按 E_PROFILE_INVALID 透传。</summary>
    private static TuningApplication? ApplyTuning(
        Resolved resolved,
        PatchPlan plan,
        AnalysisReport analysis,
        bool allowMissingHook)
    {
        var loaded = TuningStore.LoadForSlug(resolved.WorkspaceRoot, resolved.Slug);
        if (!loaded.Ok)
        {
            throw new CliFailure(loaded.Error ?? ForgeError.Create(
                ForgeErrorCodes.ProfileInvalid,
                "读取 tuning.json 失败。",
                null));
        }

        if (loaded.Value is null)
        {
            return null;
        }

        // JSON/DOM 引擎没有 Cecil 方法证据，addHooks 的
        // target/signature 无法验证，生成器也不会接线；明确拒绝而不是“接受后只计数、不朗读”。
        if (loaded.Value.AddHooks.Count > 0 && IsJavaScriptEngine(resolved))
        {
            throw new CliFailure(ForgeError.Create(
                ForgeErrorCodes.ProfileInvalid,
                $"tuning.json 的 addHooks 不适用于 {resolved.Detection.Family}：该引擎没有可验证的方法签名证据（JSON/DOM 引擎），"
                + "追加钩子无法确认是否存在，生成器也不会接线。",
                "请用 mainHook / dropPoints 选择或排除内置钩子；内置钩子见 plan.json 的 patchPoints[].id。"
                + "如需新增钩子，请等该引擎有证据化钩子目录后再用。",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["engine"] = resolved.Detection.Family,
                    ["addHooks"] = loaded.Value.AddHooks.Count.ToString(CultureInfo.InvariantCulture),
                }));
        }

        var known = BuildKnownMethods(analysis);
        var applied = TuningApplier.Apply(
            plan,
            loaded.Value,
            resolved.Slug,
            known.Targets,
            allowMissingHook,
            known.Signatures);
        if (!applied.Ok || applied.Value is null)
        {
            throw new CliFailure(applied.Error ?? ForgeError.Create(
                ForgeErrorCodes.ProfileInvalid,
                "应用 tuning.json 失败。",
                null));
        }

        return applied.Value;
    }

    /// <summary>
    /// 从分析结果提取“真实发现过”的方法 Target 与完整 Cecil 签名（例如 candidate.Source =
    /// <c>assembly:Assembly-CSharp.dll!/UIText::AnimateText</c> → <c>UIText:AnimateText</c>；
    /// Evidence 里以「签名：」开头的行提供参数表；也接受 <c>[Assembly-CSharp.dll] </c> 方括号前缀）。
    /// 用于 addHooks 存在性与签名校验，防止填一个不存在/参数不对的方法后全链路报成功。
    /// </summary>
    internal static (IReadOnlyCollection<string> Targets, IReadOnlyDictionary<string, string> Signatures) BuildKnownMethods(
        AnalysisReport analysis)
    {
        var targets = new List<string>();
        var signatures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in analysis.Candidates ?? new List<TextCandidate>())
        {
            var target = NormalizeKnownTargetSource(candidate.Source);
            if (target.Length == 0 || !target.Contains(':', StringComparison.Ordinal))
            {
                continue;
            }

            targets.Add(target);

            var signature = ExtractCecilSignature(candidate.Evidence);
            if (signature.Length > 0)
            {
                signatures[target] = signature;
            }
        }

        return (targets.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), signatures);
    }

    /// <summary>
    /// 把 analyze 候选里的 Source 归一成“真正能写进 plan、生成器能解析”的 Target：
    /// <list type="bullet">
    ///   <item><c>il2cpp:Assembly!Type::Method(T|name;...)</c> → <c>Assembly!Type::Method(T|name;...)</c>
    ///         （IL2CPP 生成器要求带程序集名，保留 :: 与参数表）；</item>
    ///   <item><c>assembly:Assembly.dll!/Type::Method</c> / <c>[Assembly.dll] Type::Method</c>
    ///         → <c>Type:Method</c>（Unity Mono 生成器用短形式）。</item>
    /// </list>
    /// </summary>
    private static string NormalizeKnownTargetSource(string? source)
    {
        var value = (source ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return string.Empty;
        }

        // il2cpp: 前缀只去掉 scheme，后续 Assembly!Type::Method(参数) 是生成器要求的 plan 写法。
        const string il2CppPrefix = "il2cpp:";
        if (value.StartsWith(il2CppPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return value[il2CppPrefix.Length..].Trim();
        }

        // assembly: / cecil: 前缀只去掉 scheme，再做“去程序集、:: 归一”。
        foreach (var scheme in new[] { "assembly:", "cecil:" })
        {
            if (value.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                value = value[scheme.Length..].Trim();
                break;
            }
        }

        // 程序集前缀形态：Assembly.dll!/Type::Method 或 Assembly.dll!Type::Method。
        var bang = value.IndexOf('!');
        if (bang >= 0)
        {
            value = value[(bang + 1)..].TrimStart('/').Trim();
        }

        value = StripBracketAssemblyPrefix(value);
        return value.Replace("::", ":", StringComparison.Ordinal);
    }

    private static string StripBracketAssemblyPrefix(string source)
    {
        var value = source.Trim();
        if (value.StartsWith('['))
        {
            var close = value.IndexOf(']');
            if (close >= 0)
            {
                value = value[(close + 1)..].Trim();
            }
        }

        return value;
    }

    /// <summary>从候选证据里取「签名：[程序集] 完整签名」的纯签名（去掉程序集前缀与签名后的散文）。</summary>
    internal static string ExtractCecilSignature(IEnumerable<string>? evidence)
    {
        if (evidence is null)
        {
            return string.Empty;
        }

        foreach (var item in evidence)
        {
            if (string.IsNullOrWhiteSpace(item))
            {
                continue;
            }

            if (!item.StartsWith("签名：", StringComparison.Ordinal)
                && !item.Contains("完整签名（Cecil）：", StringComparison.Ordinal))
            {
                continue;
            }

            var signature = TuningApplier.ExtractCecilSignature(item);
            if (signature.Length > 0)
            {
                return signature;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// 写 02-decide/plan.json：plan 本体 + 可选的 tuning 摘要字段（附加字段，旧读者忽略）。
    /// 只改 CLI，序列化在 CLI 侧组装，不动 PatchPlan 模型。
    /// </summary>
    private static void WritePlanStage(Resolved resolved, CliOptions options, PatchPlan plan, TuningApplication? tuning)
    {
        if (options.DryRun)
        {
            return;
        }

        var directory = resolved.Workspace.StageDirectory(resolved.Slug, PipelineStage.Plan);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "plan.json");
        var node = JsonSerializer.SerializeToNode(plan, ForgeJson.Options) as JsonObject ?? new JsonObject();
        AddPatchPointSignatures(node);

        if (tuning is not null)
        {
            node["tuning"] = JsonSerializer.SerializeToNode(tuning, ForgeJson.Options);
        }

        File.WriteAllText(path, node.ToJsonString(ForgeJson.Options), new UTF8Encoding(false));
    }

    /// <summary>
    /// 让“照抄 plan.json 的 signature”成为可执行的指引：补丁点描述里的「完整签名（Cecil）」
    /// 提取成纯 Cecil 签名（去程序集前缀、去「依据：」等散文）后作为附加字段写出，旧读者忽略。
    /// </summary>
    internal static void AddPatchPointSignatures(JsonObject planNode)
    {
        if (planNode["patchPoints"] is not JsonArray patchPoints)
        {
            return;
        }

        foreach (var point in patchPoints)
        {
            if (point is not JsonObject pointNode)
            {
                continue;
            }

            var description = pointNode["description"]?.GetValue<string>();
            var signature = TuningApplier.ExtractCecilSignature(description);
            if (signature.Length > 0)
            {
                pointNode["signature"] = signature;
            }
        }
    }

    /// <summary>
    /// build/install 的生成前置：--reuse 走指纹校验并复用 03-generate；否则先做手改闸门再生成。
    /// 生成结果统一写到 03-generate/generation.json。
    /// </summary>
    /// <summary>
    /// 生成工程被手改时的 --force 备份根：放在工作区内的 backup/generate-edits/，
    /// 不放进 03-generate（SDK 风格 csproj 的 **/*.cs 会通配编译备份出来的 .cs，导致 CS0101）。
    /// </summary>
    private static string GenerateEditsBackupRoot(Resolved resolved)
        => Path.Combine(resolved.WorkspaceRoot, "backup", "generate-edits");

    /// <summary>
    /// generate/build/install 覆盖 03-generate 前的统一闸门：
    /// 被手改且没给 --force → E_GENERATE_EDITS（退出码 5）；给了 --force → 先备份（失败即中止）再生成。
    /// </summary>
    private static void RunGenerationEditsGate(
        Resolved resolved,
        CliOptions options,
        string projectDirectory,
        bool generateCommand,
        TextWriter stdout)
    {
        var edits = GenerationReuse.CheckEditsBeforeGenerate(
            projectDirectory,
            options.Force,
            DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture),
            out var ledgerMissing,
            GenerateEditsBackupRoot(resolved),
            generateCommand);
        if (!edits.Ok)
        {
            throw new CliFailure(edits.Error
                ?? ForgeError.Create(ForgeErrorCodes.GenerateEdits, "生成工程改动检查失败。"));
        }

        if (ledgerMissing)
        {
            stdout.WriteLine($"[提示] 生成工程没有改动账本（forge.manifest.json）：{projectDirectory}；这是旧版/无账本生成器的产物，本次无法检测手工修改，将按正常生成覆盖。Ren'Py 生成器可能因此拒绝；要强制覆盖请加 --force。");
            stdout.WriteLine($"  用户钩子请放 {GenerationReuse.UserHooksRelativeDirectory}/：重新生成时会保留并随 build 一起编译，不会被当成手改。");
        }

        if (!string.IsNullOrWhiteSpace(edits.Value))
        {
            stdout.WriteLine($"[备份] 已把改动备份到：{edits.Value}（被改文件已移走；只有删除的情况见 DELETED-FILES.txt）；接下来重新生成。");
        }
    }

    private static async Task<GenerationResult> PrepareGenerationAsync(
        Resolved resolved,
        CliOptions options,
        PatchPlan plan,
        TextWriter stdout,
        CancellationToken cancellationToken)
    {
        var projectDirectory = ResolveGenerationDirectory(resolved, options);
        GenerationResult generation;
        if (options.Reuse)
        {
            var reused = GenerationReuse.ReadReused(plan, projectDirectory);
            if (!reused.Ok || reused.Value is null)
            {
                throw new CliFailure(reused.Error
                    ?? ForgeError.Create(ForgeErrorCodes.GenerateStale, "--reuse 失败：无法复用生成工程。"));
            }

            if (!reused.Value.Reused || reused.Value.Generation is null)
            {
                // A5：没有改动账本（旧工程 / 还没写账本的引擎）时无法核对计划指纹。
                // 不报 E_GENERATE_STALE：退化为正常构建（照样走手改闸门），并把原因说清楚。
                var reason = reused.Value.DegradedReason == ReuseDecision.NoManifestReason
                    ? $"没有生成账本（forge.manifest.json），--reuse 退化为正常构建：{projectDirectory}。"
                    : $"无法核对生成账本，--reuse 退化为正常构建：{projectDirectory}。";
                stdout.WriteLine("[警告] " + reason);
                stdout.WriteLine("  之后想继续用 --reuse：先正常跑一次 forge build/install，让生成器把账本写出来。");
                generation = await GenerateFreshAsync(
                    resolved,
                    options,
                    plan,
                    projectDirectory,
                    generateCommand: false,
                    stdout,
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                generation = reused.Value.Generation;
                var fingerprint = generation.Metadata.TryGetValue("planFingerprint", out var value) ? value : string.Empty;
                var shortFingerprint = fingerprint.Length > 8 ? fingerprint[..8] : fingerprint;
                stdout.WriteLine($"[复用] 计划指纹一致（{shortFingerprint}…），跳过重新生成：{projectDirectory}");
            }
        }
        else
        {
            generation = await GenerateFreshAsync(
                resolved,
                options,
                plan,
                projectDirectory,
                generateCommand: false,
                stdout,
                cancellationToken).ConfigureAwait(false);
        }

        WriteStage(resolved, PipelineStage.Generate, "generation.json", generation, options.DryRun);
        return generation;
    }

    /// <summary>
    /// 真正重新生成时的统一入口（generate / build / install 共用）：
    /// A1——生成前把 Hooks/User/（用户钩子）整目录快照到工作区 work/ 下的临时目录，
    /// 生成后原样恢复；这样重新生成（含 --force 备份）不会把用户写的钩子清出构建。
    /// 用户文件不参与手改闸门、不进 backup/generate-edits，也永远不会被生成器删掉。
    /// </summary>
    private static async Task<GenerationResult> GenerateFreshAsync(
        Resolved resolved,
        CliOptions options,
        PatchPlan plan,
        string projectDirectory,
        bool generateCommand,
        TextWriter stdout,
        CancellationToken cancellationToken)
    {
        var snapshot = GenerationReuse.CaptureUserHooks(
            projectDirectory,
            resolved.Workspace.WorkDirectory(resolved.Workspace.NewWorkId("user-hooks")));
        if (snapshot is not null)
        {
            stdout.WriteLine($"[保留] 发现 {snapshot.FileCount} 个用户钩子文件（{GenerationReuse.UserHooksRelativeDirectory}/），重新生成会保留它们并随 build 一起编译。");
        }

        try
        {
            RunGenerationEditsGate(resolved, options, projectDirectory, generateCommand, stdout);
            return await GenerateProjectAsync(resolved, options, plan, projectDirectory, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (snapshot is not null)
            {
                var restored = false;
                try
                {
                    var count = GenerationReuse.RestoreUserHooks(snapshot);
                    stdout.WriteLine($"[保留] 已恢复 {count} 个用户钩子文件到 {GenerationReuse.UserHooksRelativeDirectory}/（已随本次生成工程一起编译）。");
                    restored = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 恢复失败不能静默：快照还留着，手册路径直接给用户，方便手工拷回。
                    stdout.WriteLine($"[警告] 恢复用户钩子失败：{ex.Message}；快照仍保留在 {snapshot.SnapshotDirectory}，请手工拷回 {snapshot.SourceDirectory}。");
                }
                finally
                {
                    if (restored)
                    {
                        GenerationReuse.DeleteUserHooksSnapshot(snapshot);
                    }
                }
            }
        }
    }

    private static T? TryReadStage<T>(Resolved resolved, PipelineStage stage, string fileName)
        where T : class
    {
        var path = Path.Combine(resolved.Workspace.StageDirectory(resolved.Slug, stage), fileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return ForgeJson.Deserialize<T>(File.ReadAllText(path));
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>无适配器引擎只导出分析报告时的诚实骨架：不支持自动生成，人工待办阻塞。</summary>
    private static PatchPlan BuildAdapterlessPlan(Resolved resolved, AnalysisReport analysis)
    {
        var plan = new PatchPlan
        {
            GameSlug = resolved.Slug,
            Route = PlanRoute.Unsupported,
            Confidence = 0,
            Target = new PlanTarget
            {
                GamePath = resolved.GameDirectory,
                Engine = resolved.Detection.Family,
                EngineVersion = resolved.Detection.Version,
                Bitness = resolved.Detection.Bitness,
            },
        };

        plan.ManualTodo.Add(new ManualTodoItem
        {
            Id = "M-A01",
            Title = "该引擎没有内置适配器，不能自动生成可安装补丁",
            Detail = "本报告只汇总分析产物（含 Ghidra 静态结果）与覆盖声明；真正可玩需在 x64dbg/Textractor 中定位文本函数后人工接钩子。",
            Blocking = true,
        });

        foreach (var todo in analysis.Coverage.ManualTodo)
        {
            plan.ManualTodo.Add(new ManualTodoItem
            {
                Id = "M-A" + (plan.ManualTodo.Count + 1).ToString("D2", CultureInfo.InvariantCulture),
                Title = todo,
                Blocking = false,
            });
        }

        return plan;
    }

    private static void WriteStage<T>(Resolved resolved, PipelineStage stage, string fileName, T value, bool dryRun)
    {
        if (dryRun)
        {
            return;
        }

        var directory = resolved.Workspace.StageDirectory(resolved.Slug, stage);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        File.WriteAllText(path, ForgeJson.Serialize(value), new UTF8Encoding(false));
    }

    private static List<object> DescribeCandidates(AnalysisReport analysis)
        => analysis.Candidates
            .Select(candidate => (object)new
            {
                candidate.Id,
                kind = candidate.Kind.ToString().ToLowerInvariant(),
                candidate.Source,
                candidate.Score,
                level = candidate.Score >= 70 ? "high" : candidate.Score >= 50 ? "medium" : "low",
                candidate.Evidence,
            })
            .ToList();

    private static object DescribeCoverage(CoverageReport coverage)
        => new
        {
            covered = coverage.Covered,
            notCovered = coverage.NotCovered,
            manualTodo = coverage.ManualTodo,
        };

    private static List<string> BuildDetectionEvidence(DetectionResult detection, string contractFamily)
    {
        var evidence = new List<string>(detection.Primary.Evidence)
        {
            $"research:family={detection.Family}",
            $"contract:family={contractFamily}",
        };

        if (detection.Candidates.Count > 0)
        {
            evidence.Add("candidates=" + string.Join(",", detection.Candidates.Take(3).Select(c => $"{c.Engine}:{c.Score}")));
        }

        return evidence;
    }

    private static string DescribeBitness(int bitness) => bitness switch
    {
        32 => "32 位",
        64 => "64 位",
        _ => "位数未识别",
    };

    internal static string SlugFrom(string gameDirectory) => PathSafety.SlugFromGameDirectory(gameDirectory);

    private static async Task<int> WriteSuccessAsync(
        string command,
        string message,
        Dictionary<string, object?> data,
        TextWriter stdout,
        TextWriter stderr,
        bool json)
    {
        if (json)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(
                new CliResponse
                {
                    Ok = true,
                    Command = command,
                    Message = message,
                    Data = data,
                },
                ForgeJson.Compact)).ConfigureAwait(false);
            return ExitCodes.Success;
        }

        return ExitCodes.Success;
    }

    private static async Task<int> WriteFailureAsync(
        ForgeError error,
        string command,
        TextWriter stdout,
        TextWriter stderr,
        bool json,
        Dictionary<string, object?>? data = null)
    {
        if (json)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(
                new CliResponse
                {
                    Ok = false,
                    Command = command,
                    Code = error.Code,
                    Message = error.Message,
                    Suggestion = error.Suggestion,
                    Details = error.Details,
                    Data = data,
                },
                ForgeJson.Compact)).ConfigureAwait(false);
            return ExitCodes.FromError(error);
        }

        await stderr.WriteLineAsync($"错误 [{error.Code}]：{error.Message}").ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(error.Suggestion))
        {
            await stderr.WriteLineAsync($"建议：{error.Suggestion}").ConfigureAwait(false);
        }

        if (error.Details is { Count: > 0 } details)
        {
            foreach (var pair in details)
            {
                await stderr.WriteLineAsync($"详情 {pair.Key}：{pair.Value}").ConfigureAwait(false);
            }
        }

        return ExitCodes.FromError(error);
    }

    /// <summary>
    /// route 的对外写法：与 plan.json 同一份 JSON 口径（ForgeJson 的小写下划线枚举），
    /// 避免 plan.json 是 <c>automatic_with_confirmation</c> 而 --json 信封是 CamelCase。
    /// </summary>
    private static string RouteWire(PlanRoute route)
        => JsonSerializer.Serialize(route, ForgeJson.Options).Trim('"');

    private static string CommandText(CliCommand command) => command.ToString().ToLowerInvariant();

    /// <summary>
    /// 选点诚实性闸门：如果方案里没有任何带字符串参数的补丁点，生成物只能记录调用次数，
    /// 不会朗读。NEEDY 真机 E2E（task-27）证明这类方案不能当成“自动成功”，必须提前告诉用户。
    /// 判断逻辑放在 Core 的 <see cref="PatchPlanTextInspector"/>，同时覆盖 Mono 的 Description
    /// 与 IL2CPP 的 Target（task-37 P2：此前只查 Description 导致 IL2CPP 正常方案误报）。
    /// 运行时取文本的引擎（Ren'Py，task-53）不适用该警告——静态签名缺失不等于不能读。
    /// </summary>
    private static async Task WarnIfNoTextHooksAsync(PatchPlan plan, TextWriter stderr)
    {
        if (!PatchPlanTextInspector.WarnsNoTextSource(plan))
        {
            return;
        }

        await stderr.WriteLineAsync(
            "[警告] 本次计划的补丁点既没有字符串参数，也没有可读的实例文本字段：生成物只能记录调用次数，不会朗读。"
            + " 请按报告的人工待办人工指定文本来源，或换一款文本写法可静态识别的游戏再试。").ConfigureAwait(false);
    }

    /// <summary>
    /// “计划里没有正文入口”的提醒（0.2.49）。0.2.48 复盘：Utage 游戏的计划只挑到系统对话框，
    /// CLI 仍报“安装完成”，用户装完发现一句台词都不读。这里在 plan/generate/install 三个节点都提醒。
    /// </summary>
    private static async Task WarnIfNoDialogueEntryAsync(PatchPlan plan, TextWriter stderr)
    {
        if (!PlanQualityInspector.HasNoDialogueEntryRisk(plan))
        {
            return;
        }

        await stderr.WriteLineAsync("[注意] " + PlanQualityInspector.DescribeNoDialogueEntry()).ConfigureAwait(false);
        await stderr.WriteLineAsync(
            "       先看 plan 里 R-106 的说明与人工待办；装完后以 BepInEx\\LogOutput.log 里的 [Speech] 行为准。")
            .ConfigureAwait(false);
    }
}


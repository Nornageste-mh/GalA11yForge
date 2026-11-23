using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using GalA11yForge.Core.Generation;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Workspaces;
using GalA11yForge.Verify.Internal;
using GalA11yForge.Verify.Models;

namespace GalA11yForge.Verify;

/// <summary>
/// <c>forge diagnose</c> 的检测核心：把工作区里的阶段产物、构建日志、verify 报告与语音日志
/// 汇总成一份可执行的 <see cref="RepairBrief"/>。
///
/// <para>
/// 红线：简报只允许出现计数、钩子名、阶段产物相对路径与正则；绝不出现台词原文、CG 路径、
/// 用户名或绝对路径。所有自由文本都经过 <see cref="Scrub"/> 处理。
/// </para>
/// </summary>
public static class RepairBriefBuilder
{
    private static readonly (PipelineStage Stage, string FileName, string StageLabel, string Verb)[] StageOrder =
    {
        (PipelineStage.Detect, "detect.json", "detect", "analyze"),
        (PipelineStage.Analyze, "analysis.json", "analyze", "analyze"),
        (PipelineStage.Plan, "plan.json", "generate", "plan"),
        (PipelineStage.Generate, "generation.json", "generate", "generate"),
        (PipelineStage.Build, "build.json", "build", "build"),
        (PipelineStage.Deploy, "deploy.json", "deploy", "install"),
        (PipelineStage.Verify, "verify.json", "verify", "verify"),
    };

    private static readonly Regex WindowsHomePathRx = new(
        @"^[A-Za-z]:[\\/]Users[\\/][^\\/]+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex UnixHomePathRx = new(
        @"^/(?:Users|home)/[^/]+",
        RegexOptions.Compiled);

    private static readonly Regex SpeechMarkerRx = new(
        @"\[\s*(?:a11y-speech|speech|朗读)\s*\][^\r\n]*",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex AbsolutePathRx = new(
        @"(?:[A-Za-z]:[\\/][^\s""'<>|]+)|(?:\\\\[^\s""'<>|]+)|(?:/(?:home|Users)/[^\s""'<>|]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex BuildErrorCodeRx = new(
        @"\berror\s+(?<code>[A-Za-z]{1,10}\d{2,6})\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex BuildErrorSiteRx = new(
        @"(?<file>[^\s:""'()<>|]+\.(?:cs|csproj|props|targets))\((?<line>\d+)(?:,(?<col>\d+))?\)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex IdentifierRx = new(
        @"^[A-Za-z_][A-Za-z0-9_]*(?:`\d+)?$",
        RegexOptions.Compiled);

    private static readonly Regex TypeNameRx = new(
        @"^(?:[A-Za-z_][A-Za-z0-9_]*(?:`\d+)?)(?:[.+](?:[A-Za-z_][A-Za-z0-9_]*(?:`\d+)?))*$",
        RegexOptions.Compiled);

    /// <summary>生成修复简报。输入不合法时返回稳定错误码；检测本身不抛异常。</summary>
    public static ForgeResult<RepairBrief> Build(RepairBriefInput input)
    {
        if (input is null)
        {
            return ForgeResult<RepairBrief>.Failure(
                ForgeErrorCodes.ArgumentInvalid,
                "缺少修复简报输入。",
                "forge diagnose 需要 --game（或已有 workspace 的 slug）。");
        }

        try
        {
            return BuildCore(input);
        }
        catch (Exception ex)
        {
            return ForgeResult<RepairBrief>.Failure(
                ForgeErrorCodes.Internal,
                "生成修复简报时出现内部错误（" + ex.GetType().Name + "）。",
                "把当时的命令行、06-verify/verify.json 与生成时间发给维护者。");
        }
    }

    /// <summary>渲染给人读的 REPAIR.md（中文，可直接照做）。</summary>
    public static string ToMarkdown(RepairBrief brief)
    {
        ArgumentNullException.ThrowIfNull(brief);

        var builder = new StringBuilder();
        builder.AppendLine("# 修复简报（REPAIR.md）");
        builder.AppendLine();
        builder.AppendLine("- 游戏标识：" + (brief.GameSlug.Length > 0 ? brief.GameSlug : "（未知）"));
        builder.AppendLine("- 引擎：" + (string.IsNullOrWhiteSpace(brief.Engine) ? "未识别" : brief.Engine));
        builder.AppendLine("- 卡住阶段：" + brief.Stage);
        builder.AppendLine("- 生成时间（UTC）：" + brief.GeneratedAtUtc);
        builder.AppendLine("- 摘要：" + brief.Summary);
        builder.AppendLine();
        if (brief.CommandPrefix.StartsWith("& ", StringComparison.Ordinal))
        {
            builder.AppendLine("> 命令写法：PowerShell。命令前缀 `& \"路径\"` 表示直接调用该 forge.exe，整行可直接复制执行；");
            builder.AppendLine("> cmd 用户：把前缀 `& \"路径\"` 换成不带 `& ` 的 exe 路径（例如 cd 到发布包根目录后用 `.\\app\\forge.exe`），");
            builder.AppendLine("> 并把参数里的 `$env:USERPROFILE` 换成 `%USERPROFILE%`、`$env:LOCALAPPDATA` 换成 `%LOCALAPPDATA%`、`$env:TEMP` 换成 `%TEMP%`。");
        }
        else
        {
            // R6-04：无法定位当前 exe（例如改名/从 PATH 调用）时，命令前缀会退回裸 `forge`；
            // 不能继续宣称前缀是 `& "路径"`，否则用户照抄会报「找不到 forge 命令」。
            builder.AppendLine("> 前缀无法自动定位，请把命令里的 forge 替换成你的 exe 实际路径（例如 .\\app\\forge.exe）。");
            builder.AppendLine("> 其余参数与整行写法不变；参数里的 `$env:USERPROFILE` 如需在 cmd 使用请换成 `%USERPROFILE%`。");
        }

        builder.AppendLine();

        if (brief.Problems.Count == 0)
        {
            builder.AppendLine("## 问题");
            builder.AppendLine();
            builder.AppendLine("没有发现可自动定位的问题。");
            builder.AppendLine();
        }
        else
        {
            builder.AppendLine("## 问题（" + brief.Problems.Count.ToString(CultureInfo.InvariantCulture) + " 个）");
            builder.AppendLine();
            var orderedProblems = brief.Problems
                .OrderBy(problem => SeverityRank(problem.Severity))
                .ToList();
            for (var i = 0; i < orderedProblems.Count; i++)
            {
                var problem = orderedProblems[i];
                builder.AppendLine("### " + (i + 1).ToString(CultureInfo.InvariantCulture) + ". [" + problem.Severity + "] " + problem.Title);
                builder.AppendLine();
                builder.AppendLine("- 问题 id：" + problem.Id);
                builder.AppendLine("- 修复类型：" + problem.FixKind);
                if (!string.IsNullOrWhiteSpace(problem.TargetFile))
                {
                    builder.AppendLine("- 目标文件：" + problem.TargetFile);
                }

                if (!string.IsNullOrWhiteSpace(problem.Anchor))
                {
                    builder.AppendLine("- 定位：" + problem.Anchor);
                }

                AppendList(builder, "证据", problem.Evidence);
                AppendList(builder, "可能原因", problem.Causes);

                if (!string.IsNullOrWhiteSpace(problem.TuningSnippet))
                {
                    builder.AppendLine();
                    builder.AppendLine(SnippetHeading(problem));
                    builder.AppendLine();
                    builder.AppendLine("```json");
                    builder.AppendLine(problem.TuningSnippet);
                    builder.AppendLine("```");
                }

                AppendCommands(builder, "重跑命令", problem.RerunCommands);
                AppendCommands(builder, "验收命令", problem.AcceptanceCommands);
                builder.AppendLine();
            }
        }

        builder.AppendLine("## 最小修改面");
        builder.AppendLine();
        var minimalChanges = brief.Problems
            .Where(problem => !string.IsNullOrWhiteSpace(problem.TargetFile) || !string.IsNullOrWhiteSpace(problem.TuningSnippet))
            .ToList();
        if (minimalChanges.Count == 0)
        {
            builder.AppendLine("- 无：按下面「下一步命令」处理后重跑 `" + brief.CommandPrefix + " diagnose`。");
            builder.AppendLine();
        }
        else
        {
            builder.AppendLine("只改下面这些文件/配置就够，生成工程的其它文件不要动：");
            builder.AppendLine();
            foreach (var problem in minimalChanges)
            {
                if (!string.IsNullOrWhiteSpace(problem.TargetFile))
                {
                    builder.AppendLine("- `" + problem.Id + "`（" + problem.Severity + "）：目标文件 `" + problem.TargetFile + "`");
                }
                else
                {
                    builder.AppendLine("- `" + problem.Id + "`（" + problem.Severity + "）：" + SnippetShortLabel(problem));
                }

                if (string.Equals(problem.Id, "generated-project-invalid", StringComparison.Ordinal))
                {
                    builder.AppendLine("  - 修法：改回合法 XML；或重新 generate（`" + brief.CommandPrefix + " build --force` 会先把被改文件备份到 `<工作区>/backup/generate-edits/<时间戳>/`）。");
                }

                if (!string.IsNullOrWhiteSpace(problem.TuningSnippet))
                {
                    builder.AppendLine();
                    builder.AppendLine("```json");
                    builder.AppendLine(problem.TuningSnippet);
                    builder.AppendLine("```");
                }
            }

            builder.AppendLine();
        }

        AppendCommands(builder, "下一步命令", brief.NextCommands);
        AppendList(builder, "本工具无法自动判断的", brief.Unverified);
        return builder.ToString();
    }

    /// <summary>固定 camelCase 序列化（机器读）。</summary>
    public static string ToJson(RepairBrief brief)
    {
        ArgumentNullException.ThrowIfNull(brief);
        return ForgeJson.Serialize(brief);
    }

    private static void AppendList(StringBuilder builder, string title, List<string> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        builder.AppendLine();
        builder.AppendLine(title + "：");
        foreach (var item in items)
        {
            if (!string.IsNullOrWhiteSpace(item))
            {
                builder.AppendLine("- " + item);
            }
        }
    }

    private static void AppendCommands(StringBuilder builder, string title, List<string> commands)
    {
        if (commands.Count == 0)
        {
            return;
        }

        builder.AppendLine();
        builder.AppendLine(title + "：");
        builder.AppendLine();
        builder.AppendLine("```");
        foreach (var command in commands)
        {
            builder.AppendLine(command);
        }

        builder.AppendLine("```");
    }

    private static ForgeResult<RepairBrief> BuildCore(RepairBriefInput input)
    {
        if (string.IsNullOrWhiteSpace(input.WorkspaceRoot))
        {
            return ForgeResult<RepairBrief>.Failure(
                ForgeErrorCodes.ArgumentInvalid,
                "缺少工作区目录（--workspace）。",
                "例如：forge diagnose --game \"D:\\Games\\Game\" --workspace \"$env:LOCALAPPDATA\\GalA11yForge\"（PowerShell；cmd 用 %LOCALAPPDATA%）");
        }

        string workspaceRoot;
        try
        {
            workspaceRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input.WorkspaceRoot.Trim()));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ForgeResult<RepairBrief>.Failure(ForgeErrorCodes.ArgumentInvalid, "工作区目录不合法。", "确认 --workspace 是本地目录路径。");
        }

        var slug = NormalizeSlug(input.Slug);
        if (slug.Length == 0)
        {
            slug = NormalizeSlug(SafeDirectoryName(input.GamePath));
        }

        if (slug.Length == 0)
        {
            return ForgeResult<RepairBrief>.Failure(
                ForgeErrorCodes.ArgumentInvalid,
                "缺少游戏标识（无法从 --game 推导 slug）。",
                "用 --game 指向游戏安装目录；工作区里应已有 games/<slug>/ 阶段产物。");
        }

        ForgeWorkspace workspace;
        try
        {
            workspace = new ForgeWorkspace(workspaceRoot);
        }
        catch (Exception)
        {
            return ForgeResult<RepairBrief>.Failure(ForgeErrorCodes.ArgumentInvalid, "无法把工作区目录初始化为 ForgeWorkspace。", "确认 --workspace 指向 GalA11yForge 的工作区根目录。");
        }

        var state = new BriefState(workspaceRoot, slug, input, workspace)
        {
            GameArg = DescribeGameArgument(input.GamePath),
            WorkspaceArg = DescribeWorkspaceArgument(workspaceRoot),
            ForgePrefix = BuildForgePrefix(input.ForgeExecutablePath),
            VerifyCommand = string.Empty,
        };
        // 所有命令都带 --workspace：diagnose 诊断的是哪个工作区，照抄命令就必须写回哪个工作区，
        // 否则会落到默认工作区（%LOCALAPPDATA%\GalA11yForge）造成「命令成功但游戏没变」的假成功。
        var workspaceArgument = " --workspace " + state.WorkspaceArg;
        state.VerifyCommand = input.SpeechLogPath is null
            ? state.ForgePrefix + " verify --game " + state.GameArg + workspaceArgument
            : state.ForgePrefix + " verify --game " + state.GameArg + workspaceArgument + " --speech-log " + DescribePathArgument(input.SpeechLogPath);

        var brief = state.Brief;
        brief.GeneratedAtUtc = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        brief.GameSlug = slug;
        brief.CommandPrefix = state.ForgePrefix;

        LoadStageFiles(state);
        brief.Engine = ResolveEngine(state);
        state.NeedsBuild = !IsRenpyEngine(brief.Engine);

        InspectStageCompleteness(state);
        InspectGenerationEdits(state);
        InspectGeneratedProject(state);
        InspectBuild(state);
        InspectBuildLogs(state);
        ReconcileBuildProblems(state);
        InspectVerify(state);
        InspectSpeechLog(state);
        InspectPlanQuality(state);

        var p0Ids = brief.Problems
            .Where(problem => string.Equals(problem.Severity, "P0", StringComparison.OrdinalIgnoreCase))
            .Select(problem => problem.Id)
            .ToList();
        if (p0Ids.Count > 0)
        {
            // 有 P0 时阶段只看 P0：不能让「缺 05-deploy/06-verify」这类未完成阶段把真正的卡点盖掉。
            brief.Stage = DetermineStageFromProblems(p0Ids, state);
        }
        else if (state.MissingStages.Count == 0)
        {
            brief.Stage = DetermineStageFromProblems(brief.Problems.Select(problem => problem.Id), state);
        }

        FinalizeBrief(state);
        return ForgeResult<RepairBrief>.Success(brief);
    }

    private static void LoadStageFiles(BriefState state)
    {
        state.Detection = TryLoad<EngineDetection>(state.PathOf(PipelineStage.Detect, "detect.json"), state, "00-detect/detect.json");
        state.Analysis = TryLoad<AnalysisReport>(state.PathOf(PipelineStage.Analyze, "analysis.json"), state, "01-analyze/analysis.json");
        state.Plan = TryLoad<PatchPlan>(state.PathOf(PipelineStage.Plan, "plan.json"), state, "02-decide/plan.json");
        state.Generation = TryLoad<GenerationResult>(state.PathOf(PipelineStage.Generate, "generation.json"), state, "03-generate/generation.json");
        state.Build = TryLoad<BuildResult>(state.PathOf(PipelineStage.Build, "build.json"), state, "04-build/build.json");
        state.Deploy = TryLoad<DeployManifest>(state.PathOf(PipelineStage.Deploy, "deploy.json"), state, "05-deploy/deploy.json");
        state.Verify = TryLoad<VerifyReport>(state.PathOf(PipelineStage.Verify, "verify.json"), state, "06-verify/verify.json");
    }

    private static T? TryLoad<T>(string path, BriefState state, string relativeName) where T : class
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var value = ForgeJson.Deserialize<T>(File.ReadAllText(path));
            if (value is null)
            {
                state.AddUnverified(relativeName + " 内容为空或不是 JSON 对象，已跳过该阶段判断。");
            }

            return value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            state.AddUnverified(relativeName + " 读不出来（不是有效 JSON），已跳过该阶段判断。");
            return null;
        }
    }

    private static string? ResolveEngine(BriefState state)
    {
        if (!string.IsNullOrWhiteSpace(state.Input.Engine))
        {
            return state.Input.Engine!.Trim();
        }

        if (state.Detection is not null
            && !string.IsNullOrWhiteSpace(state.Detection.Family)
            && !string.Equals(state.Detection.Family, "unknown", StringComparison.OrdinalIgnoreCase))
        {
            return state.Detection.Family;
        }

        if (state.Plan is not null
            && !string.IsNullOrWhiteSpace(state.Plan.Target.Engine)
            && !string.Equals(state.Plan.Target.Engine, "unknown", StringComparison.OrdinalIgnoreCase))
        {
            return state.Plan.Target.Engine;
        }

        return null;
    }

    private static bool IsRenpyEngine(string? engine) =>
        engine is not null && engine.Contains("renpy", StringComparison.OrdinalIgnoreCase);

    private static void InspectStageCompleteness(BriefState state)
    {
        foreach (var entry in StageOrder)
        {
            state.PresentStages[entry.Stage] = File.Exists(state.PathOf(entry.Stage, entry.FileName));
        }

        var required = new List<int> { 0, 1, 2, 3 };
        if (state.PresentStages[PipelineStage.Generate] && state.NeedsBuild)
        {
            required.Add(4);
        }

        required.Add(5);
        required.Add(6);

        state.MissingStages = required.Where(index => !state.PresentStages[StageOrder[index].Stage]).ToList();
        var buildHandled = state.MissingStages.Contains(4);

        if (state.MissingStages.Count > 0)
        {
            state.EarliestMissingStage = StageOrder[state.MissingStages[0]];
            // 00-detect/detect.json 由 forge analyze 自动写入：空工作区若把阶段写成「detect」，
            // 下一步命令却是 forge analyze，会让人以为漏了一个阶段。阶段与命令统一按「分析」算。
            state.Brief.Stage = state.EarliestMissingStage.Stage == PipelineStage.Detect
                ? StageOrder.First(entry => entry.Stage == PipelineStage.Analyze).StageLabel
                : state.EarliestMissingStage.StageLabel;
        }

        var pipelineIndexes = state.MissingStages.Where(index => !(buildHandled && index == 4)).ToList();
        if (pipelineIndexes.Count > 0)
        {
            var first = StageOrder[pipelineIndexes[0]];
            var problem = new RepairProblem
            {
                Id = "pipeline-incomplete",
                Severity = "P1",
                Title = "管线还没跑完：缺少 " + pipelineIndexes.Count.ToString(CultureInfo.InvariantCulture)
                    + " 个阶段产物（最早缺的是 " + first.Stage.DirectoryName() + "/" + first.FileName + "）",
                FixKind = "manual",
            };
            foreach (var index in pipelineIndexes)
            {
                var entry = StageOrder[index];
                problem.Evidence.Add("缺少 " + entry.Stage.DirectoryName() + "/" + entry.FileName);
            }

            problem.Causes.Add("这些阶段还没执行（按下一步命令补齐即可）。");
            problem.Causes.Add("工作区换过或被清理（--workspace 与之前不一致）。");
            if (pipelineIndexes[0] <= 1)
            {
                problem.Evidence.Add("00-detect/detect.json 由 `forge analyze` 自动写入（analyze 会先识别引擎再分析，不需要单独跑 detect）。");
                problem.Causes.Add("从 forge analyze 开始即可：它会自动识别引擎，并同时补齐 00-detect 与 01-analyze。");
            }

            foreach (var index in pipelineIndexes)
            {
                var command = state.Command(StageOrder[index].Verb);
                if (!problem.RerunCommands.Contains(command))
                {
                    problem.RerunCommands.Add(command);
                }
            }

            problem.AcceptanceCommands.Add(state.VerifyCommand);
            state.AddProblem(problem);
        }

        if (buildHandled && state.PresentStages[PipelineStage.Generate])
        {
            var buildProblem = new RepairProblem
            {
                Id = "build-missing",
                Severity = "P1",
                Title = "构建阶段没有产物（04-build/build.json 不存在：还没跑 build，或 build 失败时 CLI 不写 build.json）",
                FixKind = "code",
            };
            buildProblem.Evidence.Add("缺少 04-build/build.json");
            buildProblem.Evidence.Add("03-generate/generation.json 已存在（复用生成工程构建，避免重新生成覆盖手改）");
            buildProblem.Causes.Add("还没执行 forge build。");
            buildProblem.Causes.Add("build 失败（编译错误/缺 SDK/目标框架不对）后直接退出，失败时不会写 build.json。");
            // R6-07：这里先给不带 --reuse 的普通 build。--reuse 要求计划/工程指纹完全一致，
            // 复制工作区、删改 tuning 等都会让指纹变化而必报 E_GENERATE_STALE；普通 build 会先检查手改，
            // 被守卫拦下时再按提示选 --force（先备份）或 --reuse（保留手改）。
            buildProblem.Evidence.Add("正常 `forge build` 会先检查生成工程是否被手改；若计划/工程指纹变了，--reuse 会报 E_GENERATE_STALE 并提示改用普通 build。");
            buildProblem.RerunCommands.Add(state.BuildCommand);
            buildProblem.RerunCommands.Add(state.VerifyCommand);
            buildProblem.AcceptanceCommands.Add(state.InstallCommand);
            buildProblem.AcceptanceCommands.Add(state.VerifyCommand);
            state.AddProblem(buildProblem);
        }
    }

    private static void InspectGenerationEdits(BriefState state)
    {
        var projectDirectory = ResolveProjectDirectory(state);
        if (projectDirectory is null)
        {
            return;
        }

        var guard = GenerationGuard.Inspect(projectDirectory);
        if (!guard.DirectoryExists)
        {
            state.AddUnverified("生成工程目录不在 generation.json 记录的路径上，无法判断文件是否被手改。");
            return;
        }

        if (!guard.ManifestExists)
        {
            state.AddUnverified("生成工程缺少 forge.manifest.json，无法判断文件是否被手改（可能是旧版生成器或手动拷贝的工程）。");
            return;
        }

        if (!guard.HasEdits)
        {
            if (string.IsNullOrWhiteSpace(guard.ManifestPlanFingerprint))
            {
                state.AddUnverified("生成工程账本没有 plan 指纹（旧版生成器生成），无法判断文件是否被手改。");
            }

            if (guard.MissingFiles.Count > 0)
            {
                state.AddUnverified("生成工程有 " + guard.MissingFiles.Count.ToString(CultureInfo.InvariantCulture) + " 个账本记录的文件不在磁盘上（可能被删除或移动）。");
            }

            return;
        }

        var editedFiles = guard.EditedFiles;
        var newestEditedUtc = DateTime.MinValue;
        foreach (var edited in editedFiles)
        {
            var fullPath = CombineProjectPath(projectDirectory, edited.RelativePath);
            if (fullPath is null || !File.Exists(fullPath))
            {
                continue;
            }

            var editedUtc = File.GetLastWriteTimeUtc(fullPath);
            if (editedUtc > newestEditedUtc)
            {
                newestEditedUtc = editedUtc;
            }
        }

        var buildJsonPath = state.PathOf(PipelineStage.Build, "build.json");
        var lastBuildUtc = File.Exists(buildJsonPath) ? File.GetLastWriteTimeUtc(buildJsonPath) : DateTime.MinValue;
        var editsAfterBuild = lastBuildUtc != DateTime.MinValue && newestEditedUtc > lastBuildUtc;
        var problem = new RepairProblem
        {
            Id = editsAfterBuild ? "build-blocked" : "generated-edits",
            Severity = editsAfterBuild ? "P0" : "P1",
            Title = Truncate(
                editsAfterBuild
                    ? "生成工程被手改，且改动晚于最近一次构建：默认 build 会被守卫拦下（E_GENERATE_EDITS），--reuse 也可能编译失败"
                    : "生成工程被手工改过（" + editedFiles.Count.ToString(CultureInfo.InvariantCulture) + " 个文件与生成账本不一致）",
                200),
            FixKind = "code",
        };
        foreach (var edited in editedFiles.Take(5))
        {
            problem.Evidence.Add("被改：" + NormalizeRelativeForDisplay(edited.RelativePath));
        }

        if (editedFiles.Count > 5)
        {
            problem.Evidence.Add("另有 " + (editedFiles.Count - 5).ToString(CultureInfo.InvariantCulture) + " 个被改文件未列出。");
        }

        if (editsAfterBuild)
        {
            problem.Evidence.Add("手改晚于 04-build/build.json（最近一次构建）：build 默认会先检查账本并以 E_GENERATE_EDITS 拒绝，不会自动覆盖。");
            problem.Evidence.Add("两条路：`" + state.ForgePrefix + " build --force` 会先把被改文件备份再重新生成（不保留改动）；`" + state.ForgePrefix + " build --reuse` 保留手改，但要求手改能编译通过。");
            problem.Causes.Add("改了 03-generate 生成工程里的源码后，又跑了 forge build（守卫按账本拦下）。");
            problem.Causes.Add("想保留手改内容时，应使用 build/install --reuse；想回到生成器产物时用 --force（先备份）。");
            problem.RerunCommands.Add(state.Command("build") + " --force");
            problem.RerunCommands.Add(state.BuildReuseCommand);
        }
        else
        {
            problem.Evidence.Add("默认 build 会先检查生成账本：发现手改会以 E_GENERATE_EDITS 拒绝并保留现场，不会自动覆盖这些改动。");
            problem.Evidence.Add("要继续用这些手改：build/install 加 --reuse；要回到生成器产物：加 --force（先把被改文件备份到 `<工作区>/backup/generate-edits/<时间戳>/`，再重新生成）。");
            problem.Causes.Add("改了 03-generate 生成工程里的源码，但之后还没有明确选择 --reuse 或 --force。");
            problem.Causes.Add("想保留手改内容时，应使用 build/install --reuse；想回到生成器产物时用 --force（先备份）。");
            problem.RerunCommands.Add(state.BuildReuseCommand);
            problem.RerunCommands.Add(state.VerifyCommand);
        }

        problem.TargetFile = NormalizeRelativeForDisplay(editedFiles[0].RelativePath);
        problem.Anchor = "03-generate 生成工程（forge.manifest.json 账本）";
        problem.AcceptanceCommands.Add(state.InstallCommand);
        problem.AcceptanceCommands.Add(state.VerifyCommand);
        state.AddProblem(problem);
    }

    /// <summary>
    /// 生成工程顶层 *.csproj 的 XML 完整性检查：文件存在但无法解析时，dotnet build 必然失败
    /// （例如 MSB4025）。这是「生成工程被手改」里唯一能确定会阻断构建的情况，按 P0 报出。
    /// </summary>
    private static void InspectGeneratedProject(BriefState state)
    {
        var projectDirectory = ResolveProjectDirectory(state);
        if (projectDirectory is null || !Directory.Exists(projectDirectory))
        {
            return;
        }

        List<string> projectFiles;
        try
        {
            projectFiles = Directory
                .EnumerateFiles(projectDirectory, "*.csproj", SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            state.AddUnverified("生成工程目录里的 csproj 列表读不出来，无法判断工程文件是否损坏。");
            return;
        }

        var reported = 0;
        foreach (var projectFile in projectFiles)
        {
            if (reported >= 3)
            {
                break;
            }

            if (!TryDescribeInvalidProject(projectFile, out var detail, out var lineNumber, out var linePosition, out var rootName))
            {
                continue;
            }

            var display = RelativeOrFileName(projectFile, state.WorkspaceRoot);
            var problem = new RepairProblem
            {
                Id = "generated-project-invalid",
                Severity = "P0",
                Title = Truncate("生成工程文件损坏，构建会失败：" + display, 200),
                FixKind = "code",
                TargetFile = display,
            };
            problem.Evidence.Add("文件：" + display);
            problem.Evidence.Add(detail);
            problem.Evidence.Add("建议：手改修复该 csproj；或 `" + state.ForgePrefix + " build --force` 重新生成（会先把被改文件备份到 `<工作区>/backup/generate-edits/<时间戳>/`，不会直接丢改动）。");
            if (lineNumber > 0)
            {
                problem.Anchor = "第 " + lineNumber.ToString(CultureInfo.InvariantCulture) + " 行"
                    + (linePosition > 0 ? "第 " + linePosition.ToString(CultureInfo.InvariantCulture) + " 列" : string.Empty);
            }
            else if (!string.IsNullOrEmpty(rootName))
            {
                problem.Anchor = "XML 根节点是 <" + rootName + ">";
            }
            else
            {
                problem.Anchor = "03-generate 生成工程";
            }

            problem.Causes.Add("手工编辑 csproj 时改坏了 XML（例如漏写 '>'、标签不配对）。");
            problem.Causes.Add("生成文件被其它工具误写，或写入不完整。");
            problem.RerunCommands.Add(state.Command("build") + " --force");
            problem.AcceptanceCommands.Add(state.InstallCommand);
            problem.AcceptanceCommands.Add(state.VerifyCommand);
            state.AddProblem(problem);
            reported++;
        }
    }

    private static bool TryDescribeInvalidProject(
        string path,
        out string detail,
        out int lineNumber,
        out int linePosition,
        out string? rootName)
    {
        detail = string.Empty;
        lineNumber = 0;
        linePosition = 0;
        rootName = null;

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var document = XDocument.Load(stream);
            if (document.Root is null)
            {
                detail = "XML 解析结果没有根节点。";
                return true;
            }

            if (!string.Equals(document.Root.Name.LocalName, "Project", StringComparison.Ordinal))
            {
                rootName = Scrub(document.Root.Name.LocalName, 40);
                detail = "XML 根节点是 <" + rootName + ">，不是 <Project>，MSBuild 会拒绝加载。";
                return true;
            }

            return false;
        }
        catch (XmlException ex)
        {
            lineNumber = ex.LineNumber;
            linePosition = ex.LinePosition;
            detail = "XML 解析错误：" + Scrub(FirstLine(ex.Message), 200);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            detail = "无法读取 csproj 文件：" + ex.GetType().Name + "。";
            return true;
        }
    }

    private static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var value = text.Trim();
        var index = value.IndexOfAny(new[] { '\r', '\n' });
        return index < 0 ? value : value[..index].Trim();
    }

    private static string? ResolveProjectDirectory(BriefState state)
    {
        var stageDirectory = state.StageDir(PipelineStage.Generate);
        var recorded = state.Generation?.ProjectDirectory;
        if (!string.IsNullOrWhiteSpace(recorded))
        {
            if (TryValidateRecordedProjectDirectory(state, recorded, out var recordedDirectory))
            {
                return recordedDirectory;
            }

            // R6-05：工作区被复制/移动后 generation.json 里仍是旧绝对路径；继续按它检查会看旧工作区，
            // 造成「复制后的新工作区 diagnose 静默通过」。这里按当前工作区重算，并明确告诉用户原因。
            state.AddUnverified(Truncate(
                "03-generate/generation.json 记录的旧路径已失效（不在当前工作区或目录不存在），已按当前工作区重算："
                + AnonymizeUserPath(recorded) + " → "
                + RelativeOrFileName(stageDirectory, state.WorkspaceRoot) + "。",
                260));
            return Directory.Exists(stageDirectory) ? stageDirectory : null;
        }

        if (!Directory.Exists(stageDirectory))
        {
            return null;
        }

        if (File.Exists(Path.Combine(stageDirectory, GenerationGuard.ManifestFileName)))
        {
            return stageDirectory;
        }

        try
        {
            foreach (var directory in Directory.EnumerateDirectories(stageDirectory, "*", SearchOption.TopDirectoryOnly))
            {
                if (File.Exists(Path.Combine(directory, GenerationGuard.ManifestFileName)))
                {
                    return directory;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 目录枚举失败就当作找不到生成工程，交给未验证项说明。
        }

        return null;
    }

    /// <summary>
    /// 校验 generation.json 里记录的工程目录仍属于当前工作区且真实存在；否则调用方按当前工作区重算。
    /// </summary>
    private static bool TryValidateRecordedProjectDirectory(BriefState state, string recorded, out string resolved)
    {
        resolved = string.Empty;
        try
        {
            var fullPath = Path.GetFullPath(recorded);
            if (!PathSafety.IsUnder(state.WorkspaceRoot, fullPath) || !Directory.Exists(fullPath))
            {
                return false;
            }

            resolved = fullPath;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void InspectBuild(BriefState state)
    {
        if (state.Build is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(state.Build.LogPath))
        {
            state.AddUnverified("04-build/build.json 没有记录构建日志路径，无法读取错误行。");
            return;
        }

        if (!File.Exists(state.Build.LogPath))
        {
            state.AddUnverified("构建日志不在 build.json 记录的路径上，无法读取错误行。");
            return;
        }

        List<BuildErrorDiagnostic> errors;
        try
        {
            errors = ExtractBuildErrors(state.Build.LogPath, state.ProjectDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            state.AddUnverified("构建日志读不出来，无法判断构建是否报错。");
            return;
        }

        if (errors.Count == 0)
        {
            return;
        }

        var problem = new RepairProblem
        {
            Id = "build-log-errors",
            Severity = "P1",
            Title = "构建日志里有 " + errors.Count.ToString(CultureInfo.InvariantCulture) + " 行错误：生成工程编译没通过",
            FixKind = "code",
        };
        foreach (var error in errors)
        {
            problem.Evidence.Add("错误行：" + error.Evidence);
        }

        problem.Evidence.Add("日志：" + RelativeOrFileName(state.Build.LogPath, state.WorkspaceRoot));
        problem.Causes.Add("手改的钩子代码编译错误（方法签名/命名空间/缺少 using 不对）。");
        problem.Causes.Add("生成工程依赖缺失或目标框架与游戏环境不匹配。");
        var first = errors.FirstOrDefault(error => !string.IsNullOrWhiteSpace(error.TargetFile));
        if (first is not null)
        {
            problem.TargetFile = first.TargetFile;
            problem.Anchor = first.Anchor;
        }

        problem.RerunCommands.Add(state.BuildReuseCommand);
        problem.AcceptanceCommands.Add(state.BuildReuseCommand);
        problem.AcceptanceCommands.Add(state.InstallCommand);
        problem.AcceptanceCommands.Add(state.VerifyCommand);
        state.AddProblem(problem);
    }

    /// <summary>
    /// 04-build/build.json 只在构建成功时写入，失败时永远是上一次成功的结果。
    /// 判断「最近一次构建失败」必须看工作区 logs/build-*.log 的最新一条：
    /// 它比 build.json / generation.json 更新、且含 error 行，才是当前状态的失败证据。
    /// </summary>
    private static void InspectBuildLogs(BriefState state)
    {
        var logsDirectory = state.Workspace.LogsRoot;
        if (!Directory.Exists(logsDirectory))
        {
            return;
        }

        string? newest = null;
        var newestUtc = DateTime.MinValue;
        try
        {
            foreach (var path in Directory.EnumerateFiles(logsDirectory, "build-*.log", SearchOption.TopDirectoryOnly))
            {
                var utc = File.GetLastWriteTimeUtc(path);
                if (utc > newestUtc)
                {
                    newest = path;
                    newestUtc = utc;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        if (newest is null)
        {
            return;
        }

        var buildJsonPath = state.PathOf(PipelineStage.Build, "build.json");
        var generationJsonPath = state.PathOf(PipelineStage.Generate, "generation.json");
        if (!File.Exists(buildJsonPath) && !File.Exists(generationJsonPath))
        {
            // 管线还没走到 generate/build，旧日志与当前状态无关。
            return;
        }

        var baselineUtc = DateTime.MinValue;
        if (File.Exists(buildJsonPath))
        {
            baselineUtc = File.GetLastWriteTimeUtc(buildJsonPath);
        }

        if (File.Exists(generationJsonPath))
        {
            var generationUtc = File.GetLastWriteTimeUtc(generationJsonPath);
            if (generationUtc > baselineUtc)
            {
                baselineUtc = generationUtc;
            }
        }

        if (newestUtc <= baselineUtc)
        {
            // 失败日志比最近一次成功构建/重新生成更旧，不能代表当前状态。
            return;
        }

        List<BuildErrorDiagnostic> errors;
        try
        {
            errors = ExtractBuildErrors(newest, state.ProjectDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            state.AddUnverified("最新构建日志读不出来，无法判断最近一次构建是否失败。");
            return;
        }

        if (errors.Count == 0)
        {
            return;
        }

        var first = errors[0];
        var problem = new RepairProblem
        {
            Id = "build-failed",
            Severity = "P0",
            Title = Truncate("最近一次构建失败：" + first.Evidence, 160),
            FixKind = "code",
        };
        problem.Evidence.Add("错误行：" + first.Evidence);
        if (errors.Count > 1)
        {
            problem.Evidence.Add("构建日志里还有 " + (errors.Count - 1).ToString(CultureInfo.InvariantCulture) + " 行错误（最多列前 3 条）。");
        }

        problem.Evidence.Add("构建日志：" + RelativeOrFileName(newest, state.WorkspaceRoot) + "（比 04-build/build.json / 03-generate/generation.json 更新，说明是最近一次构建）");
        if (File.Exists(buildJsonPath))
        {
            problem.Evidence.Add("04-build/build.json 还是上一次成功构建的结果（构建失败时 CLI 不写新的 build.json），不要按它里面的 logPath 判断当前状态。");
        }

        problem.Causes.Add("生成工程源码编译错误（手改后的签名/命名空间/using 与生成器不一致）。");
        problem.Causes.Add("生成工程依赖缺失或目标框架不对（缺 SDK / 网络还原失败）。");
        problem.Causes.Add("改 tuning/plan 后没重新生成就直接 --reuse 构建（旧生成工程与计划不一致）。");
        if (!string.IsNullOrWhiteSpace(first.TargetFile))
        {
            problem.TargetFile = first.TargetFile;
            problem.Anchor = first.Anchor;
        }

        problem.RerunCommands.Add(state.BuildReuseCommand);
        problem.RerunCommands.Add(state.Command("build") + " --force");
        problem.AcceptanceCommands.Add(state.InstallCommand);
        problem.AcceptanceCommands.Add(state.VerifyCommand);
        state.AddProblem(problem);
    }

    /// <summary>构建类问题去重：更具体的 P0（build-failed / generated-project-invalid）优先，避免同一现场报多条互相矛盾的修复路线。</summary>
    private static void ReconcileBuildProblems(BriefState state)
    {
        var ids = state.Brief.Problems.Select(problem => problem.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hasBuildFailure = ids.Contains("build-failed");
        if (hasBuildFailure)
        {
            RemoveProblem(state, "build-missing");
            RemoveProblem(state, "build-log-errors");
        }

        if (hasBuildFailure || ids.Contains("generated-project-invalid"))
        {
            RemoveProblem(state, "build-blocked");
        }
    }

    private static void RemoveProblem(BriefState state, string id) =>
        state.Brief.Problems.RemoveAll(problem => string.Equals(problem.Id, id, StringComparison.OrdinalIgnoreCase));

    private static string? CombineProjectPath(string projectDirectory, string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
            var full = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static List<BuildErrorDiagnostic> ExtractBuildErrors(string logPath, string? projectDirectory)
    {
        var diagnostics = new List<BuildErrorDiagnostic>();
        foreach (var line in ReadTailLines(logPath, 400))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var hasError = BuildErrorCodeRx.IsMatch(line)
                || line.Contains("Build FAILED", StringComparison.OrdinalIgnoreCase)
                || line.Contains("生成失败", StringComparison.Ordinal);
            if (!hasError)
            {
                continue;
            }

            diagnostics.Add(DescribeBuildErrorLine(line, projectDirectory));
            if (diagnostics.Count >= 3)
            {
                break;
            }
        }

        return diagnostics;
    }

    private static BuildErrorDiagnostic DescribeBuildErrorLine(string rawLine, string? projectDirectory)
    {
        var line = rawLine.Length > 600 ? rawLine[..600] : rawLine;
        string? targetFile = null;
        string? anchor = null;
        var site = BuildErrorSiteRx.Match(line);
        if (site.Success)
        {
            var file = site.Groups["file"].Value.Trim();
            var lineNumber = site.Groups["line"].Value;
            var column = site.Groups["col"].Success ? "," + site.Groups["col"].Value : string.Empty;
            targetFile = ToTargetFile(file, projectDirectory);
            anchor = targetFile + "(" + lineNumber + column + ")";
        }

        var code = BuildErrorCodeRx.Match(line);
        string message;
        if (code.Success)
        {
            var index = line.IndexOf(code.Value, StringComparison.Ordinal);
            message = index >= 0 ? line[(index + code.Value.Length)..] : line;
        }
        else
        {
            message = line;
        }

        var evidence = new StringBuilder();
        if (anchor is not null)
        {
            evidence.Append(anchor).Append(' ');
        }

        if (code.Success)
        {
            evidence.Append("error ").Append(code.Groups["code"].Value).Append("：");
        }

        evidence.Append(Scrub(message, 180));
        return new BuildErrorDiagnostic(evidence.ToString().Trim(), targetFile, anchor);
    }

    private static string ToTargetFile(string file, string? projectDirectory)
    {
        try
        {
            if (Path.IsPathRooted(file) && !string.IsNullOrWhiteSpace(projectDirectory))
            {
                var relative = Path.GetRelativePath(projectDirectory, file);
                if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
                {
                    return relative.Replace('\\', '/');
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // 路径解析失败时退回文件名。
        }

        return Path.GetFileName(file);
    }

    private static List<string> ReadTailLines(string path, int maxLines)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var length = stream.Length;
        var take = (int)Math.Min(length, 192 * 1024);
        if (take > 0)
        {
            stream.Seek(length - take, SeekOrigin.Begin);
        }

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        var lines = text.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        if (take < length && lines.Count > 1)
        {
            lines.RemoveAt(0);
        }

        return lines.Count <= maxLines ? lines : lines.Skip(lines.Count - maxLines).ToList();
    }

    private static void InspectVerify(BriefState state)
    {
        var report = state.Verify;
        if (report is null)
        {
            return;
        }

        var failed = report.Checks.Where(check => check.Status == VerifyCheckStatus.Fail).ToList();
        foreach (var check in failed)
        {
            var severity = NormalizeSeverity(check.Priority);
            var problem = new RepairProblem
            {
                Id = "verify-" + (string.IsNullOrWhiteSpace(check.Id) ? "unknown" : check.Id),
                Severity = severity,
                Title = "verify 检查 " + check.Id + "「" + check.Name + "」未通过",
                FixKind = FixKindForCheck(check.Id),
            };
            problem.Evidence.Add("检查项：" + check.Id + "（严重级 " + severity + "）");
            if (!string.IsNullOrWhiteSpace(check.Detail))
            {
                problem.Evidence.Add("详情：" + Scrub(check.Detail, 220));
            }

            if (check.Metrics is { Count: > 0 })
            {
                problem.Evidence.Add("指标：" + string.Join("，", check.Metrics.Take(6).Select(pair => pair.Key + "=" + pair.Value.ToString("0.###", CultureInfo.InvariantCulture))));
            }

            problem.Causes.AddRange(CausesForCheck(check.Id));
            problem.RerunCommands.Add(state.VerifyCommand);
            problem.AcceptanceCommands.Add(state.VerifyCommand);
            state.AddProblem(problem);
        }

        if (failed.Count == 0 && IsNotPassed(report.Overall))
        {
            var problem = new RepairProblem
            {
                Id = "verify-not-passed",
                Severity = "P1",
                Title = "verify 总结果不是通过（overall=" + report.Overall + "）",
                FixKind = "manual",
            };
            problem.Evidence.Add("06-verify/verify.json 的 overall=" + report.Overall);
            if (report.Checks.Count > 0)
            {
                problem.Evidence.Add("检查项 " + report.Checks.Count.ToString(CultureInfo.InvariantCulture) + " 个，失败 0 个（可能全部跳过或证据不足）。");
            }

            problem.Causes.Add("有检查项被跳过或缺少证据，需要补日志/补安装后重跑 verify。");
            problem.RerunCommands.Add(state.VerifyCommand);
            problem.AcceptanceCommands.Add(state.VerifyCommand);
            state.AddProblem(problem);
        }

        if (report.Unverified is { Count: > 0 })
        {
            state.AddUnverified("verify 有 " + report.Unverified.Count.ToString(CultureInfo.InvariantCulture) + " 项未验证（详见 06-verify/verify.json）。");
        }
    }

    private static bool IsNotPassed(string? overall) =>
        !string.IsNullOrWhiteSpace(overall)
        && !string.Equals(overall, VerifyOverall.Pass, StringComparison.OrdinalIgnoreCase)
        && !string.Equals(overall, VerifyOverall.PassWithSkips, StringComparison.OrdinalIgnoreCase);

    private static string FixKindForCheck(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return "manual";
        }

        if (id.StartsWith("s-", StringComparison.OrdinalIgnoreCase))
        {
            return "tuning";
        }

        if (id.StartsWith('b') || id.StartsWith('k') || id.StartsWith('m') || id.StartsWith('r'))
        {
            return "reinstall";
        }

        return "manual";
    }

    private static IEnumerable<string> CausesForCheck(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            yield return "按检查详情里的证据逐项修复后再重跑 verify。";
            yield break;
        }

        if (id.StartsWith("s-", StringComparison.OrdinalIgnoreCase))
        {
            yield return "钩子/朗读通道问题：加 --speech-log 指定本次运行日志，重新跑 diagnose 看计数。";
            yield return "语音后端不可用（Tolk/NVDA/争渡/SAPI 都没有真正出声）也会导致“钩子挂上但没读出”。";
            yield break;
        }

        if (id.StartsWith('b'))
        {
            yield return "BepInEx/插件文件缺失或被改动。";
            yield return "doorstop 配置没有真正生效；重装一次补丁再 verify。";
            yield break;
        }

        if (id.StartsWith('k'))
        {
            yield return "部署备份缺失或被手动删除（不要手删 games/<slug>/backup）。";
            yield break;
        }

        if (id.StartsWith('m'))
        {
            yield return "游戏文件被更新或被其它补丁改过，部署清单与磁盘状态不一致。";
            yield return "重装补丁后重跑 verify。";
            yield break;
        }

        if (id.StartsWith('r'))
        {
            yield return "回滚不完整（有残留文件或备份没有恢复）。";
            yield break;
        }

        if (id.StartsWith('e'))
        {
            yield return "语音后端（Tolk/NVDA/争渡/SAPI5）当前不可用；先确认读屏软件在运行。";
            yield break;
        }

        yield return "按检查详情里的证据逐项修复后再重跑 verify。";
    }

    private static void InspectSpeechLog(BriefState state)
    {
        if (string.IsNullOrWhiteSpace(state.Input.SpeechLogPath))
        {
            state.AddUnverified("没有提供语音日志（--speech-log），无法判断钩子是否挂上、有没有朗读。");
            return;
        }

        var logPath = ResolveSpeechLogPath(state.Input.SpeechLogPath!, state.WorkspaceRoot);
        if (logPath is null)
        {
            var missing = new RepairProblem
            {
                Id = "speech-log-missing",
                Severity = "P1",
                Title = "找不到 --speech-log 指定的语音日志文件",
                FixKind = "manual",
            };
            missing.Evidence.Add("指定的语音日志文件不存在。");
            missing.Causes.Add("路径写错，或日志还没生成（先启动游戏读几句再退出）。");
            missing.RerunCommands.Add(state.VerifyCommand);
            missing.AcceptanceCommands.Add(state.VerifyCommand);
            state.AddProblem(missing);
            return;
        }

        SpeechLogSummary summary;
        try
        {
            summary = SpeechLogInspector.InspectAsync(logPath).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            state.AddUnverified("语音日志读不出来，无法判断钩子挂载与朗读。");
            return;
        }

        var logName = RelativeOrFileName(logPath, state.WorkspaceRoot);
        var plannedTargets = state.Plan?.PatchPoints
            .Where(point => point.Kind == PatchPointKind.Hook && !string.IsNullOrWhiteSpace(point.Target))
            .Select(point => point.Target!)
            .ToArray();
        var plannedCount = state.Plan?.PatchPoints.Count(point => point.Kind == PatchPointKind.Hook);
        var mounted = summary.HookMountedLines;
        var mainHookSnippet = BuildMainHookSnippet(state.Analysis, state.Plan);
        var missingTargets = ResolveMissingHookTargets(plannedTargets, summary);
        var missingSnippet = BuildMissingHookSnippet(missingTargets, state.Analysis, state.Plan);
        var targetSnippet = missingSnippet.Snippet;
        var logLine = $"日志：{logName}（扫描 {summary.ScannedLines} 行）";

        if (mounted == 0)
        {
            if (summary.HookResolveErrorLines > 0)
            {
                var problem = new RepairProblem
                {
                    Id = "hooks-resolve-failed",
                    Severity = "P0",
                    Title = "日志里有 " + summary.HookResolveErrorLines.ToString(CultureInfo.InvariantCulture) + " 行钩子解析失败，一个钩子都没挂上",
                    FixKind = targetSnippet is null ? "code" : "tuning",
                };
                problem.Evidence.Add("钩子解析失败行：" + summary.HookResolveErrorLines.ToString(CultureInfo.InvariantCulture));
                problem.Evidence.Add("钩子挂载行：0");
                if (plannedCount is int count)
                {
                    problem.Evidence.Add("计划钩子：" + count.ToString(CultureInfo.InvariantCulture) + " 个（02-decide/plan.json）");
                }

                problem.Evidence.Add(logLine);
                problem.Causes.Add("目标方法重载有歧义（Ambiguous match），生成期没有挑到唯一方法。");
                problem.Causes.Add("目标方法在运行时不存在（游戏版本不一致/被裁剪）。");
                problem.Causes.Add("目标方法签名与计划里的完整签名不一致。");
                AddSnippetNotes(problem, missingSnippet.Notes);
                problem.TuningSnippet = targetSnippet;
                AddSpeechRerunCommands(problem, state, targetSnippet is not null);
                AddSpeechExpectation(problem, "重跑后日志里 [Hook] 已挂载 行数应等于计划钩子数，且不再出现钩子解析失败行。");
                state.AddProblem(problem);
            }
            else if (plannedCount is int expected && expected > 0)
            {
                var problem = new RepairProblem
                {
                    Id = "hooks-not-mounted",
                    Severity = "P0",
                    Title = "计划 " + expected.ToString(CultureInfo.InvariantCulture) + " 个钩子，日志里一个都没挂上",
                    FixKind = "reinstall",
                };
                problem.Evidence.Add("计划钩子：" + expected.ToString(CultureInfo.InvariantCulture) + " 个（02-decide/plan.json）");
                problem.Evidence.Add("钩子挂载行：0");
                problem.Evidence.Add(logLine);
                var plannedNames = DescribePlannedHookNames(plannedTargets);
                if (plannedNames is not null)
                {
                    problem.Evidence.Add("计划钩子名：" + plannedNames);
                }

                problem.Evidence.Add("一个都没挂上更像是插件没加载/游戏版本不一致：先重装补丁再诊断，不要先改 tuning。");
                problem.Causes.Add("游戏版本与计划不一致（目标类/方法不存在或改了名）。");
                problem.Causes.Add("插件没加载（BepInEx 日志里看不到 A11yPlugin/Loading 行）。");
                problem.Causes.Add("日志不是本次安装后产生的（旧日志里没有 [Hook] 行）。");
                problem.RerunCommands.Add(state.InstallCommand);
                problem.RerunCommands.Add(state.VerifyCommand);
                AddSpeechExpectation(problem, "重跑后日志里 [Hook] 已挂载 行数应大于 0，诊断不再报 hooks-not-mounted。");
                problem.AcceptanceCommands.Add(state.VerifyCommand);
                state.AddProblem(problem);
            }
            else
            {
                state.AddUnverified("日志里没有钩子挂载行（可能是 Ren'Py 覆盖层/兜底轮询/旧日志），无法判断钩子是否挂上。");
            }
        }
        else
        {
            if (plannedCount is int expected && expected > mounted)
            {
                var missing = plannedTargets is null ? null : SpeechLogChecks.DescribeMissingHooks(plannedTargets, summary.MountedHookTargets);
                var title = "计划 " + expected.ToString(CultureInfo.InvariantCulture)
                    + " 个钩子，日志只挂载 " + mounted.ToString(CultureInfo.InvariantCulture)
                    + " 个（缺少 " + (expected - mounted).ToString(CultureInfo.InvariantCulture) + " 个）";
                if (missing is not null)
                {
                    title += "：" + missing;
                }

                var problem = new RepairProblem
                {
                    Id = "hooks-partially-mounted",
                    Severity = "P0",
                    Title = Truncate(title, 160),
                    FixKind = targetSnippet is null ? "manual" : "tuning",
                };
                problem.Evidence.Add("计划钩子：" + expected.ToString(CultureInfo.InvariantCulture) + " 个（02-decide/plan.json）");
                problem.Evidence.Add("日志挂载：" + mounted.ToString(CultureInfo.InvariantCulture) + " 行");
                problem.Evidence.Add("缺少钩子：" + (missing ?? "日志里没有可对照的“→ 类型::方法”行（旧版日志）"));
                if (missingTargets.Count > 0)
                {
                    problem.Evidence.Add("缺失 target（计划里有、日志没看到）：" + string.Join("、", missingTargets.Take(3)));
                }

                if (summary.HookResolveErrorLines > 0)
                {
                    problem.Evidence.Add("钩子解析失败行：" + summary.HookResolveErrorLines.ToString(CultureInfo.InvariantCulture));
                }

                problem.Evidence.Add(logLine);
                problem.Causes.Add("游戏版本与计划不一致（部分目标不存在或改了名）。");
                problem.Causes.Add("部分钩子目标方法在运行时没被调用/被裁剪。");
                problem.Causes.Add("日志不是本次安装后产生的（只记录了部分挂载）。");
                AddSnippetNotes(problem, missingSnippet.Notes);
                problem.TuningSnippet = targetSnippet;
                AddSpeechRerunCommands(problem, state, targetSnippet is not null);
                AddSpeechExpectation(
                    problem,
                    "重跑后日志里 [Hook] 已挂载 行数应等于计划 " + expected.ToString(CultureInfo.InvariantCulture) + "，诊断不再报 hooks-partially-mounted（新钩子目标能解析出唯一方法）。");
                problem.AcceptanceCommands.Add(state.InstallCommand);
                problem.AcceptanceCommands.Add(state.VerifyCommand);
                state.AddProblem(problem);
            }

            if (summary.ValidLines == 0)
            {
                var problem = new RepairProblem
                {
                    Id = "hooks-mounted-no-speech",
                    Severity = "P0",
                    Title = "钩子挂上了，但日志里没有一行有效朗读（先确认语音后端）",
                    FixKind = mainHookSnippet is not null ? "tuning" : "code",
                };
                problem.Evidence.Add("钩子挂载：" + mounted.ToString(CultureInfo.InvariantCulture) + " 行");
                problem.Evidence.Add("有效朗读：0 行");
                problem.Evidence.Add("朗读行：" + summary.SpeechLines.ToString(CultureInfo.InvariantCulture) + "（占位/空白 " + summary.PlaceholderLines.ToString(CultureInfo.InvariantCulture) + "）");
                if (summary.WatchLines > 0)
                {
                    problem.Evidence.Add("兜底轮询：" + summary.WatchLines.ToString(CultureInfo.InvariantCulture) + " 行");
                }

                problem.Evidence.Add("错误行：" + summary.ErrorLines.ToString(CultureInfo.InvariantCulture));
                problem.Evidence.Add(logLine);
                problem.Evidence.Add("先确认语音后端：`forge doctor --json` 会检查 Tolk/NVDA/争渡/SAPI 等后端是否可用；后端不可用时换 mainHook 也不会出声。");
                problem.Causes.Add("语音后端不可用（Tolk/NVDA/争渡/SAPI 都没有真正出声）——先跑 `forge doctor --json` 确认后端。");
                problem.Causes.Add("钩子目标的方法没有 string 参数（只能计数，读不到文本）。");
                problem.Causes.Add("mainHook 选错，挂到了对话框/菜单而不是正文（只有确认后端可用后才值得换）。");
                if (mainHookSnippet is null)
                {
                    problem.Evidence.Add("没有可直接替换的 mainHook 候选：先重跑 forge analyze/plan，确认识别结果里有正文（Dialogue）候选；若候选正常，再查语音后端是否真的出声。");
                }

                problem.TuningSnippet = mainHookSnippet;
                // 先 doctor 确认后端，再换钩子：两条路都要在重跑命令里看得见。
                problem.RerunCommands.Add(state.DoctorCommand);
                if (mainHookSnippet is not null)
                {
                    AddSpeechRerunCommands(problem, state, hasSnippet: true);
                }
                else
                {
                    problem.RerunCommands.Add(state.BuildReuseCommand);
                    problem.RerunCommands.Add(state.InstallCommand);
                    problem.RerunCommands.Add(state.VerifyCommand);
                }

                AddSpeechExpectation(problem, "重跑后日志里 [Speech]/[朗读] 有效行数应大于 0（或改变 mainHook 后钩子命中行出现）。");
                problem.AcceptanceCommands.Add(state.InstallCommand);
                problem.AcceptanceCommands.Add(state.VerifyCommand);
                state.AddProblem(problem);
            }
            else if (summary.HookHitLines == 0 && summary.WatchLines > 0)
            {
                var problem = new RepairProblem
                {
                    Id = "speech-watch-only",
                    Severity = "P1",
                    Title = "朗读全部来自兜底轮询（钩子命中 0 行，兜底轮询 " + summary.WatchLines.ToString(CultureInfo.InvariantCulture) + " 行）",
                    FixKind = mainHookSnippet is not null ? "tuning" : "manual",
                };
                problem.Evidence.Add("兜底轮询朗读：" + summary.WatchLines.ToString(CultureInfo.InvariantCulture) + " 行");
                problem.Evidence.Add("钩子命中：0 行");
                problem.Evidence.Add("有效朗读：" + summary.ValidLines.ToString(CultureInfo.InvariantCulture) + " 行");
                problem.Evidence.Add(logLine);
                problem.Causes.Add("钩子没命中正文（挂到了非朗读路径或只覆盖了对话框）。");
                problem.Causes.Add("只有兜底轮询在监控 UI 文本，剧情正文可能读不到。");
                problem.TuningSnippet = mainHookSnippet;
                if (mainHookSnippet is not null)
                {
                    AddSpeechRerunCommands(problem, state, hasSnippet: true);
                }
                else
                {
                    problem.RerunCommands.Add(state.Command("plan"));
                    problem.RerunCommands.Add(state.Command("build"));
                    problem.RerunCommands.Add(state.VerifyCommand);
                }

                AddSpeechExpectation(problem, "重跑后日志里 [Hook] 命中 行数应大于 0。");
                problem.AcceptanceCommands.Add(state.VerifyCommand);
                state.AddProblem(problem);
            }
        }

        if (summary.ErrorLines > 0)
        {
            var problem = new RepairProblem
            {
                Id = "speech-errors",
                Severity = "P1",
                Title = "语音日志里有 " + summary.ErrorLines.ToString(CultureInfo.InvariantCulture) + " 行错误",
                FixKind = summary.HookResolveErrorLines > 0 ? "code" : "manual",
            };
            problem.Evidence.Add("错误行（[A11y错误]/Exception）：" + summary.ErrorLines.ToString(CultureInfo.InvariantCulture));
            if (summary.HookResolveErrorLines > 0)
            {
                problem.Evidence.Add("钩子解析失败行：" + summary.HookResolveErrorLines.ToString(CultureInfo.InvariantCulture));
            }

            problem.Evidence.Add(logLine);
            problem.Causes.Add(summary.HookResolveErrorLines > 0
                ? "钩子解析失败/Ambiguous match：看 [Hook:resolve] 行确认挑到了哪个重载。"
                : "语音桥或后端抛了异常，部分朗读可能失败。");
            problem.RerunCommands.Add(state.VerifyCommand);
            problem.AcceptanceCommands.Add(state.InstallCommand);
            problem.AcceptanceCommands.Add(state.VerifyCommand);
            state.AddProblem(problem);
        }
    }

    /// <summary>语音日志里「计划里有、运行时没挂上」的钩子 target：未挂载的按计划顺序归一化。</summary>
    private static IReadOnlyList<string> ResolveMissingHookTargets(IReadOnlyList<string>? plannedTargets, SpeechLogSummary summary)
    {
        if (plannedTargets is null || plannedTargets.Count == 0)
        {
            return Array.Empty<string>();
        }

        if (summary.HookMountedLines > 0)
        {
            return SpeechLogChecks.FindMissingHookTargets(plannedTargets, summary.MountedHookTargets);
        }

        return plannedTargets
            .Select(SpeechLogChecks.NormalizeHookTarget)
            .Where(target => target.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>tuning 片段生效需要重新 plan → build → install → verify，才能用新日志验证。</summary>
    private static void AddSpeechRerunCommands(RepairProblem problem, BriefState state, bool hasSnippet)
    {
        if (hasSnippet)
        {
            problem.RerunCommands.Add(state.Command("plan"));
            problem.RerunCommands.Add(state.BuildCommand);
            problem.RerunCommands.Add(state.InstallCommand);
            problem.RerunCommands.Add(state.VerifyCommand);
        }
        else
        {
            problem.RerunCommands.Add(state.InstallCommand);
            problem.RerunCommands.Add(state.VerifyCommand);
        }

        problem.AcceptanceCommands.Add(state.InstallCommand);
        problem.AcceptanceCommands.Add(state.VerifyCommand);
    }

    private static void AddSpeechExpectation(RepairProblem problem, string expectation) =>
        problem.Evidence.Add("预期输出：" + expectation);

    private static void AddSnippetNotes(RepairProblem problem, IEnumerable<string> notes)
    {
        foreach (var note in notes)
        {
            problem.Evidence.Add("片段说明：" + note);
        }
    }

    /// <summary>
    /// 只针对「计划里有、语音日志里没挂上」的 target 生成 tuning 片段：
    /// dropPoints 删掉计划里的旧点，addHooks 用 analysis 里的完整 Cecil 签名重新添加同一个 target。
    /// 签名拿不到时只给文字指引，绝不拿别的候选凑数。
    /// </summary>
    private static MissingHookSnippetResult BuildMissingHookSnippet(
        IReadOnlyList<string> missingTargets,
        AnalysisReport? analysis,
        PatchPlan? plan)
    {
        var result = new MissingHookSnippetResult();
        if (missingTargets.Count == 0 || plan is null)
        {
            return result;
        }

        var hookPoints = plan.PatchPoints
            .Where(point => point.Kind == PatchPointKind.Hook && !string.IsNullOrWhiteSpace(point.Target))
            .ToList();
        if (hookPoints.Count == 0)
        {
            return result;
        }

        var dropIds = new List<string>();
        var addEntries = new List<MissingHookSnippetEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var missingTarget in missingTargets.Take(3))
        {
            var key = TargetKeyFromPlanTarget(missingTarget);
            if (key.Length == 0 || !seen.Add(key))
            {
                continue;
            }

            var point = hookPoints.FirstOrDefault(candidate =>
                string.Equals(TargetKeyFromPlanTarget(candidate.Target), key, StringComparison.OrdinalIgnoreCase));
            if (point is null)
            {
                result.Notes.Add("缺失钩子 " + missingTarget + " 在 plan 里找不到同 target 的补丁点，无法生成 dropPoints；请先重跑 forge plan 再诊断。");
                continue;
            }

            var planTarget = point.Target!.Trim();
            if (string.Equals(TargetKeyFromPlanTarget(planTarget), planTarget, StringComparison.OrdinalIgnoreCase))
            {
                // TuningApplier 先校验 addHooks 与现有补丁点是否重复、之后才处理 dropPoints，
                // 所以 drop+add 同一个已经不带程序集前缀的 target 会被 E_PROFILE_INVALID 拒绝。
                result.Notes.Add("plan 里 " + key + " 的 Target 已是不带程序集前缀的 tuning 形式（" + planTarget + "），drop+add 同一 target 没有意义且会被按重复 target 拒绝；请手改 plan 去掉该点，或重跑 analyze/plan 换候选。");
                continue;
            }

            var signature = FindSignatureForHookPoint(point, key, analysis);
            if (signature is null)
            {
                result.Notes.Add("缺失钩子 " + key + " 找不到完整 Cecil 签名（analysis 候选和 plan 描述里都没有），无法生成可用的 addHooks；先重跑 forge analyze 再诊断。");
                continue;
            }

            if (!string.IsNullOrWhiteSpace(point.Id))
            {
                dropIds.Add(point.Id!);
            }

            addEntries.Add(new MissingHookSnippetEntry(key, signature));
        }

        if (addEntries.Count == 0)
        {
            return result;
        }

        result.MatchedTargets = addEntries.Count;
        result.Snippet = ForgeJson.Serialize(new
        {
            dropPoints = dropIds.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            addHooks = addEntries
                .Select(entry => new
                {
                    target = entry.Target,
                    signature = entry.Signature,
                    description = "tuning.json 指定",
                })
                .ToArray(),
        });
        return result;
    }

    private static string? FindSignatureForHookPoint(PatchPoint point, string key, AnalysisReport? analysis)
    {
        if (analysis is not null)
        {
            foreach (var candidate in analysis.Candidates)
            {
                var idMatches = !string.IsNullOrWhiteSpace(point.CandidateId) &&
                    string.Equals(candidate.Id, point.CandidateId, StringComparison.OrdinalIgnoreCase);
                if (!idMatches)
                {
                    if (!TryParseCandidateSource(candidate.Source, out _, out var typeName, out var methodName) ||
                        !string.Equals(BuildTuningTarget(typeName, methodName), key, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }

                var signature = FindCecilSignature(candidate.Evidence);
                if (signature is not null)
                {
                    return signature;
                }
            }
        }

        return TrySignatureFromPlanDescription(point.Description);
    }

    private static string? TrySignatureFromPlanDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return null;
        }

        const string marker = "完整签名（Cecil）：";
        var index = description.IndexOf(marker, StringComparison.Ordinal);
        if (index < 0)
        {
            return null;
        }

        var rest = description[(index + marker.Length)..];
        var end = rest.IndexOf('。');
        if (end >= 0)
        {
            rest = rest[..end];
        }

        return NormalizeTuningSignature(rest);
    }

    /// <summary>把分析证据/plan 描述里的展示签名归一成 tuning.json 接受的「返回类型 类型::方法(参数)」。</summary>
    private static string? NormalizeTuningSignature(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var signature = raw.Trim();
        if (signature.StartsWith("[", StringComparison.Ordinal))
        {
            var close = signature.IndexOf(']');
            if (close <= 0)
            {
                return null;
            }

            signature = signature[(close + 1)..].TrimStart();
        }

        if (signature.Length == 0 || signature.Length > 400)
        {
            return null;
        }

        var open = signature.IndexOf('(');
        var closeParen = signature.LastIndexOf(')');
        if (open <= 0 || closeParen < open)
        {
            return null;
        }

        return signature[..open].Contains(':') ? signature : null;
    }

    private static string SnippetHeading(RepairProblem problem)
    {
        var snippet = problem.TuningSnippet;
        if (snippet is null)
        {
            return "tuning 片段：";
        }

        if (snippet.Contains("\"mainHook\"", StringComparison.Ordinal))
        {
            return "tuning 片段（mainHook：合并进现有 `games/<slug>/tuning.json` 的顶层 mainHook 字段，不要整体覆盖；按 pointId 换主钩子）：";
        }

        if (snippet.Contains("\"dropPoints\"", StringComparison.Ordinal))
        {
            return "tuning 片段（dropPoints + addHooks：合并进现有 `games/<slug>/tuning.json`，先删掉计划里的旧点、再用完整签名重新添加同一个 target，不要整体覆盖）：";
        }

        return "tuning 片段（addHooks：合并进现有 `games/<slug>/tuning.json` 的 addHooks，不要整体覆盖；只填 target 与完整签名）：";
    }

    private static string SnippetShortLabel(RepairProblem problem)
    {
        var snippet = problem.TuningSnippet;
        if (snippet is null)
        {
            return "tuning 片段";
        }

        if (snippet.Contains("\"mainHook\"", StringComparison.Ordinal))
        {
            return "mainHook 片段（合并进 tuning.json 顶层 mainHook）";
        }

        return snippet.Contains("\"dropPoints\"", StringComparison.Ordinal)
            ? "dropPoints + addHooks 片段（合并进 tuning.json）"
            : "addHooks 片段（合并进 tuning.json）";
    }

    private static string? DescribePlannedHookNames(IReadOnlyList<string>? plannedTargets)
    {
        if (plannedTargets is null || plannedTargets.Count == 0)
        {
            return null;
        }

        var names = plannedTargets
            .Select(SpeechLogChecks.NormalizeHookTarget)
            .Where(name => name.Length > 0)
            .Take(3)
            .ToList();
        return names.Count == 0 ? null : string.Join("、", names);
    }

    private static void InspectPlanQuality(BriefState state)
    {
        var plan = state.Plan;
        if (plan is null)
        {
            return;
        }

        if (!PlanQualityInspector.HasNoDialogueEntryRisk(plan))
        {
            return;
        }

        var snippet = BuildAddHooksSnippet(state.Analysis, plan);
        var problem = new RepairProblem
        {
            Id = "no-dialogue-entry",
            Severity = "P0",
            Title = "计划里没有已识别的正文入口（台词管线）",
            FixKind = snippet is null ? "reinstall" : "tuning",
        };
        problem.Evidence.Add("02-decide/plan.json 带风险项 R-106：" + PlanQualityInspector.DescribeNoDialogueEntry());
        problem.Causes.Add("分析阶段没找到正文（Dialogue）候选：脚本可能在别的程序集，或引擎结构不同。");
        problem.Causes.Add("tuning 的 mainHook/dropPoints 把正文钩子删掉了。");
        problem.TuningSnippet = snippet;
        problem.RerunCommands.Add(state.Command("plan"));
        problem.RerunCommands.Add(state.Command("build"));
        problem.AcceptanceCommands.Add(state.VerifyCommand);
        state.AddProblem(problem);
    }

    private static string DetermineStageFromProblems(IEnumerable<string> problemIds, BriefState state)
    {
        var ids = problemIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (ids.Contains("build-failed") || ids.Contains("build-blocked") ||
            ids.Contains("build-log-errors") || ids.Contains("build-missing"))
        {
            return "build";
        }

        if (ids.Contains("generated-edits") || ids.Contains("generated-project-invalid") || ids.Contains("no-dialogue-entry"))
        {
            return "generate";
        }

        if (ids.Any(id => id.StartsWith("verify-", StringComparison.OrdinalIgnoreCase)))
        {
            return "verify";
        }

        if (ids.Any(id => id.StartsWith("hooks-", StringComparison.OrdinalIgnoreCase) || id.StartsWith("speech-", StringComparison.OrdinalIgnoreCase)))
        {
            return "verify";
        }

        return state.Verify is not null ? "verify" : "unknown";
    }

    private static void FinalizeBrief(BriefState state)
    {
        var brief = state.Brief;
        if (brief.Stage.Length == 0)
        {
            brief.Stage = "unknown";
        }

        // R6-03：console 按 brief.Problems 原顺序打印、repair-brief.json 也原样序列化，
        // 所以必须在返回前统一排序（REPAIR.md 另行排序），保证三处都是 P0→P1→P2→其它。
        brief.Problems = brief.Problems
            .OrderBy(problem => SeverityRank(problem.Severity))
            .ToList();

        // P0 存在时，阶段与下一步只由 P0 推导：不能让「管线还没跑完」之类 P1 把方向带偏。
        var blockingProblems = brief.Problems
            .Where(problem => string.Equals(problem.Severity, "P0", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var commandSource = blockingProblems.Count > 0 ? blockingProblems : brief.Problems;
        var nextCommands = new List<string>();
        foreach (var problem in commandSource)
        {
            foreach (var command in problem.RerunCommands)
            {
                if (!nextCommands.Contains(command))
                {
                    nextCommands.Add(command);
                }
            }
        }

        if (nextCommands.Count == 0)
        {
            nextCommands.Add(state.VerifyCommand);
        }

        brief.NextCommands = nextCommands.Take(8).ToList();

        var p0 = brief.Problems.Count(problem => string.Equals(problem.Severity, "P0", StringComparison.OrdinalIgnoreCase));
        var p1 = brief.Problems.Count(problem => string.Equals(problem.Severity, "P1", StringComparison.OrdinalIgnoreCase));
        var p2 = brief.Problems.Count(problem => string.Equals(problem.Severity, "P2", StringComparison.OrdinalIgnoreCase));
        if (brief.Problems.Count == 0)
        {
            brief.Summary = "未发现可自动定位的问题";
        }
        else
        {
            var focus = blockingProblems.Count > 0 ? blockingProblems[0] : brief.Problems[0];
            brief.Summary = Truncate(
                "发现 " + brief.Problems.Count.ToString(CultureInfo.InvariantCulture)
                + " 个问题（P0 " + p0.ToString(CultureInfo.InvariantCulture)
                + "、P1 " + p1.ToString(CultureInfo.InvariantCulture)
                + "、P2 " + p2.ToString(CultureInfo.InvariantCulture)
                + "），最可能卡在「" + brief.Stage + "」阶段：" + focus.Title,
                200);
        }

        state.AddUnverified("人耳听感：是否真的出声、语速/打断是否合适，只能真人试听。");
        state.AddUnverified("游戏版本一致性：无法确认游戏是否官方版本、是否被其它补丁改动。");
    }

    private static string? BuildAddHooksSnippet(AnalysisReport? analysis, PatchPlan? plan)
    {
        if (analysis?.Candidates is null || analysis.Candidates.Count == 0)
        {
            return null;
        }

        var usedCandidateIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedTargetKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (plan is not null)
        {
            foreach (var point in plan.PatchPoints.Where(point => point.Kind == PatchPointKind.Hook))
            {
                if (!string.IsNullOrWhiteSpace(point.CandidateId))
                {
                    usedCandidateIds.Add(point.CandidateId);
                }

                var key = TargetKeyFromPlanTarget(point.Target);
                if (key.Length > 0)
                {
                    usedTargetKeys.Add(key);
                }
            }
        }

        var candidates = new List<HookCandidate>();
        foreach (var candidate in analysis.Candidates)
        {
            if (candidate is null || string.IsNullOrWhiteSpace(candidate.Source))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(candidate.Id) && usedCandidateIds.Contains(candidate.Id))
            {
                continue;
            }

            if (!TryParseCandidateSource(candidate.Source, out _, out var typeName, out var methodName))
            {
                continue;
            }

            if (usedTargetKeys.Contains(typeName + ":" + methodName))
            {
                continue;
            }

            var signature = FindCecilSignature(candidate.Evidence);
            if (signature is null)
            {
                continue;
            }

            var hasTextFieldEvidence = candidate.Evidence.Any(item =>
                item.Contains("类型文本字段：", StringComparison.Ordinal)
                || item.Contains("文本属性链：", StringComparison.Ordinal));
            var isDialogue = candidate.Kind is TextCandidateKind.Dialogue or TextCandidateKind.Choice or TextCandidateKind.Menu;
            if (!isDialogue && !hasTextFieldEvidence)
            {
                continue;
            }

            candidates.Add(new HookCandidate(
                BuildTuningTarget(typeName, methodName),
                signature,
                hasTextFieldEvidence,
                candidate.Kind == TextCandidateKind.Dialogue,
                candidate.Score));
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        var selected = candidates
            .OrderByDescending(candidate => (candidate.HasTextFieldEvidence ? 2 : 0) + (candidate.IsDialogue ? 1 : 0))
            .ThenByDescending(candidate => candidate.Score)
            .Take(3)
            .Select(candidate => new { target = candidate.Target, signature = candidate.Signature })
            .ToArray();
        return ForgeJson.Serialize(new { addHooks = selected });
    }

    private static string? BuildMainHookSnippet(AnalysisReport? analysis, PatchPlan? plan)
    {
        if (analysis?.Candidates is null || plan is null)
        {
            return null;
        }

        var dialogueIds = analysis.Candidates
            .Where(candidate => candidate.Kind == TextCandidateKind.Dialogue && !string.IsNullOrWhiteSpace(candidate.Id))
            .Select(candidate => candidate.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (dialogueIds.Count == 0)
        {
            return null;
        }

        var hooks = plan.PatchPoints.Where(point => point.Kind == PatchPointKind.Hook).ToList();
        var current = hooks.FirstOrDefault(point => point.IsPrimary) ?? hooks.FirstOrDefault();
        var alternative = hooks.FirstOrDefault(point =>
            !ReferenceEquals(point, current)
            && !string.IsNullOrWhiteSpace(point.CandidateId)
            && dialogueIds.Contains(point.CandidateId));
        if (alternative is null || string.IsNullOrWhiteSpace(alternative.Id))
        {
            return null;
        }

        return ForgeJson.Serialize(new { mainHook = new { pointId = alternative.Id } });
    }

    private static string? FindCecilSignature(List<string>? evidence)
    {
        if (evidence is null)
        {
            return null;
        }

        foreach (var item in evidence)
        {
            if (string.IsNullOrWhiteSpace(item) || !item.StartsWith("签名：", StringComparison.Ordinal))
            {
                continue;
            }

            var signature = NormalizeTuningSignature(item["签名：".Length..]);
            if (signature is not null)
            {
                return signature;
            }
        }

        return null;
    }

    private static bool TryParseCandidateSource(string source, out string assembly, out string typeName, out string methodName)
    {
        assembly = "Assembly-CSharp.dll";
        typeName = string.Empty;
        methodName = string.Empty;

        var text = source.Trim();
        if (text.StartsWith("assembly:", StringComparison.OrdinalIgnoreCase))
        {
            text = text["assembly:".Length..].Trim();
        }

        var bang = text.IndexOf("!/", StringComparison.Ordinal);
        if (bang > 0)
        {
            assembly = text[..bang].Trim();
            text = text[(bang + 2)..].Trim();
        }

        var open = text.IndexOf('(');
        if (open > 0)
        {
            text = text[..open].Trim();
        }

        var separator = text.LastIndexOf("::", StringComparison.Ordinal);
        if (separator > 0)
        {
            typeName = text[..separator].Trim();
            methodName = text[(separator + 2)..].Trim();
        }
        else
        {
            var dot = text.LastIndexOf('.');
            if (dot <= 0 || dot == text.Length - 1)
            {
                return false;
            }

            typeName = text[..dot].Trim();
            methodName = text[(dot + 1)..].Trim();
        }

        typeName = typeName.Replace('/', '+');
        return TypeNameRx.IsMatch(typeName) && IdentifierRx.IsMatch(methodName);
    }

    /// <summary>
    /// tuning.json 的 addHooks.target 只接受「类型:方法」（TuningApplier 会拒绝
    /// "Assembly-CSharp.dll!/" 这类 plan 展示前缀），这里统一输出不带程序集前缀的形式。
    /// </summary>
    private static string BuildTuningTarget(string typeName, string methodName) => typeName + ":" + methodName;

    private static string TargetKeyFromPlanTarget(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var text = raw.Trim();
        var bang = text.LastIndexOf("!/", StringComparison.Ordinal);
        if (bang >= 0)
        {
            text = text[(bang + 2)..].Trim();
        }

        var open = text.IndexOf('(');
        if (open > 0)
        {
            text = text[..open].Trim();
        }

        text = text.Replace("::", ":", StringComparison.Ordinal);
        var colon = text.LastIndexOf(':');
        if (colon <= 0 || colon >= text.Length - 1)
        {
            return string.Empty;
        }

        return text[..colon].Trim().Replace('/', '+') + ":" + text[(colon + 1)..].Trim();
    }

    private static string? ResolveSpeechLogPath(string configured, string workspaceRoot)
    {
        try
        {
            if (Path.IsPathRooted(configured))
            {
                var rooted = Path.GetFullPath(configured);
                return File.Exists(rooted) ? rooted : null;
            }

            var fromWorkingDirectory = Path.GetFullPath(configured);
            if (File.Exists(fromWorkingDirectory))
            {
                return fromWorkingDirectory;
            }

            var fromWorkspace = Path.GetFullPath(Path.Combine(workspaceRoot, configured));
            return File.Exists(fromWorkspace) ? fromWorkspace : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string NormalizeSlug(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var text = raw.Trim().ToLowerInvariant();
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            builder.Append(char.IsAsciiLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == '.' ? ch : '-');
        }

        var result = builder.ToString().Trim('-', '.', '_');
        while (result.Contains("--", StringComparison.Ordinal))
        {
            result = result.Replace("--", "-", StringComparison.Ordinal);
        }

        if (result.Length > 64)
        {
            result = result[..64].Trim('-', '.', '_');
        }

        return result;
    }

    private static string SecureDirectoryName(string path) => SafeDirectoryName(path);

    private static string SafeDirectoryName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFileName(Path.TrimEndingDirectorySeparator(path.Trim()));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return string.Empty;
        }
    }

    private static string DescribeGameArgument(string? gamePath)
    {
        if (string.IsNullOrWhiteSpace(gamePath))
        {
            return "\"<游戏目录>\"";
        }

        return Quote(AnonymizeUserPath(gamePath.Trim()));
    }

    private static string DescribePathArgument(string path) => Quote(AnonymizeUserPath(path.Trim()));

    /// <summary>
    /// 命令里的 --workspace 必须是诊断时用的工作区绝对路径，否则命令会跑到默认工作区。
    /// 用户目录部分用 PowerShell 会展开的 $env:USERPROFILE / $HOME 代替，命令可直接复制执行且不泄露用户名。
    /// </summary>
    private static string DescribeWorkspaceArgument(string workspaceRoot)
    {
        try
        {
            return Quote(AnonymizeUserPath(Path.GetFullPath(workspaceRoot)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Quote(workspaceRoot);
        }
    }

    /// <summary>
    /// 命令里的路径若在用户目录下，用 PowerShell 会展开的 $env:USERPROFILE / $HOME 代替用户名：
    /// 命令可直接复制执行，但不会把用户名写进简报。
    /// </summary>
    private static string AnonymizeUserPath(string path)
    {
        var windowsHome = WindowsHomePathRx.Match(path);
        if (windowsHome.Success)
        {
            return "$env:USERPROFILE" + path[windowsHome.Length..];
        }

        var unixHome = UnixHomePathRx.Match(path);
        if (unixHome.Success)
        {
            return "$HOME" + path[unixHome.Length..];
        }

        return path;
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", string.Empty, StringComparison.Ordinal) + "\"";

    /// <summary>人读版里按严重度排序（P0 最先），方便一眼看到真正的阻断点。</summary>
    private static int SeverityRank(string? severity) => severity?.ToUpperInvariant() switch
    {
        "P0" => 0,
        "P1" => 1,
        "P2" => 2,
        _ => 3,
    };

    /// <summary>
    /// 命令前缀：能定位到当前 forge.exe 时写成 `&amp; "C:\...\forge.exe"`（PowerShell 可直接执行，用户目录用
    /// $env:USERPROFILE/$HOME 匿名）；定位不到时退回 `forge`（测试与库调用）。
    /// </summary>
    private static string BuildForgePrefix(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return "forge";
        }

        try
        {
            var full = Path.GetFullPath(executablePath.Trim());
            if (!File.Exists(full))
            {
                return "forge";
            }

            return "& " + Quote(AnonymizeUserPath(full));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "forge";
        }
    }

    private static string NormalizeSeverity(string? priority)
    {
        if (string.IsNullOrWhiteSpace(priority))
        {
            return "P1";
        }

        var text = priority.Trim().ToUpperInvariant();
        return text is "P0" or "P1" or "P2" ? text : "P1";
    }

    private static string NormalizeRelativeForDisplay(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return string.Empty;
        }

        return relativePath.Replace('\\', '/').TrimStart('/');
    }

    private static string RelativeOrFileName(string path, string workspaceRoot)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
            var relative = Path.GetRelativePath(root, full);
            if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
            {
                return relative.Replace('\\', '/');
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // 无法计算相对路径时退回文件名。
        }

        return Path.GetFileName(path);
    }

    private static string Scrub(string? text, int maxLength = 200)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var value = text.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Replace("\t", " ", StringComparison.Ordinal);
        value = SpeechMarkerRx.Replace(value, "[朗读行已隐去]");
        value = AbsolutePathRx.Replace(value, "<绝对路径已隐去>");
        value = Regex.Replace(value, @"\s{2,}", " ", RegexOptions.None, TimeSpan.FromMilliseconds(50));
        return Truncate(value.Trim(), maxLength);
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength].TrimEnd() + "…";

    private sealed class BuildErrorDiagnostic
    {
        public BuildErrorDiagnostic(string evidence, string? targetFile, string? anchor)
        {
            Evidence = evidence;
            TargetFile = targetFile;
            Anchor = anchor;
        }

        public string Evidence { get; }

        public string? TargetFile { get; }

        public string? Anchor { get; }
    }

    private sealed class MissingHookSnippetEntry
    {
        public MissingHookSnippetEntry(string target, string signature)
        {
            Target = target;
            Signature = signature;
        }

        public string Target { get; }

        public string Signature { get; }
    }

    private sealed class MissingHookSnippetResult
    {
        public string? Snippet { get; set; }

        public List<string> Notes { get; } = new();

        public int MatchedTargets { get; set; }
    }

    private sealed class HookCandidate
    {
        public HookCandidate(string target, string signature, bool hasTextFieldEvidence, bool isDialogue, double score)
        {
            Target = target;
            Signature = signature;
            HasTextFieldEvidence = hasTextFieldEvidence;
            IsDialogue = isDialogue;
            Score = score;
        }

        public string Target { get; }

        public string Signature { get; }

        public bool HasTextFieldEvidence { get; }

        public bool IsDialogue { get; }

        public double Score { get; }
    }

    private sealed class BriefState
    {
        public BriefState(string workspaceRoot, string slug, RepairBriefInput input, ForgeWorkspace workspace)
        {
            WorkspaceRoot = workspaceRoot;
            Slug = slug;
            Input = input;
            Workspace = workspace;
        }

        public string WorkspaceRoot { get; }

        public string Slug { get; }

        public RepairBriefInput Input { get; }

        public ForgeWorkspace Workspace { get; }

        public RepairBrief Brief { get; } = new();

        public string GameArg { get; set; } = "\"<游戏目录>\"";

        /// <summary>绝对工作区路径（带双引号、空格安全；用户目录用 PowerShell 可展开的 $env:USERPROFILE/$HOME 代替用户名）。</summary>
        public string WorkspaceArg { get; set; } = "\"<工作区>\"";

        /// <summary>命令前缀：可复制执行的 forge 可执行文件（<c>&amp; "C:\...\forge.exe"</c>），或退回 <c>forge</c>。</summary>
        public string ForgePrefix { get; set; } = "forge";

        public string VerifyCommand { get; set; } = string.Empty;

        public bool NeedsBuild { get; set; } = true;

        public List<int> MissingStages { get; set; } = new();

        public (PipelineStage Stage, string FileName, string StageLabel, string Verb) EarliestMissingStage { get; set; }

        public Dictionary<PipelineStage, bool> PresentStages { get; } = new();

        public EngineDetection? Detection { get; set; }

        public AnalysisReport? Analysis { get; set; }

        public PatchPlan? Plan { get; set; }

        public GenerationResult? Generation { get; set; }

        public BuildResult? Build { get; set; }

        public DeployManifest? Deploy { get; set; }

        public VerifyReport? Verify { get; set; }

        public string? ProjectDirectory { get; set; }

        public string BuildCommand => ForgePrefix + " build --game " + GameArg + " --workspace " + WorkspaceArg;

        public string BuildReuseCommand => ForgePrefix + " build --reuse --game " + GameArg + " --workspace " + WorkspaceArg;

        public string InstallCommand => ForgePrefix + " install --game " + GameArg + " --workspace " + WorkspaceArg;

        public string Command(string verb) => ForgePrefix + " " + verb + " --game " + GameArg + " --workspace " + WorkspaceArg;

        public string DoctorCommand => ForgePrefix + " doctor --json --workspace " + WorkspaceArg;

        public string StageDir(PipelineStage stage) => Workspace.StageDirectory(Slug, stage);

        public string PathOf(PipelineStage stage, string fileName) => Path.Combine(StageDir(stage), fileName);

        public void AddProblem(RepairProblem problem) => Brief.Problems.Add(problem);

        public void AddUnverified(string text)
        {
            if (!string.IsNullOrWhiteSpace(text) && !Brief.Unverified.Contains(text))
            {
                Brief.Unverified.Add(text);
            }
        }
    }
}

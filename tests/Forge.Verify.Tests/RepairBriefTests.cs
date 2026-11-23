using System.Text;
using System.Text.Json;
using GalA11yForge.Core.Generation;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Tuning;
using GalA11yForge.Core.Workspaces;
using GalA11yForge.Verify.Models;

namespace GalA11yForge.Verify.Tests;

/// <summary>
/// RepairBriefBuilder（forge diagnose 的检测核心）测试：
/// 四类现场（空工作区 / 构建失败 / verify 失败 / 语音日志）+ 红线（台词原文不外泄）
/// + 缺钩子时 REPAIR.md 给出可粘贴的 addHooks 片段。
/// </summary>
public sealed class RepairBriefTests
{
    private const string Slug = "sample-game";

    [Fact]
    public void Build_empty_workspace_reports_missing_stages()
    {
        using var scene = new Scene();

        var result = RepairBriefBuilder.Build(scene.Input());

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        Assert.Equal(Slug, brief.GameSlug);
        // 空工作区：00-detect 由 analyze 自动补齐，阶段与下一步命令都按「分析」算。
        Assert.Equal("analyze", brief.Stage);
        Assert.Null(brief.Engine);
        Assert.False(string.IsNullOrWhiteSpace(brief.GeneratedAtUtc));
        Assert.Contains("卡住阶段：analyze", RepairBriefBuilder.ToMarkdown(brief), StringComparison.Ordinal);

        var problem = Assert.Single(brief.Problems);
        Assert.Equal("pipeline-incomplete", problem.Id);
        Assert.Equal("P1", problem.Severity);
        Assert.Equal("manual", problem.FixKind);
        Assert.Contains(problem.Evidence, item => item.Contains("00-detect/detect.json", StringComparison.Ordinal));
        Assert.Contains(problem.Evidence, item => item.Contains("06-verify/verify.json", StringComparison.Ordinal));
        Assert.NotEmpty(problem.RerunCommands);
        Assert.NotEmpty(problem.AcceptanceCommands);
        // 阶段（detect）与下一步命令（analyze）必须一致：detect.json 由 analyze 自动写入。
        Assert.Contains(problem.Evidence, item => item.Contains("不需要单独跑 detect", StringComparison.Ordinal));
        Assert.StartsWith("forge analyze", brief.NextCommands[0], StringComparison.Ordinal);
        Assert.DoesNotContain(brief.NextCommands, command => command.Contains("forge detect", StringComparison.Ordinal));
        Assert.Contains(brief.Unverified, item => item.Contains("人耳听感", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_commands_always_pass_workspace_in_json_and_markdown()
    {
        using var scene = new Scene();
        scene.WriteStandardPipeline(writeBuild: false);

        var result = RepairBriefBuilder.Build(scene.Input());

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        var expected = "--workspace \"" + ExpectedWorkspaceArgument(scene) + "\"";

        var json = RepairBriefBuilder.ToJson(brief);
        using var document = JsonDocument.Parse(json);
        var commands = new List<string>();
        foreach (var command in document.RootElement.GetProperty("nextCommands").EnumerateArray())
        {
            commands.Add(command.GetString()!);
        }

        foreach (var problem in document.RootElement.GetProperty("problems").EnumerateArray())
        {
            foreach (var name in new[] { "rerunCommands", "acceptanceCommands" })
            {
                foreach (var command in problem.GetProperty(name).EnumerateArray())
                {
                    commands.Add(command.GetString()!);
                }
            }
        }

        // 每条 next/rerun/acceptance 命令都必须写回诊断时的工作区，否则会跑到默认工作区假成功。
        Assert.NotEmpty(commands);
        foreach (var command in commands)
        {
            Assert.StartsWith("forge ", command, StringComparison.Ordinal);
            Assert.Contains(expected, command, StringComparison.Ordinal);
        }

        var markdown = RepairBriefBuilder.ToMarkdown(brief);
        foreach (var command in commands)
        {
            Assert.Contains(command, markdown, StringComparison.Ordinal);
        }

        Assert.Contains(expected, markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_generation_without_build_reports_build_stage()
    {
        using var scene = new Scene();
        scene.WriteStandardPipeline(writeBuild: false);

        var result = RepairBriefBuilder.Build(scene.Input());

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        Assert.Equal("build", brief.Stage);
        var problem = Assert.Single(brief.Problems);
        Assert.Equal("build-missing", problem.Id);
        Assert.Equal("P1", problem.Severity);
        Assert.Equal("code", problem.FixKind);
        Assert.Contains(problem.Evidence, item => item.Contains("04-build/build.json", StringComparison.Ordinal));
        // R6-07：build-missing 先给不带 --reuse 的普通 build（复制工作区/改 tuning 后指纹变化，--reuse 必报 E_GENERATE_STALE）。
        Assert.StartsWith("forge build --game", brief.NextCommands[0], StringComparison.Ordinal);
        Assert.DoesNotContain("--reuse", brief.NextCommands[0], StringComparison.Ordinal);
        Assert.Contains(problem.Evidence, item => item.Contains("会先检查生成工程是否被手改", StringComparison.Ordinal));

        var json = RepairBriefBuilder.ToJson(brief);
        Assert.DoesNotContain(scene.TempRoot, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("C:\\Users", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_problems_are_sorted_p0_before_p1_in_json_and_console_order()
    {
        using var scene = new Scene();
        var projectDirectory = Path.Combine(scene.Workspace, "work", "gen-order");
        Directory.CreateDirectory(projectDirectory);
        File.WriteAllText(
            Path.Combine(projectDirectory, "Fivedays.A11y.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <\n",
            new UTF8Encoding(false));
        scene.WriteStandardPipeline(generation: new GenerationResult { ProjectDirectory = projectDirectory });

        // 删掉部署/自检产物，制造一个 P1 pipeline-incomplete：它不能排在 P0 前面。
        File.Delete(Path.Combine(scene.Workspace, "games", Slug, "05-deploy", "deploy.json"));
        File.Delete(Path.Combine(scene.Workspace, "games", Slug, "06-verify", "verify.json"));

        var result = RepairBriefBuilder.Build(scene.Input());

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        Assert.True(brief.Problems.Count >= 2, "应同时有 P0 与 P1 两类问题");
        var generatedIndex = brief.Problems.FindIndex(problem => problem.Id == "generated-project-invalid");
        var pipelineIndex = brief.Problems.FindIndex(problem => problem.Id == "pipeline-incomplete");
        Assert.True(generatedIndex >= 0, "坏 csproj 应报 generated-project-invalid");
        Assert.True(pipelineIndex >= 0, "缺 05/06 应报 pipeline-incomplete");
        Assert.Equal("P0", brief.Problems[0].Severity);
        Assert.True(generatedIndex < pipelineIndex, "console 与 repair-brief.json 里 P0 必须排在 P1 前面");

        var json = RepairBriefBuilder.ToJson(brief);
        using var document = JsonDocument.Parse(json);
        var ids = new List<string>();
        var severities = new List<string>();
        foreach (var problem in document.RootElement.GetProperty("problems").EnumerateArray())
        {
            ids.Add(problem.GetProperty("id").GetString()!);
            severities.Add(problem.GetProperty("severity").GetString()!);
        }

        Assert.Equal("generated-project-invalid", ids[0]);
        Assert.Equal("P0", severities[0]);
        Assert.Equal("pipeline-incomplete", ids[1]);
        // R6-06 的 AllowRedeploy 属 Forge.Build 文案，Verify 侧输出不得出现该内部开关名。
        Assert.DoesNotContain("AllowRedeploy", json, StringComparison.Ordinal);
        Assert.DoesNotContain("AllowRedeploy", RepairBriefBuilder.ToMarkdown(brief), StringComparison.Ordinal);
    }

    [Fact]
    public void Build_stale_generation_project_directory_falls_back_to_current_workspace()
    {
        using var scene = new Scene();
        // 模拟「工作区被复制/移动后」：generation.json 里还是旧绝对路径，新路径下没有这份工程。
        var oldProjectDirectory = Path.Combine(scene.TempRoot, "old-workspace", "games", Slug, "03-generate");
        Directory.CreateDirectory(oldProjectDirectory);
        scene.WriteStandardPipeline(generation: new GenerationResult { ProjectDirectory = oldProjectDirectory });

        // 当前工作区 03-generate 里的 csproj 损坏；只有重算工程目录才能发现它。
        var currentProjectDirectory = Path.Combine(scene.Workspace, "games", Slug, "03-generate");
        const string projectFile = "Fivedays.A11y.csproj";
        File.WriteAllText(
            Path.Combine(currentProjectDirectory, projectFile),
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <\n",
            new UTF8Encoding(false));

        var result = RepairBriefBuilder.Build(scene.Input());

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        var problem = Assert.Single(brief.Problems, item => item.Id == "generated-project-invalid");
        Assert.Equal("P0", problem.Severity);
        Assert.EndsWith(projectFile, problem.TargetFile!, StringComparison.Ordinal);
        Assert.Contains(brief.Unverified, item => item.Contains("旧路径已失效", StringComparison.Ordinal));
        Assert.Contains(brief.Unverified, item => item.Contains("已按当前工作区重算", StringComparison.Ordinal));

        var json = RepairBriefBuilder.ToJson(brief);
        Assert.DoesNotContain(scene.TempRoot, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("C:\\Users", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_markdown_explains_unresolved_forge_prefix()
    {
        using var scene = new Scene();
        scene.WriteStandardPipeline();

        // 无法定位 exe（参数为空）：前缀退回裸 forge，头部必须提示用户替换。
        var unresolved = RepairBriefBuilder.Build(new RepairBriefInput
        {
            WorkspaceRoot = scene.Workspace,
            Slug = Slug,
            GamePath = scene.GameDir,
        });
        Assert.True(unresolved.Ok, unresolved.Error?.Message);
        Assert.Equal("forge", unresolved.Value!.CommandPrefix);
        var unresolvedMarkdown = RepairBriefBuilder.ToMarkdown(unresolved.Value!);
        Assert.Contains("前缀无法自动定位", unresolvedMarkdown, StringComparison.Ordinal);
        Assert.Contains("替换成你的 exe 实际路径", unresolvedMarkdown, StringComparison.Ordinal);
        Assert.DoesNotContain("命令前缀 `& \"路径\"`", unresolvedMarkdown, StringComparison.Ordinal);

        // 传了路径但文件不存在：同样视为无法定位。
        var missing = RepairBriefBuilder.Build(new RepairBriefInput
        {
            WorkspaceRoot = scene.Workspace,
            Slug = Slug,
            GamePath = scene.GameDir,
            ForgeExecutablePath = Path.Combine(scene.TempRoot, "no-such-forge.exe"),
        });
        Assert.True(missing.Ok, missing.Error?.Message);
        Assert.Equal("forge", missing.Value!.CommandPrefix);
        Assert.Contains("前缀无法自动定位", RepairBriefBuilder.ToMarkdown(missing.Value!), StringComparison.Ordinal);

        // 能定位真实 exe：保留 `& "路径"` 说明与可复制命令。
        var exePath = Path.Combine(scene.TempRoot, "app", "forge.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exePath)!);
        File.WriteAllBytes(exePath, Array.Empty<byte>());
        var located = RepairBriefBuilder.Build(new RepairBriefInput
        {
            WorkspaceRoot = scene.Workspace,
            Slug = Slug,
            GamePath = scene.GameDir,
            ForgeExecutablePath = exePath,
        });
        Assert.True(located.Ok, located.Error?.Message);
        var locatedBrief = located.Value!;
        Assert.StartsWith("& \"", locatedBrief.CommandPrefix, StringComparison.Ordinal);
        Assert.Contains("$env:USERPROFILE", locatedBrief.CommandPrefix, StringComparison.Ordinal);
        var locatedMarkdown = RepairBriefBuilder.ToMarkdown(locatedBrief);
        Assert.Contains("命令前缀 `& \"路径\"`", locatedMarkdown, StringComparison.Ordinal);
        Assert.DoesNotContain("前缀无法自动定位", locatedMarkdown, StringComparison.Ordinal);
        Assert.DoesNotContain("C:\\Users", locatedMarkdown, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_build_log_errors_become_code_problem()
    {
        using var scene = new Scene();
        var logPath = scene.WriteWorkspaceFile(
            Path.Combine("logs", "build-20261122-100000-abcdef12.log"),
            "A11yPlugin/Hooks/TextHook.cs(42,13): error CS0103: The name 'DialogueManager' does not exist in the current context\n");
        scene.WriteStandardPipeline(build: new BuildResult
        {
            OutputDirectory = Path.Combine(scene.Workspace, "work", "build-001"),
            LogPath = logPath,
        });

        var result = RepairBriefBuilder.Build(scene.Input());

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        Assert.Equal("build", brief.Stage);
        var problem = Assert.Single(brief.Problems);
        Assert.Equal("build-log-errors", problem.Id);
        Assert.Equal("P1", problem.Severity);
        Assert.Equal("code", problem.FixKind);
        Assert.Equal("TextHook.cs", problem.TargetFile);
        Assert.Contains("(42,13)", problem.Anchor!, StringComparison.Ordinal);
        Assert.Contains(problem.Evidence, item => item.Contains("CS0103", StringComparison.Ordinal));
        Assert.Contains(problem.Evidence, item => item.Contains("build-20261122-100000-abcdef12.log", StringComparison.Ordinal));
        Assert.StartsWith("forge build --reuse", brief.NextCommands[0], StringComparison.Ordinal);

        var json = RepairBriefBuilder.ToJson(brief);
        Assert.DoesNotContain(scene.TempRoot, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("C:\\Users", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_verify_failures_become_problems()
    {
        using var scene = new Scene();
        var verify = new VerifyReport
        {
            Overall = VerifyOverall.Fail,
            Checks = new List<VerifyCheck>
            {
                new()
                {
                    Id = "s-02",
                    Name = "有效朗读输出",
                    Priority = VerifyPriority.P0,
                    Status = VerifyCheckStatus.Fail,
                    Detail = "[Speech] 机密台词甲 你好；有效朗读=0",
                },
                new()
                {
                    Id = "b-01",
                    Name = "BepInEx 文件齐全",
                    Priority = VerifyPriority.P1,
                    Status = VerifyCheckStatus.Fail,
                    Detail = "缺少 BepInEx/core/BepInEx.dll",
                },
                new()
                {
                    Id = "m-03",
                    Name = "部署账本一致",
                    Priority = VerifyPriority.P1,
                    Status = VerifyCheckStatus.Pass,
                },
            },
        };
        scene.WriteStandardPipeline(verify: verify);

        var result = RepairBriefBuilder.Build(scene.Input());

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        Assert.Equal("verify", brief.Stage);
        Assert.Equal(2, brief.Problems.Count);
        Assert.Equal("verify-s-02", brief.Problems[0].Id);
        Assert.Equal("P0", brief.Problems[0].Severity);
        Assert.Equal("tuning", brief.Problems[0].FixKind);
        Assert.Equal("verify-b-01", brief.Problems[1].Id);
        Assert.Equal("reinstall", brief.Problems[1].FixKind);
        Assert.StartsWith("forge verify", brief.NextCommands[0], StringComparison.Ordinal);

        var json = RepairBriefBuilder.ToJson(brief);
        Assert.DoesNotContain("机密台词甲", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("verify-s-02", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_hook_mismatch_produces_add_hooks_snippet_without_dialogue_leak()
    {
        using var scene = new Scene();
        var analysis = new AnalysisReport
        {
            Detection = new EngineDetection { Family = "unity_mono", Version = "2021.3.20", Bitness = 64, Confidence = 0.95 },
            Candidates = new List<TextCandidate>
            {
                Candidate(
                    "tc-001",
                    TextCandidateKind.Dialogue,
                    "assembly:Assembly-CSharp.dll!/Game.Script::ShowText",
                    "签名：[Assembly-CSharp.dll] System.Void Game.Script::ShowText(System.String text)",
                    85),
                Candidate(
                    "tc-002",
                    TextCandidateKind.Choice,
                    "assembly:Assembly-CSharp.dll!/Game.Script::ShowMulti",
                    "签名：[Assembly-CSharp.dll] System.Void Game.Script::ShowMulti(System.String[] choices)",
                    75),
                Candidate(
                    "tc-003",
                    TextCandidateKind.Dialogue,
                    "assembly:Assembly-CSharp.dll!/Game.Script::ShowMain",
                    "签名：[Assembly-CSharp.dll] System.Void Game.Script::ShowMain(System.String text)",
                    70),
                Candidate(
                    "tc-004",
                    TextCandidateKind.Dialogue,
                    "assembly:Assembly-CSharp.dll!/Game.Extra::ReadLine",
                    "签名：[Assembly-CSharp.dll] System.String Game.Extra::ReadLine(System.String line)",
                    60),
            },
        };
        var plan = StandardPlan();
        plan.PatchPoints = new List<PatchPoint>
        {
            Hook("hook-001", "Assembly-CSharp.dll!/Game.Script:ShowText", "tc-001", primary: true),
            Hook("hook-002", "Assembly-CSharp.dll!/Game.Script:ShowMulti", "tc-002"),
            Hook("hook-003", "Assembly-CSharp.dll!/Game.Script:ShowMain", "tc-003"),
        };
        scene.WriteStandardPipeline(plan: plan, analysis: analysis);

        var speechLog = scene.WriteWorkspaceFile(
            Path.Combine("logs", "a11y_speech.log"),
            string.Join(
                "\n",
                new[]
                {
                    "[Message:   BepInEx] Loading [A11yPlugin 0.1.0.0]",
                    "[Hook] 已挂载 Hook_hook_001 → Game.Script::ShowText",
                    "[Hook] 已挂载 Hook_hook_002 → Game.Script::ShowMulti",
                    "[Speech] 【机密台词甲】你好，欢迎来到秘密基地。",
                    "[Speech] 【机密台词乙】这张 CG 是 cg001.png",
                    "[Speech:watch] 兜底读到 【机密台词甲】你好，欢迎来到秘密基地。",
                    string.Empty,
                }));

        var result = RepairBriefBuilder.Build(scene.Input(speechLog: speechLog));

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        Assert.Equal("verify", brief.Stage);

        var problem = Assert.Single(brief.Problems, item => item.Id == "hooks-partially-mounted");
        Assert.Equal("P0", problem.Severity);
        Assert.Contains("计划 3 个钩子", problem.Title, StringComparison.Ordinal);
        Assert.Contains("缺少", problem.Title, StringComparison.Ordinal);
        Assert.Contains("Game.Script::ShowMain", problem.Title, StringComparison.Ordinal);
        Assert.Contains("Game.Script::ShowMain", string.Join("\n", problem.Evidence), StringComparison.Ordinal);
        Assert.NotNull(problem.TuningSnippet);

        using var snippet = JsonDocument.Parse(problem.TuningSnippet!);
        var addHooks = snippet.RootElement.GetProperty("addHooks");
        Assert.Equal(JsonValueKind.Array, addHooks.ValueKind);
        Assert.Equal(1, addHooks.GetArrayLength());
        var entry = addHooks[0];
        // 片段只针对「计划里有、日志没挂上」的 target，不能拿 analysis 里未使用的候选凑数。
        Assert.Equal("Game.Script:ShowMain", entry.GetProperty("target").GetString());
        var dropPoints = snippet.RootElement.GetProperty("dropPoints");
        Assert.Equal(
            new[] { "hook-003" },
            dropPoints.EnumerateArray().Select(item => item.GetString()).ToArray());
        var signature = entry.GetProperty("signature").GetString()!;
        Assert.DoesNotContain("dll!/", problem.TuningSnippet!, StringComparison.Ordinal);
        Assert.DoesNotContain("[Assembly-CSharp.dll]", signature, StringComparison.Ordinal);
        Assert.DoesNotContain("[", signature, StringComparison.Ordinal);
        Assert.Equal("System.Void Game.Script::ShowMain(System.String text)", signature);
        Assert.DoesNotContain("Assembly-CSharp.dll!", problem.TuningSnippet!, StringComparison.Ordinal);
        Assert.DoesNotContain("ReadLine", problem.TuningSnippet!, StringComparison.Ordinal);
        Assert.Contains(problem.RerunCommands, command => command.Contains("forge plan", StringComparison.Ordinal));
        Assert.Contains(problem.RerunCommands, command => command.Contains("forge build", StringComparison.Ordinal));
        Assert.Contains(problem.RerunCommands, command => command.Contains("forge install", StringComparison.Ordinal));
        Assert.Contains(problem.RerunCommands, command => command.Contains("forge verify", StringComparison.Ordinal));
        Assert.Contains(problem.AcceptanceCommands, command => command.Contains("forge install", StringComparison.Ordinal));
        Assert.Contains(problem.AcceptanceCommands, command => command.Contains("forge verify", StringComparison.Ordinal));
        Assert.Contains(problem.Evidence, item => item.Contains("预期输出", StringComparison.Ordinal));

        var json = RepairBriefBuilder.ToJson(brief);
        var markdown = RepairBriefBuilder.ToMarkdown(brief);
        var forbidden = new[]
        {
            "机密台词甲",
            "机密台词乙",
            "秘密基地",
            "cg001.png",
            scene.TempRoot,
            "\\Users\\",
            "C:\\Users",
        };
        foreach (var text in forbidden)
        {
            Assert.DoesNotContain(text, json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(text, markdown, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("generatedAtUtc", json, StringComparison.Ordinal);
        Assert.Contains("tuningSnippet", json, StringComparison.Ordinal);
        Assert.Contains("addHooks", json, StringComparison.Ordinal);
        Assert.Contains("REPAIR.md", markdown, StringComparison.Ordinal);
        Assert.Contains("addHooks", markdown, StringComparison.Ordinal);
        Assert.Contains("dropPoints + addHooks", markdown, StringComparison.Ordinal);
        Assert.Contains("合并进现有", markdown, StringComparison.Ordinal);
        Assert.Contains("不要整体覆盖", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_log_without_mounted_hooks_reports_hooks_not_mounted()
    {
        using var scene = new Scene();
        var analysis = new AnalysisReport
        {
            Candidates = new List<TextCandidate>
            {
                Candidate(
                    "tc-020",
                    TextCandidateKind.Dialogue,
                    "assembly:Assembly-CSharp.dll!/Game.Script::ShowText",
                    "签名：[Assembly-CSharp.dll] System.Void Game.Script::ShowText(System.String text)",
                    90),
                Candidate(
                    "tc-021",
                    TextCandidateKind.Dialogue,
                    "assembly:Assembly-CSharp.dll!/Game.Script::ReadLine",
                    "签名：[Assembly-CSharp.dll] System.Void Game.Script::ReadLine(System.String text)",
                    60),
            },
        };
        var plan = StandardPlan();
        plan.PatchPoints = new List<PatchPoint>
        {
            Hook("hook-001", "Assembly-CSharp.dll!/Game.Script:ShowText", "tc-020"),
        };
        scene.WriteStandardPipeline(plan: plan, analysis: analysis);
        var speechLog = scene.WriteWorkspaceFile(
            Path.Combine("logs", "a11y_speech.log"),
            "[Message:   BepInEx] Loading [A11yPlugin 0.1.0.0]\n[Speech] 【机密台词甲】你好\n");

        var result = RepairBriefBuilder.Build(scene.Input(speechLog: speechLog));

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        var problem = Assert.Single(brief.Problems, item => item.Id == "hooks-not-mounted");
        Assert.Equal("P0", problem.Severity);
        // 一个都没挂上更像插件没加载/版本不一致：给 reinstall，不许拿无关候选凑 addHooks 片段。
        Assert.Equal("reinstall", problem.FixKind);
        Assert.Contains(problem.Evidence, item => item.Contains("计划钩子：1", StringComparison.Ordinal));
        Assert.Contains(problem.Evidence, item => item.Contains("一个都没挂上", StringComparison.Ordinal));
        Assert.Contains(problem.Evidence, item => item.Contains("预期输出", StringComparison.Ordinal));
        Assert.Null(problem.TuningSnippet);
        Assert.Contains(problem.RerunCommands, command => command.Contains("forge install", StringComparison.Ordinal));
        Assert.Contains(problem.RerunCommands, command => command.Contains("forge verify", StringComparison.Ordinal));
        Assert.DoesNotContain(problem.RerunCommands, command => command.Contains("forge plan", StringComparison.Ordinal));

        var json = RepairBriefBuilder.ToJson(brief);
        Assert.DoesNotContain("机密台词甲", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("你好", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_add_hooks_snippet_is_accepted_by_tuning_applier()
    {
        using var scene = new Scene();
        var analysis = new AnalysisReport
        {
            Candidates = new List<TextCandidate>
            {
                Candidate(
                    "tc-040",
                    TextCandidateKind.Dialogue,
                    "assembly:Assembly-CSharp.dll!/Game.Script::ShowText",
                    "签名：[Assembly-CSharp.dll] System.Void Game.Script::ShowText(System.String text)",
                    90),
                Candidate(
                    "tc-041",
                    TextCandidateKind.Dialogue,
                    "assembly:Assembly-CSharp.dll!/Game.Script::ShowMain",
                    "签名：[Assembly-CSharp.dll] System.Void Game.Script::ShowMain(System.String text)",
                    80),
            },
        };
        var plan = StandardPlan();
        plan.PatchPoints = new List<PatchPoint>
        {
            Hook("hook-001", "Assembly-CSharp.dll!/Game.Script:ShowText", "tc-040", primary: true),
            Hook("hook-002", "Assembly-CSharp.dll!/Game.Script:ShowMain", "tc-041"),
        };
        scene.WriteStandardPipeline(plan: plan, analysis: analysis);
        var speechLog = scene.WriteWorkspaceFile(
            Path.Combine("logs", "a11y_speech.log"),
            "[Hook] 已挂载 Hook_hook_001 → Game.Script::ShowText\n[Speech] 【机密台词甲】你好，欢迎来到秘密基地。\n");

        var result = RepairBriefBuilder.Build(scene.Input(speechLog: speechLog));

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        var problem = Assert.Single(brief.Problems, item => item.Id == "hooks-partially-mounted");
        Assert.NotNull(problem.TuningSnippet);
        using var snippet = JsonDocument.Parse(problem.TuningSnippet!);
        Assert.Equal(
            new[] { "hook-002" },
            snippet.RootElement.GetProperty("dropPoints").EnumerateArray().Select(item => item.GetString()).ToArray());
        Assert.Equal(
            "Game.Script:ShowMain",
            snippet.RootElement.GetProperty("addHooks")[0].GetProperty("target").GetString());

        // 片段必须能直接写进 tuning.json 并被 TuningApplier 接受（等价于 forge plan 不报 E_PROFILE_INVALID）。
        var tuning = ForgeJson.Deserialize<TuningDocument>(problem.TuningSnippet!);
        Assert.NotNull(tuning);
        var applied = TuningApplier.Apply(plan, tuning!, Slug);
        Assert.True(applied.Ok, applied.Error?.Message);
        var application = applied.Value!;
        var added = Assert.Single(
            application.AppliedPlan!.PatchPoints,
            item => item.Id.StartsWith("tuning_", StringComparison.Ordinal));
        Assert.Equal("Game.Script:ShowMain", added.Target);
        Assert.DoesNotContain("[", added.Description, StringComparison.Ordinal);
        Assert.Contains("System.Void Game.Script::ShowMain(System.String text)", added.Description, StringComparison.Ordinal);

        var markdown = RepairBriefBuilder.ToMarkdown(brief);
        Assert.Contains("dropPoints + addHooks", markdown, StringComparison.Ordinal);
        Assert.Contains("合并进现有", markdown, StringComparison.Ordinal);
        Assert.Contains("不要整体覆盖", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("机密台词甲", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_log_with_mounted_hook_but_no_speech_reports_p0()
    {
        using var scene = new Scene();
        var analysis = new AnalysisReport
        {
            Candidates = new List<TextCandidate>
            {
                Candidate(
                    "tc-031",
                    TextCandidateKind.Dialogue,
                    "assembly:Assembly-CSharp.dll!/Game.Script::ShowText2",
                    "签名：[Assembly-CSharp.dll] System.Void Game.Script::ShowText2(System.String text)",
                    80),
            },
        };
        var plan = StandardPlan();
        plan.PatchPoints = new List<PatchPoint>
        {
            Hook("hook-001", "Assembly-CSharp.dll!/Game.Script:ShowText", "tc-030"),
        };
        scene.WriteStandardPipeline(plan: plan, analysis: analysis);
        var speechLog = scene.WriteWorkspaceFile(
            Path.Combine("logs", "a11y_speech.log"),
            "[Hook] 已挂载 Hook_hook_001 → Game.Script::ShowText\n[Speech:watch] 兜底读到一段文本\n");

        var result = RepairBriefBuilder.Build(scene.Input(speechLog: speechLog));

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        var problem = Assert.Single(brief.Problems, item => item.Id == "hooks-mounted-no-speech");
        Assert.Equal("P0", problem.Severity);
        // 没有可替换的 mainHook 候选时不许拿 addHooks 凑数，只给排查路径。
        Assert.Equal("code", problem.FixKind);
        Assert.Null(problem.TuningSnippet);
        Assert.Contains(problem.Evidence, item => item.Contains("有效朗读：0", StringComparison.Ordinal));
        Assert.Contains(problem.Evidence, item => item.Contains("没有可直接替换的 mainHook", StringComparison.Ordinal));
        // 先确认 TTS 后端再换钩子：doctor 必须是第一条重跑命令。
        Assert.StartsWith("forge doctor --json", problem.RerunCommands[0], StringComparison.Ordinal);
        Assert.Contains(problem.RerunCommands, command => command.Contains("--workspace", StringComparison.Ordinal));
        Assert.Contains(problem.RerunCommands, command => command.Contains("forge build --reuse", StringComparison.Ordinal));
        Assert.Contains(problem.RerunCommands, command => command.Contains("forge install", StringComparison.Ordinal));
        Assert.Contains(problem.RerunCommands, command => command.Contains("forge verify", StringComparison.Ordinal));
        Assert.Contains(problem.AcceptanceCommands, command => command.Contains("forge install", StringComparison.Ordinal));
        Assert.Contains(problem.Causes, item => item.Contains("先跑 `forge doctor --json`", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_edited_generation_files_report_generated_edits()
    {
        using var scene = new Scene();
        var projectDir = Path.Combine(scene.Workspace, "work", "gen-01");
        var hookDirectory = Path.Combine(projectDir, "Hooks");
        Directory.CreateDirectory(hookDirectory);
        var hookPath = Path.Combine(hookDirectory, "TextHook.cs");
        const string original = "// generated\npublic static class TextHook { }\n";
        File.WriteAllText(hookPath, original, new UTF8Encoding(false));
        var manifest = new
        {
            planFingerprint = "0123456789abcdef",
            files = new[]
            {
                new { path = "Hooks/TextHook.cs", sha256 = Hashes.Sha256(original) },
            },
        };
        File.WriteAllText(
            Path.Combine(projectDir, GenerationGuard.ManifestFileName),
            ForgeJson.Serialize(manifest),
            new UTF8Encoding(false));
        File.WriteAllText(hookPath, original + "// 手工修改\n", new UTF8Encoding(false));
        scene.WriteStandardPipeline(generation: new GenerationResult { ProjectDirectory = projectDir });

        var result = RepairBriefBuilder.Build(scene.Input());

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        var problem = Assert.Single(brief.Problems, item => item.Id == "generated-edits");
        Assert.Equal("P1", problem.Severity);
        Assert.Equal("code", problem.FixKind);
        Assert.Equal("generate", brief.Stage);
        Assert.Contains(problem.Evidence, item => item.Contains("TextHook.cs", StringComparison.Ordinal));
        Assert.Contains(problem.RerunCommands, item => item.Contains("forge build --reuse", StringComparison.Ordinal));
        Assert.DoesNotContain(problem.RerunCommands, item => item.Contains("--force", StringComparison.Ordinal));

        var json = RepairBriefBuilder.ToJson(brief);
        Assert.DoesNotContain(scene.TempRoot, json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_clean_workspace_reports_no_problems()
    {
        using var scene = new Scene();
        scene.WriteStandardPipeline();

        var result = RepairBriefBuilder.Build(scene.Input());

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        Assert.Empty(brief.Problems);
        Assert.Equal("未发现可自动定位的问题", brief.Summary);
        Assert.Equal("verify", brief.Stage);
        Assert.Single(brief.NextCommands);
        Assert.StartsWith("forge verify", brief.NextCommands[0], StringComparison.Ordinal);
        Assert.Contains(brief.Unverified, item => item.Contains("没有提供语音日志", StringComparison.Ordinal));
        Assert.Contains(brief.Unverified, item => item.Contains("人耳听感", StringComparison.Ordinal));

        var json = RepairBriefBuilder.ToJson(brief);
        Assert.DoesNotContain(scene.TempRoot, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("C:\\Users", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_plan_quality_risk_reports_no_dialogue_entry()
    {
        using var scene = new Scene();
        var analysis = new AnalysisReport
        {
            Candidates = new List<TextCandidate>
            {
                Candidate(
                    "tc-010",
                    TextCandidateKind.Dialogue,
                    "assembly:Assembly-CSharp.dll!/Game.Script::ReadLine",
                    "签名：[Assembly-CSharp.dll] System.Void Game.Script::ReadLine(System.String text)",
                    80),
            },
        };
        var plan = StandardPlan();
        plan.Risks.Add(new RiskItem
        {
            Id = PlanQualityInspector.NoDialogueEntryRiskId,
            Severity = RiskSeverity.High,
            Description = "没有已识别的正文入口",
        });
        scene.WriteStandardPipeline(plan: plan, analysis: analysis);

        var result = RepairBriefBuilder.Build(scene.Input());

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        Assert.Equal("generate", brief.Stage);
        var problem = Assert.Single(brief.Problems);
        Assert.Equal("no-dialogue-entry", problem.Id);
        Assert.Equal("P0", problem.Severity);
        Assert.Equal("tuning", problem.FixKind);
        Assert.NotNull(problem.TuningSnippet);
        using var snippet = JsonDocument.Parse(problem.TuningSnippet!);
        var addHooks = snippet.RootElement.GetProperty("addHooks");
        Assert.Equal(1, addHooks.GetArrayLength());
        Assert.Equal(
            "Game.Script:ReadLine",
            addHooks[0].GetProperty("target").GetString());
    }

    [Fact]
    public void Build_requires_workspace_and_derives_slug_from_game_directory()
    {
        var invalid = RepairBriefBuilder.Build(new RepairBriefInput { GamePath = "D:\\Games\\Sample" });
        Assert.False(invalid.Ok);
        Assert.Equal(ForgeErrorCodes.ArgumentInvalid, invalid.Error!.Code);

        using var scene = new Scene("Sample Game");
        scene.WriteStandardPipeline(slug: "sample-game");

        var result = RepairBriefBuilder.Build(new RepairBriefInput
        {
            WorkspaceRoot = scene.Workspace,
            GamePath = scene.GameDir,
        });

        Assert.True(result.Ok, result.Error?.Message);
        Assert.Equal("sample-game", result.Value!.GameSlug);
        Assert.Empty(result.Value!.Problems);
        Assert.NotEmpty(result.Value!.NextCommands);
    }

    [Fact]
    public void Build_broken_csproj_reports_p0_and_minimal_change_section()
    {
        using var scene = new Scene();
        var projectDirectory = Path.Combine(scene.Workspace, "work", "gen-broken");
        Directory.CreateDirectory(projectDirectory);
        const string projectFile = "Fivedays.A11y.csproj";
        File.WriteAllText(
            Path.Combine(projectDirectory, projectFile),
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n  <\n",
            new UTF8Encoding(false));
        scene.WriteStandardPipeline(generation: new GenerationResult { ProjectDirectory = projectDirectory });

        var result = RepairBriefBuilder.Build(scene.Input());

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        Assert.Equal("generate", brief.Stage);
        var problem = Assert.Single(brief.Problems, item => item.Id == "generated-project-invalid");
        Assert.Equal("P0", problem.Severity);
        Assert.Equal("code", problem.FixKind);
        Assert.EndsWith(projectFile, problem.TargetFile!, StringComparison.Ordinal);
        Assert.Contains(problem.Evidence, item => item.Contains("文件：", StringComparison.Ordinal) && item.Contains(projectFile, StringComparison.Ordinal));
        Assert.Contains(problem.Evidence, item => item.Contains("XML 解析错误", StringComparison.Ordinal));
        Assert.Contains(problem.Evidence, item => item.Contains("backup/generate-edits", StringComparison.Ordinal));
        Assert.DoesNotContain(
            "_edits_backup",
            string.Join("\n", problem.Evidence),
            StringComparison.Ordinal);
        Assert.Contains("行", problem.Anchor!, StringComparison.Ordinal);
        Assert.Contains(problem.RerunCommands, command => command.Contains("--force", StringComparison.Ordinal));
        Assert.DoesNotContain(problem.RerunCommands, command => command.Contains("--reuse", StringComparison.Ordinal));
        Assert.DoesNotContain(problem.RerunCommands, command => command.Contains("forge generate", StringComparison.Ordinal));
        Assert.Contains(problem.AcceptanceCommands, command => command.Contains("install", StringComparison.Ordinal));
        Assert.Contains(problem.AcceptanceCommands, command => command.Contains("verify", StringComparison.Ordinal));

        var markdown = RepairBriefBuilder.ToMarkdown(brief);
        Assert.Contains("## 最小修改面", markdown, StringComparison.Ordinal);
        Assert.Contains(projectFile, markdown, StringComparison.Ordinal);
        Assert.Contains("改回合法 XML", markdown, StringComparison.Ordinal);
        Assert.Contains("backup/generate-edits", markdown, StringComparison.Ordinal);

        var json = RepairBriefBuilder.ToJson(brief);
        Assert.DoesNotContain("_edits_backup", json, StringComparison.Ordinal);
        Assert.DoesNotContain(scene.TempRoot, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("C:\\Users", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_valid_csproj_does_not_report_generated_project_invalid()
    {
        using var scene = new Scene();
        var projectDirectory = Path.Combine(scene.Workspace, "work", "gen-ok");
        Directory.CreateDirectory(projectDirectory);
        File.WriteAllText(
            Path.Combine(projectDirectory, "Fivedays.A11y.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>netstandard2.1</TargetFramework>\n  </PropertyGroup>\n</Project>\n",
            new UTF8Encoding(false));
        scene.WriteStandardPipeline(generation: new GenerationResult { ProjectDirectory = projectDirectory });

        var result = RepairBriefBuilder.Build(scene.Input());

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        Assert.DoesNotContain(brief.Problems, item => item.Id == "generated-project-invalid");
        Assert.Empty(brief.Problems);

        var markdown = RepairBriefBuilder.ToMarkdown(brief);
        Assert.Contains("## 最小修改面", markdown, StringComparison.Ordinal);
        Assert.Contains("- 无：", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_build_failed_reports_p0_from_latest_log()
    {
        using var scene = new Scene();
        var projectDirectory = Path.Combine(scene.Workspace, "work", "gen-fail");
        Directory.CreateDirectory(projectDirectory);
        File.WriteAllText(
            Path.Combine(projectDirectory, "Fivedays.A11y.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>\n",
            new UTF8Encoding(false));
        scene.WriteStandardPipeline(generation: new GenerationResult { ProjectDirectory = projectDirectory });

        // build.json 只在成功时写入：把它的时间调旧、失败日志更新，模拟「构建失败但 build.json 还是旧成功结果」。
        var stageRoot = Path.Combine(scene.Workspace, "games", Slug);
        File.SetLastWriteTimeUtc(Path.Combine(stageRoot, "04-build", "build.json"), DateTime.UtcNow.AddMinutes(-10));
        File.SetLastWriteTimeUtc(Path.Combine(stageRoot, "03-generate", "generation.json"), DateTime.UtcNow.AddMinutes(-10));
        scene.WriteWorkspaceFile(
            Path.Combine("logs", "build-20261122-101010-deadbeef.log"),
            "Build started\nHook_hook_001.cs(29,1): error CS8803: Top-level statements must precede namespace and type declarations.\nBuild FAILED.\n");

        var result = RepairBriefBuilder.Build(scene.Input());

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        Assert.Equal("build", brief.Stage);
        var problem = Assert.Single(brief.Problems, item => item.Id == "build-failed");
        Assert.Equal("P0", problem.Severity);
        Assert.Equal("code", problem.FixKind);
        Assert.Equal("Hook_hook_001.cs", problem.TargetFile);
        Assert.Contains("(29,1)", problem.Anchor!, StringComparison.Ordinal);
        Assert.Contains(problem.Evidence, item => item.Contains("CS8803", StringComparison.Ordinal));
        Assert.Contains(problem.Evidence, item => item.Contains("错误行", StringComparison.Ordinal));
        Assert.Contains(problem.Evidence, item => item.Contains("build-20261122-101010-deadbeef.log", StringComparison.Ordinal));
        Assert.Contains(problem.RerunCommands, command => command.Contains("forge build --reuse", StringComparison.Ordinal));
        Assert.Contains(problem.RerunCommands, command => command.Contains("--force", StringComparison.Ordinal));
        Assert.Contains(problem.AcceptanceCommands, command => command.Contains("forge verify", StringComparison.Ordinal));

        // P0 存在时下一步只由 P0 推导：不能给 install/verify 这类后面阶段的命令，也不能再报同一现场的矛盾问题。
        Assert.DoesNotContain(brief.NextCommands, command => command.Contains("forge install", StringComparison.Ordinal));
        Assert.DoesNotContain(brief.NextCommands, command => command.Contains("forge verify", StringComparison.Ordinal));
        Assert.DoesNotContain(brief.Problems, item => item.Id == "build-log-errors");
        Assert.DoesNotContain(brief.Problems, item => item.Id == "build-missing");
    }

    [Fact]
    public void Build_edits_after_build_report_build_blocked_p0()
    {
        using var scene = new Scene();
        var projectDirectory = Path.Combine(scene.Workspace, "work", "gen-edited");
        Directory.CreateDirectory(projectDirectory);
        const string original = "// generated\npublic static class TextHook { }\n";
        var hookPath = Path.Combine(projectDirectory, "Hooks", "TextHook.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(hookPath)!);
        File.WriteAllText(hookPath, original, new UTF8Encoding(false));
        var manifest = new
        {
            planFingerprint = "0123456789abcdef",
            files = new[]
            {
                new { path = "Hooks/TextHook.cs", sha256 = Hashes.Sha256(original) },
            },
        };
        File.WriteAllText(
            Path.Combine(projectDirectory, GenerationGuard.ManifestFileName),
            ForgeJson.Serialize(manifest),
            new UTF8Encoding(false));
        scene.WriteStandardPipeline(generation: new GenerationResult { ProjectDirectory = projectDirectory });

        // 手改晚于最近一次 build：build 默认会被 E_GENERATE_EDITS 拦下，必须先给 P0 指路。
        File.WriteAllText(hookPath, original + "// 手工修改\n", new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(hookPath, DateTime.UtcNow);
        File.SetLastWriteTimeUtc(
            Path.Combine(scene.Workspace, "games", Slug, "04-build", "build.json"),
            DateTime.UtcNow.AddMinutes(-5));

        var result = RepairBriefBuilder.Build(scene.Input());

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        Assert.Equal("build", brief.Stage);
        var problem = Assert.Single(brief.Problems, item => item.Id == "build-blocked");
        Assert.Equal("P0", problem.Severity);
        Assert.Equal("code", problem.FixKind);
        Assert.Contains(problem.Evidence, item => item.Contains("E_GENERATE_EDITS", StringComparison.Ordinal));
        Assert.Contains(problem.Evidence, item => item.Contains("TextHook.cs", StringComparison.Ordinal));
        Assert.Contains(problem.Evidence, item => item.Contains("备份", StringComparison.Ordinal));
        Assert.Contains(problem.RerunCommands, command => command.Contains("--force", StringComparison.Ordinal));
        Assert.Contains(problem.RerunCommands, command => command.Contains("forge build --reuse", StringComparison.Ordinal));

        var json = RepairBriefBuilder.ToJson(brief);
        Assert.DoesNotContain(scene.TempRoot, json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_p0_stage_wins_over_missing_stages()
    {
        using var scene = new Scene();
        var projectDirectory = Path.Combine(scene.Workspace, "work", "gen-broken-stage");
        Directory.CreateDirectory(projectDirectory);
        var projectFile = "Fivedays.A11y.csproj";
        File.WriteAllText(
            Path.Combine(projectDirectory, projectFile),
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <\n",
            new UTF8Encoding(false));
        // 只跑到 generate：缺 04-build/05-deploy/06-verify，最容易把阶段误判成 deploy 并让下一步从 install 开始。
        scene.Write(PipelineStage.Detect, new EngineDetection { Family = "unity_mono", Version = "2021.3.20", Bitness = 64, Confidence = 0.95 });
        scene.Write(PipelineStage.Analyze, new AnalysisReport());
        scene.Write(PipelineStage.Plan, StandardPlan());
        scene.Write(PipelineStage.Generate, new GenerationResult { ProjectDirectory = projectDirectory });

        var result = RepairBriefBuilder.Build(scene.Input());

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        Assert.Equal("generate", brief.Stage);
        Assert.Contains(brief.Problems, item => item.Id == "generated-project-invalid" && item.Severity == "P0");
        Assert.StartsWith("forge build", brief.NextCommands[0], StringComparison.Ordinal);
        Assert.DoesNotContain(brief.NextCommands, command => command.Contains("forge install", StringComparison.Ordinal));
        Assert.DoesNotContain(brief.NextCommands, command => command.Contains("forge verify", StringComparison.Ordinal));
        Assert.DoesNotContain(brief.NextCommands, command => command.Contains("forge analyze", StringComparison.Ordinal));

        var markdown = RepairBriefBuilder.ToMarkdown(brief);
        Assert.Contains("## 最小修改面", markdown, StringComparison.Ordinal);
        Assert.Contains(projectFile, markdown, StringComparison.Ordinal);

        var json = RepairBriefBuilder.ToJson(brief);
        Assert.DoesNotContain(scene.TempRoot, json, StringComparison.OrdinalIgnoreCase);
    }

    private static PatchPlan StandardPlan() => new()
    {
        GameSlug = Slug,
        Route = PlanRoute.Automatic,
        Target = new PlanTarget { Engine = "unity_mono" },
        Confidence = 0.9,
    };

    private static TextCandidate Candidate(
        string id,
        TextCandidateKind kind,
        string source,
        string signatureEvidence,
        double score) => new()
    {
        Id = id,
        Kind = kind,
        Source = source,
        Score = score,
        Evidence = new List<string> { signatureEvidence, "类型文本字段：text。" },
    };

    private static PatchPoint Hook(string id, string target, string candidateId, bool primary = false) => new()
    {
        Id = id,
        Kind = PatchPointKind.Hook,
        Target = target,
        CandidateId = candidateId,
        Confidence = 0.9,
        Description = "读取正文文本。完整签名（Cecil）：[Assembly-CSharp.dll] System.Void Game.Script::ShowText(System.String text)。",
        IsPrimary = primary,
    };

    private static VerifyReport PassedVerify() => new()
    {
        Overall = VerifyOverall.Pass,
        Checks = new List<VerifyCheck>
        {
            new()
            {
                Id = "s-02",
                Name = "有效朗读输出",
                Priority = VerifyPriority.P1,
                Status = VerifyCheckStatus.Pass,
            },
        },
    };

    [Fact]
    public void Build_with_forge_executable_prefixes_all_commands_and_explains_shells()
    {
        using var scene = new Scene();
        var forgePath = Path.Combine(scene.TempRoot, "forge.exe");
        File.WriteAllText(forgePath, "stub");
        var input = scene.Input();
        input.ForgeExecutablePath = forgePath;
        input.GamePath = scene.GameDir;

        var result = RepairBriefBuilder.Build(input);

        Assert.True(result.Ok, result.Error?.Message);
        var brief = result.Value!;
        Assert.NotEmpty(brief.NextCommands);
        Assert.StartsWith("& \"", brief.NextCommands[0], StringComparison.Ordinal);
        Assert.Contains("forge.exe", brief.NextCommands[0], StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(brief.Problems);
        foreach (var problem in brief.Problems)
        {
            Assert.All(problem.RerunCommands, command => Assert.StartsWith("& \"", command, StringComparison.Ordinal));
            Assert.All(problem.AcceptanceCommands, command => Assert.StartsWith("& \"", command, StringComparison.Ordinal));
        }

        var markdown = RepairBriefBuilder.ToMarkdown(brief);
        Assert.Contains("PowerShell", markdown, StringComparison.Ordinal);
        Assert.Contains("cmd", markdown, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("%USERPROFILE%", markdown, StringComparison.Ordinal);
        Assert.Contains("%LOCALAPPDATA%", markdown, StringComparison.Ordinal);
        Assert.Contains("%TEMP%", markdown, StringComparison.Ordinal);
    }

    /// <summary>临时工作区 + 游戏目录，按 CLI 的落盘约定写阶段产物（games/&lt;slug&gt;/0X-stage/xxx.json）。</summary>
    /// <summary>命令里的工作区绝对路径：用户目录部分按实现约定换成 PowerShell 可展开的 $env:USERPROFILE（不泄露用户名）。</summary>
    private static string ExpectedWorkspaceArgument(Scene scene)
    {
        var full = Path.GetFullPath(scene.Workspace);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 0 && full.StartsWith(home, StringComparison.OrdinalIgnoreCase))
        {
            return "$env:USERPROFILE" + full[home.Length..];
        }

        return full;
    }

    private sealed class Scene : IDisposable
    {
        private readonly TempFolder _temp;

        public Scene(string gameDirectoryName = "game")
        {
            _temp = new TempFolder();
            Workspace = _temp.Sub("ws");
            GameDir = Path.Combine(_temp.Root, gameDirectoryName);
            Directory.CreateDirectory(GameDir);
        }

        public string Workspace { get; }

        public string GameDir { get; }

        public string TempRoot => _temp.Root;

        public RepairBriefInput Input(string? speechLog = null) => new()
        {
            WorkspaceRoot = Workspace,
            Slug = Slug,
            GamePath = GameDir,
            SpeechLogPath = speechLog,
        };

        public void WriteStandardPipeline(
            string slug = Slug,
            AnalysisReport? analysis = null,
            PatchPlan? plan = null,
            VerifyReport? verify = null,
            BuildResult? build = null,
            GenerationResult? generation = null,
            bool writeBuild = true)
        {
            Write(PipelineStage.Detect, new EngineDetection
            {
                Family = "unity_mono",
                Version = "2021.3.20",
                Bitness = 64,
                Confidence = 0.95,
            }, slug);
            Write(PipelineStage.Analyze, analysis ?? new AnalysisReport(), slug);
            Write(PipelineStage.Plan, plan ?? StandardPlan(), slug);
            Write(PipelineStage.Generate, generation ?? new GenerationResult(), slug);
            if (writeBuild)
            {
                Write(PipelineStage.Build, build ?? new BuildResult(), slug);
            }

            Write(PipelineStage.Deploy, new DeployManifest(), slug);
            Write(PipelineStage.Verify, verify ?? PassedVerify(), slug);
        }

        public void Write(PipelineStage stage, object value, string? slug = null)
        {
            var directory = Path.Combine(Workspace, "games", slug ?? Slug, stage.DirectoryName());
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, FileNameOf(stage));
            File.WriteAllText(path, ForgeJson.Serialize(value), new UTF8Encoding(false));
        }

        public string WriteWorkspaceFile(string relativePath, string content)
        {
            var path = Path.Combine(Workspace, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content, new UTF8Encoding(false));
            return path;
        }

        public void Dispose() => _temp.Dispose();

        private static string FileNameOf(PipelineStage stage) => stage switch
        {
            PipelineStage.Detect => "detect.json",
            PipelineStage.Analyze => "analysis.json",
            PipelineStage.Plan => "plan.json",
            PipelineStage.Generate => "generation.json",
            PipelineStage.Build => "build.json",
            PipelineStage.Deploy => "deploy.json",
            PipelineStage.Verify => "verify.json",
            _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, "未知流水线阶段"),
        };
    }
}

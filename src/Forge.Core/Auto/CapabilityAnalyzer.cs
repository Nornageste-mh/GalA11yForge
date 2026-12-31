using GalA11yForge.Core.Models;

namespace GalA11yForge.Core.Auto;

public enum CapabilityLevel
{
    Unknown = 0,
    None = 1,
    Partial = 2,
    Strong = 3,
}

public enum RuntimeKind
{
    Unknown = 0,
    Mono = 1,
    Il2Cpp = 2,
    RenpyPython = 3,
    JavaScriptNwjs = 4,
    Native = 5,
}

public enum InjectionKind
{
    None = 0,
    BepInEx5 = 1,
    BepInEx6 = 2,
    RenpyOverlay = 3,
    JsPlugin = 4,
    HtmlInjection = 5,
    NativeProxy = 6,
    StandalonePlugin = 7,
}

/// <summary>
/// 引擎支持证据等级。只允许按仓库内可追溯证据填写：
/// 真实游戏验证 / 仅合成夹具 / 未验证。用于策略选择时按可靠性排序，
/// 并决定是否强制生成人工验收待办。
/// </summary>
public enum EngineEvidenceLevel
{
    Unknown = 0,
    SyntheticOnly = 1,
    RealGamePartial = 2,
    RealGameVerified = 3,
}

/// <summary>内置适配器的事实描述（由内置适配器注册表投影，避免 Core 依赖适配器程序集）。</summary>
public sealed class AdapterFact
{
    public string EngineId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Version { get; set; } = string.Empty;

    public bool HasAnalyzer { get; set; }

    public bool HasPlanner { get; set; }

    public bool HasGenerator { get; set; }

    public bool HasBuilder { get; set; }

    public bool HasDeployer { get; set; }

    public bool HasVerifier { get; set; }

    public bool RequiresIl2CppInterop { get; set; }

    /// <summary>生成器需要随包/上层的 Framework（语音平台代码）。</summary>
    public bool RequiresFramework { get; set; }

    /// <summary>纯 JS 插件，没有 dotnet 构建步骤。</summary>
    public bool SkipsBuild { get; set; }

    public EngineEvidenceLevel Evidence { get; set; } = EngineEvidenceLevel.Unknown;

    public List<string> KnownLimitations { get; set; } = new();
}

/// <summary>语音后端探测事实（只说明“组件是否存在”，不能证明真的出声）。</summary>
public sealed class VoiceFacts
{
    public bool? BackendAvailable { get; set; }

    public List<string> Backends { get; set; } = new();

    public List<string> Notes { get; set; } = new();
}

/// <summary>加载器兼容性（由 LoaderCompatProbe 或静态推断得出）。</summary>
public enum LoaderCompatibility
{
    Unknown = 0,
    Supported = 1,
    Degraded = 2,
    Unsupported = 3,
    NotApplicable = 4,
}

public sealed class CapabilityInput
{
    public EngineDetection Detection { get; set; } = new();

    public AnalysisReport? Analysis { get; set; }

    public AdapterFact? Adapter { get; set; }

    public VoiceFacts Voice { get; set; } = new();

    public LoaderCompatibility Loader { get; set; } = LoaderCompatibility.Unknown;

    public bool HasRootExecutable { get; set; }

    public bool GhidraAvailable { get; set; }
}

/// <summary>
/// 能力评估结果。每个“能做/不能做”的结论都带依据，不能凭引擎名宣称能力。
/// </summary>
public sealed class CapabilityProfile
{
    public int SchemaVersion { get; set; } = 1;

    public string EngineId { get; set; } = "unknown";

    public string? EngineVersion { get; set; }

    public int Bitness { get; set; }

    public double DetectionConfidence { get; set; }

    public RuntimeKind Runtime { get; set; } = RuntimeKind.Unknown;

    public InjectionKind Injection { get; set; } = InjectionKind.None;

    public bool AdapterAvailable { get; set; }

    public bool CanAnalyze { get; set; }

    public bool CanGenerate { get; set; }

    public bool CanBuild { get; set; }

    public bool CanDeploy { get; set; }

    public bool CanVerify { get; set; }

    /// <summary>生成器需要随包/上层的 Framework（语音平台代码）。</summary>
    public bool RequiresFramework { get; set; }

    /// <summary>构建前需要游戏目录里的 IL2CPP interop（BepInEx6 首次启动产物）。</summary>
    public bool RequiresInterop { get; set; }

    /// <summary>纯 JS 插件，没有 dotnet 构建步骤。</summary>
    public bool SkipsBuild { get; set; }

    public CapabilityLevel TextCapture { get; set; } = CapabilityLevel.Unknown;

    public CapabilityLevel ChoiceCapture { get; set; } = CapabilityLevel.Unknown;

    public CapabilityLevel MenuCapture { get; set; } = CapabilityLevel.Unknown;

    public CapabilityLevel KeyboardControl { get; set; } = CapabilityLevel.Unknown;

    public CapabilityLevel VoiceOutput { get; set; } = CapabilityLevel.Unknown;

    public EngineEvidenceLevel Evidence { get; set; } = EngineEvidenceLevel.Unknown;

    public LoaderCompatibility Loader { get; set; } = LoaderCompatibility.Unknown;

    /// <summary>0–100 的综合就绪度（只用于排序与展示，不是验收结论）。</summary>
    public int ReadinessScore { get; set; }

    public int DialogueCandidateCount { get; set; }

    public int HighScoreCandidateCount { get; set; }

    public List<string> Strengths { get; set; } = new();

    public List<string> Limitations { get; set; } = new();

    public List<string> EvidenceChain { get; set; } = new();

    public List<AutoTodo> Todos { get; set; } = new();
}

/// <summary>
/// 能力评估器：只看检测/分析的实际数据，不按引擎名编造能力。
/// 纯函数，方便单测覆盖 Unity Mono / IL2CPP / Ren'Py / JS 引擎 / 未知引擎。
/// </summary>
public static class CapabilityAnalyzer
{
    public static CapabilityProfile Analyze(CapabilityInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var detection = input.Detection;
        var profile = new CapabilityProfile
        {
            EngineId = detection.Family,
            EngineVersion = detection.Version,
            Bitness = detection.Bitness,
            DetectionConfidence = detection.Confidence,
            Runtime = RuntimeFor(detection.Family),
            Injection = InjectionFor(detection.Family),
            AdapterAvailable = input.Adapter is not null,
            CanAnalyze = input.Adapter?.HasAnalyzer == true,
            CanGenerate = input.Adapter?.HasGenerator == true,
            CanBuild = input.Adapter is not null && (input.Adapter.HasBuilder || input.Adapter.SkipsBuild),
            CanDeploy = input.Adapter?.HasDeployer == true || InjectionFor(detection.Family) is InjectionKind.RenpyOverlay or InjectionKind.JsPlugin or InjectionKind.HtmlInjection,
            CanVerify = input.Adapter?.HasVerifier == true || input.Adapter is not null,
            RequiresFramework = input.Adapter?.RequiresFramework == true,
            RequiresInterop = input.Adapter?.RequiresIl2CppInterop == true,
            SkipsBuild = input.Adapter?.SkipsBuild == true,
            Evidence = input.Adapter?.Evidence ?? EngineEvidenceLevel.Unknown,
            Loader = input.Loader,
        };

        profile.EvidenceChain.AddRange(detection.Evidence.Select(e => "detect: " + e));
        if (input.Adapter is not null)
        {
            profile.EvidenceChain.Add($"adapter: {input.Adapter.Name} {input.Adapter.Version}");
        }

        if (input.Analysis is null)
        {
            profile.Todos.Add(AutoTodo.Create(
                "C-01",
                "尚未分析游戏结构，无法判断可捕获的文本与控件",
                "能力评估需要分析结果；流水线会先运行 analyze。",
                AutoTodoCategory.Capability,
                blocking: false));
            profile.Limitations.Add("没有分析结果：文本/选项/键盘能力均为未知。");
            profile.ReadinessScore = 0;
            return profile;
        }

        var analysis = input.Analysis;
        var dialogue = analysis.Candidates
            .Where(c => c.Kind is TextCandidateKind.Dialogue or TextCandidateKind.NativeApi)
            .ToList();
        var choices = analysis.Candidates.Where(c => c.Kind == TextCandidateKind.Choice).ToList();
        var menus = analysis.Candidates.Where(c => c.Kind == TextCandidateKind.Menu).ToList();
        var allHigh = analysis.Candidates.Count(c => c.Score >= 70);

        profile.DialogueCandidateCount = dialogue.Count;
        profile.HighScoreCandidateCount = allHigh;
        profile.TextCapture = LevelFor(dialogue, strongScore: 70, partialScore: 40);
        profile.ChoiceCapture = LevelFor(choices, 60, 40);
        profile.MenuCapture = LevelFor(menus, 60, 40);
        profile.KeyboardControl = analysis.Keyboard.KeyboardOnlyEvidence
            ? CapabilityLevel.Strong
            : analysis.Keyboard.Bindings.Count > 0 || analysis.Keyboard.EngineDefaults.Count > 0
                ? CapabilityLevel.Partial
                : analysis.Keyboard.Unscannable.Count > 0
                    ? CapabilityLevel.Unknown
                    : CapabilityLevel.None;

        profile.VoiceOutput = input.Voice.BackendAvailable switch
        {
            true => CapabilityLevel.Strong,
            false => CapabilityLevel.None,
            _ => CapabilityLevel.Unknown,
        };

        if (input.Voice.Backends.Count > 0)
        {
            profile.EvidenceChain.Add("voice: " + string.Join(" / ", input.Voice.Backends));
        }

        foreach (var note in input.Voice.Notes)
        {
            profile.Limitations.Add("语音后端：" + note);
        }

        foreach (var item in analysis.Unverified)
        {
            profile.Limitations.Add("未验证：" + item);
        }

        foreach (var item in analysis.Coverage.NotCovered)
        {
            profile.Limitations.Add("未覆盖：" + item);
        }

        if (input.Adapter is not null)
        {
            foreach (var limitation in input.Adapter.KnownLimitations)
            {
                profile.Limitations.Add(limitation);
            }
        }

        if (analysis.ControlSurface.Controls.Count > 0)
        {
            profile.Strengths.Add($"静态识别到 {analysis.ControlSurface.Controls.Count} 个控件 / {analysis.ControlSurface.Bindings.Count} 条绑定");
        }

        if (analysis.Keyboard.Bindings.Count > 0)
        {
            profile.Strengths.Add($"静态识别到 {analysis.Keyboard.Bindings.Count} 条键盘绑定");
        }

        BuildTodos(profile, input);
        profile.ReadinessScore = ComputeReadiness(profile);
        return profile;
    }

    private static void BuildTodos(CapabilityProfile profile, CapabilityInput input)
    {
        if (!profile.AdapterAvailable)
        {
            profile.Todos.Add(AutoTodo.Create(
                "C-10",
                $"引擎 {profile.EngineId} 没有内置适配器，无法自动生成可安装补丁",
                input.GhidraAvailable
                    ? "可先运行 Ghidra 高级分析拿到原生文本候选，再按人工 playbook 接钩子；一键流水线不会盲目安装。"
                    : "安装 Ghidra 后可运行高级分析；当前无法自动生成。",
                AutoTodoCategory.Capability,
                blocking: true,
                suggestedCommand: input.GhidraAvailable ? "forge analyze --advanced --game <游戏目录>" : null));
            return;
        }

        if (!profile.CanGenerate || !profile.CanDeploy)
        {
            profile.Todos.Add(AutoTodo.Create(
                "C-11",
                "该引擎的生成器或部署器未接线，不能自动安装",
                "只能做识别/分析/方案输出；真正可玩仍需适配器补齐。",
                AutoTodoCategory.Capability,
                blocking: true));
        }

        if (profile.TextCapture is CapabilityLevel.None or CapabilityLevel.Unknown)
        {
            profile.Todos.Add(AutoTodo.Create(
                "C-12",
                "分析没有找到可朗读的正文钩子",
                "没有文本捕获证据时安装大概率一句台词都不读；流水线会在策略阶段停下，而不是假装成功。",
                AutoTodoCategory.Capability,
                blocking: true,
                suggestedAction: "看 analyze 简报的候选与人工待办；必要时用 tuning.json addHooks 指定真实方法，或换一个能静态识别文本的引擎路线。"));
        }
        else if (profile.TextCapture == CapabilityLevel.Partial)
        {
            profile.Todos.Add(AutoTodo.Create(
                "C-13",
                "文本捕获只有中等置信度证据",
                "存在候选但分数不高，可能只覆盖部分界面；安装后必须人工确认剧情正文被朗读。",
                AutoTodoCategory.Verification,
                blocking: false));
        }

        if (profile.ChoiceCapture == CapabilityLevel.None)
        {
            profile.Todos.Add(AutoTodo.Create(
                "C-14",
                "未识别到选项文本钩子",
                "选项可能仍会被正文钩子覆盖，也可能完全读不到；需要人工确认选择界面。",
                AutoTodoCategory.Verification,
                blocking: false));
        }

        if (profile.KeyboardControl == CapabilityLevel.Unknown)
        {
            profile.Todos.Add(AutoTodo.Create(
                "C-15",
                "键盘控制面无法静态确认",
                "有静态不可读的输入来源；需要运行期按键探测或人工确认能否纯键盘走完流程。",
                AutoTodoCategory.GameSpecific,
                blocking: false));
        }

        if (profile.VoiceOutput == CapabilityLevel.None)
        {
            profile.Todos.Add(AutoTodo.Create(
                "C-16",
                "未发现可用的语音后端（NVDA/Tolk/SAPI）",
                "补丁会退回可见文本或静默日志；读屏体验需要先装 NVDA 并确认 Tolk/nvdaControllerClient 可用。",
                AutoTodoCategory.Environment,
                blocking: false));
        }

        if (profile.Loader == LoaderCompatibility.Unsupported)
        {
            profile.Todos.Add(AutoTodo.Create(
                "C-17",
                "加载器兼容性预检不通过（运行库被裁剪，BepInEx 必崩）",
                "这是引擎/运行库的硬限制，自动流程不得绕过；需要换路线或人工方案。",
                AutoTodoCategory.Capability,
                blocking: true));
        }
        else if (profile.Loader == LoaderCompatibility.Degraded)
        {
            profile.Todos.Add(AutoTodo.Create(
                "C-18",
                "加载器兼容性降级（部分 Unity API 被裁剪）",
                "补丁可能能加载但部分功能不可用；安装后要重点验证。",
                AutoTodoCategory.Verification,
                blocking: false));
        }

        if (profile.Evidence != EngineEvidenceLevel.RealGameVerified)
        {
            profile.Todos.Add(AutoTodo.Create(
                "C-19",
                "该引擎路线仍需人工验收",
                profile.Evidence switch
                {
                    EngineEvidenceLevel.SyntheticOnly => "当前只有合成夹具证据；自动流程能跑通不等于真实游戏能读，必须人工验收。",
                    EngineEvidenceLevel.RealGamePartial => "真实样本仅覆盖部分场景，仍需在目标游戏中验收朗读与键盘操作。",
                    _ => "证据等级未知：必须人工验收。",
                },
                AutoTodoCategory.Verification,
                blocking: false));
        }
    }

    private static int ComputeReadiness(CapabilityProfile profile)
    {
        if (!profile.AdapterAvailable)
        {
            return 15;
        }

        var score = 20;
        score += profile.CanAnalyze ? 10 : 0;
        score += profile.CanGenerate ? 10 : 0;
        score += profile.CanBuild ? 10 : 0;
        score += profile.CanDeploy ? 10 : 0;
        score += profile.TextCapture switch
        {
            CapabilityLevel.Strong => 25,
            CapabilityLevel.Partial => 15,
            CapabilityLevel.None => 0,
            _ => 5,
        };
        score += profile.Evidence switch
        {
            EngineEvidenceLevel.RealGameVerified => 10,
            EngineEvidenceLevel.RealGamePartial => 6,
            EngineEvidenceLevel.SyntheticOnly => 3,
            _ => 0,
        };
        score += profile.VoiceOutput == CapabilityLevel.Strong ? 5 : 0;
        return Math.Clamp(score, 0, 100);
    }

    private static CapabilityLevel LevelFor(List<TextCandidate> candidates, double strongScore, double partialScore)
    {
        if (candidates.Count == 0)
        {
            return CapabilityLevel.None;
        }

        if (candidates.Any(c => c.Score >= strongScore))
        {
            return CapabilityLevel.Strong;
        }

        return candidates.Any(c => c.Score >= partialScore) ? CapabilityLevel.Partial : CapabilityLevel.None;
    }

    public static RuntimeKind RuntimeFor(string engineId) => engineId.ToLowerInvariant() switch
    {
        "unity_mono" => RuntimeKind.Mono,
        "unity_il2cpp" => RuntimeKind.Il2Cpp,
        "renpy" => RuntimeKind.RenpyPython,
        "rpgmaker_mv" or "rpgmaker_mz" or "rpgmaker_mv_mz" or "tyranoscript"
            or "gamecreator" or "webgal" => RuntimeKind.JavaScriptNwjs,
        "unknown" => RuntimeKind.Unknown,
        _ => RuntimeKind.Native,
    };

    public static InjectionKind InjectionFor(string engineId) => engineId.ToLowerInvariant() switch
    {
        "unity_mono" => InjectionKind.BepInEx5,
        "unity_il2cpp" => InjectionKind.BepInEx6,
        "renpy" => InjectionKind.RenpyOverlay,
        "rpgmaker_mv" or "rpgmaker_mz" or "rpgmaker_mv_mz" => InjectionKind.JsPlugin,
        "tyranoscript" or "gamecreator" or "webgal" => InjectionKind.HtmlInjection,
        "kirikiriz" or "kirikiri_z" => InjectionKind.StandalonePlugin,
        "unknown" => InjectionKind.None,
        _ => InjectionKind.NativeProxy,
    };

    public static string RuntimeWire(RuntimeKind runtime) => runtime switch
    {
        RuntimeKind.Mono => "mono",
        RuntimeKind.Il2Cpp => "il2cpp",
        RuntimeKind.RenpyPython => "renpy-python",
        RuntimeKind.JavaScriptNwjs => "javascript-nwjs",
        RuntimeKind.Native => "native",
        _ => "unknown",
    };

    public static string InjectionWire(InjectionKind injection) => injection switch
    {
        InjectionKind.BepInEx5 => "bepinex5",
        InjectionKind.BepInEx6 => "bepinex6",
        InjectionKind.RenpyOverlay => "renpy-overlay",
        InjectionKind.JsPlugin => "js-plugin",
        InjectionKind.HtmlInjection => "html-injection",
        InjectionKind.NativeProxy => "native-proxy",
        InjectionKind.StandalonePlugin => "standalone-plugin",
        _ => "none",
    };
}

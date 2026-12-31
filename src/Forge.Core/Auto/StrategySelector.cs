using GalA11yForge.Core.Results;

namespace GalA11yForge.Core.Auto;

/// <summary>自动路线等级：A 自动、B 自动+人工确认/验收、C 必须人工、D 不支持。</summary>
public enum AutoStrategyRoute
{
    Automatic = 0,
    AutomaticWithConfirmation = 1,
    HumanRequired = 2,
    Unsupported = 3,
}

/// <summary>候选策略：按兼容性 / 可靠性 / 安全性三个维度打分，便于解释“为什么选它”。</summary>
public sealed class StrategyCandidate
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string AdapterEngineId { get; set; } = string.Empty;

    public AutoStrategyRoute Route { get; set; } = AutoStrategyRoute.Unsupported;

    public InjectionKind Injection { get; set; } = InjectionKind.None;

    /// <summary>0–100：引擎识别置信度、适配器完整度、加载器兼容性。</summary>
    public int Compatibility { get; set; }

    /// <summary>0–100：文本捕获证据强度、真实游戏证据等级、规划能力。</summary>
    public int Reliability { get; set; }

    /// <summary>0–100：注入方式风险、备份/回滚能力。</summary>
    public int Safety { get; set; }

    /// <summary>加权总分（兼容 35% + 可靠 35% + 安全 30%）。</summary>
    public int Total { get; set; }

    public List<string> Reasons { get; set; } = new();

    public List<string> Risks { get; set; } = new();

    public List<AutoTodo> BlockingTodos { get; set; } = new();
}

/// <summary>最终选择。HumanRequired/Unsupported 时 Selected 仍可非空（说明“最接近但要人工”的方案）。</summary>
public sealed class AutoStrategy
{
    public int SchemaVersion { get; set; } = 1;

    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string AdapterEngineId { get; set; } = string.Empty;

    public AutoStrategyRoute Route { get; set; } = AutoStrategyRoute.Unsupported;

    public InjectionKind Injection { get; set; } = InjectionKind.None;

    public int Compatibility { get; set; }

    public int Reliability { get; set; }

    public int Safety { get; set; }

    public int Total { get; set; }

    public string Rationale { get; set; } = string.Empty;

    public List<string> Reasons { get; set; } = new();

    public List<string> Risks { get; set; } = new();

    public List<AutoTodo> Todos { get; set; } = new();
}

public sealed class StrategySelection
{
    public AutoStrategy? Selected { get; set; }

    public List<StrategyCandidate> Candidates { get; set; } = new();

    public List<AutoTodo> Todos { get; set; } = new();

    public string Rationale { get; set; } = string.Empty;
}

public sealed class StrategySelectionInput
{
    public CapabilityProfile Capability { get; set; } = new();

    public AdapterFact? Adapter { get; set; }

    public bool GhidraAvailable { get; set; }

    public bool HasRootExecutable { get; set; }

    /// <summary>若存在外置/第三方适配器路线，可在此登记（当前内置适配器为空）。</summary>
    public List<AdapterFact> AlternativeAdapters { get; set; } = new();
}

/// <summary>
/// 策略选择器：在能力评估之后，按“兼容性 &gt; 可靠性 &gt; 安全性”的加权分选择最合适的路线。
/// 无法自动处理时返回 HumanRequired/Unsupported + 明确待办，而不是盲目尝试。
/// </summary>
public static class StrategySelector
{
    /// <summary>低于该总分不自动执行，转人工。</summary>
    public const int AutomaticThreshold = 55;

    public static StrategySelection Select(StrategySelectionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var selection = new StrategySelection();
        var capability = input.Capability;

        foreach (var adapter in EnumerateAdapters(input))
        {
            selection.Candidates.Add(BuildAdapterCandidate(capability, adapter));
        }

        var ghidra = BuildGhidraCandidate(input);
        if (ghidra is not null)
        {
            selection.Candidates.Add(ghidra);
        }

        selection.Candidates.Add(new StrategyCandidate
        {
            Id = "unsupported",
            Name = "不支持：给出人工处理路径",
            Route = AutoStrategyRoute.Unsupported,
            Compatibility = 0,
            Reliability = 0,
            Safety = 100,
            Total = 0,
            Reasons = { "没有可自动执行的路线；不尝试猜测性注入，避免破坏游戏。" },
        });

        selection.Candidates = selection.Candidates
            .OrderByDescending(c => c.Total)
            .ThenByDescending(c => c.Compatibility)
            .ThenByDescending(c => c.Reliability)
            .ThenByDescending(c => c.Safety)
            .ToList();

        var best = selection.Candidates[0];
        selection.Todos.AddRange(best.BlockingTodos);

        // 最高分路线本身要求人工（例如 Ghidra 兜底）时，不能降级成“不支持”：
        // 它仍然是可执行的人工路径，必须如实给出方向。
        var belowThreshold = best.Total < AutomaticThreshold;
        if (best.Route == AutoStrategyRoute.Unsupported
            || (belowThreshold && best.Route != AutoStrategyRoute.HumanRequired))
        {
            selection.Selected = ToStrategy(best);
            selection.Selected.Route = AutoStrategyRoute.Unsupported;
            if (!selection.Todos.Any(t => t.Blocking))
            {
                selection.Todos.Add(AutoTodo.Create(
                    "S-01",
                    "没有达到自动执行门槛的适配路线",
                    belowThreshold
                        ? $"最高分路线只有 {best.Total} 分（门槛 {AutomaticThreshold}），证据不足以安全自动安装。"
                        : "当前引擎没有内置适配器，也没有可用的高级分析兜底。",
                    AutoTodoCategory.Strategy,
                    blocking: true,
                    suggestedAction: "按下方候选理由补齐证据（安装依赖、提供 Ghidra、或人工定位文本钩子）后重试。"));
            }

            selection.Rationale = selection.Todos[0].Title;
            RebuildReasons(selection);
            return selection;
        }

        var route = ResolveRoute(input, best);
        var strategy = ToStrategy(best);
        strategy.Route = route;
        if (route == AutoStrategyRoute.HumanRequired)
        {
            if (!strategy.Todos.Any(t => t.Blocking))
            {
                strategy.Todos.Add(AutoTodo.Create(
                    "S-02",
                    "该路线需要人工确认后才能继续",
                    "自动证据不足以直接安装；流水线停在策略阶段，不写游戏目录。",
                    AutoTodoCategory.Strategy,
                    blocking: true));
            }
        }

        selection.Selected = strategy;
        selection.Todos.AddRange(strategy.Todos.Where(t => t.Blocking));
        selection.Rationale = strategy.Rationale;
        RebuildReasons(selection);
        return selection;
    }

    private static void RebuildReasons(StrategySelection selection)
    {
        var candidate = selection.Candidates[0];
        var reasons = new List<string>
        {
            $"首选：{candidate.Name}（总分 {candidate.Total}：兼容 {candidate.Compatibility} / 可靠 {candidate.Reliability} / 安全 {candidate.Safety}）",
        };
        reasons.AddRange(candidate.Reasons);
        foreach (var other in selection.Candidates.Skip(1))
        {
            reasons.Add($"备选 {other.Id}：总分 {other.Total}（{RouteText(other.Route)}）");
        }

        if (selection.Selected is not null)
        {
            selection.Selected.Reasons = reasons;
        }
    }

    private static IEnumerable<AdapterFact> EnumerateAdapters(StrategySelectionInput input)
    {
        if (input.Adapter is not null)
        {
            yield return input.Adapter;
        }

        foreach (var adapter in input.AlternativeAdapters)
        {
            if (input.Adapter is null || !string.Equals(adapter.EngineId, input.Adapter.EngineId, StringComparison.OrdinalIgnoreCase))
            {
                yield return adapter;
            }
        }
    }

    private static StrategyCandidate BuildAdapterCandidate(CapabilityProfile capability, AdapterFact adapter)
    {
        var candidate = new StrategyCandidate
        {
            Id = "adapter:" + adapter.EngineId,
            Name = adapter.Name,
            AdapterEngineId = adapter.EngineId,
            Injection = capability.Injection,
            Route = AutoStrategyRoute.Automatic,
        };

        var compatibility = 40;
        compatibility += adapter.HasAnalyzer ? 10 : 0;
        compatibility += adapter.HasPlanner ? 5 : 0;
        compatibility += adapter.HasGenerator ? 10 : 0;
        compatibility += adapter.HasBuildDeployCapability() ? 10 : 0;
        compatibility += (int)Math.Round(capability.DetectionConfidence * 20);
        compatibility += capability.Loader switch
        {
            LoaderCompatibility.Supported or LoaderCompatibility.NotApplicable => 5,
            LoaderCompatibility.Degraded => -10,
            LoaderCompatibility.Unsupported => -40,
            _ => 0,
        };
        candidate.Compatibility = Math.Clamp(compatibility, 0, 100);

        var reliability = 10;
        reliability += capability.TextCapture switch
        {
            CapabilityLevel.Strong => 40,
            CapabilityLevel.Partial => 25,
            CapabilityLevel.None => 0,
            _ => 5,
        };
        reliability += adapter.Evidence switch
        {
            EngineEvidenceLevel.RealGameVerified => 30,
            EngineEvidenceLevel.RealGamePartial => 22,
            EngineEvidenceLevel.SyntheticOnly => 12,
            _ => 5,
        };
        reliability += capability.KeyboardControl switch
        {
            CapabilityLevel.Strong => 10,
            CapabilityLevel.Partial => 5,
            _ => 0,
        };
        reliability += adapter.HasPlanner ? 10 : 0;
        candidate.Reliability = Math.Clamp(reliability, 0, 100);

        var safety = 65;
        safety += capability.Injection switch
        {
            InjectionKind.BepInEx5 or InjectionKind.BepInEx6 => 15,
            InjectionKind.RenpyOverlay => 20,
            InjectionKind.JsPlugin or InjectionKind.HtmlInjection => 10,
            InjectionKind.StandalonePlugin => 5,
            InjectionKind.NativeProxy => -10,
            _ => 0,
        };
        safety += capability.Loader switch
        {
            LoaderCompatibility.Supported => 10,
            LoaderCompatibility.Unsupported => -50,
            LoaderCompatibility.Degraded => -15,
            _ => 0,
        };
        candidate.Safety = Math.Clamp(safety, 0, 100);

        candidate.Total = Weighted(candidate);
        candidate.Reasons.Add($"引擎识别置信度 {capability.DetectionConfidence:P0}");
        candidate.Reasons.Add($"文本捕获能力：{LevelText(capability.TextCapture)}");
        candidate.Reasons.Add($"引擎支持证据：{EvidenceText(adapter.Evidence)}");
        if (capability.TextCapture == CapabilityLevel.None)
        {
            candidate.Risks.Add("没有文本捕获证据：安装后可能完全读不到正文。");
            candidate.BlockingTodos.Add(CapabilityAnalyzerTodo(capability));
        }

        if (capability.Injection == InjectionKind.StandalonePlugin
            && adapter.Evidence != EngineEvidenceLevel.RealGameVerified)
        {
            candidate.Risks.Add("独立插件路线（KiriKiri Z）尚未完成授权真实副本验收，禁止仅凭引擎命中自动写入。");
            candidate.BlockingTodos.Add(AutoTodo.Create(
                "S-KKZ-01",
                "独立插件路线需要人工确认样本资格与真机验证",
                "仅识别为 KiriKiri Z、仅有合成样本或参考宿主时，无论评分多高都不得自动写入游戏目录；请先确认隔离副本授权、独立插件加载与前台正文来源。",
                AutoTodoCategory.Strategy,
                blocking: true,
                suggestedAction: "先使用 --dry-run 预览计划；在隔离副本获得授权后再显式确认安装。"));
        }

        if (capability.Loader == LoaderCompatibility.Unsupported)
        {
            candidate.Risks.Add("加载器兼容性预检不通过，注入必崩。");
            candidate.BlockingTodos.Add(AutoTodo.Create(
                "S-10",
                "加载器不兼容：不能自动安装 BepInEx 补丁",
                "运行库被裁剪（mscorlib/InputLegacyModule 缺 API），工具在 build/install 前就会拒绝。",
                AutoTodoCategory.Capability,
                blocking: true));
        }

        if (adapter.Evidence != EngineEvidenceLevel.RealGameVerified)
        {
            candidate.Risks.Add("该引擎路线未完成真实游戏端到端验证，自动成功不等于可玩。");
        }

        if (!adapter.HasGenerator || !adapter.HasBuildDeployCapability())
        {
            candidate.Risks.Add("生成器或部署链路不完整，无法自动安装。");
        }

        return candidate;
    }

    private static StrategyCandidate? BuildGhidraCandidate(StrategySelectionInput input)
    {
        if (!input.GhidraAvailable || !input.HasRootExecutable)
        {
            return null;
        }

        var candidate = new StrategyCandidate
        {
            Id = "ghidra-fallback",
            Name = "Ghidra 静态兜底（只能分析，不能自动安装）",
            Route = AutoStrategyRoute.HumanRequired,
            Injection = InjectionKind.None,
            Compatibility = 30,
            Reliability = 20,
            Safety = 85,
            Reasons =
            {
                "有可执行文件可交给 Ghidra headless 做原生文本候选扫描。",
                "产物是分析与人工待办，不产生可安装补丁；必须人工接钩子。",
            },
            Risks = { "只能做静态分析，不会自动生成可玩补丁。" },
        };
        candidate.Total = Weighted(candidate);
        candidate.BlockingTodos.Add(AutoTodo.Create(
            "S-20",
            "该引擎没有可自动安装的适配器，只能走 Ghidra 人工分析",
            "流水线会产出分析简报与人工待办，但不会声称补丁可用。",
            AutoTodoCategory.Strategy,
            blocking: true,
            suggestedCommand: "forge analyze --advanced --game <游戏目录>"));
        return candidate;
    }

    private static AutoStrategyRoute ResolveRoute(StrategySelectionInput input, StrategyCandidate best)
    {
        var capability = input.Capability;
        if (best.Route == AutoStrategyRoute.HumanRequired || best.Route == AutoStrategyRoute.Unsupported)
        {
            return best.Route;
        }

        if (!capability.CanGenerate || !capability.CanDeploy)
        {
            return AutoStrategyRoute.HumanRequired;
        }

        if (capability.Injection == InjectionKind.StandalonePlugin
            && capability.Evidence != EngineEvidenceLevel.RealGameVerified)
        {
            return AutoStrategyRoute.HumanRequired;
        }

        if (capability.Loader == LoaderCompatibility.Unsupported)
        {
            return AutoStrategyRoute.HumanRequired;
        }

        if (capability.TextCapture is CapabilityLevel.None or CapabilityLevel.Unknown)
        {
            return AutoStrategyRoute.HumanRequired;
        }

        if (capability.Evidence != EngineEvidenceLevel.RealGameVerified
            || capability.Loader == LoaderCompatibility.Degraded
            || capability.DetectionConfidence < 0.8)
        {
            return AutoStrategyRoute.AutomaticWithConfirmation;
        }

        return AutoStrategyRoute.Automatic;
    }

    private static AutoStrategy ToStrategy(StrategyCandidate candidate)
        => new()
        {
            Id = candidate.Id,
            Name = candidate.Name,
            AdapterEngineId = candidate.AdapterEngineId,
            Route = candidate.Route,
            Injection = candidate.Injection,
            Compatibility = candidate.Compatibility,
            Reliability = candidate.Reliability,
            Safety = candidate.Safety,
            Total = candidate.Total,
            Rationale = candidate.Reasons.FirstOrDefault() ?? candidate.Name,
            Reasons = new List<string>(candidate.Reasons),
            Risks = new List<string>(candidate.Risks),
            Todos = new List<AutoTodo>(candidate.BlockingTodos),
        };

    private static AutoTodo CapabilityAnalyzerTodo(CapabilityProfile capability)
    {
        var existing = capability.Todos.FirstOrDefault(t => t.Blocking && t.Category is AutoTodoCategory.Capability or AutoTodoCategory.Strategy);
        return existing ?? AutoTodo.Create(
            "S-03",
            "分析未产出可用的文本捕获方案",
            "没有正文钩子时自动安装没有意义。",
            AutoTodoCategory.Strategy,
            blocking: true);
    }

    private static int Weighted(StrategyCandidate candidate)
        => (int)Math.Round(candidate.Compatibility * 0.35 + candidate.Reliability * 0.35 + candidate.Safety * 0.30);

    private static bool HasBuildDeployCapability(this AdapterFact adapter)
        => adapter.HasDeployer || adapter.SkipsBuild;

    public static string RouteText(AutoStrategyRoute route) => route switch
    {
        AutoStrategyRoute.Automatic => "自动",
        AutoStrategyRoute.AutomaticWithConfirmation => "自动+人工验收",
        AutoStrategyRoute.HumanRequired => "需人工",
        _ => "不支持",
    };

    public static string LevelText(CapabilityLevel level) => level switch
    {
        CapabilityLevel.Strong => "强",
        CapabilityLevel.Partial => "部分",
        CapabilityLevel.None => "无",
        _ => "未知",
    };

    public static string EvidenceText(EngineEvidenceLevel level) => level switch
    {
        EngineEvidenceLevel.RealGameVerified => "真实游戏已验证",
        EngineEvidenceLevel.RealGamePartial => "真实游戏部分验证",
        EngineEvidenceLevel.SyntheticOnly => "仅合成夹具",
        _ => "未验证",
    };
}

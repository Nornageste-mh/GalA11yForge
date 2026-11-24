using System.Globalization;
using GalA11yForge.Core.Abstractions;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;

namespace GalA11yForge.Adapters.UnityMono.Internal;

/// <summary>
/// 只读分析：定位 Unity Mono 程序集 → Cecil 扫描 → 规则打分 → AnalysisReport。
/// 输出确定：已知入口优先，其后按 (score, S9, typewriter, sink, fullName) 排序，Id 按最终顺序生成。
/// </summary>
internal sealed class UnityMonoAnalyzer : IEngineAnalyzer
{
    public const int MaxCandidates = 50;
    public const double DefaultMinConfidence = 0.30;

    private readonly UnityMonoScanner _scanner;

    public UnityMonoAnalyzer()
        : this(new UnityMonoScanner())
    {
    }

    public UnityMonoAnalyzer(UnityMonoScanner scanner)
    {
        _scanner = scanner;
    }

    public Task<ForgeResult<AnalysisReport>> AnalyzeAsync(
        GameContext context,
        EngineDetection detection,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return Task.FromResult(Analyze(context, detection, cancellationToken));
        }
        catch (OperationCanceledException)
        {
            return Task.FromResult(ForgeResult<AnalysisReport>.Failure(
                ForgeErrorCodes.Internal,
                "分析已取消。",
                "重试，或缩小扫描范围。"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ForgeResult<AnalysisReport>.Failure(
                ForgeErrorCodes.Internal,
                $"Unity Mono 分析失败：{ex.Message}",
                "保留游戏目录不变，把该消息和 analysis 日志交给开发者。"));
        }
    }

    private ForgeResult<AnalysisReport> Analyze(
        GameContext context,
        EngineDetection detection,
        CancellationToken cancellationToken)
    {
        if (context is null)
        {
            return ForgeResult<AnalysisReport>.Failure(
                ForgeErrorCodes.ArgumentInvalid,
                "GameContext 不能为空。");
        }

        if (detection is null)
        {
            return ForgeResult<AnalysisReport>.Failure(
                ForgeErrorCodes.ArgumentInvalid,
                "EngineDetection 不能为空。",
                "先运行 detect，或由 CLI 传入 unity_mono 的检测结果。");
        }

        if (!string.Equals(detection.Family, UnityMonoAdapter.EngineId, StringComparison.OrdinalIgnoreCase))
        {
            return ForgeResult<AnalysisReport>.Failure(
                ForgeErrorCodes.EngineUnsupported,
                $"该适配器只处理 unity_mono，当前检测结果为 {detection.Family}。",
                "改用对应引擎的适配器；或人工确认引擎后重跑 detect。");
        }

        var layoutResult = UnityMonoDiscovery.Locate(context);
        if (!layoutResult.Ok)
        {
            return ForgeResult<AnalysisReport>.Failure(layoutResult.Error!);
        }

        var layout = layoutResult.Value!;
        var language = UnityMonoLanguage.Resolve(context.Profile);
        var minConfidence = NormalizeMinConfidence(context.Profile?.MinConfidence);

        var scanResult = _scanner.Scan(
            layout,
            language.Code,
            language.Source,
            minConfidence,
            cancellationToken);
        if (!scanResult.Ok)
        {
            return ForgeResult<AnalysisReport>.Failure(scanResult.Error!);
        }

        var outcome = scanResult.Value!;
        var threshold = Math.Max(30.0, minConfidence * 100.0);
        var scored = new List<UnityMonoScore>();
        foreach (var assembly in outcome.Assemblies)
        {
            foreach (var facts in assembly.Methods)
            {
                var score = UnityMonoScoring.Evaluate(facts);
                if (score is null || score.Score < threshold)
                {
                    continue;
                }

                scored.Add(score);
            }
        }

        scored.Sort(CompareScores);
        if (scored.Count > MaxCandidates)
        {
            scored.RemoveRange(MaxCandidates, scored.Count - MaxCandidates);
        }

        var candidates = new List<TextCandidate>(scored.Count);
        for (var i = 0; i < scored.Count; i++)
        {
            var score = scored[i];
            candidates.Add(ToCandidate(score, i + 1, layout, language));
        }

        var report = new AnalysisReport
        {
            GamePath = layout.GameDirectory,
            Detection = detection,
            Candidates = candidates,
            Coverage = BuildCoverage(outcome, language, scored),
            ControlSurface = BuildControlSurface(outcome),
            Keyboard = ScanKeyboard(layout, outcome, cancellationToken),
            Risks = BuildRisks(outcome, language),
            Unverified = BuildUnverified(outcome, language),
        };

        if (language.Requested is not null && !language.Recognized)
        {
            report.Unverified.Add(
                $"profile 配置 language=\"{language.Requested}\" 不在 sc|tc|ja|en 内，已按默认 sc 分析；请确认配置。");
        }

        if (candidates.Count == 0)
        {
            report.Unverified.Add(
                "未找到达到阈值的文本候选；可能程序集被加密/裁剪，或该游戏的文本管线不在已覆盖规则内。");
        }

        return ForgeResult<AnalysisReport>.Success(report);
    }

    /// <summary>
    /// 键盘面扫描是附加产出：任何未预期异常都降级成 Unscannable，不能让整个 analyze 失败。
    /// 绑定为空时必须是“没有证据”的语义，不能表现为“游戏没有键盘操作”。
    /// </summary>
    private static KeyboardSurfaceReport ScanKeyboard(
        UnityMonoGameLayout layout,
        UnityMonoScanOutcome outcome,
        CancellationToken cancellationToken)
    {
        try
        {
            return new UnityMonoKeyboardScanner().Scan(layout, outcome, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var fallback = new KeyboardSurfaceReport();
            fallback.Unscannable.Add(new KeyboardUnscannable
            {
                Source = "Unity 键盘面静态扫描",
                Reason = $"键盘面扫描异常（{ex.GetType().Name}: {ex.Message}），未产出任何绑定。",
                SuggestedAction = "runtime-probe",
            });
            fallback.Notes.Add("键盘面扫描遇到未预期异常；绑定为空是失败而不是“无键盘操作”。");
            fallback.RebuildOccupiedKeys();
            return fallback;
        }
    }

    private static double NormalizeMinConfidence(double? configured)
    {
        var value = configured ?? DefaultMinConfidence;
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return DefaultMinConfidence;
        }

        if (value > 1 && value <= 100)
        {
            value /= 100;
        }

        return Math.Clamp(value, 0, 1);
    }

    private static int CompareScores(UnityMonoScore left, UnityMonoScore right)
    {
        // 运行期已实证的常见入口（见 UnityMonoTargets.HookPriority）先于普通候选展示；
        // 否则真实游戏里大量 TalkEnd* 方法会把它们挤出 50 条上限。
        var leftPriority = UnityMonoTargets.PriorityOf(left.Facts.MethodName);
        var rightPriority = UnityMonoTargets.PriorityOf(right.Facts.MethodName);
        var result = leftPriority.CompareTo(rightPriority);
        if (result != 0)
        {
            return result;
        }

        result = right.Score.CompareTo(left.Score);
        if (result != 0)
        {
            return result;
        }

        result = right.S9.CompareTo(left.S9);
        if (result != 0)
        {
            return result;
        }

        result = right.Facts.TypewriterSinkCalls.Count.CompareTo(left.Facts.TypewriterSinkCalls.Count);
        if (result != 0)
        {
            return result;
        }

        result = right.Facts.TextSinkCalls.Count.CompareTo(left.Facts.TextSinkCalls.Count);
        if (result != 0)
        {
            return result;
        }

        return string.CompareOrdinal(left.Facts.FullName, right.Facts.FullName);
    }

    private static TextCandidate ToCandidate(
        UnityMonoScore score,
        int index,
        UnityMonoGameLayout layout,
        UnityMonoLanguage language)
    {
        var facts = score.Facts;
        var evidence = new List<string>
        {
            $"签名：[{facts.AssemblyFile}] {facts.Signature}",
            score.RuleSummary,
        };
        evidence.AddRange(score.Evidence);

        if (facts.CallerCount > 0)
        {
            evidence.Add(
                $"程序集内调用者 {facts.CallerCount} 个：{string.Join("，", facts.CallerSamples)}" +
                (facts.AnyCallerChoiceLike ? "（含 choice 调用者）" : string.Empty) + "。");
        }

        if (facts.TextFieldCount > 0)
        {
            evidence.Add($"类型文本字段：{string.Join("/", facts.TextFieldNames)}。");
        }

        evidence.Add(
            $"IL 统计：ldstr={facts.LdstrCount}，CJK 字面量方法={facts.CjkLiteralCount}，" +
            $"非台词候选={facts.NonDialogueLiteralCount}，指令数={facts.InstructionCount}（不保存台词原文）。");
        evidence.Add($"language={language.Code}（source={language.Source}）；language 只影响报告标注与朗读配置，静态规则不改写文本。");

        return new TextCandidate
        {
            Id = "tc-" + index.ToString("D3", CultureInfo.InvariantCulture),
            Kind = score.Kind,
            Source = BuildSource(facts),
            Score = score.Score,
            Evidence = evidence,
        };
    }

    private static string BuildSource(UnityMonoMethodFacts facts) =>
        $"assembly:{facts.AssemblyFile}!/{facts.TypeFullName}::{facts.MethodName}";

    private static CoverageReport BuildCoverage(
        UnityMonoScanOutcome outcome,
        UnityMonoLanguage language,
        IReadOnlyList<UnityMonoScore> scored)
    {
        var covered = new List<string>();
        var notCovered = new List<string>();
        var manual = new List<string>();

        var assemblies = outcome.Assemblies;
        var types = assemblies.Sum(a => a.TypesScanned);
        var methods = assemblies.Sum(a => a.MethodsScanned);
        var bodies = assemblies.Sum(a => a.MethodsWithBody);
        var sinkApis = assemblies.SelectMany(a => a.SinkApiCounts.Keys).Distinct(StringComparer.Ordinal).Count();
        var typewriterApis = assemblies.SelectMany(a => a.TypewriterApiCounts.Keys).Distinct(StringComparer.Ordinal).Count();

        covered.Add($"只读扫描 {assemblies.Count} 个程序集、{types} 个类型、{methods} 个方法（有 IL 体 {bodies} 个）。");
        covered.Add($"主程序集：{outcome.Layout.PrimaryAssemblyFile}；附加程序集 {outcome.Layout.AdditionalAssemblyPaths.Count} 个（Plugins/firstpass）。");
        covered.Add($"文本 sink API {sinkApis} 种、打字机/Tween sink API {typewriterApis} 种；S9 规则（string 参数 + 打字机 sink）已启用。");
        covered.Add($"语言配置：{language.Code}（来源 {language.Source}）；未知键不报错。");

        if (assemblies.Any(a => a.Truncated))
        {
            covered.Add("注意：至少一个程序集触发了类型/方法/指令上限，结果可能不完整（见 risks）。");
        }

        notCovered.Add("运行期调用顺序、参数是否为空、选项回显延迟：静态分析无法确认，需 manual 模式实测。");
        notCovered.Add("IL2CPP、加壳/加密/裁剪后的程序集：本适配器没有绕过方案。");
        notCovered.Add("Unity 资源包内的文本（TextAsset/ScriptableObject/本地化表）：当前只扫程序集 IL 与字段类型。");
        notCovered.Add("多语言资源的分层（日文原稿 vs 简中运行时文本）：只按 profile/language 标注，未做跨层配对。");
        notCovered.Add("Plugins/ 之外的第三方运行时插件（BepInEx 插件、原生 DLL）：未分析。");

        // 0.2.49：不再写别款游戏的入口名与实测秒数——按本次实际候选动态生成。
        // 起因：用户给《Mystery Lover 2》（Utage）装补丁后没有剧情朗读，
        // 报告里却还写着 DOText/AnimateText 和“67.7/416.2 秒”，像是在说另一款游戏。
        var knownEntries = scored
            .Where(score => IsKnownTextEntry(score.Facts))
            .Select(score => score.Facts.MethodName)
            .Distinct(StringComparer.Ordinal)
            .Take(5)
            .ToList();

        if (knownEntries.Count > 0)
        {
            manual.Add($"用 manual 模式跑一遍游戏，确认这些入口在剧情里真的被调用：{string.Join("、", knownEntries)}。");
        }
        else
        {
            manual.Add("本游戏没有识别到已知正文入口：用 manual 模式跑一遍，确认候选入口是否真的在剧情里被调用，否则需要人工补入口。");
        }

        manual.Add("确认选项回显事件与时机：静态分析给不出秒数，必要时在插件里加 choice_echo 去重窗口。");
        manual.Add("确认 language 层：同一段文本若有原稿层与运行时层，确认用哪一层做 hash 与朗读。");
        manual.Add("若 Harmony 报 AmbiguousMatchException，按完整签名补参数类型或只保留一个重载。");

        return new CoverageReport
        {
            Covered = covered,
            NotCovered = notCovered,
            ManualTodo = manual,
        };
    }

    private static bool IsKnownTextEntry(UnityMonoMethodFacts facts) =>
        UnityMonoTargets.IsKnownHookMethod(facts.MethodName)
        || MonoTextPatterns.TryUtagePropertyChain(facts.TypeFullName, facts.MethodName, out _);

    private const int MaxControls = 40;
    private const int MaxBindings = 120;

    /// <summary>把扫描到的控件字段转成“给 AI/人工看的控件面”。全部是启发式，结论都带置信度。</summary>
    private static ControlSurfaceReport BuildControlSurface(UnityMonoScanOutcome outcome)
    {
        var report = new ControlSurfaceReport();
        var drafts = new List<ControlDraft>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var assembly in outcome.Assemblies)
        {
            foreach (var typeFacts in assembly.Types.Values)
            {
                if (typeFacts.ControlFields.Count == 0)
                {
                    continue;
                }

                var owner = typeFacts.FullName;
                if (owner.Contains("<>", StringComparison.Ordinal) || owner.Contains('<'))
                {
                    continue;
                }

                foreach (var control in typeFacts.ControlFields)
                {
                    var key = owner + "::" + control.Name;
                    if (!seen.Add(key))
                    {
                        continue;
                    }

                    var label = FindLabel(control, typeFacts.TextFieldNames, out var labelEvidence, out var labelWeight);
                    var handlers = control.Handlers.Take(4).ToList();
                    var confidence = 0.30 + labelWeight;
                    if (handlers.Count > 0)
                    {
                        confidence += 0.20;
                    }

                    confidence += control.Kind is "button" or "toggle" or "dropdown" or "input" ? 0.10 : 0.05;
                    if (owner.Contains("menu", StringComparison.OrdinalIgnoreCase) ||
                        owner.Contains("panel", StringComparison.OrdinalIgnoreCase) ||
                        owner.Contains("choice", StringComparison.OrdinalIgnoreCase) ||
                        owner.Contains("option", StringComparison.OrdinalIgnoreCase) ||
                        owner.Contains("select", StringComparison.OrdinalIgnoreCase) ||
                        owner.Contains("dialog", StringComparison.OrdinalIgnoreCase))
                    {
                        confidence += 0.10;
                    }

                    confidence = Math.Round(Math.Clamp(confidence, 0, 0.95), 2);
                    var action = control.Kind is "button" or "toggle" or "dropdown" or "input" && confidence >= 0.65
                        ? "include"
                        : confidence >= 0.40
                            ? "review"
                            : "record";

                    var evidence = new List<string>
                    {
                        $"字段：{owner}.{control.Name}，类型 {control.TypeFullName}（{control.Kind}）。",
                        label is null
                            ? "未找到可绑定的标签字段：运行期可能由别处赋值，需要人工/运行期确认。"
                            : $"标签候选：{owner}.{label}（同类型文本字段）。{labelEvidence}",
                        handlers.Count == 0
                            ? "未发现 IL 事件绑定：可能由 Inspector/运行时动态绑定，需运行期确认。"
                            : $"IL 事件绑定：{string.Join("、", handlers)}（控件字段 ldfld 之后的 ldftn/ldvirtftn，启发式）。",
                        $"置信度构成：基础 0.30 + 标签 {labelWeight:F2} + 处理器 {(handlers.Count > 0 ? 0.20 : 0)} + 类别/类型命名 = {confidence:F2}。",
                    };

                    drafts.Add(new ControlDraft(owner, control, label, handlers, confidence, action, evidence));
                }
            }
        }

        drafts.Sort((a, b) =>
        {
            var c = b.Confidence.CompareTo(a.Confidence);
            if (c != 0) return c;
            c = string.CompareOrdinal(a.Owner, b.Owner);
            return c != 0 ? c : string.CompareOrdinal(a.Field.Name, b.Field.Name);
        });
        if (drafts.Count > MaxControls)
        {
            drafts.RemoveRange(MaxControls, drafts.Count - MaxControls);
        }

        var index = 0;
        foreach (var draft in drafts)
        {
            index++;
            var fact = new ControlFact
            {
                Id = "ctl-" + index.ToString("D3", CultureInfo.InvariantCulture),
                OwnerType = draft.Owner,
                Member = draft.Field.Name,
                Kind = draft.Field.Kind,
                LabelField = draft.Label,
                LabelSource = draft.Label is null ? "none" : "field",
                Handlers = draft.Handlers,
                Confidence = draft.Confidence,
                SuggestedAction = draft.Action,
                Evidence = draft.Evidence,
            };
            report.Controls.Add(fact);
            report.Navigation.Add(new NavigationCandidate
            {
                ControlId = fact.Id,
                Suggest = fact.SuggestedAction,
                Confidence = fact.Confidence,
                Reason = BuildNavigationReason(fact),
            });

            if (fact.LabelField is not null)
            {
                report.Bindings.Add(new ControlBinding
                {
                    From = fact.Id,
                    To = "label:" + fact.OwnerType + "." + fact.LabelField,
                    Kind = "label",
                    Confidence = fact.Confidence >= 0.7 ? 0.9 : 0.6,
                    Note = "控件可读文本很可能来自同类型文本字段。",
                });
            }

            foreach (var handler in fact.Handlers)
            {
                report.Bindings.Add(new ControlBinding
                {
                    From = fact.Id,
                    To = "handler:" + fact.OwnerType + "." + handler,
                    Kind = "handler",
                    Confidence = 0.7,
                    Note = "IL 静态推断的事件处理方法；运行期复核。",
                });
            }
        }

        AddMenuGroupBindings(report);
        if (report.Bindings.Count > MaxBindings)
        {
            report.Bindings.RemoveRange(MaxBindings, report.Bindings.Count - MaxBindings);
        }

        report.Notes.Add($"共识别 {report.Controls.Count} 个控件字段（上限 {MaxControls}）；kind=selectable 只是可聚焦基类，证据最弱。");
        report.Notes.Add("事件处理器来自 IL 启发式（控件字段之后最近的 ldftn/ldvirtftn），可能误吸收同方法内其它委托；运行期用 manual 模式复核。");
        report.Notes.Add("未推断 Unity Navigation（Selectable.navigation）链：它是运行期序列化数据，静态程序集里通常不可见。");
        report.Notes.Add("导航建议只表示“值得先暴露给读屏”的候选，不代表已经能朗读或能导航；生成补丁后仍需 verify/真机确认。");
        return report;
    }

    private static void AddMenuGroupBindings(ControlSurfaceReport report)
    {
        foreach (var group in report.Controls.GroupBy(c => c.OwnerType, StringComparer.Ordinal))
        {
            var members = group.Take(8).ToList();
            for (var i = 0; i + 1 < members.Count; i++)
            {
                report.Bindings.Add(new ControlBinding
                {
                    From = members[i].Id,
                    To = members[i + 1].Id,
                    Kind = "menu-group",
                    Confidence = 0.4,
                    Note = "同一类型/面板内的相邻控件，可能同属一个菜单或对话框。",
                });
            }
        }
    }

    private static string BuildNavigationReason(ControlFact fact)
    {
        var parts = new List<string>();
        if (fact.Kind is "button" or "toggle" or "dropdown" or "input")
        {
            parts.Add(fact.Kind);
        }

        if (fact.LabelField is not null)
        {
            parts.Add("找到标签字段 " + fact.LabelField);
        }

        if (fact.Handlers.Count > 0)
        {
            parts.Add("有事件处理器 " + string.Join("、", fact.Handlers));
        }

        if (parts.Count == 0)
        {
            parts.Add("只有字段类型证据");
        }

        return string.Join("；", parts) + "；静态推断，运行期需复核。";
    }

    /// <summary>按控件类别挑最像标签的文本字段；挑不出来就返回 null，宁缺毋滥。</summary>
    private static string? FindLabel(
        UnityMonoControlField control,
        IReadOnlyList<string> textFields,
        out string evidence,
        out double weight)
    {
        evidence = "按控件类别 token 匹配。";
        weight = 0.0;
        if (textFields.Count == 0)
        {
            return null;
        }

        var tokens = control.Kind switch
        {
            "button" => new[] { "button", "btn", "choice", "option", "label", "text", "name", "key", "item", "title" },
            "toggle" => new[] { "toggle", "switch", "sound", "label", "text", "name" },
            "slider" => new[] { "slider", "volume", "value", "label", "text", "name" },
            "dropdown" => new[] { "dropdown", "select", "label", "text", "name" },
            "input" => new[] { "input", "field", "label", "text", "name" },
            _ => new[] { "label", "text", "name" },
        };

        var matches = textFields
            .Where(f => tokens.Any(t => f.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (matches.Count == 0)
        {
            if (textFields.Count == 1)
            {
                weight = 0.20;
                evidence = "同类型只有一个文本字段，直接作为标签候选。";
                return textFields[0];
            }

            weight = 0;
            return null;
        }

        // 控件名与字段名同词干时优先（startButton ↔ startLabel）；比“该类型第一个文本字段”可靠得多。
        var stem = Stem(control.Name);
        var stemMatches = matches
            .Where(f => Stem(f).Equals(stem, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (stemMatches.Count == 1)
        {
            weight = 0.25;
            evidence = $"控件名与标签字段名同词干（{control.Name} / {stemMatches[0]}）。";
            return stemMatches[0];
        }

        if (matches.Count == 1)
        {
            weight = 0.25;
            return matches[0];
        }

        weight = 0.18;
        evidence = $"同类型有 {matches.Count} 个候选标签字段（{string.Join("/", matches.Take(4))}），只取首个，需人工确认绑定。";
        return matches[0];
    }

    private static string Stem(string name)
    {
        var suffixes = new[]
        {
            "label", "text", "name", "title", "caption", "button", "btn", "toggle", "switch",
            "slider", "dropdown", "input", "field", "value",
        };
        var result = name;
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var suffix in suffixes)
            {
                if (result.Length > suffix.Length && result.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    result = result[..^suffix.Length];
                    changed = true;
                    break;
                }
            }
        }

        return result;
    }

    private sealed record ControlDraft(
        string Owner,
        UnityMonoControlField Field,
        string? Label,
        List<string> Handlers,
        double Confidence,
        string Action,
        List<string> Evidence);

    private static List<RiskItem> BuildRisks(UnityMonoScanOutcome outcome, UnityMonoLanguage language)
    {
        var risks = new List<RiskItem>
        {
            new()
            {
                Id = "R-001",
                Severity = RiskSeverity.High,
                Description = "静态分析不能证明运行期文本顺序/参数非空；候选入口需要 manual 模式实测。",
                Mitigation = "按 docs/14 默认 manual 模式先跑一局，再切换自动朗读。",
            },
            new()
            {
                Id = "R-002",
                Severity = RiskSeverity.Medium,
                Description = "S9 与类型级 S1 是启发式规则：依赖“string 参数 + 打字机 sink”和同类型 TMP 字段，可能漏掉无 Tween 的打字机实现。",
                Mitigation = "保留未验证清单；用运行期 hook 命中率复核，必要时人工补签名。",
            },
            new()
            {
                Id = "R-003",
                Severity = RiskSeverity.Medium,
                Description = "生成器 HookTargetParser 只接受基础类型参数，plan 的 Target 省略了 TMPro/自定义结构参数；同名重载可能歧义。",
                Mitigation = "Target 用 Type:Method，完整签名写在 Description/Evidence；运行期报歧义时人工指定重载。",
            },
            new()
            {
                Id = "R-004",
                Severity = RiskSeverity.Low,
                Description = "附加程序集读取失败只会跳过并记入 notes，不会让整次分析失败。",
                Mitigation = "查看 coverage/unverified 与 notes，确认目标文本入口是否在跳过的程序集里。",
            },
        };

        if (language.Requested is not null && !language.Recognized)
        {
            risks.Add(new RiskItem
            {
                Id = "R-005",
                Severity = RiskSeverity.Low,
                Description = $"language=\"{language.Requested}\" 未识别，已回退 sc。",
                Mitigation = "改为 sc|tc|ja|en 之一后重跑。",
            });
        }

        if (outcome.Assemblies.Any(a => a.Truncated))
        {
            risks.Add(new RiskItem
            {
                Id = "R-006",
                Severity = RiskSeverity.High,
                Description = "扫描触发类型/方法/指令上限，结果被截断，可能漏掉候选。",
                Mitigation = "缩小到单个程序集或人工指定入口；当前上限见 README。",
            });
        }

        return risks;
    }

    private static List<string> BuildUnverified(UnityMonoScanOutcome outcome, UnityMonoLanguage language)
    {
        var list = new List<string>
        {
            "运行期未实测（本适配器只在只读静态分析阶段；manual/auto 模式由后续运行期步骤验证）。",
            "选项 Choice 的文本来源与回显时机未由 IL 证明。",
            "文本入口的 string 参数是否与显示层一致（多语言/双层文本时），未做跨层配对。",
            "Harmony Postfix 的参数名/类型/顺序需与实际运行程序集一致；生成器会按证据为含字符串参数的钩子接线朗读，但仍以运行期日志 [Speech] 为准。",
        };

        if (!language.WasConfigured)
        {
            list.Add("profile 未显式配置 language，按 docs/14 默认 sc 分析；如需 tc/ja/en 请显式配置。");
        }

        if (outcome.Layout.AdditionalAssemblyPaths.Count > 0)
        {
            list.Add("附加程序集只做同一套规则扫描；未确认它们是否随游戏实际加载。");
        }

        return list;
    }
}

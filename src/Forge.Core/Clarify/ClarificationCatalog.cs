using GalA11yForge.Core.Models;

namespace GalA11yForge.Core.Models;

/// <summary>
/// 澄清问题目录：根据本次分析结果，生成“只有玩家/AI 才知道、静态分析无法确认”的问题，
/// 并把分析已经能探测到的值填进 DetectedValue（明确标注来源，不冒充用户确认）。
/// 问题的 Effect 必须对应真实实现的映射，见 <see cref="ClarificationMerger"/>。
/// </summary>
public static class ClarificationCatalog
{
    public const string EngineConfirmed = "engine-confirmed";
    public const string PureVn = "pure-vn";
    public const string FullKeyboard = "full-keyboard";
    public const string OccupiedKeys = "occupied-keys";
    public const string OccupiedKeysList = "occupied-keys-list";
    public const string VoiceOver = "voice-over";
    public const string AvoidVoicedLines = "avoid-voiced-lines";
    public const string MultiLanguage = "multi-language";
    public const string Qte = "qte";
    public const string QteAssist = "qte-assist";

    /// <summary>构建问题目录（每次 analyze 后可重建；答案由 clarify.json 单独保存，不在这里覆盖）。</summary>
    public static ClarificationSheet Build(AnalysisReport analysis, string slug)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        var detection = analysis.Detection ?? new EngineDetection();
        var keyboard = analysis.Keyboard ?? new KeyboardSurfaceReport();
        var notes = new List<string>();

        var sheet = new ClarificationSheet
        {
            GameSlug = slug,
            EngineFamily = detection.Family ?? "unknown",
            EngineVersion = detection.Version,
            Questions = new List<ClarificationQuestion>
            {
                new()
                {
                    Id = EngineConfirmed,
                    Text = $"我们探测到的引擎是「{DescribeEngine(detection)}」，对吗？",
                    Why = "影响后续所有适配器/生成器选择；探测错会导致整条链走错引擎。",
                    Options = new List<string> { "是", "不是（请说明正确引擎）", "不确定" },
                    DetectedValue = DescribeEngine(detection),
                    DetectedFrom = "01-analyze/detect.json（规则命中与置信度）",
                    DefaultValue = "是",
                    Effect = ClarificationEffect.RecordOnly,
                    Impact = "只记录；若选“不是”，请补充正确引擎，人工换适配器。",
                    ImportantForQuality = false,
                },
                new()
                {
                    Id = PureVn,
                    Text = "这是纯视觉小说吗（基本只有读文本 + 选项，没有探索/战斗/小游戏）？",
                    Why = "纯 VN 可以把生成重点放在正文/选项/回看；非纯 VN 需要额外的人工导航与按键规划。",
                    Options = new List<string> { "是", "否（有探索/战斗/小游戏）", "不确定" },
                    DetectedValue = "未判断（静态分析不识别玩法结构）",
                    DetectedFrom = "无可靠静态证据",
                    DefaultValue = "不确定",
                    Effect = ClarificationEffect.RecordOnly,
                    Impact = "只记录，供报告/下一位 AI 判断工作量；不自动改变生成物。",
                    ImportantForQuality = false,
                },
                new()
                {
                    Id = FullKeyboard,
                    Text = "游戏本身能不能全程只用键盘完成（不依赖鼠标/触摸）？",
                    Why = "决定热键是否与游戏操作冲突，以及是否需要在报告里声明“导航仍依赖鼠标”。",
                    Options = new List<string> { "是（完全键盘可玩）", "否（需要鼠标/触摸）", "不确定" },
                    DetectedValue = keyboard.KeyboardOnlyEvidence
                        ? "静态证据：是（分析发现仅键盘可完成的证据）"
                        : keyboard.Unscannable.Count > 0
                            ? "不确定（有静态不可读的按键来源）"
                            : "不确定（静态分析只能看到部分输入绑定）",
                    DetectedFrom = "analysis.json keyboard（InputManager / keymap / rpy key 等）",
                    DefaultValue = "不确定",
                    Effect = ClarificationEffect.AffectsAnalysis,
                    Impact = "下次 analyze 会写回 keyboard.KeyboardOnlyEvidence，并加入键盘面说明。",
                    ImportantForQuality = true,
                },
                new()
                {
                    Id = OccupiedKeys,
                    Text = "游戏里有没有我们没探测到的按键占用（例如某个功能只能用某键触发）？",
                    Why = "无障碍热键要避开游戏已有按键，否则会抢键；静态扫描读不到运行时改键/原生输入。",
                    Options = new List<string> { "没有额外占用", "有额外占用（请补键名）", "不确定" },
                    DetectedValue = keyboard.OccupiedKeys.Count > 0
                        ? "检测到：" + string.Join("、", keyboard.OccupiedKeys)
                        : "未检测到（不等于没有）",
                    DetectedFrom = "analysis.json keyboard.bindings / engineDefaults",
                    DefaultValue = "不确定",
                    Effect = ClarificationEffect.AffectsAnalysis,
                    Impact = "选“有”时请再答 occupied-keys-list；选“没有”会把该确认写进键盘面说明。",
                    ImportantForQuality = true,
                },
                new()
                {
                    Id = OccupiedKeysList,
                    Text = "如果需要补充按键，请列出（逗号分隔，例如 F5,Enter,G）。",
                    Why = "把玩家已知、静态分析漏掉的按键并进键盘面，后续热键避让与简报都使用它。",
                    Options = new List<string>(),
                    DetectedValue = keyboard.OccupiedKeys.Count > 0
                        ? string.Join(",", keyboard.OccupiedKeys)
                        : null,
                    DetectedFrom = "analysis.json keyboard.occupiedKeys",
                    DefaultValue = null,
                    Effect = ClarificationEffect.AffectsAnalysis,
                    Impact = "会作为 source=user-clarify 的键盘绑定写入 analysis.json，置信度 1.0。",
                    ImportantForQuality = true,
                    NeedsUser = false,
                },
                new()
                {
                    Id = VoiceOver,
                    Text = "游戏有配音吗？",
                    Why = "有配音时，正文朗读可能与配音重复；需要决定是否跳过已配音台词。",
                    Options = new List<string> { "有配音", "无配音", "不确定" },
                    DetectedValue = "未判断（音频资源存在不等于有逐句配音）",
                    DetectedFrom = "无可靠静态证据",
                    DefaultValue = "不确定",
                    Effect = ClarificationEffect.RecordOnly,
                    Impact = "只记录，供报告与人工决策；不自动改生成物。",
                    ImportantForQuality = true,
                },
                new()
                {
                    Id = AvoidVoicedLines,
                    Text = "需要避开已配音的剧情台词、只朗读未配音文本吗？",
                    Why = "避免“配音 + TTS”双重朗读；这通常需要逐句配音元数据，工具目前不能自动判断。",
                    Options = new List<string> { "需要避开", "不需要（全部朗读）", "不确定" },
                    DetectedValue = "未判断（缺少逐句配音元数据）",
                    DetectedFrom = "无可靠静态证据",
                    DefaultValue = "不确定",
                    Effect = ClarificationEffect.RecordOnly,
                    Impact = "只记录；若选“需要避开”，plan 会生成人工待办说明需要人工/额外数据。",
                    ImportantForQuality = true,
                },
                new()
                {
                    Id = MultiLanguage,
                    Text = "游戏存在多语言切换吗？",
                    Why = "多语言会影响文本语料/字体/朗读范围；静态分析目前只把它记成待确认。",
                    Options = new List<string> { "有多语言", "只有一种语言", "不确定" },
                    DetectedValue = "未判断（未扫描语言切换资源）",
                    DetectedFrom = "无可靠静态证据",
                    DefaultValue = "不确定",
                    Effect = ClarificationEffect.RecordOnly,
                    Impact = "只记录，供报告与人工决策。",
                    ImportantForQuality = false,
                },
                new()
                {
                    Id = Qte,
                    Text = "游戏存在需要快速反应的环节（QTE、限时选项等）吗？",
                    Why = "读屏朗读会占用时间，QTE 可能无法完成；需要提前列入人工待办。",
                    Options = new List<string> { "有快速反应环节", "没有", "不确定" },
                    DetectedValue = "未判断（静态分析不识别限时交互）",
                    DetectedFrom = "无可靠静态证据",
                    DefaultValue = "不确定",
                    Effect = ClarificationEffect.ManualTodo,
                    Impact = "选“有”会写入 plan.json manualTodo，如实说明工具不能自动降低难度。",
                    ImportantForQuality = true,
                },
                new()
                {
                    Id = QteAssist,
                    Text = "需要对快速反应环节做难度降低吗？",
                    Why = "工具不能修改游戏内规则；只能列出人工方案（改配置/外挂脚本/替代操作）。",
                    Options = new List<string> { "需要降低难度（人工处理）", "不需要", "不确定" },
                    DetectedValue = "未判断",
                    DetectedFrom = "无可靠静态证据",
                    DefaultValue = "不确定",
                    Effect = ClarificationEffect.ManualTodo,
                    Impact = "选“需要”会写入人工待办；本工具不承诺自动降难度。",
                    ImportantForQuality = true,
                },
            },
        };

        notes.Add("答案存在 games/<slug>/clarify.json；不确定的答案不会被当成确认。");
        notes.Add("标 AffectsAnalysis 的答案会在下次 analyze 时合并；标 ManualTodo 的会出现在 plan 的人工待办里。");
        sheet.DerivedNotes = notes;

        // 保守默认值单独记录（source=default、Confirmed=false）：让 AI/人看到“现在用的是什么假设”，
        // 又不会被后续 analyze/plan 当成用户确认。
        foreach (var question in sheet.Questions)
        {
            if (!string.IsNullOrWhiteSpace(question.DefaultValue))
            {
                sheet.Answers[question.Id] = new ClarificationAnswer
                {
                    Value = question.DefaultValue!,
                    Source = "default",
                    Confirmed = false,
                };
            }
        }

        return sheet;
    }

    private static string DescribeEngine(EngineDetection detection)
    {
        var family = string.IsNullOrWhiteSpace(detection.Family) ? "unknown" : detection.Family;
        var version = string.IsNullOrWhiteSpace(detection.Version) ? "版本未识别" : detection.Version;
        return $"{family} {version}（置信度 {detection.Confidence:P0}）";
    }
}

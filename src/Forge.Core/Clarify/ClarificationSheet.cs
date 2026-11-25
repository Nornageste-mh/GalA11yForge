namespace GalA11yForge.Core.Models;

/// <summary>
/// 一条澄清问题的影响类型。工具只实现真实生效的映射：
/// - RecordOnly：只记录，供报告/下一位 AI 参考，不改变任何生成物；
/// - AffectsAnalysis：下次 analyze 时合并进 analysis.json（例如用户补充的按键占用、纯 VN 判断）；
/// - AffectsPlan：plan 阶段用于调整人工待办/生成设置或提示；
/// - ManualTodo：无法自动处理，进入 plan.json 的人工待办（例如 QTE 降难度）。
/// 工具不能承诺“降低 QTE 难度”这类游戏内改动，只能如实给出人工待办。
/// </summary>
public enum ClarificationEffect
{
    RecordOnly = 0,
    AffectsAnalysis = 1,
    AffectsPlan = 2,
    ManualTodo = 3,
}

/// <summary>一条给用户/AI 的澄清问题。</summary>
public sealed class ClarificationQuestion
{
    /// <summary>稳定 id（clarify.json 的 answers 键），例如 engine-confirmed / full-keyboard。</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>直接问用户的话。</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>为什么问：这条答案会影响哪个结论/产物。</summary>
    public string Why { get; set; } = string.Empty;

    /// <summary>可选答案（第一个通常是保守/默认项）。</summary>
    public List<string> Options { get; set; } = new();

    /// <summary>分析已经自动探测到的值（可能为空/“不确定”）。</summary>
    public string? DetectedValue { get; set; }

    /// <summary>自动值的来源与置信度说明，例如“analysis.keyboard（静态只读到 InputManager）”。</summary>
    public string? DetectedFrom { get; set; }

    /// <summary>保守默认答案；用户未回答时使用，不能当作用户确认。</summary>
    public string? DefaultValue { get; set; }

    /// <summary>影响类型。</summary>
    public ClarificationEffect Effect { get; set; } = ClarificationEffect.RecordOnly;

    /// <summary>对用户可读的影响说明（例如“会合并进键盘面，避免热键冲突”）。</summary>
    public string? Impact { get; set; }

    /// <summary>未回答时是否值得在 plan 里提示（不阻塞，只提醒质量缺口）。</summary>
    public bool ImportantForQuality { get; set; }

    /// <summary>是否一定需要用户确认（自动值不能直接当用户答案）。</summary>
    public bool NeedsUser { get; set; } = true;
}

/// <summary>一条已记录的答案。</summary>
public sealed class ClarificationAnswer
{
    /// <summary>答案值；自由文本问题可为空字符串（未回答）。</summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>来源：user（用户/AI 明确回答）、default（保守默认）、detected（仅自动探测，未确认）。</summary>
    public string Source { get; set; } = "user";

    /// <summary>是否为用户/AI 明确确认过（默认值与纯探测值都是 false）。</summary>
    public bool Confirmed { get; set; }

    public string? Note { get; set; }

    public DateTimeOffset AnsweredAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// 某一游戏的“澄清表”（games/&lt;slug&gt;/clarify.json）。
/// 它不替代 analysis/plan，而是把只有玩家/AI 才知道、静态分析无法确认的信息固定下来，
/// 让下一轮 analyze/plan 直接复用，减少重复询问与重复逆向。
/// </summary>
public sealed class ClarificationSheet
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public string GameSlug { get; set; } = string.Empty;

    public string EngineFamily { get; set; } = "unknown";

    public string? EngineVersion { get; set; }

    /// <summary>本次问题目录（每次 analyze 后可重建；答案独立保存）。</summary>
    public List<ClarificationQuestion> Questions { get; set; } = new();

    /// <summary>问题 id → 答案（大小写不敏感）。</summary>
    public Dictionary<string, ClarificationAnswer> Answers { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>由已回答内容派生、可写进报告的说明（例如“用户确认有配音且需避开配音台词”）。</summary>
    public List<string> DerivedNotes { get; set; } = new();

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public bool IsAnswered(string questionId)
        => Answers.TryGetValue(questionId, out var answer) && answer.Confirmed;
}

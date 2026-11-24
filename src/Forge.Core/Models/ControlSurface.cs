namespace GalA11yForge.Core.Models;

/// <summary>
/// 静态分析得到的“控件面”：哪些控件存在、标签可能来自哪个字段、事件接到哪个方法、
/// 以及哪些控件值得进入屏幕阅读器导航。全部是启发式推断，置信度随证据强弱变化。
/// </summary>
public sealed class ControlSurfaceReport
{
    /// <summary>识别到的控件（Button/Toggle/Slider/Dropdown/Scrollbar/Input 等字段）。</summary>
    public List<ControlFact> Controls { get; set; } = new();

    /// <summary>控件与标签、事件处理函数、同组控件之间的关系。</summary>
    public List<ControlBinding> Bindings { get; set; } = new();

    /// <summary>导航候选：按置信度排序，供人工/AI 决定先补哪个控件。</summary>
    public List<NavigationCandidate> Navigation { get; set; } = new();

    /// <summary>本节的边界与人工复核提示。</summary>
    public List<string> Notes { get; set; } = new();
}

/// <summary>单个 UI 控件的事实。</summary>
public sealed class ControlFact
{
    /// <summary>稳定 Id（ctl-001…），供简报与 tuning 引用。</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>控件所属类型全名，例如 <c>FakeGame.FakeMenuPanel</c>。</summary>
    public string OwnerType { get; set; } = string.Empty;

    /// <summary>字段名，例如 <c>startButton</c>。</summary>
    public string Member { get; set; } = string.Empty;

    /// <summary>button / toggle / slider / dropdown / scrollbar / input / selectable。</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>最可能给这个控件提供可读文本的字段名；没有证据时为 null。</summary>
    public string? LabelField { get; set; }

    /// <summary>标签来源：field（同类型文本字段）/ none。</summary>
    public string LabelSource { get; set; } = "none";

    /// <summary>通过 AddListener/事件绑定到该控件的处理方法（IL 静态推断）。</summary>
    public List<string> Handlers { get; set; } = new();

    /// <summary>0–1 的启发式置信度。</summary>
    public double Confidence { get; set; }

    /// <summary>建议动作：include（纳入导航）/ review（人工确认）/ record（仅记录）。</summary>
    public string SuggestedAction { get; set; } = "record";

    /// <summary>判定依据（给 AI 与人工复核用）。</summary>
    public List<string> Evidence { get; set; } = new();
}

/// <summary>控件之间/控件与标签、处理器之间的绑定边。</summary>
public sealed class ControlBinding
{
    public string From { get; set; } = string.Empty;

    public string To { get; set; } = string.Empty;

    /// <summary>label / handler / menu-group / sibling。</summary>
    public string Kind { get; set; } = string.Empty;

    public double Confidence { get; set; }

    public string? Note { get; set; }
}

/// <summary>导航建议项（指向 ControlFact.Id）。</summary>
public sealed class NavigationCandidate
{
    public string ControlId { get; set; } = string.Empty;

    public string Suggest { get; set; } = "record";

    public double Confidence { get; set; }

    public string Reason { get; set; } = string.Empty;
}

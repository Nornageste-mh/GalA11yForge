namespace GalA11yForge.Core.Models;

/// <summary>分析结果（01-analyze/analysis.json）。必须带 coverage 与 unverified，报告侧据此生成覆盖声明。</summary>
public sealed class AnalysisReport
{
    public int SchemaVersion { get; set; } = 1;

    public string? GamePath { get; set; }

    public EngineDetection Detection { get; set; } = new();

    public List<TextCandidate> Candidates { get; set; } = new();

    public CoverageReport Coverage { get; set; } = new();

    /// <summary>
    /// 控件面（按钮/开关/滑条等）：静态启发式，可能为空；只用于给 AI 与人工的简报，
    /// 不能当作“已经能朗读/能导航”的证据。
    /// </summary>
    public ControlSurfaceReport ControlSurface { get; set; } = new();

    /// <summary>静态分析得到的键盘占用面（跨引擎；无法静态读取的来源进 Unscannable）。</summary>
    public KeyboardSurfaceReport Keyboard { get; set; } = new();

    public List<RiskItem> Risks { get; set; } = new();

    /// <summary>未验证项：没有实测证据、不能当作已通过的结论。</summary>
    public List<string> Unverified { get; set; } = new();
}


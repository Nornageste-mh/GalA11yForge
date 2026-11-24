namespace GalA11yForge.Core.Models;

/// <summary>
/// 静态分析得到的“键盘面”：游戏从哪些来源绑定了哪些键、哪些键被引擎或游戏占用，
/// 以及哪些来源静态不可读（需要运行期探测）。全部是启发式推断，用于选择不冲突的
/// 无障碍热键，并告诉 AI/人工“这台游戏里已有键盘操作长什么样”。
/// </summary>
public sealed class KeyboardSurfaceReport
{
    /// <summary>具体按键绑定（键名规范化后，例如 F5 / Enter / KeyPad8 / Tab）。</summary>
    public List<KeyboardBinding> Bindings { get; set; } = new();

    /// <summary>按引擎/来源汇总的占用键集合（排序、去重），给热键选择用。</summary>
    public List<string> OccupiedKeys { get; set; } = new();

    /// <summary>引擎默认键位（例如 Ren'Py 的方向键/Enter/Esc；不是游戏自定义绑定）。</summary>
    public List<string> EngineDefaults { get; set; } = new();

    /// <summary>静态不可读的来源（加密脚本/IL2CPP 方法体/原生 exe 等），需要运行期探测。</summary>
    public List<KeyboardUnscannable> Unscannable { get; set; } = new();

    /// <summary>是否检测到“仅键盘可完成”的明确证据；没有证据时保持 false。</summary>
    public bool KeyboardOnlyEvidence { get; set; }

    /// <summary>本节的边界与人工复核提示。</summary>
    public List<string> Notes { get; set; } = new();

    /// <summary>刷新 <see cref="OccupiedKeys"/>（各绑定 Key 去重排序）。</summary>
    public void RebuildOccupiedKeys()
    {
        OccupiedKeys = Bindings
            .Select(b => b.Key)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

/// <summary>一条按键绑定。</summary>
public sealed class KeyboardBinding
{
    /// <summary>规范化键名，例如 F5、Enter、Tab、KeyPad8、MouseLeft。</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>动作/含义，例如 skip、backlog、menu、choice-up、toggle-a11y。</summary>
    public string Action { get; set; } = "unknown";

    /// <summary>来源：engine-default / input-manager / input-actions / rewrite-rewired / il-keycode / rpy-key / keyconfig / js-keydown / ks-tag / unscannable。</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>证据文件或符号；静态来源尽量给相对路径。</summary>
    public string? EvidencePath { get; set; }

    /// <summary>0–1 的启发式置信度。</summary>
    public double Confidence { get; set; } = 0.5;

    /// <summary>补充说明（例如“引擎默认，可被游戏覆盖”“IL 常量推断”）。</summary>
    public string? Note { get; set; }
}

/// <summary>静态不可读的键盘来源。</summary>
public sealed class KeyboardUnscannable
{
    /// <summary>来源描述，例如 “IL2CPP 方法体（dump.cs 无 IL）”/“加密 JS”/“原生 exe”。</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>不可读原因。</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>建议的替代路径：运行期按键探测 / 文档人工确认 / 不支持。</summary>
    public string SuggestedAction { get; set; } = "runtime-probe";
}

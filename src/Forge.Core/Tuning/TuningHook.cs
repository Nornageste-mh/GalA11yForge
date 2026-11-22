namespace GalA11yForge.Core.Tuning;

/// <summary>tuning.json 里追加的一个钩子。</summary>
public sealed class TuningHook
{
    /// <summary>必填，"命名空间.类型:方法"，例 "Game.Text:SetText"。不能带程序集前缀或参数。</summary>
    public string Target { get; set; } = string.Empty;

    /// <summary>
    /// 必填，Cecil 风格完整签名，例 "System.Void Game.Scenario:SetText(System.String text)"。
    /// 生成器从「完整签名（Cecil）：」这段文本里解析参数类型，不要改格式。
    /// </summary>
    public string Signature { get; set; } = string.Empty;

    /// <summary>可选的人类可读说明（当前 v1 只用于日志展示，不进入生成代码）。</summary>
    public string? Description { get; set; }
}

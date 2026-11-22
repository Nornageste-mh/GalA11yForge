namespace GalA11yForge.Core.Tuning;

/// <summary>指定哪个补丁点作为主朗读出口。</summary>
public sealed class TuningMainHook
{
    /// <summary>补丁点 Id（与 PatchPoint.Id 一致）。与 Target 二选一；都填时 PointId 优先。</summary>
    public string? PointId { get; set; }

    /// <summary>补丁点 Target（与 PatchPoint.Target 完全一致）。例 "Game.Text:SetText"。</summary>
    public string? Target { get; set; }
}

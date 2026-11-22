using System.Text.Json.Serialization;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Core.Tuning;

/// <summary>tuning.json 应用到 plan 之后的摘要（会写进 plan.json 的 Tuning 字段）。</summary>
public sealed class TuningApplication
{
    /// <summary>来源文件（工作区相对路径，例 games/sample-game/tuning.json）。</summary>
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>被设为主朗读出口的补丁点 Id；没有指定 mainHook 时为 null。</summary>
    public string? MainHookPointId { get; set; }

    /// <summary>addHooks 生成的补丁点 Id（tuning_001…），顺序与 tuning.json 一致。</summary>
    public List<string> AddedPointIds { get; set; } = new();

    /// <summary>dropPoints 实际删掉的补丁点 Id。</summary>
    public List<string> DroppedPointIds { get; set; } = new();

    /// <summary>不阻断生成但有信息量的提示，例如 dropPoints 里不存在的 id。</summary>
    public List<string> Warnings { get; set; } = new();

    /// <summary>
    /// 应用 tuning 之后的新 plan。契约 §3 的 Apply 返回值只带摘要，
    /// 该属性承载新 plan（不参与 JSON 序列化，避免 plan.json 里重复一大段）。
    /// </summary>
    [JsonIgnore]
    public PatchPlan? AppliedPlan { get; set; }
}

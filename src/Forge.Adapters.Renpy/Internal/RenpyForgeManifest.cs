using System.Text.Json.Serialization;

namespace GalA11yForge.Adapters.Renpy.Internal;

/// <summary>
/// <c>forge.manifest.json</c>：Ren'Py 生成路径的写盘账本，与 UnityMono 生成器同族。
///
/// <para>
/// 用途（0.2.87 F1）：1) CLI <c>--reuse</c> 用 <c>planFingerprint</c> 判断生成后计划是否变过；
/// 2) 非 <c>--reuse</c> 生成前用文件 SHA256 判断生成物是否被手改，避免静默覆盖。
/// 字段名必须与 <c>GalA11yForge.Core.Generation.GenerationGuard.Inspect</c> 读取的一致：
/// 顶层 <c>planFingerprint</c>，以及 <c>files[].path</c> / <c>files[].sha256</c>（camelCase）。
/// </para>
///
/// <para>
/// 与 <c>a11y_manifest.json</c> 的分工：后者是给卸载/部署用的 9 个内容文件清单（snake_case，
/// 不含本工具生成的清单文件）；本账本额外把 <c>a11y_manifest.json</c> 与 <c>deploy_plan.json</c>
/// 也纳入哈希，但不含自身（与 Unity 生成器“files 不含 manifest 自身”一致）。
/// 本账本只留在生成目录，不进入 deploy_plan 的复制步骤，不会写进游戏目录。
/// </para>
/// </summary>
internal sealed class RenpyForgeManifest
{
    public const int CurrentSchemaVersion = 1;

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>生成器标识；Ren'Py 覆盖层方案用 <c>renpy-overlay</c>，便于 CLI/诊断区分引擎。</summary>
    [JsonPropertyName("generator")]
    public string Generator { get; set; } = RenpyOverlayCatalog.ForgeManifestGenerator;

    [JsonPropertyName("generatorVersion")]
    public string GeneratorVersion { get; set; } = RenpyAdapter.AdapterVersion;

    [JsonPropertyName("gameSlug")]
    public string GameSlug { get; set; } = string.Empty;

    [JsonPropertyName("engine")]
    public string Engine { get; set; } = RenpyAdapter.EngineId;

    [JsonPropertyName("patchVersion")]
    public string PatchVersion { get; set; } = string.Empty;

    [JsonPropertyName("createdAt")]
    public string CreatedAt { get; set; } = string.Empty;

    /// <summary>
    /// 生成时 plan 的规范化指纹（<c>GalA11yForge.Core.Generation.PlanFingerprint.Compute</c>）。
    /// CLI 的 <c>--reuse</c> 把它与当前 plan 的指纹比较；不等即 E_GENERATE_STALE。
    /// </summary>
    [JsonPropertyName("planFingerprint")]
    public string PlanFingerprint { get; set; } = string.Empty;

    /// <summary>不含本账本自身，按 path 序数排序（稳定输出，跨进程字节一致）。</summary>
    [JsonPropertyName("files")]
    public List<RenpyForgeManifestFile> Files { get; set; } = new();
}

internal sealed class RenpyForgeManifestFile
{
    /// <summary>相对生成目录的路径，'/' 分隔，例如 game/a11y_platform/00_contract.rpy。</summary>
    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    /// <summary>磁盘实测的 SHA256（小写 hex，与 GenerationGuard 的比较口径一致）。</summary>
    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    /// <summary>ArtifactKind 的 snake_case 文本（script/documentation/config/...），与 Unity manifest 同口径。</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "other";

    /// <summary>可选：内容文件在覆盖层里的角色（contract/speech/... 或 manifest/deploy-plan）。</summary>
    [JsonPropertyName("role")]
    public string? Role { get; set; }

    [JsonPropertyName("bytes")]
    public long Bytes { get; set; }
}

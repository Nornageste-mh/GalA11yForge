using System.Text.Json;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Serialization;

namespace GalA11yForge.Adapters.Il2Cpp.Internal;

/// <summary>
/// <c>forge.manifest.json</c>：IL2CPP 生成器的写盘账本（与 Unity Mono 的 GeneratorManifest 同一 schema）。
///
/// <para>
/// Unity Mono / Ren'Py / RPG Maker / Tyrano 的生成器都会写这个文件，只有 IL2CPP 以前不写，
/// 导致 <c>generate/build --reuse</c> 对 IL2CPP 恒 E_GENERATE_STALE，旧版本残留的
/// <c>Hooks/Hook_00N.cs</c> 也永远不会被清理。这里补齐：
/// 1) 记录本次写了哪些文件及其 sha256（<see cref="GalA11yForge.Core.Generation.GenerationGuard"/> 用它判断
///    生成物有没有被用户改过）；2) 重复生成时只清理「上次是本生成器写的、这次不再输出」的文件，
///    绝不删 <c>Hooks/User/**</c> 与用户自己的文件。
/// </para>
/// </summary>
internal sealed class Il2CppManifest
{
    public const string FileName = "forge.manifest.json";
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public string Generator { get; set; } = "unity_il2cpp";

    public string GeneratorVersion { get; set; } = string.Empty;

    public string FrameworkFingerprint { get; set; } = string.Empty;

    public string GameSlug { get; set; } = string.Empty;

    public string Namespace { get; set; } = string.Empty;

    public string PluginGuid { get; set; } = string.Empty;

    public string PluginVersion { get; set; } = string.Empty;

    public string Engine { get; set; } = "unity_il2cpp";

    /// <summary>生成时 plan 的规范化指纹；CLI --reuse 据此判断计划是否在生成后变过。</summary>
    public string? PlanFingerprint { get; set; }

    /// <summary>不含 manifest 自身，按 path 序数排序。</summary>
    public List<Il2CppManifestFile> Files { get; set; } = new();

    public static Il2CppManifest? TryRead(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(path);
            return ForgeJson.Deserialize<Il2CppManifest>(json);
        }
        catch (JsonException)
        {
            // 旧版本/手改坏的 manifest 不影响生成：当成“没有账本”，只覆盖不清理。
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}

internal sealed class Il2CppManifestFile
{
    public string Path { get; set; } = string.Empty;

    public string Sha256 { get; set; } = string.Empty;

    public ArtifactKind Kind { get; set; } = ArtifactKind.Other;
}

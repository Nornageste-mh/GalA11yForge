using System.Text.Json;
using System.Text.Json.Nodes;
using GalA11yForge.Core.Generation;
using GalA11yForge.Generators;

namespace GalA11yForge.Generators.Tests;

/// <summary>
/// 0.2.87 F1：manifest 必须记录 plan 指纹（CLI 的 --reuse 靠它判 E_GENERATE_STALE）；
/// 同时校验生成工程 README 的「AI 改造指南」与第三方许可文案。
/// </summary>
public sealed class ManifestFingerprintTests : GeneratorTestBase
{
    private static JsonDocument ReadJson(string path) => JsonDocument.Parse(ReadText(path));

    private static string ManifestPath(string outDir) => Path.Combine(outDir, "forge.manifest.json");

    private static string? FingerprintOf(string outDir)
    {
        using var manifest = ReadJson(ManifestPath(outDir));
        return manifest.RootElement.TryGetProperty("planFingerprint", out var value) ? value.GetString() : null;
    }

    [Fact]
    public async Task Manifest_carries_core_computed_plan_fingerprint()
    {
        var plan = SamplePlans.Create();

        var result = await CreateGenerator().GenerateAsync(Context(), plan, OutDir);

        Assert.True(result.Ok, result.Error?.Message);
        var expected = PlanFingerprint.Compute(plan);
        var actual = FingerprintOf(OutDir);
        Assert.Equal(expected, actual);
        Assert.Equal(64, actual!.Length);
        Assert.Matches("^[0-9a-f]{64}$", actual);
    }

    [Fact]
    public async Task Same_plan_generates_same_fingerprint()
    {
        var plan = SamplePlans.Create();
        var firstDir = Path.Combine(Workspace, "first");
        var secondDir = Path.Combine(Workspace, "second");

        var first = await CreateGenerator().GenerateAsync(Context(), plan, firstDir);
        var second = await CreateGenerator().GenerateAsync(Context(), plan, secondDir);

        Assert.True(first.Ok, first.Error?.Message);
        Assert.True(second.Ok, second.Error?.Message);
        Assert.Equal(FingerprintOf(firstDir), FingerprintOf(secondDir));
    }

    [Fact]
    public async Task Plan_changes_change_the_manifest_fingerprint()
    {
        var baseline = SamplePlans.Create();
        var changedConfidence = SamplePlans.Create();
        changedConfidence.PatchPoints[0].Confidence = 0.95;
        var changedPrimary = SamplePlans.Create();
        changedPrimary.PatchPoints[0].IsPrimary = true;

        var baselineDir = Path.Combine(Workspace, "baseline");
        var confidenceDir = Path.Combine(Workspace, "confidence");
        var primaryDir = Path.Combine(Workspace, "primary");

        foreach (var (plan, dir) in new[] { (baseline, baselineDir), (changedConfidence, confidenceDir), (changedPrimary, primaryDir) })
        {
            var result = await CreateGenerator().GenerateAsync(Context(), plan, dir);
            Assert.True(result.Ok, result.Error?.Message);
        }

        var baselinePrint = FingerprintOf(baselineDir);
        Assert.NotNull(baselinePrint);
        Assert.NotEqual(baselinePrint, FingerprintOf(confidenceDir));
        Assert.NotEqual(baselinePrint, FingerprintOf(primaryDir));
    }

    [Fact]
    public async Task Old_manifest_without_fingerprint_can_be_regenerated()
    {
        var plan = SamplePlans.Create();
        Assert.True((await CreateGenerator().GenerateAsync(Context(), plan, OutDir)).Ok);

        // 模拟 0.2.86 生成的旧账本：去掉 planFingerprint 字段后仍然允许覆盖重生成。
        var manifestPath = ManifestPath(OutDir);
        var node = JsonNode.Parse(ReadText(manifestPath))!.AsObject();
        Assert.True(node.Remove("planFingerprint"));
        File.WriteAllText(manifestPath, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        var regenerated = await CreateGenerator().GenerateAsync(Context(), plan, OutDir);

        Assert.True(regenerated.Ok, regenerated.Error?.Message);
        using var manifest = ReadJson(manifestPath);
        Assert.Equal(PlanFingerprint.Compute(plan), manifest.RootElement.GetProperty("planFingerprint").GetString());
    }

    [Fact]
    public async Task Profile_exposes_camel_case_primary_hook_point_id()
    {
        var plan = SamplePlans.Create();

        var result = await CreateGenerator().GenerateAsync(Context(), plan, OutDir);

        Assert.True(result.Ok, result.Error?.Message);
        var profileText = ReadText(Path.Combine(OutDir, "profile.json"));
        Assert.Contains("\"primaryHookPointId\"", profileText);
        using var profile = ReadJson(Path.Combine(OutDir, "profile.json"));
        Assert.Equal(
            "dialogue-set-text",
            profile.RootElement.GetProperty("settings").GetProperty("primaryHookPointId").GetString());
    }

    [Fact]
    public async Task Readme_contains_ai_remodel_guide()
    {
        var result = await CreateGenerator().GenerateAsync(Context(), SamplePlans.Create(), OutDir);

        Assert.True(result.Ok, result.Error?.Message);
        var readme = ReadText(Path.Combine(OutDir, "README.md"));
        Assert.Contains("## AI 改造指南", readme);
        Assert.Contains("tuning.json", readme);
        Assert.Contains("mainHook", readme);
        Assert.Contains("app\\forge.exe build --reuse", readme);
        Assert.Contains("app\\forge.exe install", readme);
        Assert.Contains("app\\forge.exe diagnose", readme);
        Assert.Contains("REPAIR.md", readme);
        Assert.Contains("backup/generate-edits/", readme);
        Assert.Contains("E_GENERATE_EDITS", readme);
        Assert.Contains("E_GENERATE_STALE", readme);
        Assert.Contains("--force", readme);
        // 不再教“构建/安装要手动”，也不再有“不要改生成代码”的禁止语。
        Assert.DoesNotContain("不做**；构建要你手动跑脚本", readme);
        Assert.DoesNotContain("不要盲改生成文件", readme);
        Assert.DoesNotContain("不要自行修改生成的代码", readme);
    }

    [Fact]
    public async Task Generated_docs_state_bepinex5_is_mit()
    {
        var result = await CreateGenerator().GenerateAsync(Context(), SamplePlans.Create(), OutDir);

        Assert.True(result.Ok, result.Error?.Message);

        var readme = ReadText(Path.Combine(OutDir, "README.md"));
        Assert.Contains("BepInEx 5.x 本体：MIT", readme);
        Assert.DoesNotContain("BepInEx 5.x：LGPL-2.1", readme);
        Assert.Contains("UnityDoorstop", readme);
        Assert.Contains("HarmonyX：MIT", readme);

        var notice = ReadText(Path.Combine(OutDir, "NOTICE.md"));
        Assert.Contains("| BepInEx 5.4.x（本体） | MIT |", notice);
        Assert.DoesNotContain("| BepInEx 5.4.x | LGPL-2.1 |", notice);
        Assert.Contains("| UnityDoorstop（BepInEx 5 包内 winhttp.dll） | LGPL-2.1 |", notice);

        var installGuide = ReadText(Path.Combine(OutDir, "安装说明.md"));
        Assert.Contains("BepInEx 5 本体采用 MIT", installGuide);
        Assert.Contains("LGPL-2.1", installGuide);
        Assert.DoesNotContain("BepInEx 5 采用 LGPL-2.1", installGuide);
    }
}

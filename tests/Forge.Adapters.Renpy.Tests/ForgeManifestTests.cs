using System.Security.Cryptography;
using System.Text.Json;
using GalA11yForge.Adapters.Renpy.Internal;
using GalA11yForge.Core.Generation;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Adapters.Renpy.Tests;

/// <summary>
/// 0.2.87 F1：Ren'Py 生成路径也要写 <c>forge.manifest.json</c> 账本。
/// 没有它，CLI 的 <c>--reuse</c> 必报 E_GENERATE_STALE，非 <c>--reuse</c> 时用户手改文件会被静默覆盖。
/// 这里直接对着 Core 的 <see cref="GenerationGuard"/> 验证账本契约（不假设 CLI 实现细节）。
/// </summary>
public sealed class ForgeManifestTests
{
    private readonly RenpyAdapter _adapter = new();

    [Fact]
    public async Task ForgeManifest_RecordsPlanFingerprintAndEveryFileHash()
    {
        using var fixture = new RenpyFixture("8.5");
        var context = fixture.Context();
        var plan = await PlanAsync(context);

        var result = await _adapter.GenerateAsync(context, plan, fixture.GeneratedDirectory, CancellationToken.None);

        Assert.True(result.Ok, result.Error?.Message);
        var generation = result.Value!;
        Assert.Equal(12, generation.Artifacts.Count);
        Assert.Contains(generation.Artifacts, a => a.RelativePath == RenpyOverlayCatalog.ForgeManifestFileName);
        Assert.Equal(12, Directory.GetFiles(generation.ProjectDirectory, "*", SearchOption.AllDirectories).Length);

        var doc = ReadManifest(generation.ProjectDirectory);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("renpy-overlay", root.GetProperty("generator").GetString());
        Assert.Equal("0.1.0.0", root.GetProperty("generatorVersion").GetString());
        Assert.Equal("synthetic-gal", root.GetProperty("gameSlug").GetString());
        Assert.Equal("renpy", root.GetProperty("engine").GetString());
        Assert.Equal("0.2.0.1", root.GetProperty("patchVersion").GetString());

        var fingerprint = root.GetProperty("planFingerprint").GetString()!;
        Assert.Equal(PlanFingerprint.Compute(plan), fingerprint);
        Assert.Matches("^[0-9a-f]{64}$", fingerprint);

        var files = root.GetProperty("files").EnumerateArray().ToList();
        Assert.Equal(9 + 2, files.Count);
        var paths = files.Select(f => f.GetProperty("path").GetString()!).ToList();
        Assert.Equal(paths.OrderBy(p => p, StringComparer.Ordinal), paths);
        Assert.Contains("a11y_manifest.json", paths);
        Assert.Contains("deploy_plan.json", paths);
        Assert.DoesNotContain(RenpyOverlayCatalog.ForgeManifestFileName, paths);

        foreach (var file in files)
        {
            var relative = file.GetProperty("path").GetString()!;
            var path = Path.Combine(generation.ProjectDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
            var bytes = File.ReadAllBytes(path);
            Assert.Equal(Sha256(bytes), file.GetProperty("sha256").GetString());
            Assert.Equal(bytes.LongLength, file.GetProperty("bytes").GetInt64());
        }
    }

    [Fact]
    public async Task ForgeManifest_IsCleanForGenerationGuardAfterFreshGenerate()
    {
        using var fixture = new RenpyFixture("6.99");
        var context = fixture.Context();
        var plan = await PlanAsync(context);
        var result = await _adapter.GenerateAsync(context, plan, fixture.GeneratedDirectory, CancellationToken.None);
        Assert.True(result.Ok, result.Error?.Message);

        var guard = GenerationGuard.Inspect(result.Value!.ProjectDirectory);

        Assert.True(guard.DirectoryExists);
        Assert.True(guard.ManifestExists);
        Assert.Equal(PlanFingerprint.Compute(plan), guard.ManifestPlanFingerprint);
        Assert.False(guard.HasEdits);
        Assert.Empty(guard.EditedFiles);
        Assert.Empty(guard.MissingFiles);
    }

    [Fact]
    public async Task ForgeManifest_EditedGeneratedFile_IsReportedAndBackedUp()
    {
        using var fixture = new RenpyFixture("8.5");
        var context = fixture.Context();
        var plan = await PlanAsync(context);
        var result = await _adapter.GenerateAsync(context, plan, fixture.GeneratedDirectory, CancellationToken.None);
        Assert.True(result.Ok, result.Error?.Message);

        const string relative = "game/a11y_platform/02_dialogue.rpy";
        var editedPath = Path.Combine(result.Value!.ProjectDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
        var editedBytes = File.ReadAllBytes(editedPath).Concat("// 用户手改：在对话后加自己的语音逻辑\n"u8.ToArray()).ToArray();
        File.WriteAllBytes(editedPath, editedBytes);

        var guard = GenerationGuard.Inspect(result.Value.ProjectDirectory);

        Assert.True(guard.HasEdits);
        var edited = Assert.Single(guard.EditedFiles);
        Assert.Equal(relative, edited.RelativePath);
        Assert.Equal(Sha256(File.ReadAllBytes(editedPath)), edited.ActualSha256);
        Assert.NotEqual(edited.ExpectedSha256, edited.ActualSha256);

        var backupRoot = GenerationGuard.BackupEditedFiles(guard, "20260101-000000");

        Assert.NotNull(backupRoot);
        Assert.Equal(
            Path.Combine(result.Value.ProjectDirectory, GenerationGuard.BackupFolderName, "20260101-000000"),
            backupRoot);
        var backedUp = Path.Combine(backupRoot!, relative.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(backedUp));
        Assert.Equal(editedBytes, File.ReadAllBytes(backedUp));
    }

    [Fact]
    public async Task ForgeManifest_DeletedGeneratedFile_IsReportedMissing()
    {
        using var fixture = new RenpyFixture("8.5");
        var context = fixture.Context();
        var plan = await PlanAsync(context);
        var result = await _adapter.GenerateAsync(context, plan, fixture.GeneratedDirectory, CancellationToken.None);
        Assert.True(result.Ok, result.Error?.Message);

        const string relative = "game/a11y_platform/03_menu.rpy";
        File.Delete(Path.Combine(result.Value!.ProjectDirectory, relative.Replace('/', Path.DirectorySeparatorChar)));

        var guard = GenerationGuard.Inspect(result.Value.ProjectDirectory);

        Assert.True(guard.HasEdits);
        Assert.Empty(guard.EditedFiles);
        Assert.Contains(relative, guard.MissingFiles);
    }

    [Fact]
    public async Task ForgeManifest_PlanChange_ChangesFingerprint()
    {
        using var fixture = new RenpyFixture("8.5");
        var context = fixture.Context();
        var plan = await PlanAsync(context);
        var first = await _adapter.GenerateAsync(context, plan, fixture.GeneratedDirectory, CancellationToken.None);
        Assert.True(first.Ok, first.Error?.Message);
        var fingerprintBefore = ReadFingerprint(first.Value!.ProjectDirectory);

        // 顶层 plan.Confidence 不进指纹（不影响生成结果），要改补丁点自身字段才能测出指纹变化。
        plan.PatchPoints[0].Confidence = Math.Round(plan.PatchPoints[0].Confidence + 0.05, 2);
        var second = await _adapter.GenerateAsync(context, plan, fixture.GeneratedDirectory, CancellationToken.None);
        Assert.True(second.Ok, second.Error?.Message);

        var fingerprintAfter = ReadFingerprint(second.Value!.ProjectDirectory);
        Assert.NotEqual(fingerprintBefore, fingerprintAfter);
        Assert.Equal(PlanFingerprint.Compute(plan), fingerprintAfter);

        var guard = GenerationGuard.Inspect(second.Value.ProjectDirectory);
        Assert.False(guard.HasEdits);
        Assert.Equal(fingerprintAfter, guard.ManifestPlanFingerprint);
    }

    [Fact]
    public async Task ForgeManifest_SecondGenerate_KeepsOneLedgerForOneFileSet()
    {
        using var fixture = new RenpyFixture("8.5");
        var context = fixture.Context();
        var plan = await PlanAsync(context);

        var first = await _adapter.GenerateAsync(context, plan, fixture.GeneratedDirectory, CancellationToken.None);
        var second = await _adapter.GenerateAsync(context, plan, fixture.GeneratedDirectory, CancellationToken.None);

        Assert.True(first.Ok, first.Error?.Message);
        Assert.True(second.Ok, second.Error?.Message);
        Assert.Equal(12, Directory.GetFiles(fixture.GeneratedDirectory, "*", SearchOption.AllDirectories).Length);

        using var doc = ReadManifest(second.Value!.ProjectDirectory);
        var files = doc.RootElement.GetProperty("files").EnumerateArray().ToList();
        Assert.Equal(11, files.Count);
        Assert.Equal(ReadFingerprint(second.Value.ProjectDirectory), ReadFingerprint(first.Value!.ProjectDirectory));
        foreach (var file in files)
        {
            var relative = file.GetProperty("path").GetString()!;
            var bytes = File.ReadAllBytes(Path.Combine(second.Value.ProjectDirectory, relative.Replace('/', Path.DirectorySeparatorChar)));
            Assert.Equal(Sha256(bytes), file.GetProperty("sha256").GetString());
        }
    }

    [Fact]
    public async Task ForgeManifest_IsNotPartOfDeployStepsOrA11yManifest()
    {
        using var fixture = new RenpyFixture("8.5");
        var context = fixture.Context();
        var plan = await PlanAsync(context);
        var result = await _adapter.GenerateAsync(context, plan, fixture.GeneratedDirectory, CancellationToken.None);
        Assert.True(result.Ok, result.Error?.Message);
        var project = result.Value!.ProjectDirectory;

        using var deploy = JsonDocument.Parse(File.ReadAllText(Path.Combine(project, RenpyOverlayCatalog.DeployPlanFileName)));
        foreach (var step in deploy.RootElement.GetProperty("steps").EnumerateArray())
        {
            var target = step.TryGetProperty("target", out var t) ? t.GetString() : null;
            Assert.NotEqual(RenpyOverlayCatalog.ForgeManifestFileName, target);
        }

        using var a11y = JsonDocument.Parse(File.ReadAllText(Path.Combine(project, RenpyOverlayCatalog.ManifestFileName)));
        Assert.Equal(9, a11y.RootElement.GetProperty("files").GetArrayLength());
    }

    private async Task<PatchPlan> PlanAsync(GameContext context)
    {
        var detection = await _adapter.DetectAsync(context);
        Assert.True(detection.Ok, detection.Error?.Message);
        var analysis = await _adapter.AnalyzeAsync(context, detection.Value!);
        Assert.True(analysis.Ok, analysis.Error?.Message);
        var plan = await _adapter.PlanAsync(context, analysis.Value!);
        Assert.True(plan.Ok, plan.Error?.Message);
        return plan.Value!;
    }

    private static JsonDocument ReadManifest(string projectDirectory)
        => JsonDocument.Parse(File.ReadAllText(
            Path.Combine(projectDirectory, RenpyOverlayCatalog.ForgeManifestFileName)));

    private static string ReadFingerprint(string projectDirectory)
        => ReadManifest(projectDirectory).RootElement.GetProperty("planFingerprint").GetString()!;

    private static string Sha256(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GalA11yForge.Core.Generation;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;

namespace GalA11yForge.Cli.Tests;

public sealed class GenerationReuseTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "forge-cli-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void ReadReused_MissingDirectory_ReturnsGenerateStale()
    {
        var result = GenerationReuse.ReadReused(CreatePlan(), Path.Combine(_root, "03-generate"));

        Assert.False(result.Ok);
        Assert.Equal(ForgeErrorCodes.GenerateStale, result.Error!.Code);
    }

    [Fact]
    public void ReadReused_NoManifest_ReturnsGenerateStale()
    {
        var project = CreateProjectDirectory();
        File.WriteAllText(Path.Combine(project, "Plugin.cs"), "class Plugin {}");

        var result = GenerationReuse.ReadReused(CreatePlan(), project);

        Assert.False(result.Ok);
        Assert.Equal(ForgeErrorCodes.GenerateStale, result.Error!.Code);
        Assert.Contains("forge.manifest.json", result.Error.Message);
    }

    [Fact]
    public void ReadReused_ManifestWithoutFingerprint_ReturnsGenerateStale()
    {
        var project = CreateProjectDirectory();
        WriteManifest(project, planFingerprint: null, ("Plugin.cs", "class Plugin {}"));

        var result = GenerationReuse.ReadReused(CreatePlan(), project);

        Assert.False(result.Ok);
        Assert.Equal(ForgeErrorCodes.GenerateStale, result.Error!.Code);
        Assert.Contains("没有计划指纹", result.Error.Message);
    }

    [Fact]
    public void ReadReused_FingerprintMismatch_ReturnsGenerateStaleWithBothShortHashes()
    {
        var project = CreateProjectDirectory();
        WriteManifest(project, new string('a', 64), ("Plugin.cs", "class Plugin {}"));

        var result = GenerationReuse.ReadReused(CreatePlan(), project);

        Assert.False(result.Ok);
        Assert.Equal(ForgeErrorCodes.GenerateStale, result.Error!.Code);
        Assert.Contains("计划已经变了", result.Error.Message);
        Assert.NotNull(result.Error.Details);
        Assert.True(result.Error.Details!.ContainsKey("currentFingerprint"));
        Assert.True(result.Error.Details.ContainsKey("projectFingerprint"));
    }

    [Fact]
    public void ReadReused_MatchingFingerprint_ReturnsGenerationWithReusedMetadata()
    {
        var plan = CreatePlan();
        var project = CreateProjectDirectory();
        WriteManifest(project, PlanFingerprint.Compute(plan), ("Plugin.cs", "class Plugin {}"));
        File.WriteAllText(
            Path.Combine(project, "generation.json"),
            JsonSerializer.Serialize(new
            {
                projectDirectory = @"C:\elsewhere",
                artifacts = new[] { new { name = "Plugin.cs", kind = "source", relativePath = "Plugin.cs" } },
                metadata = new Dictionary<string, string> { ["version"] = "0.1.0.0" },
            }));

        var result = GenerationReuse.ReadReused(plan, project);

        Assert.True(result.Ok);
        Assert.Equal(Path.GetFullPath(project), result.Value!.ProjectDirectory);
        Assert.Equal("true", result.Value.Metadata["reused"]);
        Assert.Equal(PlanFingerprint.Compute(plan), result.Value.Metadata["planFingerprint"]);
        Assert.Single(result.Value.Artifacts);
    }

    [Fact]
    public void ReadReused_MissingGenerationJson_FallsBackToProjectDirectory()
    {
        var plan = CreatePlan();
        var project = CreateProjectDirectory();
        WriteManifest(project, PlanFingerprint.Compute(plan), ("Plugin.cs", "class Plugin {}"));

        var result = GenerationReuse.ReadReused(plan, project);

        Assert.True(result.Ok);
        Assert.Equal(Path.GetFullPath(project), result.Value!.ProjectDirectory);
        Assert.Empty(result.Value.Artifacts);
    }

    [Fact]
    public void CheckEdits_NoDirectory_Allows()
    {
        var result = GenerationReuse.CheckEditsBeforeGenerate(
            Path.Combine(_root, "missing"), force: false, "20260101-120000", out var ledgerMissing);

        Assert.True(result.Ok);
        Assert.Null(result.Value);
        Assert.False(ledgerMissing);
    }

    [Fact]
    public void CheckEdits_NonEmptyDirectoryWithoutLedger_WarnsInsteadOfBlocking()
    {
        var project = CreateProjectDirectory();
        File.WriteAllText(Path.Combine(project, "Plugin.cs"), "class Plugin {}");

        var result = GenerationReuse.CheckEditsBeforeGenerate(project, force: false, "20260101-120000", out var ledgerMissing);

        Assert.True(result.Ok);
        Assert.Null(result.Value);
        Assert.True(ledgerMissing);
    }

    [Fact]
    public void CheckEdits_UneditedManifest_Allows()
    {
        var project = CreateProjectDirectory();
        WriteManifest(project, PlanFingerprint.Compute(CreatePlan()), ("Plugin.cs", "class Plugin {}"));

        var result = GenerationReuse.CheckEditsBeforeGenerate(project, force: false, "20260101-120000", out var ledgerMissing);

        Assert.True(result.Ok);
        Assert.Null(result.Value);
        Assert.False(ledgerMissing);
    }

    [Fact]
    public void CheckEdits_EditedWithoutForce_ReturnsGenerateEdits()
    {
        var project = CreateProjectDirectory();
        WriteManifest(project, PlanFingerprint.Compute(CreatePlan()), ("Plugin.cs", "class Plugin {}"));
        File.WriteAllText(Path.Combine(project, "Plugin.cs"), "class Plugin { /* 手改 */ }");

        var result = GenerationReuse.CheckEditsBeforeGenerate(project, force: false, "20260101-120000", out var ledgerMissing);

        Assert.False(result.Ok);
        Assert.False(ledgerMissing);
        Assert.Equal(ForgeErrorCodes.GenerateEdits, result.Error!.Code);
        Assert.Equal("1", result.Error.Details!["editedCount"]);
        Assert.Contains("Plugin.cs", result.Error.Details["editedFiles"]);
    }

    [Fact]
    public void CheckEdits_EditedWithForce_BacksUpOutsideProjectAndMovesOriginalAway()
    {
        var project = CreateProjectDirectory();
        WriteManifest(project, PlanFingerprint.Compute(CreatePlan()), ("Plugin.cs", "class Plugin {}"));
        var edited = "class Plugin { /* 手改 */ }";
        File.WriteAllText(Path.Combine(project, "Plugin.cs"), edited);
        var backupRoot = Path.Combine(_root, "backup", "generate-edits");

        var result = GenerationReuse.CheckEditsBeforeGenerate(
            project, force: true, "20260101-120000", out var ledgerMissing, backupRoot);

        Assert.True(result.Ok);
        Assert.False(ledgerMissing);
        Assert.NotNull(result.Value);
        Assert.StartsWith(Path.GetFullPath(backupRoot), Path.GetFullPath(result.Value!), StringComparison.OrdinalIgnoreCase);
        var backupFile = Path.Combine(result.Value!, "Plugin.cs");
        Assert.True(File.Exists(backupFile));
        Assert.Equal(edited, File.ReadAllText(backupFile));

        // 备份必须落在生成工程外：SDK 风格 csproj 的 **/*.cs 会编译工程内备份，导致 CS0101。
        Assert.False(Directory.Exists(Path.Combine(project, GenerationGuard.BackupFolderName)));

        // Ren'Py 生成器写盘前会拒绝“已存在且与旧账本不一致”的文件；
        // --force 必须把原件移走，生成器才能重新写一份干净的。
        Assert.False(File.Exists(Path.Combine(project, "Plugin.cs")));
    }

    [Fact]
    public void CheckEdits_EditedWithForce_NoBackupRoot_UsesLegacyDefault()
    {
        // 旧调用兼容：不传 backupRoot 时仍备份到工程内 _edits_backup（Core 默认行为不变）。
        var project = CreateProjectDirectory();
        WriteManifest(project, PlanFingerprint.Compute(CreatePlan()), ("Plugin.cs", "class Plugin {}"));
        File.WriteAllText(Path.Combine(project, "Plugin.cs"), "class Plugin { /* 手改 */ }");

        var result = GenerationReuse.CheckEditsBeforeGenerate(project, force: true, "20260101-120000", out var ledgerMissing);

        Assert.True(result.Ok);
        Assert.False(ledgerMissing);
        Assert.NotNull(result.Value);
        Assert.True(File.Exists(Path.Combine(result.Value!, "Plugin.cs")));
        Assert.StartsWith(
            Path.Combine(Path.GetFullPath(project), GenerationGuard.BackupFolderName),
            Path.GetFullPath(result.Value!),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CheckEdits_NoLedgerWithForce_MovesProjectContentsIntoExternalBackup()
    {
        var project = CreateProjectDirectory();
        File.WriteAllText(Path.Combine(project, "Plugin.cs"), "class Plugin { /* 手改 */ }");
        var sub = Path.Combine(project, "sub");
        Directory.CreateDirectory(sub);
        File.WriteAllText(Path.Combine(sub, "Patches.cs"), "class Patches {}");
        var backupRoot = Path.Combine(_root, "backup", "generate-edits");

        var result = GenerationReuse.CheckEditsBeforeGenerate(
            project, force: true, "20260101-120000", out var ledgerMissing, backupRoot);

        Assert.True(result.Ok);
        Assert.False(ledgerMissing);
        Assert.NotNull(result.Value);
        Assert.StartsWith(Path.GetFullPath(backupRoot), Path.GetFullPath(result.Value!), StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(result.Value!, "Plugin.cs")));
        Assert.True(File.Exists(Path.Combine(result.Value!, "sub", "Patches.cs")));
        Assert.False(File.Exists(Path.Combine(project, "Plugin.cs")));
        Assert.False(File.Exists(Path.Combine(project, "sub", "Patches.cs")));
        Assert.True(Directory.Exists(project));
        Assert.False(Directory.Exists(Path.Combine(project, GenerationGuard.BackupFolderName)));
    }

    [Fact]
    public void CheckEdits_GenerateCommandWithoutForce_SuggestsBuildReuse()
    {
        // generate 没有 --reuse：拒绝时不能只写“加 --reuse”，要引导到 build/install --reuse。
        var project = CreateProjectDirectory();
        WriteManifest(project, PlanFingerprint.Compute(CreatePlan()), ("Plugin.cs", "class Plugin {}"));
        File.WriteAllText(Path.Combine(project, "Plugin.cs"), "class Plugin { /* 手改 */ }");
        var backupRoot = Path.Combine(_root, "backup", "generate-edits");

        var result = GenerationReuse.CheckEditsBeforeGenerate(
            project, force: false, "20260101-120000", out _, backupRoot, generateCommand: true);

        Assert.False(result.Ok);
        Assert.NotNull(result.Error);
        Assert.Equal(ForgeErrorCodes.GenerateEdits, result.Error!.Code);
        Assert.Equal(ExitCodes.PartialSuccess, ExitCodes.FromError(result.Error));
        var suggestion = result.Error.Suggestion ?? "";
        Assert.Contains("generate 没有 --reuse", suggestion);
        Assert.Contains("build --reuse", suggestion);
        Assert.Contains("backup", suggestion, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CheckEdits_BuildCommandWithoutForce_SuggestsReuse()
    {
        // build/install 有 --reuse，提示应是“加 --reuse”。
        var project = CreateProjectDirectory();
        WriteManifest(project, PlanFingerprint.Compute(CreatePlan()), ("Plugin.cs", "class Plugin {}"));
        File.WriteAllText(Path.Combine(project, "Plugin.cs"), "class Plugin { /* 手改 */ }");

        var result = GenerationReuse.CheckEditsBeforeGenerate(
            project, force: false, "20260101-120000", out _, Path.Combine(_root, "backup", "generate-edits"));

        Assert.False(result.Ok);
        Assert.NotNull(result.Error);
        Assert.Equal(ForgeErrorCodes.GenerateEdits, result.Error!.Code);
        var suggestion = result.Error.Suggestion ?? "";
        Assert.Contains("加 --reuse", suggestion);
        Assert.DoesNotContain("generate 没有 --reuse", suggestion);
    }

    private string CreateProjectDirectory()
    {
        var project = Path.Combine(_root, "03-generate");
        Directory.CreateDirectory(project);
        return project;
    }

    private static void WriteManifest(string projectDirectory, string? planFingerprint, params (string RelativePath, string Content)[] files)
    {
        Directory.CreateDirectory(projectDirectory);
        foreach (var file in files)
        {
            var path = Path.Combine(projectDirectory, file.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file.Content);
        }

        var manifest = new
        {
            schemaVersion = 1,
            generator = "unity_mono",
            javaScriptFingerprint = (string?)null,
            planFingerprint,
            files = files.Select(file => new { path = file.RelativePath, sha256 = Sha256(file.Content) }).ToArray(),
        };
        File.WriteAllText(Path.Combine(projectDirectory, GenerationGuard.ManifestFileName), JsonSerializer.Serialize(manifest));
    }

    private static string Sha256(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

    private static PatchPlan CreatePlan() => new()
    {
        SchemaVersion = 1,
        GameSlug = "demo",
        Route = PlanRoute.Automatic,
        Target = new PlanTarget { Engine = "unity_mono", EngineVersion = "2019.4.40f1", Bitness = 64 },
        PatchPoints =
        {
            new PatchPoint
            {
                Id = "pp-001",
                Kind = PatchPointKind.Hook,
                Target = "Game.Text:SetText",
                Confidence = 0.9,
                Description = "主钩子",
                IsPrimary = true,
            },
            new PatchPoint
            {
                Id = "pp-002",
                Kind = PatchPointKind.Hook,
                Target = "Game.Text:AppendText",
                Confidence = 0.8,
            },
        },
        Artifacts = { new GeneratedArtifact { Name = "Plugin.cs", RelativePath = "Plugin.cs", Description = "生成代码" } },
    };
}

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
    public void ReadReused_NoManifest_DegradesToNormalBuild()
    {
        // A5：没有 forge.manifest.json 的旧工程/无账本引擎不再 E_GENERATE_STALE，
        // 而是明确返回“降级”判定，让 build/install 退化为正常构建。
        var project = CreateProjectDirectory();
        File.WriteAllText(Path.Combine(project, "Plugin.cs"), "class Plugin {}");

        var result = GenerationReuse.ReadReused(CreatePlan(), project);

        Assert.True(result.Ok);
        Assert.NotNull(result.Value);
        Assert.False(result.Value!.Reused);
        Assert.Equal(ReuseDecision.NoManifestReason, result.Value.DegradedReason);
        Assert.Null(result.Value.Generation);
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
        Assert.NotNull(result.Value);
        Assert.True(result.Value!.Reused);
        Assert.Equal(PlanFingerprint.Compute(plan), result.Value.PlanFingerprint);
        var generation = result.Value.Generation!;
        Assert.Equal(Path.GetFullPath(project), generation.ProjectDirectory);
        Assert.Equal("true", generation.Metadata["reused"]);
        Assert.Equal(PlanFingerprint.Compute(plan), generation.Metadata["planFingerprint"]);
        Assert.Single(generation.Artifacts);
    }

    [Fact]
    public void ReadReused_MissingGenerationJson_FallsBackToProjectDirectory()
    {
        var plan = CreatePlan();
        var project = CreateProjectDirectory();
        WriteManifest(project, PlanFingerprint.Compute(plan), ("Plugin.cs", "class Plugin {}"));

        var result = GenerationReuse.ReadReused(plan, project);

        Assert.True(result.Ok);
        Assert.NotNull(result.Value);
        Assert.True(result.Value!.Reused);
        Assert.Equal(Path.GetFullPath(project), result.Value.Generation!.ProjectDirectory);
        Assert.Empty(result.Value.Generation.Artifacts);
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
    public void CheckEdits_DeletedGeneratedFileWithoutForce_ReturnsGenerateEditsNamingMissingFile()
    {
        var project = CreateProjectDirectory();
        WriteManifest(project, PlanFingerprint.Compute(CreatePlan()), ("Plugin.cs", "class Plugin {}"));
        File.Delete(Path.Combine(project, "Plugin.cs"));

        var result = GenerationReuse.CheckEditsBeforeGenerate(project, force: false, "20260101-120000", out var ledgerMissing);

        Assert.False(result.Ok);
        Assert.False(ledgerMissing);
        Assert.Equal(ForgeErrorCodes.GenerateEdits, result.Error!.Code);
        Assert.Equal("0", result.Error.Details!["editedCount"]);
        Assert.Equal("1", result.Error.Details["missingCount"]);
        Assert.Contains("Plugin.cs", result.Error.Details["missingFiles"]);
        Assert.Contains("删除", result.Error.Message);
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
    public void CheckEdits_DeletedGeneratedFileWithForce_WritesDeletedFilesNote()
    {
        // 纯删除没有内容可备份：Core 的备份函数返回 null，但 CLI 仍要建目录并写清单，
        // 否则用户只看到“0 个文件被手工改过”，删除这件事被静默吞掉。
        var project = CreateProjectDirectory();
        WriteManifest(project, PlanFingerprint.Compute(CreatePlan()), ("Plugin.cs", "class Plugin {}"));
        File.Delete(Path.Combine(project, "Plugin.cs"));
        var backupRoot = Path.Combine(_root, "backup", "generate-edits");

        var result = GenerationReuse.CheckEditsBeforeGenerate(
            project, force: true, "20260101-120000", out var ledgerMissing, backupRoot);

        Assert.True(result.Ok);
        Assert.False(ledgerMissing);
        Assert.NotNull(result.Value);
        Assert.StartsWith(Path.GetFullPath(backupRoot), Path.GetFullPath(result.Value!), StringComparison.OrdinalIgnoreCase);

        var note = Path.Combine(result.Value!, "DELETED-FILES.txt");
        Assert.True(File.Exists(note));
        var text = File.ReadAllText(note);
        Assert.Contains("Plugin.cs", text);
        Assert.Contains("删除", text);
        Assert.Contains("没有原内容可以备份", text);
    }

    [Fact]
    public void CheckEdits_EditedAndDeletedWithForce_BacksUpOriginalsAndDeletedFilesNote()
    {
        // 混合场景：手改的文件备份原件，被删的文件记清单，两者必须在同一个备份目录里。
        var project = CreateProjectDirectory();
        WriteManifest(
            project,
            PlanFingerprint.Compute(CreatePlan()),
            ("Plugin.cs", "class Plugin {}"),
            ("Patches.cs", "class Patches {}"));
        var edited = "class Plugin { /* 手改 */ }";
        File.WriteAllText(Path.Combine(project, "Plugin.cs"), edited);
        File.Delete(Path.Combine(project, "Patches.cs"));
        var backupRoot = Path.Combine(_root, "backup", "generate-edits");

        var result = GenerationReuse.CheckEditsBeforeGenerate(
            project, force: true, "20260101-120000", out var ledgerMissing, backupRoot);

        Assert.True(result.Ok);
        Assert.False(ledgerMissing);
        Assert.NotNull(result.Value);
        Assert.StartsWith(Path.GetFullPath(backupRoot), Path.GetFullPath(result.Value!), StringComparison.OrdinalIgnoreCase);

        var backedUp = Path.Combine(result.Value!, "Plugin.cs");
        Assert.True(File.Exists(backedUp));
        Assert.Equal(edited, File.ReadAllText(backedUp));

        var note = Path.Combine(result.Value!, "DELETED-FILES.txt");
        Assert.True(File.Exists(note));
        Assert.Contains("Patches.cs", File.ReadAllText(note));

        Assert.False(File.Exists(Path.Combine(project, "Plugin.cs")));
        Assert.False(File.Exists(Path.Combine(project, "Patches.cs")));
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

    [Fact]
    public void CheckEdits_EditedUserHookRecordedInManifest_IsNotTreatedAsGenerateEdits()
    {
        // A1：即使将来生成器把 Hooks/User/** 记进账本，用户自己改钩子也不算“生成工程被手改”。
        var project = CreateProjectDirectory();
        WriteManifest(
            project,
            PlanFingerprint.Compute(CreatePlan()),
            ("Plugin.cs", "class Plugin {}"),
            ("Hooks/User/Hook_Custom.cs", "// user hook v1"));
        File.WriteAllText(Path.Combine(project, "Hooks", "User", "Hook_Custom.cs"), "// user hook v2");

        var result = GenerationReuse.CheckEditsBeforeGenerate(project, force: false, "20260101-120000", out var ledgerMissing);

        Assert.True(result.Ok);
        Assert.Null(result.Value);
        Assert.False(ledgerMissing);
    }

    [Fact]
    public void CheckEdits_OnlyUserHooksWithoutManifest_DoesNotWarnLedgerMissing()
    {
        // 没有账本时“目录非空”也不该因为用户钩子而报警：用户钩子不是生成物。
        var project = CreateProjectDirectory();
        var userHooks = Path.Combine(project, "Hooks", "User");
        Directory.CreateDirectory(userHooks);
        File.WriteAllText(Path.Combine(userHooks, "Hook_Custom.cs"), "// user hook");

        var result = GenerationReuse.CheckEditsBeforeGenerate(project, force: false, "20260101-120000", out var ledgerMissing);

        Assert.True(result.Ok);
        Assert.Null(result.Value);
        Assert.False(ledgerMissing);
    }

    [Fact]
    public void CheckEdits_NoLedgerWithForce_LeavesUserHooksOutOfBackup()
    {
        // --force 无账本时会把整个生成目录挪进备份；Hooks/User/** 必须留在工程里（用户代码不是生成物）。
        var project = CreateProjectDirectory();
        File.WriteAllText(Path.Combine(project, "Plugin.cs"), "class Plugin { /* 手改 */ }");
        var userHooks = Path.Combine(project, "Hooks", "User");
        Directory.CreateDirectory(userHooks);
        File.WriteAllText(Path.Combine(userHooks, "Hook_Custom.cs"), "// user hook");
        File.WriteAllText(Path.Combine(userHooks, "notes.txt"), "keep me");
        var backupRoot = Path.Combine(_root, "backup", "generate-edits");

        var result = GenerationReuse.CheckEditsBeforeGenerate(
            project, force: true, "20260101-120000", out var ledgerMissing, backupRoot);

        Assert.True(result.Ok);
        Assert.False(ledgerMissing);
        Assert.NotNull(result.Value);
        Assert.True(File.Exists(Path.Combine(project, "Hooks", "User", "Hook_Custom.cs")));
        Assert.True(File.Exists(Path.Combine(project, "Hooks", "User", "notes.txt")));
        Assert.False(Directory.Exists(Path.Combine(result.Value!, "Hooks", "User")));
        Assert.False(File.Exists(Path.Combine(project, "Plugin.cs")));
    }

    [Fact]
    public void UserHooks_CaptureAndRestore_RoundTripsFiles()
    {
        var project = CreateProjectDirectory();
        var userHooks = Path.Combine(project, "Hooks", "User");
        Directory.CreateDirectory(Path.Combine(userHooks, "Nested"));
        File.WriteAllText(Path.Combine(userHooks, "Hook_Speaker.cs"), "// speaker");
        File.WriteAllText(Path.Combine(userHooks, "Nested", "Hook_Choice.cs"), "// choice");
        var scratchRoot = Path.Combine(_root, "work", "user-hooks-test");

        var snapshot = GenerationReuse.CaptureUserHooks(project, scratchRoot);

        Assert.NotNull(snapshot);
        Assert.Equal(2, snapshot!.FileCount);
        Assert.True(Directory.Exists(snapshot.SnapshotDirectory));

        // 模拟生成器重写/删除了用户目录
        Directory.Delete(userHooks, recursive: true);

        var restored = GenerationReuse.RestoreUserHooks(snapshot);

        Assert.Equal(2, restored);
        Assert.Equal("// speaker", File.ReadAllText(Path.Combine(userHooks, "Hook_Speaker.cs")));
        Assert.Equal("// choice", File.ReadAllText(Path.Combine(userHooks, "Nested", "Hook_Choice.cs")));

        GenerationReuse.DeleteUserHooksSnapshot(snapshot);
        Assert.False(Directory.Exists(snapshot.SnapshotDirectory));
    }

    [Fact]
    public void UserHooks_CaptureMissingDirectory_ReturnsNull()
    {
        var project = CreateProjectDirectory();

        var snapshot = GenerationReuse.CaptureUserHooks(project, Path.Combine(_root, "work", "snapshot"));

        Assert.Null(snapshot);
    }

    [Theory]
    [InlineData("Hooks/User/Hook_Custom.cs", true)]
    [InlineData("Hooks/User", true)]
    [InlineData("hooks\\user\\Hook_Custom.cs", true)]
    [InlineData("Hooks/Hook_001.cs", false)]
    [InlineData("Hooks/UserData/Hook.cs", false)]
    [InlineData("", false)]
    public void IsUserOwnedPath_MatchesOnlyHooksUserTree(string relativePath, bool expected)
    {
        Assert.Equal(expected, GenerationReuse.IsUserOwnedPath(relativePath));
    }

    [Fact]
    public void LocateReusedBuild_ReadsStageBuildJson()
    {
        var project = CreateProjectDirectory();
        var dll = Path.Combine(project, "A11y.dll");
        File.WriteAllBytes(dll, new byte[] { 1, 2, 3 });
        var stageBuildJson = CreateBuildJson(dll);

        var result = GenerationReuse.LocateReusedBuild(stageBuildJson, project, null);

        Assert.True(result.Ok);
        Assert.NotNull(result.Value);
        Assert.False(result.Value!.FromFallback);
        Assert.Equal(Path.GetFullPath(dll), Assert.Single(result.Value.Build.Artifacts));
    }

    [Fact]
    public void LocateReusedBuild_FallsBackToNewestWorkBuildDirectory()
    {
        var project = CreateProjectDirectory();
        var workRoot = Path.Combine(_root, "work");
        var older = Path.Combine(workRoot, "build-20260101-100000-aaaaaaaa");
        var newer = Path.Combine(workRoot, "build-20260101-110000-bbbbbbbb");
        Directory.CreateDirectory(older);
        Directory.CreateDirectory(newer);
        File.WriteAllBytes(Path.Combine(older, "Old.dll"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(newer, "New.dll"), new byte[] { 2 });
        Directory.SetLastWriteTimeUtc(older, new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc));
        Directory.SetLastWriteTimeUtc(newer, new DateTime(2026, 1, 1, 11, 0, 0, DateTimeKind.Utc));

        var result = GenerationReuse.LocateReusedBuild(Path.Combine(_root, "missing-build.json"), null, workRoot);

        Assert.True(result.Ok);
        Assert.NotNull(result.Value);
        Assert.True(result.Value!.FromFallback);
        Assert.Equal(Path.GetFullPath(newer), result.Value.Build.OutputDirectory);
        Assert.Equal(Path.GetFullPath(Path.Combine(newer, "New.dll")), Assert.Single(result.Value.Build.Artifacts));
    }

    [Fact]
    public void LocateReusedBuild_ListedArtifactMissing_FallsBackToWorkDirectory()
    {
        var project = CreateProjectDirectory();
        var stageBuildJson = CreateBuildJson(Path.Combine(project, "gone.dll"));
        var workRoot = Path.Combine(_root, "work");
        var buildDir = Path.Combine(workRoot, "build-20260101-100000-cccccccc");
        Directory.CreateDirectory(buildDir);
        File.WriteAllBytes(Path.Combine(buildDir, "Plugin.dll"), new byte[] { 3 });

        var result = GenerationReuse.LocateReusedBuild(stageBuildJson, project, workRoot);

        Assert.True(result.Ok);
        Assert.NotNull(result.Value);
        Assert.True(result.Value!.FromFallback);
        Assert.Equal(Path.GetFullPath(Path.Combine(buildDir, "Plugin.dll")), Assert.Single(result.Value.Build.Artifacts));
    }

    [Fact]
    public void LocateReusedBuild_NoBuildJsonNoWorkDlls_ReturnsArtifactInvalid()
    {
        var project = CreateProjectDirectory();

        var result = GenerationReuse.LocateReusedBuild(
            Path.Combine(_root, "missing-build.json"), project, Path.Combine(_root, "work"));

        Assert.False(result.Ok);
        Assert.NotNull(result.Error);
        Assert.Equal(ForgeErrorCodes.ArtifactInvalid, result.Error!.Code);
        Assert.Equal(ExitCodes.PartialSuccess, ExitCodes.FromError(result.Error));
        Assert.Contains("forge build", result.Error.Suggestion ?? "");
    }

    private string CreateBuildJson(string artifactPath)
    {
        var path = Path.Combine(_root, "04-build", "build.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(
            path,
            JsonSerializer.Serialize(new
            {
                outputDirectory = Path.GetDirectoryName(artifactPath),
                artifacts = new[] { artifactPath },
                logPath = (string?)null,
                metadata = new Dictionary<string, string> { ["version"] = "0.1.0.0" },
            }));
        return path;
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

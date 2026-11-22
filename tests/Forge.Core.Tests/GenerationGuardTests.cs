using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GalA11yForge.Core.Generation;

namespace GalA11yForge.Core.Tests;

public sealed class GenerationGuardTests
{
    private static string Sha256Hex(string content)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

    private static string ManifestJson(string? fingerprint, params (string Path, string Sha256)[] files)
    {
        var payload = new
        {
            schemaVersion = 1,
            planFingerprint = fingerprint,
            files = files
                .Select(file => new Dictionary<string, string>
                {
                    ["path"] = file.Path,
                    ["sha256"] = file.Sha256,
                })
                .ToArray(),
        };
        return JsonSerializer.Serialize(payload);
    }

    [Fact]
    public void ManifestFileName_IsForgeManifestJson()
    {
        Assert.Equal("forge.manifest.json", GenerationGuard.ManifestFileName);
        Assert.Equal("_edits_backup", GenerationGuard.BackupFolderName);
    }

    [Fact]
    public void Inspect_MissingDirectory_ReturnsEmptyReport()
    {
        using var folder = new TempFolder();
        var project = Path.Combine(folder.Root, "missing");

        var report = GenerationGuard.Inspect(project);

        Assert.False(report.DirectoryExists);
        Assert.False(report.ManifestExists);
        Assert.False(report.HasEdits);
        Assert.Empty(report.EditedFiles);
        Assert.Empty(report.MissingFiles);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(project)), report.ProjectDirectory);
    }

    [Fact]
    public void Inspect_BlankPath_ReturnsEmptyReport()
    {
        var report = GenerationGuard.Inspect("   ");

        Assert.Equal(string.Empty, report.ProjectDirectory);
        Assert.False(report.DirectoryExists);
        Assert.False(report.ManifestExists);
        Assert.False(report.HasEdits);
    }

    [Fact]
    public void Inspect_NoManifest_ReportsDirectoryOnly()
    {
        using var folder = new TempFolder();
        var project = folder.Sub("project");

        var report = GenerationGuard.Inspect(project);

        Assert.True(report.DirectoryExists);
        Assert.False(report.ManifestExists);
        Assert.False(report.HasEdits);
    }

    [Fact]
    public void Inspect_NoChanges_ReportsCleanProject()
    {
        using var folder = new TempFolder();
        var project = folder.Sub("project");
        const string plugin = "class Plugin { void OnStart() {} }";
        const string readme = "# test";
        folder.File(Path.Combine("project", "src", "Plugin.cs"), plugin);
        folder.File(Path.Combine("project", "README.md"), readme);
        folder.File(Path.Combine("project", "forge.manifest.json"), ManifestJson(
            "fp-123",
            ("src/Plugin.cs", Sha256Hex(plugin)),
            ("README.md", Sha256Hex(readme))));

        var report = GenerationGuard.Inspect(project);

        Assert.True(report.ManifestExists);
        Assert.Equal("fp-123", report.ManifestPlanFingerprint);
        Assert.Empty(report.EditedFiles);
        Assert.Empty(report.MissingFiles);
        Assert.False(report.HasEdits);
    }

    [Fact]
    public void Inspect_DetectsEditedFile()
    {
        using var folder = new TempFolder();
        var project = folder.Sub("project");
        const string original = "class Plugin { }";
        const string modified = "class Plugin { void OnStart() {} }";
        folder.File(Path.Combine("project", "src", "Plugin.cs"), original);
        folder.File(Path.Combine("project", "forge.manifest.json"), ManifestJson(
            "fp-123",
            ("src/Plugin.cs", Sha256Hex(original))));
        folder.File(Path.Combine("project", "src", "Plugin.cs"), modified);

        var report = GenerationGuard.Inspect(project);

        Assert.True(report.ManifestExists);
        var edited = Assert.Single(report.EditedFiles);
        Assert.Equal("src/Plugin.cs", edited.RelativePath);
        Assert.Equal(Sha256Hex(original), edited.ExpectedSha256);
        Assert.Equal(Sha256Hex(modified), edited.ActualSha256);
        Assert.True(report.HasEdits);
    }

    [Fact]
    public void Inspect_ReportsMissingFile()
    {
        using var folder = new TempFolder();
        var project = folder.Sub("project");
        folder.File(Path.Combine("project", "forge.manifest.json"), ManifestJson(
            null,
            ("README.md", Sha256Hex("# test"))));

        var report = GenerationGuard.Inspect(project);

        // 删除生成文件同样是改动：不能当作“没改动”静默重建。
        Assert.True(report.HasEdits);
        Assert.Empty(report.EditedFiles);
        Assert.Equal(new[] { "README.md" }, report.MissingFiles);
        Assert.Null(report.ManifestPlanFingerprint);
    }

    [Fact]
    public void Inspect_EditedAndMissingFiles_AreBothReported()
    {
        using var folder = new TempFolder();
        var project = folder.Sub("project");
        const string original = "class Plugin { }";
        const string modified = "class Plugin { void OnStart() {} }";
        folder.File(Path.Combine("project", "src", "Plugin.cs"), original);
        folder.File(Path.Combine("project", "forge.manifest.json"), ManifestJson(
            null,
            ("src/Plugin.cs", Sha256Hex(original)),
            ("README.md", Sha256Hex("# test"))));
        folder.File(Path.Combine("project", "src", "Plugin.cs"), modified);

        var report = GenerationGuard.Inspect(project);

        Assert.True(report.HasEdits);
        Assert.Single(report.EditedFiles);
        Assert.Equal(new[] { "README.md" }, report.MissingFiles);
    }

    [Fact]
    public void Inspect_BadManifest_DoesNotThrow()
    {
        using var folder = new TempFolder();
        var project = folder.Sub("project");
        folder.File(Path.Combine("project", "forge.manifest.json"), "{ not json");

        var report = GenerationGuard.Inspect(project);

        Assert.True(report.DirectoryExists);
        Assert.True(report.ManifestExists);
        Assert.Null(report.ManifestPlanFingerprint);
        Assert.Empty(report.EditedFiles);
        Assert.Empty(report.MissingFiles);
    }

    [Fact]
    public void Inspect_IgnoresUnsafeManifestPaths()
    {
        using var folder = new TempFolder();
        var project = folder.Sub("project");
        folder.File(Path.Combine("project", "forge.manifest.json"), ManifestJson(
            null,
            ("../escape.cs", Sha256Hex("x")),
            ("C:/absolute.cs", Sha256Hex("x"))));

        var report = GenerationGuard.Inspect(project);

        Assert.Empty(report.EditedFiles);
        Assert.Empty(report.MissingFiles);
    }

    [Fact]
    public void Inspect_HashComparisonIsCaseInsensitive()
    {
        using var folder = new TempFolder();
        var project = folder.Sub("project");
        folder.File(Path.Combine("project", "Plugin.cs"), "x");
        folder.File(Path.Combine("project", "forge.manifest.json"), ManifestJson(
            null,
            ("Plugin.cs", Sha256Hex("x").ToUpperInvariant())));

        var report = GenerationGuard.Inspect(project);

        Assert.Empty(report.EditedFiles);
        Assert.False(report.HasEdits);
    }

    [Fact]
    public void BackupEditedFiles_NoEdits_ReturnsNull()
    {
        using var folder = new TempFolder();
        var project = folder.Sub("project");

        Assert.Null(GenerationGuard.BackupEditedFiles(GenerationGuard.Inspect(project), "20261114T080000Z"));
        Assert.Null(GenerationGuard.BackupEditedFiles(new GenerationGuardReport(), "20261114T080000Z"));
    }

    [Fact]
    public void BackupEditedFiles_MissingOnly_ReturnsNullAndCreatesNothing()
    {
        using var folder = new TempFolder();
        var project = folder.Sub("project");
        folder.File(Path.Combine("project", "forge.manifest.json"), ManifestJson(
            null,
            ("README.md", Sha256Hex("# test"))));
        var report = GenerationGuard.Inspect(project);
        Assert.True(report.HasEdits);

        var backup = GenerationGuard.BackupEditedFiles(report, "20261114T080000Z");

        Assert.Null(backup);
        Assert.False(Directory.Exists(Path.Combine(report.ProjectDirectory, GenerationGuard.BackupFolderName)));
    }

    [Fact]
    public void BackupEditedFiles_ExternalRoot_MissingOnly_ReturnsNullAndCreatesNothing()
    {
        using var folder = new TempFolder();
        var project = folder.Sub("project");
        folder.File(Path.Combine("project", "forge.manifest.json"), ManifestJson(
            null,
            ("README.md", Sha256Hex("# test"))));
        var externalRoot = Path.Combine(folder.Root, "workspace", "backups");
        var report = GenerationGuard.Inspect(project);

        var backup = GenerationGuard.BackupEditedFiles(report, "20261114T080000Z", externalRoot);

        Assert.Null(backup);
        Assert.False(Directory.Exists(externalRoot));
    }

    [Fact]
    public void BackupEditedFiles_CopiesEditedFilesUnderTimestampFolder()
    {
        using var folder = new TempFolder();
        var project = folder.Sub("project");
        const string original = "class Plugin { }";
        const string modified = "class Plugin { void OnStart() {} }";
        folder.File(Path.Combine("project", "src", "Plugin.cs"), original);
        folder.File(Path.Combine("project", "forge.manifest.json"), ManifestJson(
            "fp-123",
            ("src/Plugin.cs", Sha256Hex(original))));
        folder.File(Path.Combine("project", "src", "Plugin.cs"), modified);
        var report = GenerationGuard.Inspect(project);

        var backup = GenerationGuard.BackupEditedFiles(report, "20261114T080000Z");

        Assert.NotNull(backup);
        Assert.Equal(
            Path.Combine(report.ProjectDirectory, GenerationGuard.BackupFolderName, "20261114T080000Z"),
            backup);
        Assert.True(Directory.Exists(backup));
        var copied = Path.Combine(backup!, "src", "Plugin.cs");
        Assert.True(System.IO.File.Exists(copied));
        Assert.Equal(modified, System.IO.File.ReadAllText(copied));
    }

    [Fact]
    public void BackupEditedFiles_SanitizesTimestamp()
    {
        using var folder = new TempFolder();
        var project = folder.Sub("project");
        folder.File(Path.Combine("project", "Plugin.cs"), "a");
        folder.File(Path.Combine("project", "forge.manifest.json"), ManifestJson(
            null,
            ("Plugin.cs", Sha256Hex("b"))));
        var report = GenerationGuard.Inspect(project);

        var backup = GenerationGuard.BackupEditedFiles(report, "2026/11/14 08:00");

        Assert.NotNull(backup);
        Assert.Equal("2026-11-14 08-00", Path.GetFileName(backup));
        Assert.True(Directory.Exists(backup));
    }

    [Fact]
    public void BackupEditedFiles_MissingProjectDirectory_ReturnsNull()
    {
        using var folder = new TempFolder();
        var report = new GenerationGuardReport
        {
            ProjectDirectory = Path.Combine(folder.Root, "missing"),
            EditedFiles = new List<EditedGeneratedFile>
            {
                new() { RelativePath = "Plugin.cs", ExpectedSha256 = "aa", ActualSha256 = "bb" },
            },
        };

        Assert.Null(GenerationGuard.BackupEditedFiles(report, "20261114T080000Z"));
    }

    [Fact]
    public void BackupEditedFiles_ExternalRoot_WritesOutsideProjectOnly()
    {
        using var folder = new TempFolder();
        var project = CreateEditedProject(folder, "project", out var modified);
        var externalRoot = Path.Combine(folder.Root, "workspace", "backups");
        var report = GenerationGuard.Inspect(project);

        var backup = GenerationGuard.BackupEditedFiles(report, "20261114T080000Z", externalRoot);

        Assert.NotNull(backup);
        Assert.Equal(Path.Combine(externalRoot, "20261114T080000Z"), backup);
        var copied = Path.Combine(backup!, "src", "Plugin.cs");
        Assert.True(System.IO.File.Exists(copied));
        Assert.Equal(modified, System.IO.File.ReadAllText(copied));
        // 传了外部 backupRoot 后，工程内不应再出现 _edits_backup（否则 SDK 通配会把它编进来）。
        Assert.False(Directory.Exists(Path.Combine(project, GenerationGuard.BackupFolderName)));
        Assert.False(Directory.Exists(Path.Combine(report.ProjectDirectory, GenerationGuard.BackupFolderName)));
    }

    [Fact]
    public void BackupEditedFiles_ExternalRoot_SanitizesTimestamp()
    {
        using var folder = new TempFolder();
        var project = CreateEditedProject(folder, "project", out _);
        var externalRoot = Path.Combine(folder.Root, "workspace", "backups");
        var report = GenerationGuard.Inspect(project);

        var backup = GenerationGuard.BackupEditedFiles(report, "2026/11/14 08:00", externalRoot);

        Assert.NotNull(backup);
        Assert.Equal(Path.Combine(externalRoot, "2026-11-14 08-00"), backup);
        Assert.True(Directory.Exists(backup));
    }

    [Fact]
    public void BackupEditedFiles_ExternalRoot_NoEdits_ReturnsNullAndCreatesNothing()
    {
        using var folder = new TempFolder();
        var project = folder.Sub("project");
        folder.File(Path.Combine("project", "Plugin.cs"), "x");
        folder.File(Path.Combine("project", "forge.manifest.json"), ManifestJson(
            null,
            ("Plugin.cs", Sha256Hex("x"))));
        var externalRoot = Path.Combine(folder.Root, "workspace", "backups");
        var report = GenerationGuard.Inspect(project);
        Assert.False(report.HasEdits);

        var backup = GenerationGuard.BackupEditedFiles(report, "20261114T080000Z", externalRoot);

        Assert.Null(backup);
        Assert.False(Directory.Exists(externalRoot));
    }

    [Fact]
    public void BackupEditedFiles_BlankExternalRoot_FallsBackToProjectFolder()
    {
        using var folder = new TempFolder();
        var project = CreateEditedProject(folder, "project", out _);
        var report = GenerationGuard.Inspect(project);

        var backup = GenerationGuard.BackupEditedFiles(report, "20261114T080000Z", "   ");

        Assert.NotNull(backup);
        Assert.Equal(
            Path.Combine(report.ProjectDirectory, GenerationGuard.BackupFolderName, "20261114T080000Z"),
            backup);
        Assert.True(Directory.Exists(backup));
    }

    [Fact]
    public void BackupEditedFiles_ExternalRootBlockedByFile_Throws()
    {
        using var folder = new TempFolder();
        var project = CreateEditedProject(folder, "project", out _);
        var report = GenerationGuard.Inspect(project);
        var blockedRoot = Path.Combine(folder.Root, "blocked-backup-root");
        folder.File("blocked-backup-root", "not a directory");

        // 复制失败必须抛出（不能静默返回 null 让调用方以为已备份），由调用方在覆盖前中止。
        Assert.ThrowsAny<IOException>(
            () => GenerationGuard.BackupEditedFiles(report, "20261114T080000Z", blockedRoot));
    }

    private static string CreateEditedProject(TempFolder folder, string projectName, out string modified)
    {
        const string original = "class Plugin { }";
        modified = "class Plugin { void OnStart() {} }";
        folder.File(Path.Combine(projectName, "src", "Plugin.cs"), original);
        folder.File(Path.Combine(projectName, "forge.manifest.json"), ManifestJson(
            "fp-123",
            ("src/Plugin.cs", Sha256Hex(original))));
        folder.File(Path.Combine(projectName, "src", "Plugin.cs"), modified);
        return folder.Sub(projectName);
    }
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Core.Generation;

/// <summary>被用户改过的生成文件（磁盘哈希 ≠ 生成时记进账本的哈希）。</summary>
public sealed class EditedGeneratedFile
{
    /// <summary>相对补丁工程根的路径，统一用 '/' 分隔。</summary>
    public string RelativePath { get; set; } = string.Empty;

    /// <summary>forge.manifest.json 里记录的哈希（小写 hex，比较时大小写不敏感）。</summary>
    public string ExpectedSha256 { get; set; } = string.Empty;

    /// <summary>磁盘上当前的哈希；文件不可读时为空白字符串（按“已改动”处理）。</summary>
    public string ActualSha256 { get; set; } = string.Empty;
}

/// <summary>生成工程改动检测结果。只读账本，不修改任何文件。</summary>
public sealed class GenerationGuardReport
{
    public string ProjectDirectory { get; set; } = string.Empty;

    public bool DirectoryExists { get; set; }

    public bool ManifestExists { get; set; }

    /// <summary>生成时记进 manifest 的 plan 指纹；旧工程没有该字段时为 null。</summary>
    public string? ManifestPlanFingerprint { get; set; }

    public List<EditedGeneratedFile> EditedFiles { get; set; } = new();

    /// <summary>
    /// manifest 有、磁盘上没有的文件。删除生成文件同样是改动：删掉的钩子重新生成前
    /// 必须先让用户确认，不能当作“没有改动”静默重建。
    /// </summary>
    public List<string> MissingFiles { get; set; } = new();

    /// <summary>有被改文件或被删文件都算“需要用户确认的改动”。</summary>
    public bool HasEdits => EditedFiles.Count > 0 || MissingFiles.Count > 0;
}

/// <summary>
/// 生成工程“改动检测 + 备份”闸门：读 forge.manifest.json 里记录的文件哈希，
/// 判断 03-generate 下的文件是否被 AI/用户改过，并在 --force 覆盖前备份。
/// 不引用 Forge.Generators，只依赖账本的 JSON 结构（camelCase）。
/// </summary>
public static class GenerationGuard
{
    public const string ManifestFileName = "forge.manifest.json";

    /// <summary>
    /// 默认备份目录名（位于生成工程根下）。CLI 的 --force 会改用工作区备份目录，
    /// 避免备份被 SDK 风格 csproj 的 **/*.cs 通配一起编译。
    /// </summary>
    public const string BackupFolderName = "_edits_backup";

    /// <summary>只读检测：目录/账本不存在时返回空报告，不抛异常。</summary>
    public static GenerationGuardReport Inspect(string projectDirectory)
    {
        var report = new GenerationGuardReport();
        if (string.IsNullOrWhiteSpace(projectDirectory))
        {
            return report;
        }

        string projectRoot;
        try
        {
            projectRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return report;
        }

        report.ProjectDirectory = projectRoot;
        report.DirectoryExists = Directory.Exists(projectRoot);
        if (!report.DirectoryExists)
        {
            return report;
        }

        var manifestPath = Path.Combine(projectRoot, ManifestFileName);
        report.ManifestExists = File.Exists(manifestPath);
        if (!report.ManifestExists)
        {
            return report;
        }

        ManifestProbe? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<ManifestProbe>(
                File.ReadAllText(manifestPath),
                ForgeJson.Options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // 账本不可读/坏掉：当作“没有可用指纹与文件清单”，由调用方决定是否报错；
            // 不在这里抛异常，避免只读检测把整个 build 流程打断。
            return report;
        }

        if (manifest is null)
        {
            return report;
        }

        report.ManifestPlanFingerprint = string.IsNullOrWhiteSpace(manifest.PlanFingerprint)
            ? null
            : manifest.PlanFingerprint;

        if (manifest.Files is null)
        {
            return report;
        }

        foreach (var entry in manifest.Files)
        {
            if (entry is null)
            {
                continue;
            }

            var relativePath = NormalizeRelativePath(entry.Path);
            if (relativePath is null)
            {
                continue;
            }

            var fullPath = ResolveUnder(projectRoot, relativePath);
            if (fullPath is null)
            {
                // 账本里出现逃逸路径：不读、不哈希，避免越界访问。
                continue;
            }

            if (!File.Exists(fullPath))
            {
                report.MissingFiles.Add(relativePath);
                continue;
            }

            string actual;
            try
            {
                actual = Sha256File(fullPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 文件被占用/不可读：按“与预期不一致”处理，宁可让用户显式选择也不静默覆盖。
                actual = string.Empty;
            }

            var expected = entry.Sha256 ?? string.Empty;
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                report.EditedFiles.Add(new EditedGeneratedFile
                {
                    RelativePath = relativePath,
                    ExpectedSha256 = expected,
                    ActualSha256 = actual,
                });
            }
        }

        return report;
    }

    /// <summary>
    /// 把被改文件备份到 &lt;backupRoot&gt;/&lt;timestamp&gt;/&lt;相对路径&gt;；没有可备份内容时返回 null。
    /// 复制失败会抛异常，调用方必须在覆盖生成文件之前中止。
    /// <para>
    /// 只备份 <see cref="EditedGeneratedFile"/> 列表里的被改文件；<see cref="GenerationGuardReport.MissingFiles"/>
    /// 里的删除文件已经没有内容可复制，只保留在检测报告里（因此“只有删除”的报告返回 null，不创建备份目录）。
    /// </para>
    /// <para>
    /// backupRoot 为 null 或空白时沿用默认的 &lt;projectDirectory&gt;/_edits_backup/&lt;timestamp&gt;/
    /// （位于生成工程内，SDK 风格 csproj 的 **/*.cs 通配可能把备份的 .cs 一起编译）；
    /// CLI 的 --force 会显式传入工作区备份目录，让备份落在工程外，避免被编译。
    /// </para>
    /// </summary>
    /// <param name="report">由 <see cref="Inspect(string)"/> 得到的检测结果。</param>
    /// <param name="timestamp">备份子目录名；非法文件名字符会被替换为 '-'。</param>
    /// <param name="backupRoot">备份根目录；null/空白时用工程内的 <see cref="BackupFolderName"/>。</param>
    /// <exception cref="IOException">复制失败（磁盘满、文件被占用等）。</exception>
    /// <exception cref="UnauthorizedAccessException">没有写权限。</exception>
    public static string? BackupEditedFiles(
        GenerationGuardReport report,
        string timestamp,
        string? backupRoot = null)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (report.EditedFiles.Count == 0 || string.IsNullOrWhiteSpace(report.ProjectDirectory))
        {
            return null;
        }

        var projectRoot = report.ProjectDirectory;
        if (!Directory.Exists(projectRoot))
        {
            return null;
        }

        var root = ResolveBackupRoot(projectRoot, backupRoot);
        var backupDirectory = Path.Combine(root, SanitizeTimestamp(timestamp));
        var copied = 0;
        foreach (var edited in report.EditedFiles)
        {
            var relativePath = NormalizeRelativePath(edited.RelativePath);
            if (relativePath is null)
            {
                continue;
            }

            var source = ResolveUnder(projectRoot, relativePath);
            if (source is null || !File.Exists(source))
            {
                // 文件在检测之后被删掉：没有内容要保，跳过。
                continue;
            }

            var destination = Path.Combine(backupDirectory, relativePath);
            var directory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.Copy(source, destination, overwrite: true);
            copied++;
        }

        return copied == 0 ? null : backupDirectory;
    }

    private static string ResolveBackupRoot(string projectRoot, string? backupRoot)
    {
        if (string.IsNullOrWhiteSpace(backupRoot))
        {
            return Path.Combine(projectRoot, BackupFolderName);
        }

        // 外部备份根由调用方（CLI）传入：规范化成绝对路径，时间戳子目录仍走同一套清洗。
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(backupRoot));
    }

    private static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string? NormalizeRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return PathSafety.ValidateRelative(path);
        }
        catch (ForgePathException)
        {
            return null;
        }
    }

    private static string? ResolveUnder(string root, string relativePath)
    {
        try
        {
            var combined = Path.GetFullPath(Path.Combine(root, relativePath));
            return PathSafety.IsUnder(root, combined) ? combined : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string SanitizeTimestamp(string? timestamp)
    {
        var raw = (timestamp ?? string.Empty).Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            builder.Append(Array.IndexOf(invalid, ch) >= 0 || ch is '/' or '\\' ? '-' : ch);
        }

        var safe = builder.ToString().Trim().TrimEnd('.', ' ');
        if (safe.Length == 0)
        {
            return "unknown";
        }

        return safe.Length <= 64 ? safe : safe[..64];
    }

    private sealed class ManifestProbe
    {
        [System.Text.Json.Serialization.JsonPropertyName("planFingerprint")]
        public string? PlanFingerprint { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("files")]
        public List<ManifestFileProbe>? Files { get; set; }
    }

    private sealed class ManifestFileProbe
    {
        [System.Text.Json.Serialization.JsonPropertyName("path")]
        public string? Path { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("sha256")]
        public string? Sha256 { get; set; }
    }
}

using System.Globalization;
using System.Text;
using System.Text.Json;
using GalA11yForge.Core.Generation;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;

namespace GalA11yForge.Cli;

/// <summary>
/// build/install 的两个生成前置，独立成纯函数便于单测：
/// 1) --reuse：计划指纹和生成工程一致才复用（否则 E_GENERATE_STALE）；
/// 2) 重新生成前：生成工程被手改时默认拒绝（E_GENERATE_EDITS），--force 先备份。
/// 只读生成工程/工作区，不读写游戏目录。
/// </summary>
internal static class GenerationReuse
{
    /// <summary>
    /// --reuse：校验 03-generate 的账本与计划指纹，通过后返回可复用的 GenerationResult。
    /// 账本缺失（旧版生成器 / 还没写账本的引擎）不再报 E_GENERATE_STALE：返回降级判定，
    /// 由调用方退化为普通构建并说明原因；有账本但指纹缺失/不符仍 E_GENERATE_STALE（退出码 5）。
    /// </summary>
    public static ForgeResult<ReuseDecision> ReadReused(PatchPlan plan, string projectDirectory)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);

        var currentFingerprint = PlanFingerprint.Compute(plan);
        var currentShort = currentFingerprint[..Math.Min(8, currentFingerprint.Length)];
        var guard = GenerationGuard.Inspect(projectDirectory);
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["projectDirectory"] = projectDirectory,
            ["currentFingerprint"] = currentFingerprint,
        };

        if (!guard.DirectoryExists)
        {
            return ForgeResult<ReuseDecision>.Failure(ForgeError.Create(
                ForgeErrorCodes.GenerateStale,
                $"--reuse 需要已有的生成工程，但目录不存在：{projectDirectory}。",
                "先正常跑一次 forge generate（或 forge build/install）把工程生成出来；之后只改生成代码时才用 --reuse。",
                details));
        }

        if (!guard.ManifestExists)
        {
            // A5：没有账本就无法核对计划指纹，但 03-generate 里的工程往往还是好的。
            // 不判死刑：上层退化为正常构建（会先走改动闸门），并明确告诉用户 --reuse 为什么没生效。
            return ForgeResult<ReuseDecision>.Success(ReuseDecision.Degrade(ReuseDecision.NoManifestReason));
        }

        if (string.IsNullOrWhiteSpace(guard.ManifestPlanFingerprint))
        {
            return ForgeResult<ReuseDecision>.Failure(ForgeError.Create(
                ForgeErrorCodes.GenerateStale,
                $"生成工程里的 forge.manifest.json 没有计划指纹，无法确认还能不能复用：{projectDirectory}。",
                "这个工程是旧版生成器产出的：重新生成一次后 --reuse 才可用（0.2.87 起 Unity Mono 与 Ren'Py 生成器都会写这个账本）。",
                details));
        }

        if (!string.Equals(guard.ManifestPlanFingerprint, currentFingerprint, StringComparison.OrdinalIgnoreCase))
        {
            var projectShort = guard.ManifestPlanFingerprint[..Math.Min(8, guard.ManifestPlanFingerprint.Length)];
            details["projectFingerprint"] = guard.ManifestPlanFingerprint;
            return ForgeResult<ReuseDecision>.Failure(ForgeError.Create(
                ForgeErrorCodes.GenerateStale,
                $"--reuse 不能复用：计划已经变了（当前指纹 {currentShort}…，工程指纹 {projectShort}…）。",
                "改过 tuning.json/profile 或重新 analyze 导致计划变化时，请先正常 forge build/install 重新生成；只改了生成工程里的代码才用 --reuse。",
                details));
        }

        var generation = ReadGenerationResult(projectDirectory)
            ?? new GenerationResult { ProjectDirectory = projectDirectory };
        generation.ProjectDirectory = projectDirectory;
        generation.Metadata["reused"] = "true";
        generation.Metadata["planFingerprint"] = currentFingerprint;
        return ForgeResult<ReuseDecision>.Success(ReuseDecision.Reuse(generation, currentFingerprint));
    }

    /// <summary>
    /// 重新生成前的改动闸门。返回 Ok(null)=可以直接生成；Ok(备份目录)=已备份、可以生成；
    /// Failure(E_GENERATE_EDITS)=被手改且没给 --force；Failure(E_IO)=备份失败必须中止。
    /// <paramref name="ledgerMissing"/> 为 true 表示目录非空但没有账本（旧工程），调用方应提示“检测不了”。
    /// <paramref name="backupRoot"/> 为空时沿用 Core 默认（工程内 _edits_backup，可能被 csproj 通配编译）；
    /// CLI 三条路径都传工作区外的备份根，避免备份的 .cs 被 SDK 风格工程一起编译。
    /// <paramref name="generateCommand"/> 为 true 时提示语按 generate 写（generate 没有 --reuse 选项）。
    /// </summary>
    public static ForgeResult<string?> CheckEditsBeforeGenerate(
        string projectDirectory,
        bool force,
        string timestamp,
        out bool ledgerMissing,
        string? backupRoot = null,
        bool generateCommand = false)
    {
        ledgerMissing = false;
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);

        // A1：Hooks/User/** 是用户自有代码，不参与“生成工程被手改”的判定——
        // 不报 E_GENERATE_EDITS、不备份、不移走，否则重新生成（尤其 --force）每次都被它们卡住。
        var guard = ExcludeUserOwnedEntries(GenerationGuard.Inspect(projectDirectory));
        if (!guard.DirectoryExists)
        {
            return ForgeResult<string?>.Success(null);
        }

        if (!guard.ManifestExists)
        {
            var hasFiles = Directory.EnumerateFiles(projectDirectory, "*", SearchOption.AllDirectories)
                .Any(path => !IsUnderBackup(projectDirectory, path) && !IsUserOwnedFile(projectDirectory, path));
            if (!hasFiles)
            {
                return ForgeResult<string?>.Success(null);
            }

            if (!force)
            {
                // 没有账本就无法知道哪些文件被改过；只提示，不猜着删。
                ledgerMissing = true;
                return ForgeResult<string?>.Success(null);
            }

            // --force 且没有账本：无法逐文件核对，只能把整个生成目录挪进备份再重新生成。
            // 备份成功才动原文件；任何一步失败都中止，绝不先删后备份。
            try
            {
                var movedTo = MoveProjectContentsToBackup(projectDirectory, timestamp, backupRoot);
                return ForgeResult<string?>.Success(movedTo);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return ForgeResult<string?>.Failure(ForgeError.Create(
                    ForgeErrorCodes.Io,
                    $"备份生成工程失败，已中止（避免直接覆盖你的改动）：{projectDirectory}。",
                    ex.Message));
            }
        }

        if (!guard.HasEdits)
        {
            return ForgeResult<string?>.Success(null);
        }

        var edited = guard.EditedFiles.Select(file => file.RelativePath).ToList();
        var missing = guard.MissingFiles.ToList();
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["projectDirectory"] = projectDirectory,
            ["editedCount"] = edited.Count.ToString(CultureInfo.InvariantCulture),
            ["editedFiles"] = string.Join("; ", edited.Take(10)),
            ["missingCount"] = missing.Count.ToString(CultureInfo.InvariantCulture),
            ["missingFiles"] = string.Join("; ", missing.Take(10)),
        };

        var difference = new List<string>();
        if (edited.Count > 0) { difference.Add($"{edited.Count} 个文件被手工改过"); }
        if (missing.Count > 0) { difference.Add($"{missing.Count} 个文件被删除/缺失"); }
        var differenceText = difference.Count == 0 ? "内容不一致" : string.Join("、", difference);

        if (!force)
        {
            var backupHint = DescribeBackupDirectory(backupRoot, timestamp);
            var suggestion = (generateCommand
                ? $"generate 没有 --reuse 选项；想保留改动继续，请改用 forge build --reuse 或 forge install --reuse（直接复用现有生成工程）。确实要重新生成：加 --force（会先把被改文件备份到 {backupHint}）。"
                : $"只想保留改动并重新构建/安装：加 --reuse；确实要重新生成：加 --force（会先把被改文件备份到 {backupHint}）。")
                + $" 用户钩子请放在 {UserHooksRelativeDirectory}/ 下：重新生成时会原样保留、随 build 一起编译，不会被当成手改。";
            return ForgeResult<string?>.Failure(ForgeError.Create(
                ForgeErrorCodes.GenerateEdits,
                $"生成工程里 {differenceText}，和生成时记录不一致；为免覆盖你的改动，这次拒绝重新生成：{projectDirectory}。",
                suggestion,
                details));
        }

        try
        {
            var backup = GenerationGuard.BackupEditedFiles(guard, timestamp, backupRoot);

            // 只有删除、没有手改时 Core 没有文件可复制、返回 null；但仍要留下 DELETED-FILES.txt
            // 说明哪些文件生成后被删掉，不能只报“0 个文件被手工改过”就静默重建。
            backup ??= missing.Count > 0 ? ResolveBackupDirectory(projectDirectory, timestamp, backupRoot) : null;
            if (backup is null)
            {
                return ForgeResult<string?>.Success(null);
            }

            if (missing.Count > 0)
            {
                WriteDeletedFilesNote(backup, missing);
            }

            // Ren'Py 生成器写盘前会预检：已存在且和旧账本指纹不一致的文件直接拒绝覆盖
            // （E_ARTIFACT_INVALID）。只备份不移走，--force 在 Ren'Py 上仍然会失败；
            // 所以备份成功后把被改文件从工程目录移走，让生成器重新写一份干净的。
            foreach (var relativePath in edited)
            {
                MoveEditedFileToBackup(projectDirectory, relativePath, backup);
            }

            return ForgeResult<string?>.Success(backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ForgeResult<string?>.Failure(ForgeError.Create(
                ForgeErrorCodes.Io,
                $"备份或移走被改动的生成文件失败，已中止（避免直接覆盖你的改动）：{projectDirectory}。",
                ex.Message,
                details));
        }
    }

    /// <summary>判断路径是否位于 03-generate/_edits_backup 之下（移动时跳过，避免备份挪自己）。</summary>
    private static bool IsUnderBackup(string projectDirectory, string path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        var backup = Path.Combine(root, GenerationGuard.BackupFolderName);
        return string.Equals(Path.GetFullPath(path), backup, StringComparison.OrdinalIgnoreCase)
            || Path.GetFullPath(path).StartsWith(backup + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>把账本里属于 Hooks/User/** 的条目摘掉（用户自有的新增/修改不算生成工程被手改）。</summary>
    private static GenerationGuardReport ExcludeUserOwnedEntries(GenerationGuardReport report)
    {
        if (!report.EditedFiles.Any(file => IsUserOwnedPath(file.RelativePath))
            && !report.MissingFiles.Any(IsUserOwnedPath))
        {
            return report;
        }

        var filtered = new GenerationGuardReport
        {
            ProjectDirectory = report.ProjectDirectory,
            DirectoryExists = report.DirectoryExists,
            ManifestExists = report.ManifestExists,
            ManifestPlanFingerprint = report.ManifestPlanFingerprint,
        };
        filtered.EditedFiles.AddRange(report.EditedFiles.Where(file => !IsUserOwnedPath(file.RelativePath)));
        filtered.MissingFiles.AddRange(report.MissingFiles.Where(path => !IsUserOwnedPath(path)));
        return filtered;
    }

    /// <summary>把被改文件移进备份目录对应位置；目标已存在时覆盖（备份里是同名原件）。</summary>
    private static void MoveEditedFileToBackup(string projectDirectory, string relativePath, string backupRoot)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        var source = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!source.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException($"拒绝移动工程目录之外的文件：{relativePath}");
        }

        if (!File.Exists(source))
        {
            return;
        }

        var destination = Path.Combine(backupRoot, relativePath);
        var parent = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.Move(source, destination, overwrite: true);
    }

    /// <summary>
    /// 没有改动账本时的 --force：整个生成目录（备份夹除外）挪进
    /// &lt;backupRoot&gt;/&lt;时间戳&gt;/（backupRoot 为空时退回工程内 _edits_backup/）。
    /// </summary>
    private static string MoveProjectContentsToBackup(string projectDirectory, string timestamp, string? backupRoot)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        var safeTimestamp = string.Concat(timestamp.Select(ch =>
            char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '-'));
        if (safeTimestamp.Length == 0)
        {
            safeTimestamp = "backup";
        }

        var backupBase = string.IsNullOrWhiteSpace(backupRoot)
            ? Path.Combine(root, GenerationGuard.BackupFolderName)
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(backupRoot));
        var backupRootPath = Path.Combine(backupBase, safeTimestamp);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToList())
        {
            if (IsUnderBackup(root, file) || IsUserOwnedFile(root, file))
            {
                continue;
            }

            var relative = Path.GetRelativePath(root, file);
            var destination = Path.Combine(backupRootPath, relative);
            var parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.Move(file, destination, overwrite: true);
        }

        return backupRootPath;
    }

    /// <summary>给用户看的备份位置：CLI 传了工作区备份根时给绝对路径，否则给工程内默认相对路径。</summary>
    private static string DescribeBackupDirectory(string? backupRoot, string timestamp)
    {
        if (string.IsNullOrWhiteSpace(backupRoot))
        {
            return Path.Combine(GenerationGuard.BackupFolderName, timestamp) + Path.DirectorySeparatorChar;
        }

        return Path.Combine(Path.GetFullPath(backupRoot), timestamp) + Path.DirectorySeparatorChar;
    }

    /// <summary>
    /// 只有删除、没有手改时用来算备份目录：规则与 Core 的 BackupEditedFiles 一致
    /// （backupRoot 为空→工程内 _edits_backup；时间戳做同一套文件名清洗）。
    /// </summary>
    private static string ResolveBackupDirectory(string projectDirectory, string timestamp, string? backupRoot)
    {
        var projectRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        var backupBase = string.IsNullOrWhiteSpace(backupRoot)
            ? Path.Combine(projectRoot, GenerationGuard.BackupFolderName)
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(backupRoot));
        return Path.Combine(backupBase, SanitizeTimestamp(timestamp));
    }

    /// <summary>与 Core 的备份时间戳清洗规则保持一致，保证清单和备份目录同源。</summary>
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

    /// <summary>被删除的生成文件没有内容可备份，写一份人读清单，避免静默重建。</summary>
    private static void WriteDeletedFilesNote(string backupDirectory, IReadOnlyList<string> missingFiles)
    {
        Directory.CreateDirectory(backupDirectory);
        var builder = new StringBuilder();
        builder.AppendLine("DELETED-FILES.txt");
        builder.AppendLine();
        builder.AppendLine("这些文件生成后被删除，没有原内容可以备份（文件已不存在）。");
        builder.AppendLine("本次 --force 会按正常流程把它们重新生成；如果想保留“删除”这个改动，请改用 --reuse，不要用 --force。");
        builder.AppendLine();
        builder.AppendLine("被删除/缺失的文件：");
        foreach (var relativePath in missingFiles)
        {
            builder.AppendLine("- " + relativePath);
        }

        var path = Path.Combine(backupDirectory, "DELETED-FILES.txt");
        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>读 03-generate/generation.json；没有/坏了都返回 null，由调用方回退成“目录即工程”。</summary>
    private static GenerationResult? ReadGenerationResult(string projectDirectory)
    {
        var path = Path.Combine(projectDirectory, "generation.json");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return ForgeJson.Deserialize<GenerationResult>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 生成工程里约定给用户写的钩子目录（相对工程根，'/' 分隔）。生成器不写这里；
    /// 重新生成（含 --force）前 CLI 会先把它整目录快照到临时目录、生成后原样恢复，
    /// 所以这些文件既不会被当成“手改生成文件”拦下，也不会进 backup/generate-edits。
    /// </summary>
    public const string UserHooksRelativeDirectory = "Hooks/User";

    /// <summary>相对路径是否属于用户自有代码目录 Hooks/User/**（大小写不敏感）。</summary>
    public static bool IsUserOwnedPath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        var normalized = relativePath.Replace('\\', '/').Trim().Trim('/');
        return normalized.Equals(UserHooksRelativeDirectory, StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith(UserHooksRelativeDirectory + "/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>绝对路径是否位于生成工程的 Hooks/User/ 下（“无账本整目录备份”时跳过它）。</summary>
    private static bool IsUserOwnedFile(string projectDirectory, string absolutePath)
    {
        string root;
        string full;
        try
        {
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
            full = Path.GetFullPath(absolutePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return IsUserOwnedPath(Path.GetRelativePath(root, full));
    }

    /// <summary>
    /// 把 &lt;project&gt;/Hooks/User/ 下的全部文件复制一份到临时快照目录（不动原文件）。
    /// 目录不存在时返回 null（没有用户钩子，正常生成即可）。
    /// </summary>
    public static UserHooksSnapshot? CaptureUserHooks(string projectDirectory, string snapshotRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotRoot);

        var projectRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        var source = Path.Combine(projectRoot, UserHooksRelativeDirectory.Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(source))
        {
            return null;
        }

        var files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
        var snapshotDirectory = Path.Combine(Path.GetFullPath(snapshotRoot), "Hooks", "User");
        Directory.CreateDirectory(snapshotDirectory);

        var relatives = new List<string>(files.Count);
        foreach (var file in files)
        {
            var relative = Path.GetRelativePath(source, file);
            var destination = Path.Combine(snapshotDirectory, relative);
            var parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.Copy(file, destination, overwrite: true);
            relatives.Add(relative);
        }

        return new UserHooksSnapshot
        {
            ProjectDirectory = projectRoot,
            SourceDirectory = source,
            SnapshotDirectory = snapshotDirectory,
            RelativePaths = relatives,
        };
    }

    /// <summary>把快照里的用户钩子文件复制回 &lt;project&gt;/Hooks/User/（覆盖生成器可能重写的同名文件）。</summary>
    public static int RestoreUserHooks(UserHooksSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Directory.CreateDirectory(snapshot.SourceDirectory);
        var restored = 0;
        foreach (var relative in snapshot.RelativePaths)
        {
            var source = Path.Combine(snapshot.SnapshotDirectory, relative);
            if (!File.Exists(source))
            {
                continue;
            }

            var destination = Path.Combine(snapshot.SourceDirectory, relative);
            var parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.Copy(source, destination, overwrite: true);
            restored++;
        }

        return restored;
    }

    /// <summary>删除临时快照目录；清不掉不影响生成结果（快照里还有用户代码，留给工作区清理更安全）。</summary>
    public static void DeleteUserHooksSnapshot(UserHooksSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return;
        }

        try
        {
            if (Directory.Exists(snapshot.SnapshotDirectory))
            {
                Directory.Delete(snapshot.SnapshotDirectory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不是业务错误。
        }
    }

    /// <summary>
    /// --reuse-build：定位已有构建结果。优先读 04-build/build.json；文件缺失或产物已不在，
    /// 就退到 work/build-*（工作区与生成工程下都找）挑最新的、目录里直接含 DLL 的构建目录。
    /// 都找不到返回 E_ARTIFACT_INVALID（退出码 5），并提示先 forge build。
    /// </summary>
    public static ForgeResult<ReusedBuildLocation> LocateReusedBuild(
        string stageBuildJsonPath,
        string? generationDirectory,
        string? workRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stageBuildJsonPath);
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["buildJson"] = stageBuildJsonPath,
        };
        if (!string.IsNullOrWhiteSpace(workRoot))
        {
            details["workRoot"] = workRoot;
        }

        if (!string.IsNullOrWhiteSpace(generationDirectory))
        {
            details["generationDirectory"] = generationDirectory;
        }

        var stageBuild = TryReadBuildResult(stageBuildJsonPath);
        if (stageBuild is not null)
        {
            var artifacts = UsableArtifacts(stageBuild);
            if (artifacts.Count > 0)
            {
                stageBuild.Artifacts = artifacts;
                return ForgeResult<ReusedBuildLocation>.Success(new ReusedBuildLocation
                {
                    Build = stageBuild,
                    FromFallback = false,
                });
            }
        }

        var fallback = FindBuildDirectoryWithDlls(workRoot, generationDirectory);
        if (fallback is not null)
        {
            return ForgeResult<ReusedBuildLocation>.Success(new ReusedBuildLocation
            {
                Build = fallback,
                FromFallback = true,
            });
        }

        var stageProblem = stageBuild is null
            ? $"没有可用的 04-build/build.json：{stageBuildJsonPath}"
            : $"04-build/build.json 里登记的构建产物已经不存在：{stageBuildJsonPath}";
        return ForgeResult<ReusedBuildLocation>.Failure(ForgeError.Create(
            ForgeErrorCodes.ArtifactInvalid,
            $"--reuse-build 找不到可安装的构建产物（{stageProblem}；work/build-* 里也没有含 DLL 的目录）。",
            "先跑一次 forge build 把构建产物生成出来，再用 forge install --reuse-build；或者直接 forge install（会重新生成并构建）。",
            details));
    }

    private static BuildResult? TryReadBuildResult(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return ForgeJson.Deserialize<BuildResult>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>把 BuildResult.Artifacts 解析成实际存在的 DLL 绝对路径（相对路径按 OutputDirectory 解析）。</summary>
    private static List<string> UsableArtifacts(BuildResult build)
    {
        var result = new List<string>();
        string? outputDirectory = null;
        if (!string.IsNullOrWhiteSpace(build.OutputDirectory))
        {
            try
            {
                outputDirectory = Path.GetFullPath(build.OutputDirectory);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                outputDirectory = null;
            }
        }

        foreach (var artifact in build.Artifacts)
        {
            if (string.IsNullOrWhiteSpace(artifact))
            {
                continue;
            }

            string path;
            try
            {
                path = Path.IsPathRooted(artifact)
                    ? Path.GetFullPath(artifact)
                    : outputDirectory is null
                        ? string.Empty
                        : Path.GetFullPath(Path.Combine(outputDirectory, artifact));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (path.Length > 0
                && File.Exists(path)
                && string.Equals(Path.GetExtension(path), ".dll", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(path);
            }
        }

        return result;
    }

    /// <summary>在 work/build-* 里挑最新的、目录里直接含 DLL 的构建目录（PluginBuilder 的产物布局）。</summary>
    private static BuildResult? FindBuildDirectoryWithDlls(string? workRoot, string? generationDirectory)
    {
        var searchRoots = new List<string>();
        if (!string.IsNullOrWhiteSpace(workRoot))
        {
            searchRoots.Add(workRoot);
        }

        if (!string.IsNullOrWhiteSpace(generationDirectory))
        {
            var projectWork = Path.Combine(generationDirectory, "work");
            if (Directory.Exists(projectWork))
            {
                searchRoots.Add(projectWork);
            }
        }

        foreach (var root in searchRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            var best = Directory.EnumerateDirectories(root, "build-*", SearchOption.TopDirectoryOnly)
                .Select(directory => new
                {
                    Directory = directory,
                    Dlls = Directory.EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly)
                        .Select(Path.GetFullPath)
                        .OrderBy(path => path, StringComparer.Ordinal)
                        .ToList(),
                })
                .Where(candidate => candidate.Dlls.Count > 0)
                .OrderByDescending(candidate => Directory.GetLastWriteTimeUtc(candidate.Directory))
                .FirstOrDefault();
            if (best is not null)
            {
                return new BuildResult
                {
                    OutputDirectory = Path.GetFullPath(best.Directory),
                    Artifacts = best.Dlls,
                    Metadata = new Dictionary<string, string>(StringComparer.Ordinal),
                };
            }
        }

        return null;
    }
}

/// <summary>--reuse 的判定结果：Reused=true 表示可直接复用 03-generate；否则应退化为普通构建。</summary>
internal sealed class ReuseDecision
{
    /// <summary>没有 forge.manifest.json（旧工程 / 还没写账本的引擎），无法核对计划指纹。</summary>
    public const string NoManifestReason = "no-manifest";

    public bool Reused { get; private init; }

    public string? DegradedReason { get; private init; }

    public GenerationResult? Generation { get; private init; }

    public string? PlanFingerprint { get; private init; }

    public static ReuseDecision Reuse(GenerationResult generation, string planFingerprint) => new()
    {
        Reused = true,
        Generation = generation,
        PlanFingerprint = planFingerprint,
    };

    public static ReuseDecision Degrade(string reason) => new() { DegradedReason = reason };
}

/// <summary>用户钩子目录（Hooks/User/**）的临时快照句柄：记录快照目录与文件清单，生成后原样恢复。</summary>
internal sealed class UserHooksSnapshot
{
    public string ProjectDirectory { get; init; } = string.Empty;

    public string SourceDirectory { get; init; } = string.Empty;

    public string SnapshotDirectory { get; init; } = string.Empty;

    public IReadOnlyList<string> RelativePaths { get; init; } = Array.Empty<string>();

    public int FileCount => RelativePaths.Count;
}

/// <summary>--reuse-build 定位到的构建结果及其来源。</summary>
internal sealed class ReusedBuildLocation
{
    public BuildResult Build { get; init; } = new();

    /// <summary>true 表示 04-build/build.json 不可用，产物是从 work/build-* 里找回来的。</summary>
    public bool FromFallback { get; init; }
}

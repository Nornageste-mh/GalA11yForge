using System.Text.Json;
using GalA11yForge.Core;
using GalA11yForge.Core.Abstractions;
using GalA11yForge.Core.Generation;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Workspaces;
using GalA11yForge.Generators.Internal;
using GalA11yForge.Generators.Templates;

namespace GalA11yForge.Generators;

/// <summary>
/// RPG Maker MV / MZ 无障碍插件生成器（纯 JS 插件，不编译 DLL，不使用 BepInEx）。
///
/// <para>
/// 固定 6 件产物：<c>GalA11y_RPGMaker.js</c>、<c>install.ps1</c>、<c>uninstall.ps1</c>、
/// <c>forge.manifest.json</c>、<c>README-A11Y.txt</c>、<c>NOTICE-A11Y.txt</c>，
/// 全部 UTF-8 无 BOM（脚本内提示文字只用 ASCII，避免 PowerShell 5.1 把无 BOM UTF-8 当 ANSI 读）。
/// </para>
///
/// <para>
/// 硬性边界：只写 <c>outputDirectory</c> 内部；不写游戏目录；不复制上游插件源码；
/// 产物里保留 aefren/F&amp;H 与 Craig Brett/rpgmaker-mv-access 的 MIT 版权与全文。
/// 相同输入（plan + 游戏路径 + 引擎 family）产物字节相同。
/// </para>
/// </summary>
public sealed class RpgMakerGenerator : ICodeGenerator
{
    /// <summary>MV 的检测 family id（设计文档 §3）。</summary>
    public const string EngineIdMv = "rpgmaker_mv";

    /// <summary>MZ 的检测 family id（设计文档 §3）。</summary>
    public const string EngineIdMz = "rpgmaker_mz";

    /// <summary>写进 forge.manifest.json 的 generator 名，用于防止多个生成器互相覆盖。</summary>
    public const string GeneratorName = "rpgmaker";

    public const string PluginName = RpgMakerScriptTemplate.PluginName;
    public const string PluginFileName = PluginName + ".js";

    public const string InstallScriptFileName = "install.ps1";

    public const string UninstallScriptFileName = "uninstall.ps1";

    public const string ReadmeFileName = "README-A11Y.txt";

    public const string NoticeFileName = "NOTICE-A11Y.txt";

    /// <summary>MV 的插件目录（相对游戏根，'/' 分隔）。</summary>
    public const string MvPluginDirectory = "www/js/plugins";

    /// <summary>MZ 的插件目录（相对游戏根，'/' 分隔）。</summary>
    public const string MzPluginDirectory = "js/plugins";

    /// <summary>MV 的插件注册文件（相对游戏根）。</summary>
    public const string MvRegisterFile = "www/js/plugins.js";

    /// <summary>MZ 的插件注册文件（相对游戏根）。</summary>
    public const string MzRegisterFile = "js/plugins.js";

    /// <summary>CLI 的 build 阶段看到这个值就知道该引擎是纯 JS 插件、没有 dotnet 工程可构建。</summary>
    public const string BuildMode = "js-plugin-no-build";

    public Task<ForgeResult<GenerationResult>> GenerateAsync(
        GameContext context,
        PatchPlan plan,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(Generate(context, plan, outputDirectory));
    }

    private static ForgeResult<GenerationResult> Generate(GameContext context, PatchPlan plan, string outputDirectory)
    {
        if (plan.Route == PlanRoute.Unsupported)
        {
            return ForgeResult<GenerationResult>.Failure(GeneratorErrors.EngineUnsupported(
                "plan 的路线是 unsupported，不能生成 RPG Maker 插件。",
                "先运行 analyze 重新分析游戏；如果游戏不是 RPG Maker MV/MZ，请不要用本生成器。"));
        }

        var engineId = ResolveEngineId(plan.Target?.Engine);
        if (engineId is null)
        {
            var actual = plan.Target?.Engine ?? "(缺少 plan.target.engine)";
            return ForgeResult<GenerationResult>.Failure(GeneratorErrors.EngineUnsupported(
                $"RpgMakerGenerator 只支持 {EngineIdMv} / {EngineIdMz}，plan 给的是 {actual}。",
                "确认 plan.json 的 target.engine 是 rpgmaker_mv 或 rpgmaker_mz，再重新生成。"));
        }

        var isMz = string.Equals(engineId, EngineIdMz, StringComparison.Ordinal);
        var pluginDirectory = isMz ? MzPluginDirectory : MvPluginDirectory;
        var registerFile = isMz ? MzRegisterFile : MvRegisterFile;

        var slug = ResolveSlug(plan, context);
        if (string.IsNullOrWhiteSpace(slug))
        {
            return ForgeResult<GenerationResult>.Failure(GeneratorErrors.Argument(
                "plan 和 context 里都没有游戏 slug：生成器需要它来防止两个游戏共用输出目录。",
                "通过 CLI 运行（会自动设置 slug），或在 plan.json 填 gameSlug。"));
        }

        var gamePath = ResolveGamePath(plan, context);

        if (!TryResolveOutputDirectory(outputDirectory, context, gamePath, out var outputRoot, out var pathError))
        {
            return ForgeResult<GenerationResult>.Failure(pathError!);
        }

        if (!TryLoadPreviousManifest(outputRoot, slug, out var previous, out var manifestError))
        {
            return ForgeResult<GenerationResult>.Failure(manifestError!);
        }

        var files = BuildFiles(slug, isMz ? EngineIdMz : EngineIdMv, pluginDirectory, registerFile, gamePath, plan);
        var artifacts = files
            .Select(f => f.ToArtifact())
            .OrderBy(a => a.RelativePath, StringComparer.Ordinal)
            .ToList();

        var result = new GenerationResult
        {
            ProjectDirectory = outputRoot,
            Artifacts = artifacts,
            Metadata = BuildMetadata(slug, engineId, pluginDirectory, registerFile, files, plan, context.DryRun),
        };

        if (context.DryRun)
        {
            return ForgeResult<GenerationResult>.Success(result);
        }

        try
        {
            WriteFiles(outputRoot, files, previous);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ForgeResult<GenerationResult>.Failure(GeneratorErrors.Io(
                $"写入 RPG Maker 生成物失败：{outputRoot}：{ex.Message}",
                "检查输出目录是否被占用、是否有写权限，然后重试。"));
        }

        return ForgeResult<GenerationResult>.Success(result);
    }

    private static List<GeneratedFile> BuildFiles(
        string slug,
        string engineId,
        string pluginDirectory,
        string registerFile,
        string gamePath,
        PatchPlan plan)
    {
        var engineLabel = string.Equals(engineId, EngineIdMz, StringComparison.Ordinal) ? "RPG Maker MZ" : "RPG Maker MV";
        var gameDirForReadme = string.IsNullOrWhiteSpace(gamePath) ? "<游戏目录>" : gamePath.Trim();
        var gameDirForScript = string.IsNullOrWhiteSpace(gamePath) ? "<game folder>" : EscapePowerShellSingleQuoted(gamePath.Trim());

        var tokens = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ENGINE_LABEL"] = engineLabel,
            ["PLUGIN_FILE"] = PluginFileName,
            ["PLUGIN_DIR"] = pluginDirectory,
            ["REGISTER_FILE"] = registerFile,
            ["GAME_DIR"] = gameDirForReadme,
            ["PS_GAME_DIR"] = gameDirForScript,
            ["VERSION"] = ForgeInfo.Version,
        };

        var files = new List<GeneratedFile>
        {
            TextFile(
                PluginFileName,
                ArtifactKind.Script,
                $"RPG Maker {engineLabel} 无障碍插件（ES5 单文件；aria-live 公告层 + 窗口钩子 + [A11ySpeech] 日志）",
                RpgMakerScriptTemplate.Text),
            TextFile(
                InstallScriptFileName,
                ArtifactKind.Script,
                "一键安装脚本：只调用 forge.exe install，不复制安装逻辑",
                TemplateRenderer.Render(RpgMakerInstallScriptTemplate.Text, tokens)),
            TextFile(
                UninstallScriptFileName,
                ArtifactKind.Script,
                "一键回滚脚本：只调用 forge.exe verify --rollback，不复制安装逻辑",
                TemplateRenderer.Render(RpgMakerUninstallScriptTemplate.Text, tokens)),
            TextFile(
                ReadmeFileName,
                ArtifactKind.Documentation,
                "给玩家/汉化组的说明：安装、确认朗读、配置、卸载、已知限制",
                TemplateRenderer.Render(RpgMakerReadmeTemplate.Text, tokens)),
            TextFile(
                NoticeFileName,
                ArtifactKind.Documentation,
                "上游 MIT 版权声明全文（aefren/F&H、Craig Brett/rpgmaker-mv-access）与本插件许可",
                RpgMakerNoticeTemplate.Render()),
        };

        foreach (var file in files)
        {
            var problems = ArtifactTextValidator.Validate(file.RelativePath, TextFileCodec.Decode(file.Content, out _));
            if (problems.Count > 0)
            {
                throw new InvalidOperationException("生成物自检失败：" + string.Join("；", problems));
            }
        }

        files.Add(BuildManifest(slug, engineId, files, plan));

        return files
            .OrderBy(f => f.RelativePath, StringComparer.Ordinal)
            .ToList();
    }

    private static GeneratedFile BuildManifest(
        string slug,
        string engineId,
        IReadOnlyList<GeneratedFile> contentFiles,
        PatchPlan plan)
    {
        var manifest = new GeneratorManifest
        {
            SchemaVersion = GeneratorManifest.CurrentSchemaVersion,
            Generator = GeneratorName,
            GeneratorVersion = ForgeInfo.Version,
            FrameworkFingerprint = string.Empty,
            GameSlug = slug,
            Namespace = RpgMakerScriptTemplate.PluginName,
            PluginGuid = string.Empty,
            PluginVersion = ForgeInfo.Version,
            Engine = engineId,
            PlanFingerprint = PlanFingerprint.Compute(plan),
            Files = contentFiles
                .Select(f => new ManifestFileEntry
                {
                    Path = f.RelativePath,
                    Sha256 = DeterministicIds.Sha256Hex(f.Content),
                    Kind = f.Kind,
                })
                .OrderBy(f => f.Path, StringComparer.Ordinal)
                .ToList(),
            Sources = new List<ManifestSourceEntry>
            {
                new()
                {
                    Id = "aefren-fear-and-hunger-accessibility",
                    Sha256 = DeterministicIds.Sha256Hex(RpgMakerNoticeTemplate.AefrenMitText),
                },
                new()
                {
                    Id = "craigbrett17-rpgmaker-mv-access",
                    Sha256 = DeterministicIds.Sha256Hex(RpgMakerNoticeTemplate.CraigBrettMitText),
                },
            }
                .OrderBy(s => s.Id, StringComparer.Ordinal)
                .ToList(),
        };

        var json = TextFileCodec.ToCrLf(GeneratedJson.Serialize(manifest));
        return new GeneratedFile(
            GeneratorManifest.FileName,
            ArtifactKind.Other,
            "生成器写盘账本：6 件产物的 SHA256、来源哈希与 plan 指纹（--reuse / 防覆盖用）",
            TextFileCodec.Utf8NoBom(json));
    }

    private static Dictionary<string, string> BuildMetadata(
        string slug,
        string engineId,
        string pluginDirectory,
        string registerFile,
        IReadOnlyList<GeneratedFile> files,
        PatchPlan plan,
        bool dryRun)
    {
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["generator"] = GeneratorName,
            ["generatorVersion"] = ForgeInfo.Version,
            ["engine"] = engineId,
            ["gameSlug"] = slug,
            ["pluginFile"] = PluginFileName,
            ["pluginDirectory"] = pluginDirectory,
            ["registerFile"] = registerFile,
            ["buildMode"] = BuildMode,
            ["planFingerprint"] = PlanFingerprint.Compute(plan),
            ["fileCount"] = files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["dryRun"] = dryRun ? "true" : "false",
            ["manifest"] = GeneratorManifest.FileName,
        };
    }

    private static GeneratedFile TextFile(string relativePath, ArtifactKind kind, string description, string text)
    {
        var normalized = TextFileCodec.ToCrLf(text);
        return new GeneratedFile(relativePath, kind, description, TextFileCodec.Utf8NoBom(normalized));
    }

    /// <summary>把 plan.target.engine 归一成 MV/MZ family；其它返回 null（明确报错，不猜）。</summary>
    private static string? ResolveEngineId(string? engine)
    {
        var value = engine?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        if (string.Equals(value, EngineIdMv, StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "rpgmaker_mv", StringComparison.OrdinalIgnoreCase))
        {
            return EngineIdMv;
        }

        if (string.Equals(value, EngineIdMz, StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "rpgmaker_mz", StringComparison.OrdinalIgnoreCase))
        {
            return EngineIdMz;
        }

        return null;
    }

    private static string ResolveSlug(PatchPlan plan, GameContext context)
    {
        var slug = plan.GameSlug?.Trim();
        if (!string.IsNullOrEmpty(slug))
        {
            return slug;
        }

        return context.Slug?.Trim() ?? string.Empty;
    }

    private static string ResolveGamePath(PatchPlan plan, GameContext context)
    {
        var fromPlan = plan.Target?.GamePath?.Trim();
        if (!string.IsNullOrEmpty(fromPlan))
        {
            return fromPlan;
        }

        return context.GameDirectory?.Trim() ?? string.Empty;
    }

    /// <summary>PowerShell 单引号字符串转义：' → ''，换行压成空格。</summary>
    private static string EscapePowerShellSingleQuoted(string value)
    {
        return value
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\n', ' ')
            .Replace('\r', ' ')
            .Replace("'", "''", StringComparison.Ordinal);
    }

    private static bool TryResolveOutputDirectory(
        string outputDirectory,
        GameContext context,
        string gamePath,
        out string outputRoot,
        out ForgeError? error)
    {
        outputRoot = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            error = GeneratorErrors.Argument(
                "输出目录不能为空：生成器只写工作区里的生成目录。",
                "用 --out <目录> 指定一个空目录（CLI 默认 03-generate）。");
            return false;
        }

        string candidate;
        try
        {
            var root = PathSafety.NormalizeRoot(context.WorkspaceRoot);
            candidate = Path.IsPathFullyQualified(outputDirectory)
                ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory))
                : PathSafety.ResolveUnder(root, outputDirectory);
            PathSafety.EnsureWriteAllowed(root, candidate, string.IsNullOrWhiteSpace(gamePath) ? null : gamePath);
        }
        catch (ForgePathException ex)
        {
            error = ex.Error;
            return false;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = GeneratorErrors.Argument(
                $"输出目录不是合法的路径：{outputDirectory}：{ex.Message}",
                "改用一个工作区内的相对路径或合法的绝对路径。");
            return false;
        }

        var normalizedRoot = PathSafety.NormalizeRoot(context.WorkspaceRoot);
        if (string.Equals(candidate, normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            error = GeneratorErrors.Argument(
                "输出目录不能是工作区根目录本身：生成器会往里写 6 个文件，可能覆盖你的东西。",
                "用 --out 指定工作区下的子目录，例如 03-generate。");
            return false;
        }

        if (File.Exists(candidate))
        {
            error = GeneratorErrors.Argument(
                $"输出目录已存在同名文件：{candidate}",
                "删除该文件或换一个输出目录。");
            return false;
        }

        outputRoot = candidate;
        return true;
    }

    private static bool TryLoadPreviousManifest(
        string outputRoot,
        string slug,
        out GeneratorManifest? previous,
        out ForgeError? error)
    {
        previous = null;
        error = null;

        if (!Directory.Exists(outputRoot))
        {
            return true;
        }

        string[] entries;
        try
        {
            entries = Directory.GetFileSystemEntries(outputRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = GeneratorErrors.Io(
                $"无法读取输出目录：{outputRoot}：{ex.Message}",
                "检查目录权限后重试。");
            return false;
        }

        if (entries.Length == 0)
        {
            return true;
        }

        var manifestPath = Path.Combine(outputRoot, GeneratorManifest.FileName);
        if (!File.Exists(manifestPath))
        {
            error = GeneratorErrors.Argument(
                $"输出目录已有 {entries.Length} 个条目，且没有 {GeneratorManifest.FileName}：为避免覆盖你的文件，生成器拒绝写入。",
                "换一个空的 --out 目录，或确认该目录确实由 GalA11y Forge 生成并保留 forge.manifest.json。");
            return false;
        }

        GeneratorManifest? manifest;
        try
        {
            manifest = GeneratorManifest.TryRead(manifestPath);
        }
        catch (JsonException ex)
        {
            error = GeneratorErrors.ArtifactInvalid(
                $"既有的 {GeneratorManifest.FileName} 不是有效 JSON：{manifestPath}：{ex.Message}",
                "删除该文件（只删账本，不动其它文件）后重新生成；或换一个空输出目录。");
            return false;
        }

        if (manifest is null)
        {
            error = GeneratorErrors.ArtifactInvalid(
                $"既有的 {GeneratorManifest.FileName} 为空或不是 JSON 对象：{manifestPath}",
                "删除该账本后重新生成；或换一个空输出目录。");
            return false;
        }

        if (manifest.SchemaVersion != GeneratorManifest.CurrentSchemaVersion)
        {
            error = GeneratorErrors.ArtifactInvalid(
                $"既有的 {GeneratorManifest.FileName} schemaVersion 是 {manifest.SchemaVersion}，当前只支持 {GeneratorManifest.CurrentSchemaVersion}。",
                "用当前版本的 GalA11y Forge 重新生成；旧账本不要手改。");
            return false;
        }

        if (!string.Equals(manifest.Generator, GeneratorName, StringComparison.Ordinal))
        {
            error = GeneratorErrors.ArtifactInvalid(
                $"输出目录是其它生成器（{manifest.Generator}）的工程，拒绝覆盖。",
                "换一个空输出目录；每个引擎/生成器使用自己的生成目录。");
            return false;
        }

        if (!string.IsNullOrWhiteSpace(manifest.GameSlug)
            && !string.Equals(manifest.GameSlug, slug, StringComparison.OrdinalIgnoreCase))
        {
            error = GeneratorErrors.ArtifactInvalid(
                $"输出目录属于游戏 slug「{manifest.GameSlug}」，与本次「{slug}」不一致，拒绝覆盖。",
                "换一个空输出目录，或确认为同一个游戏后再生成。");
            return false;
        }

        foreach (var file in manifest.Files)
        {
            try
            {
                PathSafety.ValidateRelative(file.Path);
            }
            catch (ForgePathException ex)
            {
                error = GeneratorErrors.ArtifactInvalid(
                    $"既有的 {GeneratorManifest.FileName} 里有不安全的文件路径「{file.Path}」：{ex.Error.Message}",
                    "删除该账本后重新生成；不要手改账本里的路径。");
                return false;
            }
        }

        previous = manifest;
        return true;
    }

    private static void WriteFiles(string outputRoot, IReadOnlyList<GeneratedFile> files, GeneratorManifest? previous)
    {
        Directory.CreateDirectory(outputRoot);

        if (previous is not null)
        {
            var current = new HashSet<string>(files.Select(f => f.RelativePath), StringComparer.OrdinalIgnoreCase);
            foreach (var old in previous.Files)
            {
                if (current.Contains(old.Path))
                {
                    continue;
                }

                string stalePath;
                try
                {
                    stalePath = PathSafety.ResolveUnder(outputRoot, old.Path);
                }
                catch (ForgePathException)
                {
                    continue;
                }

                if (File.Exists(stalePath))
                {
                    File.Delete(stalePath);
                }
            }
        }

        foreach (var file in files)
        {
            var fullPath = PathSafety.ResolveUnder(outputRoot, file.RelativePath);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllBytes(fullPath, file.Content);
        }
    }
}

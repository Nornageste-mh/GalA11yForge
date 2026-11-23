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
/// TyranoScript 无障碍注入生成器（纯 JS 注入，不编译 DLL，不使用 BepInEx）。
///
/// <para>
/// 固定 6 件产物：<c>GalA11y_Tyrano.js</c>、<c>install.ps1</c>、<c>uninstall.ps1</c>、
/// <c>forge.manifest.json</c>、<c>README-A11Y.txt</c>、<c>NOTICE-A11Y.txt</c>，
/// 全部 UTF-8 无 BOM（ps1 内提示只用 ASCII，避免 PowerShell 5.1 把无 BOM UTF-8 当 ANSI 读）。
/// </para>
///
/// <para>
/// 硬性边界：只写 <c>outputDirectory</c> 内部；不写游戏目录；不读游戏剧本、不复制台词；
/// 产物只使用公开 DOM 结构 + aria-live，不复制第三方插件代码。
/// 相同输入（plan + 游戏路径）产物字节相同。
/// </para>
/// </summary>
public sealed class TyranoGenerator : ICodeGenerator
{
    /// <summary>检测 family id（设计文档 §2/§3）。</summary>
    public const string EngineId = "tyranoscript";

    /// <summary>写进 forge.manifest.json 的 generator 名，用于防止多个生成器互相覆盖。</summary>
    public const string GeneratorName = "tyrano";

    public const string PluginFileName = TyranoScriptTemplate.PluginName + ".js";

    public const string InstallScriptFileName = "install.ps1";

    public const string UninstallScriptFileName = "uninstall.ps1";

    public const string ReadmeFileName = "README-A11Y.txt";

    public const string NoticeFileName = "NOTICE-A11Y.txt";

    /// <summary>游戏入口文件（TyranoScript 必须有 index.html）。</summary>
    public const string IndexFileName = "index.html";

    /// <summary>注入脚本在游戏目录里的相对位置（'/' 分隔，写进 index.html）。</summary>
    public const string PluginDirectory = "data/others/gala11y";

    /// <summary>同一个相对位置的 Windows 形式（写进 PowerShell 脚本）。</summary>
    public const string PluginDirectoryWindows = @"data\others\gala11y";

    /// <summary>CLI 的 build 阶段看到这个值就知道是纯 JS 注入、没有 dotnet 工程可构建。</summary>
    public const string BuildMode = "js-plugin-no-build";

    /// <summary>页面里注入的 script 标签（README 与测试共用同一段文本）。</summary>
    public const string ScriptTag =
        "<script src=\"./" + PluginDirectory + "/" + PluginFileName + "\"></script>";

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
                "plan 的路线是 unsupported，不能生成 TyranoScript 注入补丁。",
                "先运行 analyze 重新分析游戏；如果游戏不是 TyranoScript，请不要用本生成器。"));
        }

        if (!IsTyranoEngine(plan.Target?.Engine))
        {
            var actual = plan.Target?.Engine ?? "(缺少 plan.target.engine)";
            return ForgeResult<GenerationResult>.Failure(GeneratorErrors.EngineUnsupported(
                $"TyranoGenerator 只支持 {EngineId}，plan 给的是 {actual}。",
                $"确认 plan.json 的 target.engine 是 {EngineId}，再重新生成。"));
        }

        var slug = ResolveSlug(plan, context);
        if (string.IsNullOrWhiteSpace(slug))
        {
            return ForgeResult<GenerationResult>.Failure(GeneratorErrors.Argument(
                "plan 和 context 里都没有游戏 slug：生成器需要它来防止两个游戏共用输出目录。",
                "通过 CLI 运行（会自动设置 slug），或在 plan.json 填 gameSlug。"));
        }

        var gamePath = ResolveGamePath(plan, context);
        if (!TryResolveGameRoot(gamePath, out var gameRoot, out var gameError))
        {
            return ForgeResult<GenerationResult>.Failure(gameError!);
        }

        if (!TryResolveOutputDirectory(outputDirectory, context, gameRoot, out var outputRoot, out var pathError))
        {
            return ForgeResult<GenerationResult>.Failure(pathError!);
        }

        if (!TryLoadPreviousManifest(outputRoot, slug, out var previous, out var manifestError))
        {
            return ForgeResult<GenerationResult>.Failure(manifestError!);
        }

        var files = BuildFiles(slug, gameRoot, plan);
        var artifacts = files
            .Select(f => f.ToArtifact())
            .OrderBy(a => a.RelativePath, StringComparer.Ordinal)
            .ToList();

        var result = new GenerationResult
        {
            ProjectDirectory = outputRoot,
            Artifacts = artifacts,
            Metadata = BuildMetadata(slug, gameRoot, files, plan, context.DryRun),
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
                $"写入 TyranoScript 生成物失败：{outputRoot}：{ex.Message}",
                "检查输出目录是否被占用、是否有写权限，然后重试。"));
        }

        return ForgeResult<GenerationResult>.Success(result);
    }

    private static List<GeneratedFile> BuildFiles(string slug, string gameRoot, PatchPlan plan)
    {
        var tokens = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ENGINE_LABEL"] = "TyranoScript",
            ["VERSION"] = ForgeInfo.Version,
            ["PLUGIN_FILE"] = PluginFileName,
            ["PLUGIN_DIR"] = PluginDirectory,
            ["PS_PLUGIN_DIR"] = PluginDirectoryWindows,
            ["INDEX_FILE"] = IndexFileName,
            ["MANIFEST_FILE"] = GeneratorManifest.FileName,
            ["GAME_DIR"] = gameRoot,
            ["PS_GAME_DIR"] = EscapePowerShellSingleQuoted(gameRoot),
        };

        var files = new List<GeneratedFile>
        {
            TextFile(
                PluginFileName,
                ArtifactKind.Script,
                "TyranoScript 无障碍注入脚本（ES5 单文件：aria-live 公告层 + MutationObserver + [A11ySpeech] 日志）",
                TyranoScriptTemplate.Text),
            TextFile(
                InstallScriptFileName,
                ArtifactKind.Script,
                "独立安装脚本：备份 index.html、注入 script 标签、复制插件（不依赖 forge.exe）",
                TemplateRenderer.Render(TyranoInstallScriptTemplate.Text, tokens)),
            TextFile(
                UninstallScriptFileName,
                ArtifactKind.Script,
                "幂等回滚脚本：还原 index.html、删除插件目录",
                TemplateRenderer.Render(TyranoUninstallScriptTemplate.Text, tokens)),
            TextFile(
                ReadmeFileName,
                ArtifactKind.Documentation,
                "给玩家/汉化组的说明：安装、确认朗读、配置、卸载、已知限制",
                TemplateRenderer.Render(TyranoReadmeTemplate.Text, tokens)),
            TextFile(
                NoticeFileName,
                ArtifactKind.Documentation,
                "本补丁 MIT 全文与来源/边界声明（TyranoScript 引擎本体不随包分发）",
                TemplateRenderer.Render(TyranoNoticeTemplate.Text, tokens)),
        };

        foreach (var file in files)
        {
            var problems = ArtifactTextValidator.Validate(file.RelativePath, TextFileCodec.Decode(file.Content, out _));
            if (problems.Count > 0)
            {
                throw new InvalidOperationException("生成物自检失败：" + string.Join("；", problems));
            }
        }

        files.Add(BuildManifest(slug, files, plan));

        return files
            .OrderBy(f => f.RelativePath, StringComparer.Ordinal)
            .ToList();
    }

    private static GeneratedFile BuildManifest(string slug, IReadOnlyList<GeneratedFile> contentFiles, PatchPlan plan)
    {
        var manifest = new GeneratorManifest
        {
            SchemaVersion = GeneratorManifest.CurrentSchemaVersion,
            Generator = GeneratorName,
            GeneratorVersion = ForgeInfo.Version,
            FrameworkFingerprint = string.Empty,
            GameSlug = slug,
            Namespace = TyranoScriptTemplate.PluginName,
            PluginGuid = string.Empty,
            PluginVersion = ForgeInfo.Version,
            Engine = EngineId,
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
            Sources = new List<ManifestSourceEntry>(),
        };

        var json = TextFileCodec.ToCrLf(GeneratedJson.Serialize(manifest));
        return new GeneratedFile(
            GeneratorManifest.FileName,
            ArtifactKind.Other,
            "生成器写盘账本：6 件产物的 SHA256、来源记录与 plan 指纹（--reuse / 防覆盖用）",
            TextFileCodec.Utf8NoBom(json));
    }

    private static Dictionary<string, string> BuildMetadata(
        string slug,
        string gameRoot,
        IReadOnlyList<GeneratedFile> files,
        PatchPlan plan,
        bool dryRun)
    {
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["generator"] = GeneratorName,
            ["generatorVersion"] = ForgeInfo.Version,
            ["engine"] = EngineId,
            ["gameSlug"] = slug,
            ["gameDirectory"] = gameRoot,
            ["pluginFile"] = PluginFileName,
            ["pluginDirectory"] = PluginDirectory,
            ["indexFile"] = IndexFileName,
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

    private static bool IsTyranoEngine(string? engine)
    {
        var value = engine?.Trim();
        return !string.IsNullOrEmpty(value)
            && (string.Equals(value, EngineId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "tyrano", StringComparison.OrdinalIgnoreCase));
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

    /// <summary>
    /// 确认游戏根目录里确实有 index.html：没有入口文件就不能注入，也不猜目录。
    /// 返回规范的绝对路径（用于 README/ps1 占位符）。
    /// </summary>
    private static bool TryResolveGameRoot(string gamePath, out string gameRoot, out ForgeError? error)
    {
        gameRoot = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(gamePath))
        {
            error = GeneratorErrors.Argument(
                "找不到游戏目录：TyranoScript 补丁必须注入游戏根目录的 index.html。",
                "在 plan.json 的 target.gamePath 填写游戏根目录，或用 --game 指定。");
            return false;
        }

        string candidate;
        string indexPath;
        try
        {
            candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gamePath.Trim()));
            indexPath = Path.Combine(candidate, IndexFileName);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = GeneratorErrors.Argument(
                $"游戏目录不是合法的路径：{gamePath}：{ex.Message}",
                "确认 --game 指向一个存在的 TyranoScript 游戏目录。");
            return false;
        }

        if (!File.Exists(indexPath))
        {
            error = GeneratorErrors.Argument(
                $"游戏目录里没有 {IndexFileName}：{candidate}。这不是 TyranoScript 游戏的根目录（或缺了入口文件）。",
                $"确认 --game 指向包含 {IndexFileName} 的游戏根目录；本生成器不会猜测或改写其它目录。");
            return false;
        }

        gameRoot = candidate;
        return true;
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

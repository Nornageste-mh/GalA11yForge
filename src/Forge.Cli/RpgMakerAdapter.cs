using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GalA11yForge.Build;
using GalA11yForge.Cli.ControlScan;
using GalA11yForge.Cli.KeyboardScan;
using GalA11yForge.Core;
using GalA11yForge.Core.Abstractions;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Detection.RpgMaker;
using GalA11yForge.Generators;

namespace GalA11yForge.Cli;

/// <summary>
/// RPG Maker MV/MZ 的 CLI 适配器（0.2.88 P0）。
///
/// <para>
/// analyze：按目录结构判断 MV/MZ，只读 plugins.js / 核心 js / System.json，产出静态钩子候选；
/// plan：把 <see cref="RpgMakerHookCatalog"/> 的 9 条窗口钩子变成补丁点（主点 rm-msg-start）；
/// generate：转调 <see cref="RpgMakerGenerator"/> 生成 6 件 JS 插件工程。
/// </para>
///
/// <para>
/// 边界：不联网、不读取台词正文；不编译 DLL、不用 BepInEx；分析阶段的“有没有真的读出来”
/// 一律写进 Unverified，必须靠真机 + --speech-log 才能升级证据。
/// </para>
/// </summary>
internal sealed class RpgMakerAdapter : IEngineAnalyzer, IPlanner, ICodeGenerator
{
    /// <summary>doctor/错误消息里显示的适配器名字。</summary>
    public const string DisplayName = "RPG Maker MV/MZ 适配器（JS 插件，不用 BepInEx）";

    /// <summary>适配器版本（不是产品版本）。</summary>
    public const string AdapterVersion = "0.1.0.0";

    /// <summary>Single-file 插件的文件名（与生成器一致）。</summary>
    public const string PluginFileName = RpgMakerGenerator.PluginFileName;

    private static readonly Regex PluginNamePattern = new(
        "\"name\"\\s*:\\s*\"(?<name>[^\"]*)\"",
        RegexOptions.CultureInvariant);

    private static readonly Regex CoreVersionPattern = new(
        @"(?:rpg_core|rmmz_core)\.js[^\r\n]{0,64}?(\d+\.\d+(?:\.\d+)?)",
        RegexOptions.CultureInvariant);

    private readonly RpgMakerGenerator _generator = new();

    public Task<ForgeResult<AnalysisReport>> AnalyzeAsync(
        GameContext context,
        EngineDetection detection,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Analyze(context, detection, cancellationToken));

    public Task<ForgeResult<PatchPlan>> PlanAsync(
        GameContext context,
        AnalysisReport analysis,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Plan(context, analysis, cancellationToken));

    public Task<ForgeResult<GenerationResult>> GenerateAsync(
        GameContext context,
        PatchPlan plan,
        string outputDirectory,
        CancellationToken cancellationToken = default)
        => _generator.GenerateAsync(context, plan, outputDirectory, cancellationToken);

    // ------------------------------------------------------------------ analyze

    private static ForgeResult<AnalysisReport> Analyze(
        GameContext context,
        EngineDetection detection,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryNormalizeFamily(detection.Family, out var family, out var isMz))
        {
            return ForgeResult<AnalysisReport>.Failure(ForgeError.Create(
                ForgeErrorCodes.EngineUnsupported,
                $"RPG Maker 适配器不支持引擎族「{detection.Family}」：只支持 rpgmaker_mv / rpgmaker_mz。",
                "用 forge detect 确认引擎；如果检测到 MV/MZ 冲突（rpgmaker_mv_mz），先人工确认版本。"));
        }

        var layout = RpgMakerLayoutInfo.For(family);
        var gameDirectory = context.GameDirectory;
        var registerPath = Path.Combine(gameDirectory, layout.RegisterFile.Replace('/', Path.DirectorySeparatorChar));
        var corePath = Path.Combine(gameDirectory, layout.CoreFile.Replace('/', Path.DirectorySeparatorChar));
        var systemPath = Path.Combine(gameDirectory, layout.SystemFile.Replace('/', Path.DirectorySeparatorChar));

        var pluginNames = ReadPluginNames(registerPath);
        var coreVersion = ReadCoreVersion(corePath);
        var (gameTitle, hasEncryptionKey) = ReadSystemInfo(systemPath);

        // 键盘面与控件面：静态只读 JS 源码（rpg_core 的 Input.keyMapper + 插件 keydown/addCommand），
        // 读不到或解析不了时在报告里写 Unscannable，不猜键位/不漏报边界。
        var keyboardSurface = RpgMakerKeyboardScan.Scan(gameDirectory, isMz);
        var controlSurface = RpgMakerControlScan.Scan(gameDirectory, isMz);

        var hooks = RpgMakerHookCatalog.ForFamily(family);
        var candidates = new List<TextCandidate>(hooks.Count);
        foreach (var hook in hooks)
        {
            var target = hook.ResolveTarget(family);
            candidates.Add(new TextCandidate
            {
                Id = hook.Id,
                Kind = ToCandidateKind(hook.Id),
                Source = "rpgmaker_hook:" + target,
                Score = (int)Math.Round(RpgMakerHookCatalog.DefaultConfidence * 100),
                Evidence = new List<string>
                {
                    $"[钩子] {hook.Id} → {target}",
                    $"[文件] {layout.RegisterFile}：$plugins 条目 {pluginNames.Count} 个",
                },
            });
        }

        var covered = new List<string>
        {
            $"{layout.Label} 的 JS 插件机制：只向 {layout.PluginFile} 放一个单文件插件，不注入进程、不改 DLL。",
            $"窗口钩子目录 {hooks.Count} 条：{string.Join("、", hooks.Select(hook => hook.Id))}。",
            $"注册文件 {layout.RegisterFile} 与核心脚本 {layout.CoreFile} 已定位（只读，用于确认布局）。",
        };
        var notCovered = new List<string>
        {
            "运行时实际朗读：钩子是否挂上、公告层是否被屏幕阅读器读到，需要真机 + 语音日志（--speech-log）验证。",
            "加密/混淆脚本与第三方插件内部行为：本工具不反编译、不改其它插件。",
            "MV/MZ 冲突或魔改目录结构：结构同时命中时不猜版本，先人工确认。",
        };
        var manualTodo = new List<string>
        {
            $"确认识别结果与实际版本一致（本工具按目录判定为 {layout.Label}）。",
            "安装前先备份 js/plugins 目录（工具只自动备份 plugins.js）。",
            "装好后启动游戏听第一句，并保留游戏目录下的 GalA11ySpeech.log 供 verify 使用。",
        };

        var risks = new List<RiskItem>();
        var otherPluginNames = pluginNames
            .Where(name => !string.Equals(name, RpgMakerDeployer.PluginName, StringComparison.Ordinal))
            .ToList();
        if (otherPluginNames.Count > 0)
        {
            var others = otherPluginNames;
            risks.Add(new RiskItem
            {
                Id = "R-RM-01",
                Severity = RiskSeverity.Medium,
                Description = $"游戏已有 {others.Count()} 个其它插件（{layout.RegisterFile}）：本工具只追加自己的注册项，不改其它插件；但第三方插件可能也挂同名窗口方法。",
                Mitigation = "安装前保留 plugins.js 备份（工具自动做）；装后真机试听第一句，异常时用 verify --rollback 还原。",
            });
        }

        if (hasEncryptionKey)
        {
            risks.Add(new RiskItem
            {
                Id = "R-RM-02",
                Severity = RiskSeverity.Low,
                Description = "System.json 带 encryptionKey（资源加密）：朗读走运行时窗口钩子，不读 data 文件；但本工具未在加密资源游戏上真机验证。",
                Mitigation = "先把本工具当作 demo 级方案；真机试听后再决定是否分发。",
            });
        }

        var report = new AnalysisReport
        {
            SchemaVersion = 1,
            GamePath = gameDirectory,
            Detection = new EngineDetection
            {
                SchemaVersion = detection.SchemaVersion,
                Family = family,
                Version = detection.Version ?? coreVersion,
                Bitness = detection.Bitness,
                Confidence = detection.Confidence,
                Evidence = new List<string>(detection.Evidence),
            },
            Candidates = candidates,
            Keyboard = keyboardSurface,
            ControlSurface = controlSurface,
            Coverage = new CoverageReport
            {
                Covered = covered,
                NotCovered = notCovered,
                ManualTodo = manualTodo,
            },
            Risks = risks,
            Unverified = new List<string>
            {
                "未启动游戏：钩子是否真的挂上、屏幕阅读器是否真的发声，都没有验证；只能靠真机 + --speech-log。",
                gameTitle is null
                    ? "没有读到 System.json 的 gameTitle（不影响钩子，但说明目录可能不完整）。"
                    : $"游戏标题（只用于确认目录，不写入任何产物）：{gameTitle}。",
            },
        };

        return ForgeResult<AnalysisReport>.Success(report);
    }

    // ------------------------------------------------------------------ plan

    private static ForgeResult<PatchPlan> Plan(
        GameContext context,
        AnalysisReport analysis,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var family = analysis.Detection.Family;
        if (!TryNormalizeFamily(family, out var normalized, out _))
        {
            return ForgeResult<PatchPlan>.Failure(ForgeError.Create(
                ForgeErrorCodes.EngineUnsupported,
                $"RPG Maker 规划器只支持 rpgmaker_mv / rpgmaker_mz，收到「{family}」。",
                "先重新 analyze；如果 detect 报冲突，先人工确认游戏是 MV 还是 MZ。"));
        }

        var layout = RpgMakerLayoutInfo.For(normalized);
        var patchPoints = RpgMakerHookCatalog.ToPatchPoints(normalized);
        var artifacts = new List<GeneratedArtifact>
        {
            new()
            {
                Name = RpgMakerGenerator.PluginFileName,
                Kind = ArtifactKind.Script,
                RelativePath = RpgMakerGenerator.PluginFileName,
                Description = "无障碍公告插件（ES5 单文件：aria-live 公告层 + 窗口钩子 + [A11ySpeech] 日志）",
            },
            new()
            {
                Name = RpgMakerGenerator.InstallScriptFileName,
                Kind = ArtifactKind.Script,
                RelativePath = RpgMakerGenerator.InstallScriptFileName,
                Description = "一键安装脚本（只调用 forge install，不复制安装逻辑）",
            },
            new()
            {
                Name = RpgMakerGenerator.UninstallScriptFileName,
                Kind = ArtifactKind.Script,
                RelativePath = RpgMakerGenerator.UninstallScriptFileName,
                Description = "一键回滚脚本（只调用 forge verify --rollback）",
            },
            new()
            {
                Name = RpgMakerGenerator.ReadmeFileName,
                Kind = ArtifactKind.Documentation,
                RelativePath = RpgMakerGenerator.ReadmeFileName,
                Description = "给玩家/汉化组的说明：安装、确认朗读、配置、卸载、已知限制",
            },
            new()
            {
                Name = RpgMakerGenerator.NoticeFileName,
                Kind = ArtifactKind.Documentation,
                RelativePath = RpgMakerGenerator.NoticeFileName,
                Description = "上游 MIT 版权声明与插件许可",
            },
            new()
            {
                Name = "forge.manifest.json",
                Kind = ArtifactKind.Other,
                RelativePath = "forge.manifest.json",
                Description = "生成器写盘账本：6 件产物 SHA256 与 plan 指纹（防覆盖 / --reuse）",
            },
        };

        var risks = new List<RiskItem>(analysis.Risks);
        if (risks.All(risk => !string.Equals(risk.Id, "R-RM-03", StringComparison.Ordinal)))
        {
            risks.Add(new RiskItem
            {
                Id = "R-RM-03",
                Severity = RiskSeverity.Medium,
                Description = "真机朗读未验证：本计划只保证生成 6 件插件工程并安全安装，不保证任何游戏都立刻能听。",
                Mitigation = "装好后启动游戏试听；不行就按 REPAIR.md / 语音日志（GalA11ySpeech.log）继续修。",
            });
        }

        var plan = new PatchPlan
        {
            SchemaVersion = 1,
            GameSlug = context.Slug,
            Route = PlanRoute.AutomaticWithConfirmation,
            Target = new PlanTarget
            {
                GamePath = context.GameDirectory,
                Engine = normalized,
                EngineVersion = analysis.Detection.Version,
                Bitness = analysis.Detection.Bitness,
            },
            Confidence = RpgMakerHookCatalog.DefaultConfidence,
            PatchPoints = patchPoints.ToList(),
            Artifacts = artifacts,
            Risks = risks,
            ManualTodo = new List<ManualTodoItem>
            {
                new()
                {
                    Id = "rm-confirm-version",
                    Title = $"确认游戏是 {layout.Label}（本工具按目录结构判定）",
                    Detail = "整合包或魔改目录可能同时带 MV/MZ 结构；不确定时先人工确认版本。",
                    Blocking = false,
                },
                new()
                {
                    Id = "rm-backup-plugins",
                    Title = "安装前备份 js/plugins 目录（工具只自动备份 plugins.js）",
                    Detail = "第三方插件本体不会被本工具改动；备份整个插件目录更稳妥。",
                    Blocking = false,
                },
                new()
                {
                    Id = "rm-listen",
                    Title = "真机试听第一句，并保留 GalA11ySpeech.log",
                    Detail = "没有真机证据就不能宣称可听；日志交给 forge verify --speech-log 统计。",
                    Blocking = true,
                },
            },
        };

        return ForgeResult<PatchPlan>.Success(plan);
    }

    // ------------------------------------------------------------------ helpers

    internal static bool TryNormalizeFamily(string? family, out string normalized, out bool isMz)
    {
        normalized = string.Empty;
        isMz = false;
        var value = family?.Trim();
        if (string.Equals(value, RpgMakerHookCatalog.MvEngine, StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "mv", StringComparison.OrdinalIgnoreCase))
        {
            normalized = RpgMakerHookCatalog.MvEngine;
            return true;
        }

        if (string.Equals(value, RpgMakerHookCatalog.MzEngine, StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "mz", StringComparison.OrdinalIgnoreCase))
        {
            normalized = RpgMakerHookCatalog.MzEngine;
            isMz = true;
            return true;
        }

        return false;
    }

    private static TextCandidateKind ToCandidateKind(string hookId) => hookId switch
    {
        "rm-msg-start" or "rm-msg-text" or "rm-namebox" or "rm-scroll" or "rm-battle" => TextCandidateKind.Dialogue,
        "rm-choice" or "rm-selectable" => TextCandidateKind.Choice,
        "rm-save" or "rm-mapname" => TextCandidateKind.Menu,
        _ => TextCandidateKind.Unknown,
    };

    private static IReadOnlyList<string> ReadPluginNames(string pluginsPath)
    {
        if (!File.Exists(pluginsPath))
        {
            return Array.Empty<string>();
        }

        try
        {
            var text = File.ReadAllText(pluginsPath);
            return PluginNamePattern.Matches(text)
                .Select(match => match.Groups["name"].Value)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    private static string? ReadCoreVersion(string corePath)
    {
        if (!File.Exists(corePath))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(corePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, FileOptions.SequentialScan);
            var buffer = new byte[64 * 1024];
            var read = stream.Read(buffer, 0, buffer.Length);
            if (read <= 0)
            {
                return null;
            }

            var head = Encoding.UTF8.GetString(buffer, 0, read);
            var match = CoreVersionPattern.Match(head);
            return match.Success ? match.Groups[1].Value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static (string? GameTitle, bool HasEncryptionKey) ReadSystemInfo(string systemPath)
    {
        if (!File.Exists(systemPath))
        {
            return (null, false);
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(systemPath));
            var root = document.RootElement;
            string? title = null;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("gameTitle", out var titleElement)
                && titleElement.ValueKind == JsonValueKind.String)
            {
                title = titleElement.GetString();
            }

            var hasKey = false;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("encryptionKey", out var keyElement)
                && keyElement.ValueKind == JsonValueKind.String)
            {
                hasKey = !string.IsNullOrWhiteSpace(keyElement.GetString());
            }

            return (title, hasKey);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return (null, false);
        }
    }

    private sealed record RpgMakerLayoutInfo(
        string Family,
        string Label,
        string PluginFile,
        string RegisterFile,
        string CoreFile,
        string SystemFile)
    {
        public static RpgMakerLayoutInfo For(string family)
        {
            var isMz = string.Equals(family, RpgMakerHookCatalog.MzEngine, StringComparison.Ordinal);
            return isMz
                ? new RpgMakerLayoutInfo(
                    RpgMakerHookCatalog.MzEngine,
                    "RPG Maker MZ",
                    "js/plugins/" + RpgMakerGenerator.PluginFileName,
                    RpgMakerGenerator.MzRegisterFile,
                    "js/rmmz_core.js",
                    "data/System.json")
                : new RpgMakerLayoutInfo(
                    RpgMakerHookCatalog.MvEngine,
                    "RPG Maker MV",
                    "www/js/plugins/" + RpgMakerGenerator.PluginFileName,
                    RpgMakerGenerator.MvRegisterFile,
                    "www/js/rpg_core.js",
                    "www/data/System.json");
        }
    }
}

/// <summary>
/// RPG Maker MV/MZ 结构同时命中（rpgmaker_mv_mz）时的占位适配器：
/// 不猜版本、不生成任何东西，只给出可执行的人工确认指引。
/// </summary>
internal sealed class RpgMakerConflictAdapter : IEngineAnalyzer, IPlanner, ICodeGenerator
{
    public const string EngineId = RpgMakerHookCatalog.ConflictEngine;

    public const string DisplayName = "RPG Maker MV/MZ 冲突（需人工确认版本）";

    private static readonly ForgeError ConflictError = ForgeError.Create(
        ForgeErrorCodes.ArgumentInvalid,
        "检测到 RPG Maker MV 与 MZ 的目录结构同时命中（www/js/ 与 js/ 都在）：不猜版本，先人工确认。",
        "确认游戏实际是 MV 还是 MZ（保留对应目录，移走另一套多余的 js/www 文件），再重跑 detect。");

    public Task<ForgeResult<AnalysisReport>> AnalyzeAsync(
        GameContext context,
        EngineDetection detection,
        CancellationToken cancellationToken = default)
        => Task.FromResult(ForgeResult<AnalysisReport>.Failure(ConflictError));

    public Task<ForgeResult<PatchPlan>> PlanAsync(
        GameContext context,
        AnalysisReport analysis,
        CancellationToken cancellationToken = default)
        => Task.FromResult(ForgeResult<PatchPlan>.Failure(ConflictError));

    public Task<ForgeResult<GenerationResult>> GenerateAsync(
        GameContext context,
        PatchPlan plan,
        string outputDirectory,
        CancellationToken cancellationToken = default)
        => Task.FromResult(ForgeResult<GenerationResult>.Failure(ConflictError));
}

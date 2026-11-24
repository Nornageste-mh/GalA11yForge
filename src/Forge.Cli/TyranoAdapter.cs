using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GalA11yForge.Cli.ControlScan;
using GalA11yForge.Cli.KeyboardScan;
using GalA11yForge.Core.Abstractions;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Detection.Tyrano;
using GalA11yForge.Generators;

namespace GalA11yForge.Cli;

/// <summary>
/// 内置 TyranoScript 适配器（0.2.89 引擎扩展）：只读目录做分析，按钩子目录出方案，
/// 生成 JS 注入补丁。不启动游戏、不联网、不读台词；安装/自检由 CLI 调用
/// <c>TyranoDeployer</c> 与 <c>TyranoSpeechChecks</c>（设计文档 docs/iteration/27-tyrano-adapter-design.md）。
/// </summary>
internal sealed class TyranoAdapter : IEngineAnalyzer, IPlanner, ICodeGenerator
{
    public const string DisplayName = "TyranoScript 适配器（纯 JS 注入，不用 BepInEx）";

    public const string AdapterVersion = "0.1.0.0";

    private const int MaxTextProbeBytes = 512 * 1024;

    public Task<ForgeResult<AnalysisReport>> AnalyzeAsync(
        GameContext context,
        EngineDetection detection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(detection);
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryNormalizeFamily(detection.Family, out _))
        {
            return Task.FromResult(ForgeResult<AnalysisReport>.Failure(ForgeError.Create(
                ForgeErrorCodes.EngineUnsupported,
                $"TyranoAdapter 只支持 {TyranoHookCatalog.EngineId}，检测结果是 {detection.Family}。",
                "先运行 forge detect 确认引擎；不是 TyranoScript 时不要用这个适配器。")));
        }

        return Task.FromResult(ForgeResult<AnalysisReport>.Success(Analyze(context, detection)));
    }

    private static AnalysisReport Analyze(GameContext context, EngineDetection detection)
    {
        var gameRoot = context.GameDirectory;
        var evidence = CollectEvidence(gameRoot);
        var hasIndex = File.Exists(Path.Combine(gameRoot, TyranoGenerator.IndexFileName));

        // 键盘面与控件面：静态只读 KeyConfig/Config.tjs、插件 JS 与 .ks 标签；
        // 解析不到时写 Unscannable/Notes，不编造键位（Electron 打包版会到 resources/app 下找）。
        var keyboardSurface = TyranoKeyboardScan.Scan(gameRoot);
        var controlSurface = TyranoControlScan.Scan(gameRoot);

        var candidates = new List<TextCandidate>();
        foreach (var hook in TyranoHookCatalog.All)
        {
            var lines = new List<string> { $"hook:{hook.Target}" };
            lines.AddRange(evidence.Where(item => item.StartsWith("file:", StringComparison.Ordinal)).Take(2));
            candidates.Add(new TextCandidate
            {
                Id = hook.Id,
                Kind = MapCandidateKind(hook.Id),
                Source = "tyrano_hook:" + hook.Target,
                Score = TyranoHookCatalog.DefaultConfidence * 100,
                Evidence = lines,
            });
        }

        var covered = new List<string>
        {
            "TyranoScript 6 个 DOM 钩子（ts-msg-start / ts-msg-text / ts-namebox / ts-choice / ts-backlog / ts-scroll）",
            ".ks 场景脚本与 tyrano/plugins/kag/kag.js（只读存在性，不解析台词）",
            "index.html 入口页的 tyrano_base / TYRANO 标记（有入口页时）",
        };
        var notCovered = new List<string>
        {
            "运行时真实朗读：钩子是否挂上、aria-live 是否被屏幕阅读器读出（需要真机 + gala11y-speech.log）",
            "加密/混淆过的 TyranoScript 变体与自定义主题 DOM",
            "存档、CG、音频等非文本内容（本适配器不处理）",
        };
        var manualTodo = new List<string>
        {
            "启动游戏听第一句；按 Ctrl+Alt+R 可重读 backlog",
            "跑 forge verify --speech-log <游戏目录>/gala11y-speech.log 核对朗读日志",
            hasIndex
                ? "确认 index.html 属于该游戏且允许追加 script 标签（install 会先备份）"
                : "缺少 index.html：确认 --game 指向 TyranoScript 游戏根目录（index.html 与 data/ 同级）",
        };

        var risks = new List<RiskItem>();
        if (!hasIndex)
        {
            risks.Add(new RiskItem
            {
                Id = "R-TS-01",
                Severity = RiskSeverity.High,
                Description = "游戏目录里没有 index.html：注入脚本没有落点，install 会拒绝执行。",
                Mitigation = "确认 --game 指向 TyranoScript 游戏根目录（index.html 与 data/ 同级）。",
            });
        }

        risks.Add(new RiskItem
        {
            Id = "R-TS-02",
            Severity = RiskSeverity.Medium,
            Description = "游戏可能带其它补丁或加密插件，改写 index.html 前需要人工确认（install 会先备份原文件）。",
            Mitigation = "install 后用 forge verify --rollback 验证可回滚；冲突时加 --force 前先看备份。",
        });
        risks.Add(new RiskItem
        {
            Id = "R-TS-03",
            Severity = RiskSeverity.Medium,
            Description = "真机朗读未验证：TyranoScript 没有本机样本，钩子与 aria-live 播报只在合成夹具上验证。",
            Mitigation = "在目标游戏上启动并生成 gala11y-speech.log；用 forge verify --speech-log 核对。",
        });

        var unverified = new List<string>
        {
            "未启动游戏：钩子是否挂上、屏幕阅读器是否读出 aria-live 内容未验证（需真机 + gala11y-speech.log）。",
            "TyranoScript 没有静态版本文件：engine.version=null（不编造）。",
        };
        if (!hasIndex)
        {
            unverified.Add("缺少 index.html：注入方案需人工确认后才可能安装。");
        }

        return new AnalysisReport
        {
            SchemaVersion = 1,
            GamePath = gameRoot,
            Detection = detection,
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
            Unverified = unverified,
        };
    }

    public Task<ForgeResult<PatchPlan>> PlanAsync(
        GameContext context,
        AnalysisReport analysis,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(analysis);
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryNormalizeFamily(analysis.Detection.Family, out var family))
        {
            return Task.FromResult(ForgeResult<PatchPlan>.Failure(ForgeError.Create(
                ForgeErrorCodes.EngineUnsupported,
                $"TyranoAdapter 只为 {TyranoHookCatalog.EngineId} 出方案，分析结果给的是 {analysis.Detection.Family}。",
                "重新运行 forge analyze；如果游戏不是 TyranoScript，请换对应引擎的路线。")));
        }

        var hasIndex = File.Exists(Path.Combine(context.GameDirectory, TyranoGenerator.IndexFileName));
        var manualTodo = new List<ManualTodoItem>
        {
            new()
            {
                Id = "ts-confirm-engine",
                Title = "确认这是 TyranoScript 游戏",
                Detail = "目录应包含 data/scenario/*.ks 与 tyrano/plugins/kag/kag.js；不确定时先看 detect 证据行。",
                Blocking = false,
            },
            new()
            {
                Id = "ts-backup-index",
                Title = "install 会先备份并改写 index.html",
                Detail = "原文件备份为 index.html.gala11y.bak；可在 verify --rollback 时还原。",
                Blocking = false,
            },
            new()
            {
                Id = "ts-listen",
                Title = "真机试听并核对朗读日志",
                Detail = "启动游戏后按 Ctrl+Alt+R 重读 backlog；生成 gala11y-speech.log 后用 forge verify --speech-log 核对。",
                Blocking = true,
            },
        };
        if (!hasIndex)
        {
            manualTodo.Insert(0, new ManualTodoItem
            {
                Id = "ts-missing-index",
                Title = "缺少 index.html：注入脚本没有落点",
                Detail = "确认 --game 指向 TyranoScript 游戏根目录（index.html 与 data/ 同级）；修好前不要执行 install。",
                Blocking = true,
            });
        }

        var risks = analysis.Risks
            .Concat(new[]
            {
                new RiskItem
                {
                    Id = "R-TS-04",
                    Severity = RiskSeverity.Medium,
                    Description = "真机朗读未验证：合成夹具只验证生成/安装/回滚，不证明 VN 里能读出每一句。",
                    Mitigation = "真机跑一遍并检查 gala11y-speech.log；必要时用 tuning? 不支持 —— Tyrano 走 DOM 钩子，不做逐台词微调。",
                },
            })
            .ToList();

        var artifacts = new List<GeneratedArtifact>
        {
            new()
            {
                Name = TyranoGenerator.PluginFileName,
                Kind = ArtifactKind.Script,
                RelativePath = TyranoGenerator.PluginFileName,
                Description = "TyranoScript DOM 注入插件（aria-live 播报）",
            },
            new()
            {
                Name = TyranoGenerator.InstallScriptFileName,
                Kind = ArtifactKind.Script,
                RelativePath = TyranoGenerator.InstallScriptFileName,
                Description = "安装脚本（调用 forge install）",
            },
            new()
            {
                Name = TyranoGenerator.UninstallScriptFileName,
                Kind = ArtifactKind.Script,
                RelativePath = TyranoGenerator.UninstallScriptFileName,
                Description = "回滚脚本（调用 forge verify --rollback）",
            },
            new()
            {
                Name = TyranoGenerator.ReadmeFileName,
                Kind = ArtifactKind.Documentation,
                RelativePath = TyranoGenerator.ReadmeFileName,
                Description = "生成工程说明",
            },
            new()
            {
                Name = TyranoGenerator.NoticeFileName,
                Kind = ArtifactKind.Documentation,
                RelativePath = TyranoGenerator.NoticeFileName,
                Description = "合规与许可说明",
            },
            new()
            {
                Name = "forge.manifest.json",
                Kind = ArtifactKind.Other,
                RelativePath = "forge.manifest.json",
                Description = "生成物清单与计划指纹",
            },
        };

        return Task.FromResult(ForgeResult<PatchPlan>.Success(new PatchPlan
        {
            SchemaVersion = 1,
            GameSlug = context.Slug,
            Route = PlanRoute.AutomaticWithConfirmation,
            Target = new PlanTarget
            {
                GamePath = context.GameDirectory,
                Engine = family,
                EngineVersion = analysis.Detection.Version,
                Bitness = analysis.Detection.Bitness,
            },
            Confidence = TyranoHookCatalog.DefaultConfidence,
            PatchPoints = TyranoHookCatalog.ToPatchPoints(family).ToList(),
            Artifacts = artifacts,
            Risks = risks,
            ManualTodo = manualTodo,
        }));
    }

    public Task<ForgeResult<GenerationResult>> GenerateAsync(
        GameContext context,
        PatchPlan plan,
        string outputDirectory,
        CancellationToken cancellationToken = default)
        => new TyranoGenerator().GenerateAsync(context, plan, outputDirectory, cancellationToken);

    /// <summary>只读目录证据：不做台词/脚本解析，只看文件与入口页标记。</summary>
    private static List<string> CollectEvidence(string gameRoot)
    {
        var lines = new List<string>();

        var scenarioDirectory = Path.Combine(gameRoot, "data", "scenario");
        if (Directory.Exists(scenarioDirectory))
        {
            try
            {
                var scripts = Directory
                    .EnumerateFiles(scenarioDirectory, "*.ks", SearchOption.AllDirectories)
                    .OrderBy(path => path, StringComparer.Ordinal)
                    .ToList();
                if (scripts.Count > 0)
                {
                    lines.Add($"file:{RelativePath(gameRoot, scripts[0])}");
                    lines.Add($"measured:{scripts.Count} 个 .ks 场景脚本（只读文件名，不解析台词）");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lines.Add("unverified:data/scenario 目录读不出来，脚本数量未验证。");
            }
        }
        else
        {
            var first = Path.Combine(gameRoot, "first.ks");
            if (File.Exists(first))
            {
                lines.Add("file:first.ks");
            }
            else
            {
                lines.Add("miss:data/scenario/*.ks 与 first.ks 都没找到（检测证据不足）。");
            }
        }

        var kag = Path.Combine(gameRoot, "tyrano", "plugins", "kag", "kag.js");
        lines.Add(File.Exists(kag) ? "file:tyrano/plugins/kag/kag.js" : "miss:tyrano/plugins/kag/kag.js");

        var config = Path.Combine(gameRoot, "data", "system", "Config.tjs");
        var keyConfig = Path.Combine(gameRoot, "data", "system", "KeyConfig.js");
        if (File.Exists(config))
        {
            lines.Add("file:data/system/Config.tjs");
        }
        else if (File.Exists(keyConfig))
        {
            lines.Add("file:data/system/KeyConfig.js");
        }
        else
        {
            lines.Add("miss:data/system/Config.tjs 与 KeyConfig.js 都没找到。");
        }

        var index = Path.Combine(gameRoot, TyranoGenerator.IndexFileName);
        if (File.Exists(index))
        {
            lines.Add("file:" + TyranoGenerator.IndexFileName);
            var probe = TryReadPrefix(index, MaxTextProbeBytes);
            if (probe is not null)
            {
                var marker = probe.Contains("tyrano_base", StringComparison.Ordinal)
                    ? "tyrano_base"
                    : probe.Contains("TYRANO", StringComparison.Ordinal) ? "TYRANO" : null;
                lines.Add(marker is not null
                    ? $"measured:text {TyranoGenerator.IndexFileName} 含 \"{marker}\""
                    : $"miss:text {TyranoGenerator.IndexFileName} 不含 tyrano_base / TYRANO 标记（入口页可能被混淆）。");
            }
        }
        else
        {
            lines.Add("miss:index.html（没有入口页，无法注入脚本；install 会拒绝执行）。");
        }

        var package = Path.Combine(gameRoot, "package.json");
        if (File.Exists(package))
        {
            var probe = TryReadPrefix(package, 64 * 1024);
            if (probe is not null && probe.Contains("app://", StringComparison.Ordinal))
            {
                lines.Add("measured:text package.json 含 \"app://\"（NW.js 启动辅助证据）");
            }
        }

        foreach (var runtime in new[] { "nw.pak", "nw.dll" })
        {
            if (File.Exists(Path.Combine(gameRoot, runtime)))
            {
                lines.Add($"file:{runtime}（NW.js 打包/运行库辅助证据）");
            }
        }

        return lines;
    }

    private static TextCandidateKind MapCandidateKind(string hookId) => hookId switch
    {
        "ts-choice" => TextCandidateKind.Choice,
        "ts-namebox" or "ts-backlog" or "ts-scroll" => TextCandidateKind.Menu,
        _ => TextCandidateKind.Dialogue,
    };

    private static string? TryReadPrefix(string path, int maxBytes)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[Math.Min(maxBytes, (int)Math.Min(stream.Length, maxBytes))];
            var read = stream.Read(buffer, 0, buffer.Length);
            return Encoding.UTF8.GetString(buffer, 0, read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string RelativePath(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative.Replace('\\', '/');
    }

    internal static bool TryNormalizeFamily(string? family, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(family))
        {
            return false;
        }

        var value = family.Trim();
        if (string.Equals(value, TyranoHookCatalog.EngineId, StringComparison.OrdinalIgnoreCase))
        {
            normalized = TyranoHookCatalog.EngineId;
            return true;
        }

        return false;
    }
}

using System.Text;
using GalA11yForge.Core.Models;
using GalA11yForge.Detection.Internal;

namespace GalA11yForge.Detection.Tyrano;

/// <summary>
/// TyranoScript 的候选归并（检测后处理，设计文档 docs/iteration/27-tyrano-adapter-design.md §2）：
///
/// 1) 指纹库里 Tyrano 有 4 条重叠的档位规则（R29 三件套 92 / R30、R31 双命中 70 / R32 仅 .ks 50），
///    同一目录可能同时命中多条 → 这里合并成一个候选（档位只影响 confidence，不重复上报引擎）；
/// 2) 补齐证据行：入口页 index.html 的 tyrano_base/TYRANO 标记、NW.js 辅助证据（package.json app://、
///    nw.pak/nw.dll），以及降级档的 unverified 说明；
/// 3) 版本恒为 null（TyranoScript 没有静态版本文件），由 EngineDetector 的统一逻辑写 unverified 行。
///
/// 只读目录与少量文本，不启动游戏、不执行任何脚本、不写文件。
/// </summary>
internal static class TyranoResolution
{
    private const string EngineId = TyranoHookCatalog.EngineId;

    private const int ThreePieceScore = 92;
    private const int TwoPieceScore = 70;
    private const int OnlyScriptsScore = 50;

    /// <summary>index.html 最多读 512KB（入口页通常很小，读不到标记按未命中处理）。</summary>
    private const int HtmlProbeBytes = 512 * 1024;

    /// <summary>package.json 最多读 64KB。</summary>
    private const int PackageProbeBytes = 64 * 1024;

    /// <summary>就地合并 Tyrano 候选并补齐证据；不改变主结论选择（由候选分值决定）。</summary>
    public static void Apply(
        List<DetectionCandidate> ordered,
        GameDirectoryIndex index,
        CancellationToken cancellationToken)
    {
        var candidates = ordered
            .Where(candidate => string.Equals(candidate.Engine, EngineId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (candidates.Count == 0)
        {
            return;
        }

        var best = candidates.OrderByDescending(candidate => candidate.Score).First();

        foreach (var duplicate in candidates.Where(candidate => !ReferenceEquals(candidate, best)))
        {
            duplicate.SuppressedBy ??=
                $"tyrano_tier:同一引擎的档位规则（rule={duplicate.RuleId} score={duplicate.Score}）"
                + $"已由 {best.RuleId}/score={best.Score} 合并，档位只影响 confidence，不重复上报引擎";
        }

        cancellationToken.ThrowIfCancellationRequested();

        var scripts = MatchFirst(index, "data/scenario/*.ks", "resources/app/data/scenario/*.ks")
            ?? MatchFirst(index, "first.ks", "resources/app/first.ks");
        var kag = MatchFirst(index, "tyrano/plugins/kag/kag.js", "resources/app/tyrano/plugins/kag/kag.js");
        var config = MatchFirst(index, "data/system/Config.tjs", "resources/app/data/system/Config.tjs")
            ?? MatchFirst(index, "data/system/KeyConfig.js", "resources/app/data/system/KeyConfig.js");

        var evidence = new List<string>();
        if (scripts is not null)
        {
            evidence.Add($"file:{scripts.RelativePath}");
        }

        if (kag is not null)
        {
            evidence.Add($"file:{kag.RelativePath}");
        }

        if (config is not null)
        {
            evidence.Add($"file:{config.RelativePath}");
        }

        evidence.AddRange(CollectEntryPageEvidence(index));
        evidence.AddRange(CollectLoaderEvidence(index));
        evidence.Add($"confidence:{best.Score}/100（{TierName(best.Score)}）");

        switch (best.Score)
        {
            case >= ThreePieceScore:
                evidence.Add("measured:tyrano 三件套齐全（.ks + kag.js + Config.tjs/KeyConfig.js），检测置信度 ≥0.9");
                break;
            case >= TwoPieceScore:
                evidence.Add(
                    "unverified:tyrano 缺三件套中的一项（只有 .ks + kag.js 或 .ks + Config/KeyConfig），"
                    + "confidence=0.7；按设计文档 §2 记为双命中，plan 阶段需人工确认");
                break;
            default:
                evidence.Add(
                    "unverified:tyrano 仅有 .ks 场景脚本，未见 kag.js / Config.tjs / KeyConfig.js 强证据"
                    + "（confidence=0.5，可能与 KiriKiri 松散脚本混淆），按 Unverified 处理，需人工确认引擎");
                break;
        }

        best.Evidence.Clear();
        best.Evidence.AddRange(evidence);
    }

    /// <summary>入口页证据：index.html 是否含 tyrano_base / TYRANO 标记（设计文档 §2 的强证据之一）。</summary>
    private static List<string> CollectEntryPageEvidence(GameDirectoryIndex index)
    {
        var lines = new List<string>();
        var html = MatchFirst(index, "index.html", "resources/app/index.html");
        if (html is null)
        {
            lines.Add("miss:index.html（没有入口页，无法注入脚本；plan 阶段应产出人工待办）");
            return lines;
        }

        var marker = FindMarker(html.FullPath, HtmlProbeBytes, "tyrano_base", "TYRANO");
        lines.Add(marker is not null
            ? $"measured:text {html.RelativePath} 含 \"{marker}\""
            : $"miss:text {html.RelativePath} 不含 tyrano_base / TYRANO 标记（入口页可能被混淆；plan 阶段需人工确认）");
        return lines;
    }

    /// <summary>NW.js 辅助证据：package.json main 以 app:// 开头，或游戏目录带 nw.pak / nw.dll。</summary>
    private static List<string> CollectLoaderEvidence(GameDirectoryIndex index)
    {
        var lines = new List<string>();

        var package = MatchFirst(index, "package.json", "resources/app/package.json");
        if (package is not null && FindMarker(package.FullPath, PackageProbeBytes, "app://") is not null)
        {
            lines.Add($"measured:text {package.RelativePath} 含 \"app://\"（NW.js 启动辅助证据）");
        }

        var nwPak = index.Match("nw.pak").FirstOrDefault();
        if (nwPak is not null)
        {
            lines.Add($"file:{nwPak.RelativePath}（NW.js 打包辅助证据）");
        }

        var nwDll = index.Match("nw.dll").FirstOrDefault();
        if (nwDll is not null)
        {
            lines.Add($"file:{nwDll.RelativePath}（NW.js 运行库辅助证据）");
        }

        if (lines.Count == 0)
        {
            lines.Add("miss:package.json app:// / nw.pak / nw.dll（NW.js 辅助证据均未命中，不影响 .ks + kag.js 主证据）");
        }

        return lines;
    }

    /// <summary>按顺序尝试多个 glob，返回第一个命中的文件（Electron 打包布局会把引擎放进 resources/app/）。</summary>
    private static IndexedFile? MatchFirst(GameDirectoryIndex index, params string[] globs)
    {
        foreach (var glob in globs)
        {
            var hit = index.Match(glob).FirstOrDefault();
            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
    }

    /// <summary>只读前缀并找第一个命中的标记；读不到或都不含返回 null（不编造证据）。</summary>
    private static string? FindMarker(string path, int maxBytes, params string[] markers)
    {
        if (!SafeFileReader.TryReadPrefix(path, maxBytes, out var bytes) || bytes.Length == 0)
        {
            return null;
        }

        var text = Encoding.UTF8.GetString(bytes);
        foreach (var marker in markers)
        {
            if (text.Contains(marker, StringComparison.Ordinal))
            {
                return marker;
            }
        }

        return null;
    }

    private static string TierName(int score) => score switch
    {
        >= ThreePieceScore => "三件套 .ks + kag.js + Config.tjs/KeyConfig.js 全中",
        >= TwoPieceScore => "双命中 .ks + kag.js 或 Config.tjs/KeyConfig.js 之一",
        _ => "仅 .ks 场景脚本（证据不足）",
    };
}

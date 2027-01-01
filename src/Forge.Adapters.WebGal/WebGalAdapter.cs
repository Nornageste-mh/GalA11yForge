using System.Text;
using GalA11yForge.Core;
using GalA11yForge.Core.Abstractions;
using GalA11yForge.Core.Keyboard;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Detection.WebGal;

namespace GalA11yForge.Adapters.WebGal;

/// <summary>
/// 内置 WebGAL 引擎适配器（React + Electron / HTML5 纯 JS 注入）：
/// - 只读分析 index.html / game/ / assets/ 并扫描游戏已占用按键；
/// - 规划时通过 <see cref="HotkeyAllocator"/> 自动跳过游戏占用键；
/// - 生成 <c>gala11y/GalA11y_WebGAL.js</c>（aria-live + MutationObserver 逐字防抖 + 选项/悬停提示 + 控件导航）。
/// </summary>
public sealed class WebGalAdapter : IEngineAnalyzer, IPlanner, ICodeGenerator
{
    public const string DisplayName = "WebGAL 适配器（React DOM 纯 JS 注入，自动避开游戏占用键）";
    public const string AdapterVersion = "0.1.0.0";
    public const string PluginRelativePath = "gala11y/GalA11y_WebGAL.js";

    public Task<ForgeResult<AnalysisReport>> AnalyzeAsync(
        GameContext context,
        EngineDetection detection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(detection);
        cancellationToken.ThrowIfCancellationRequested();

        if (!string.Equals(detection.Family, WebGalHookCatalog.EngineId, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(ForgeResult<AnalysisReport>.Failure(
                ForgeErrorCodes.EngineUnsupported,
                $"WebGalAdapter 只支持 {WebGalHookCatalog.EngineId}，检测结果是 {detection.Family}。"));
        }

        var root = context.GameDirectory;
        var hasIndex = File.Exists(Path.Combine(root, "index.html"));
        var hasScene = Directory.Exists(Path.Combine(root, "game", "scene"));
        var keyboard = JsKeyScanner.ScanDirectory(
            root,
            engineDefaults: new[] { "Enter", "Space", "Esc", "Ctrl" },
            sourceLabel: "webgal-js");

        var candidates = WebGalHookCatalog.All.Select(h => new TextCandidate
        {
            Id = h.Id,
            Kind = h.Id switch
            {
                "wg-choose" => TextCandidateKind.Choice,
                "wg-title" => TextCandidateKind.Menu,
                _ => TextCandidateKind.Dialogue,
            },
            Source = "webgal_hook:" + h.Target,
            Score = WebGalHookCatalog.DefaultConfidence * 100,
            Evidence = new List<string>
            {
                "hook:" + h.Target,
                hasIndex ? "file:index.html" : "missing:index.html",
                hasScene ? "dir:game/scene" : "optional:game/scene",
            },
        }).ToList();

        var risks = new List<RiskItem>();
        if (!hasIndex)
        {
            risks.Add(new RiskItem
            {
                Id = "R-WG-01",
                Severity = RiskSeverity.High,
                Description = "缺少 index.html：无法注入 WebGAL 无障碍脚本。",
                Mitigation = "确认 --game 指向包含 index.html 的 WebGAL 目录（Electron 打包版通常在 resources/app 或同级）。",
            });
        }

        risks.Add(new RiskItem
        {
            Id = "R-WG-02",
            Severity = RiskSeverity.Medium,
            Description = "自定义主题修改 CSS 模块类名前缀时，部分 DOM 选择器可能需要通过 tuning 微调。",
            Mitigation = "安装后启动游戏并检查控制台 [GalA11y:WebGAL] 日志；需要还原时运行 forge verify --rollback。",
        });

        var report = new AnalysisReport
        {
            SchemaVersion = 1,
            GamePath = root,
            Detection = detection,
            Candidates = candidates,
            Keyboard = keyboard,
            Coverage = new CoverageReport
            {
                Covered = new List<string>
                {
                    "WebGAL 6 个 React DOM 切点（正文/说话人/分支选项/标题与菜单控件/重读/整屏朗读）",
                    "静态扫描 index.html / assets/*.js 占用键（自动跳过冲突热键）",
                },
                NotCovered = new List<string>
                {
                    "Canvas 立绘内嵌图片文字与未带 aria-label 的纯图标按钮",
                    "人工 NVDA 人耳听读验证",
                },
                ManualTodo = new List<string>
                {
                    "在浏览器/Electron 中启动游戏并配合 NVDA 验证对话、分支选项与菜单按钮读出效果。",
                },
            },
            Risks = risks,
            Unverified = new List<string>
            {
                "未启动游戏：WebGAL 实机 DOM 类名匹配与 NVDA aria-live 读出需真机复核。",
            },
        };

        return Task.FromResult(ForgeResult<AnalysisReport>.Success(report));
    }

    public Task<ForgeResult<PatchPlan>> PlanAsync(
        GameContext context,
        AnalysisReport analysis,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(analysis);
        cancellationToken.ThrowIfCancellationRequested();

        var hotkeys = HotkeyAllocator.Allocate(
            analysis.Keyboard,
            new HotkeyRequest[]
            {
                new() { ActionId = "repeat", DisplayName = "重读上一句", Candidates = new[] { "Ctrl+Alt+R", "F8", "F9", "Alt+R" } },
                new() { ActionId = "nav_toggle", DisplayName = "控件导航开关", Candidates = new[] { "F2", "F8", "F9", "F10", "Alt+N" } },
                new() { ActionId = "read_screen", DisplayName = "整屏朗读", Candidates = new[] { "F4", "F10", "F11", "Alt+S" } },
            });

        var warnings = hotkeys
            .Where(h => h.Skipped || h.SkippedKeys.Count > 0)
            .Select(h => $"[快捷键] {h.DisplayName}：{h.Reason}")
            .ToList();

        var plan = new PatchPlan
        {
            SchemaVersion = 1,
            GameSlug = context.Slug ?? Path.GetFileName(context.GameDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            Route = PlanRoute.AutomaticWithConfirmation,
            Target = new PlanTarget
            {
                GamePath = context.GameDirectory,
                Engine = WebGalHookCatalog.EngineId,
                EngineVersion = analysis.Detection?.Version,
                Bitness = analysis.Detection?.Bitness ?? 64,
            },
            Confidence = WebGalHookCatalog.DefaultConfidence,
            PatchPoints = WebGalHookCatalog.ToPatchPoints(WebGalHookCatalog.EngineId).ToList(),
            Artifacts = new List<GeneratedArtifact>
            {
                new() { RelativePath = PluginRelativePath, Kind = ArtifactKind.Source, Description = "WebGAL 无障碍注入脚本" },
                new() { RelativePath = "README-a11y.md", Kind = ArtifactKind.Documentation, Description = "WebGAL 无障碍安装与热键说明" },
                new() { RelativePath = "manifest.json", Kind = ArtifactKind.Config, Description = "生成清单" },
            },
            Risks = analysis.Risks.ToList(),
            ManualTodo = new List<ManualTodoItem>
            {
                new() { Id = "WG-M1", Title = "真机启动确认 NVDA 读出 WebGAL 对话与选项", Detail = "确认 aria-live 区域能被 NVDA 实时读出，无逐字打断。", Blocking = false },
            },
            Hotkeys = hotkeys,
            Warnings = warnings,
        };

        return Task.FromResult(ForgeResult<PatchPlan>.Success(plan));
    }

    public Task<ForgeResult<GenerationResult>> GenerateAsync(
        GameContext context,
        PatchPlan plan,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();

        var repeatKey = HotkeyAllocator.ResolveAssignedKey(plan.Hotkeys, "repeat", "Ctrl+Alt+R");
        var navKey = HotkeyAllocator.ResolveAssignedKey(plan.Hotkeys, "nav_toggle", "F2");
        var screenKey = HotkeyAllocator.ResolveAssignedKey(plan.Hotkeys, "read_screen", "F4");

        var js = BuildRuntimeScript(plan.GameSlug ?? "webgal", repeatKey, navKey, screenKey);
        var readme = BuildReadme(plan, repeatKey, navKey, screenKey);

        if (!context.DryRun)
        {
            var jsPath = Path.Combine(outputDirectory, PluginRelativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(jsPath)!);
            File.WriteAllText(jsPath, js, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(outputDirectory, "README-a11y.md"), readme, new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(outputDirectory, "manifest.json"),
                ForgeJson.Serialize(new
                {
                    engine = WebGalHookCatalog.EngineId,
                    generatorVersion = ForgeInfo.Version,
                    plugin = PluginRelativePath,
                    hotkeys = plan.Hotkeys,
                }),
                new UTF8Encoding(false));
        }

        return Task.FromResult(ForgeResult<GenerationResult>.Success(new GenerationResult
        {
            ProjectDirectory = outputDirectory,
            Artifacts = plan.Artifacts.ToList(),
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["engine"] = WebGalHookCatalog.EngineId,
                ["plugin"] = PluginRelativePath,
                ["repeatKey"] = repeatKey,
                ["navKey"] = navKey,
                ["screenKey"] = screenKey,
            },
        }));
    }

    private static string BuildRuntimeScript(string slug, string repeatKey, string navKey, string screenKey)
    {
        return $$"""
// 本文件由 Gal 无障碍辅助 Demo 快速生成工具（GalA11y Demo {{ForgeInfo.Version}}）生成。
// 引擎：WebGAL（React DOM / Electron），零作品硬编码，自动跳过游戏已占用热键。
(function () {
    "use strict";
    if (window.__GALA11Y_WG_LOADED__) { return; }
    window.__GALA11Y_WG_LOADED__ = true;

    var KEYS = {
        repeat: {{System.Text.Json.JsonSerializer.Serialize(repeatKey)}},
        navToggle: {{System.Text.Json.JsonSerializer.Serialize(navKey)}},
        readScreen: {{System.Text.Json.JsonSerializer.Serialize(screenKey)}}
    };

    var SETTLE_MS = 280;
    var lastDialogue = "";
    var lastDialogueAt = 0;
    var lastChoiceSig = "";
    var pendingTimer = null;
    var liveNode = null;
    var navActive = false;
    var navItems = [];
    var navIndex = 0;

    function isEditableTarget(el) {
        if (!el) { return false; }
        var tag = (el.tagName || "").toUpperCase();
        if (tag === "INPUT" || tag === "TEXTAREA" || tag === "SELECT") { return true; }
        return !!el.isContentEditable;
    }

    function ensureLiveRegion() {
        if (liveNode && document.body && document.body.contains(liveNode)) { return liveNode; }
        if (!document.body) { return null; }
        liveNode = document.createElement("div");
        liveNode.id = "gala11y-live-wg";
        liveNode.setAttribute("role", "status");
        liveNode.setAttribute("aria-live", "assertive");
        liveNode.setAttribute("aria-atomic", "true");
        liveNode.style.cssText = "position:fixed;left:-9999px;top:0;width:1px;height:1px;overflow:hidden;";
        document.body.appendChild(liveNode);
        return liveNode;
    }

    function cleanText(raw) {
        if (raw == null) { return ""; }
        return String(raw).replace(/\s+/g, " ").trim();
    }

    function emitLive(text, tag) {
        if (!text) { return; }
        if (typeof document !== "undefined" && document.hidden) { return; }
        var node = ensureLiveRegion();
        if (node) {
            node.textContent = "";
            setTimeout(function () {
                if (node && !(typeof document !== "undefined" && document.hidden)) {
                    node.textContent = text;
                }
            }, 15);
        }
        try {
            if (window.console && console.info) {
                console.info("[GalA11y:WebGAL][" + (tag || "朗读") + "] " + text);
            }
        } catch (_) {}
    }

    // UI 焦点、选项提示与整屏摘要绝不覆盖正文缓存 lastDialogue（F05）
    function announceUi(text) {
        var clean = cleanText(text);
        if (!clean) { return; }
        emitLive(clean, "界面");
    }

    function speakDialogue(text) {
        var clean = cleanText(text);
        if (!clean) { return; }
        var now = Date.now();
        if (clean === lastDialogue && now - lastDialogueAt < 1800) { return; }
        var out = clean;
        if (lastDialogue.length >= 2 && clean.length > lastDialogue.length && clean.indexOf(lastDialogue) === 0) {
            var delta = clean.slice(lastDialogue.length).trim();
            if (delta.length > 0) { out = delta; }
        }
        lastDialogue = clean;
        lastDialogueAt = now;
        emitLive(out, "正文");
    }

    function readCurrentDialogue() {
        var nameEl = document.querySelector("[class*='TextBox_showName']");
        var textEl = document.querySelector("[class*='TextBox_textElement'], [class*='TextBox_text']");
        if (!textEl) { return ""; }
        var body = cleanText(textEl.textContent);
        if (!body) { return ""; }
        var speaker = nameEl ? cleanText(nameEl.textContent) : "";
        return speaker ? (speaker + "：" + body) : body;
    }

    function checkChoices() {
        var items = document.querySelectorAll("[class*='Choose_chooseItem']");
        if (!items || items.length === 0) {
            lastChoiceSig = "";
            return;
        }
        var labels = [];
        for (var i = 0; i < items.length; i++) {
            var t = cleanText(items[i].textContent);
            if (t) { labels.push((i + 1) + "、" + t); }
        }
        var sig = labels.join("|");
        if (sig && sig !== lastChoiceSig) {
            lastChoiceSig = sig;
            announceUi("出现 " + labels.length + " 个选项：" + labels.join("；"));
        }
    }

    function scheduleDialogueScan() {
        if (pendingTimer) { clearTimeout(pendingTimer); }
        pendingTimer = setTimeout(function () {
            pendingTimer = null;
            checkChoices();
            var line = readCurrentDialogue();
            if (line) { speakDialogue(line); }
        }, SETTLE_MS);
    }

    function matchesHotkey(ev, spec) {
        if (!spec) { return false; }
        var parts = spec.split("+").map(function (p) { return p.trim().toLowerCase(); });
        var needCtrl = parts.indexOf("ctrl") >= 0;
        var needAlt = parts.indexOf("alt") >= 0;
        var needShift = parts.indexOf("shift") >= 0;
        var main = parts[parts.length - 1];
        if (!!ev.ctrlKey !== needCtrl || !!ev.altKey !== needAlt || !!ev.shiftKey !== needShift) { return false; }
        var k = (ev.key || "").toLowerCase();
        var c = (ev.code || "").toLowerCase();
        return k === main || c === main || c === "key" + main;
    }

    function collectControls() {
        var list = [];
        var nodes = document.querySelectorAll("[class*='Choose_chooseItem'], [class*='Title_titleButton'], button, [role='button'], a[href]");
        for (var i = 0; i < nodes.length; i++) {
            var el = nodes[i];
            if (el.offsetParent !== null) {
                var label = cleanText(el.getAttribute("aria-label") || el.getAttribute("title") || el.textContent || "按钮");
                list.push({ node: el, label: label });
            }
        }
        return list;
    }

    function focusNavItem(idx) {
        var item = navItems[idx];
        if (!item) { return; }
        var beforeLabel = item.label;
        try {
            if (item.node && item.node.dispatchEvent) {
                item.node.dispatchEvent(new MouseEvent("mouseenter", { bubbles: true }));
                item.node.dispatchEvent(new MouseEvent("mouseover", { bubbles: true }));
                var after = cleanText(item.node.getAttribute("aria-label") || item.node.getAttribute("title") || item.node.textContent || beforeLabel);
                if (after) { item.label = after; }
            }
        } catch (_) {}
        announceUi(item.label + "，第 " + (idx + 1) + "/" + navItems.length + " 项");
    }

    document.addEventListener("keydown", function (ev) {
        if (isEditableTarget(ev.target)) { return; }

        if (matchesHotkey(ev, KEYS.repeat)) {
            ev.preventDefault();
            emitLive(lastDialogue || readCurrentDialogue() || "暂无可重读正文。", "重读");
            return;
        }
        if (matchesHotkey(ev, KEYS.readScreen)) {
            ev.preventDefault();
            var ctrls = collectControls();
            var line = readCurrentDialogue() || lastDialogue;
            announceUi("整屏朗读，可交互控件 " + ctrls.length + " 个。" + (line || ""));
            return;
        }
        if (matchesHotkey(ev, KEYS.navToggle)) {
            ev.preventDefault();
            if (navActive) {
                navActive = false;
                announceUi("已退出控件导航。");
            } else {
                navItems = collectControls();
                if (navItems.length === 0) {
                    announceUi("当前界面没有找到可交互控件。");
                    return;
                }
                navActive = true;
                navIndex = 0;
                announceUi("控件导航，共 " + navItems.length + " 项。" + navItems[0].label + "，第 1/" + navItems.length + " 项");
            }
            return;
        }
        if (navActive && navItems.length > 0) {
            if (ev.key === "Escape") {
                navActive = false;
                announceUi("已退出控件导航。");
            } else if (ev.key === "ArrowDown" || (ev.key === "Tab" && !ev.shiftKey)) {
                ev.preventDefault();
                navIndex = (navIndex + 1) % navItems.length;
                focusNavItem(navIndex);
            } else if (ev.key === "ArrowUp" || (ev.key === "Tab" && ev.shiftKey)) {
                ev.preventDefault();
                navIndex = (navIndex - 1 + navItems.length) % navItems.length;
                focusNavItem(navIndex);
            } else if (ev.key === "Enter" || ev.key === " ") {
                ev.preventDefault();
                var cur = navItems[navIndex];
                if (cur && cur.node && cur.node.click) { cur.node.click(); }
                announceUi("已点击：" + (cur ? cur.label : ""));
            }
        }
    }, true);

    function startObserver() {
        ensureLiveRegion();
        var root = document.getElementById("root") || document.body;
        if (!root || typeof MutationObserver === "undefined") { return; }
        var obs = new MutationObserver(function () { scheduleDialogueScan(); });
        obs.observe(root, { childList: true, subtree: true, characterData: true });
        scheduleDialogueScan();
    }

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", startObserver);
    } else {
        startObserver();
    }
})();
""";
    }

    private static string BuildReadme(PatchPlan plan, string repeatKey, string navKey, string screenKey)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# WebGAL 无障碍补丁说明（{plan.GameSlug}）");
        sb.AppendLine();
        sb.AppendLine($"- 生成器版本：{ForgeInfo.Version}");
        sb.AppendLine($"- 重读上一句：{(string.IsNullOrEmpty(repeatKey) ? "已因占用跳过" : repeatKey)}");
        sb.AppendLine($"- 控件导航开关：{(string.IsNullOrEmpty(navKey) ? "已因占用跳过" : navKey)}");
        sb.AppendLine($"- 整屏朗读：{(string.IsNullOrEmpty(screenKey) ? "已因占用跳过" : screenKey)}");
        if (plan.Warnings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## 占用键跳过记录");
            foreach (var w in plan.Warnings)
            {
                sb.AppendLine("- " + w);
            }
        }

        return sb.ToString();
    }
}

using System.Text;
using GalA11yForge.Core;
using GalA11yForge.Core.Abstractions;
using GalA11yForge.Core.Keyboard;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Detection.GameCreator;

namespace GalA11yForge.Adapters.GameCreator;

/// <summary>
/// 内置 GameCreator 引擎适配器（HTML5 / LayaAir / NW.js 纯 JS 注入）：
/// - 只读分析 index.html / script.js / asset/ 并扫描游戏已占用按键；
/// - 规划时通过 <see cref="HotkeyAllocator"/> 自动跳过游戏占用键；
/// - 生成 <c>gala11y/GalA11y_GameCreator.js</c>（aria-live + 打字机防抖 + Laya/GameDialog 钩子 + 控件导航）。
/// </summary>
public sealed class GameCreatorAdapter : IEngineAnalyzer, IPlanner, ICodeGenerator
{
    public const string DisplayName = "GameCreator 适配器（HTML5/Laya 纯 JS 注入，自动避开游戏占用键）";
    public const string AdapterVersion = "0.1.0.0";
    public const string PluginRelativePath = "gala11y/GalA11y_GameCreator.js";

    public Task<ForgeResult<AnalysisReport>> AnalyzeAsync(
        GameContext context,
        EngineDetection detection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(detection);
        cancellationToken.ThrowIfCancellationRequested();

        if (!string.Equals(detection.Family, GameCreatorHookCatalog.EngineId, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(ForgeResult<AnalysisReport>.Failure(
                ForgeErrorCodes.EngineUnsupported,
                $"GameCreatorAdapter 只支持 {GameCreatorHookCatalog.EngineId}，检测结果是 {detection.Family}。"));
        }

        var root = context.GameDirectory;
        var hasIndex = File.Exists(Path.Combine(root, "index.html"));
        var hasScript = File.Exists(Path.Combine(root, "script.js"));
        var keyboard = JsKeyScanner.ScanDirectory(
            root,
            engineDefaults: new[] { "Enter", "Space", "Esc", "Up", "Down", "Left", "Right" },
            sourceLabel: "gamecreator-js");

        var candidates = GameCreatorHookCatalog.All.Select(h => new TextCandidate
        {
            Id = h.Id,
            Kind = h.Id switch
            {
                "gc-dialog-choice" => TextCandidateKind.Choice,
                "gc-ui-focus" => TextCandidateKind.Menu,
                _ => TextCandidateKind.Dialogue,
            },
            Source = "gamecreator_hook:" + h.Target,
            Score = GameCreatorHookCatalog.DefaultConfidence * 100,
            Evidence = new List<string>
            {
                "hook:" + h.Target,
                hasIndex ? "file:index.html" : "missing:index.html",
                hasScript ? "file:script.js" : "optional:script.js",
            },
        }).ToList();

        var risks = new List<RiskItem>();
        if (!hasIndex)
        {
            risks.Add(new RiskItem
            {
                Id = "R-GC-01",
                Severity = RiskSeverity.High,
                Description = "缺少 index.html：无法注入 GameCreator 无障碍脚本。",
                Mitigation = "确认 --game 指向包含 index.html 的游戏根目录。",
            });
        }

        risks.Add(new RiskItem
        {
            Id = "R-GC-02",
            Severity = RiskSeverity.Medium,
            Description = "GameCreator 各版本模板（GAL/RPG/ACT）的 GUI_Dialogue / GameDialog 实现存在差异，需运行期人工听读复核。",
            Mitigation = "安装后启动游戏并打开浏览器/NW.js 控制台查看 [GalA11y] 日志；若不满意可用 forge verify --rollback 一键还原。",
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
                    "GameCreator 6 个运行期无障碍切点（GameDialog / 选项 / Laya 文本层 / 控件导航 / 重读 / 整屏朗读）",
                    "静态扫描 index.html / script.js 占用键（自动跳过冲突热键）",
                },
                NotCovered = new List<string>
                {
                    "Canvas 纯像素贴图文字（无 Laya.Text/Label 与 DOM 文本节点时）",
                    "人工 NVDA 人耳听读验证",
                },
                ManualTodo = new List<string>
                {
                    "启动游戏并配合 NVDA 确认首句对话与选项是否可读。",
                    "如游戏已带独立第三方无障碍补丁（如 LoveNestA11y），请避免重复叠加两套朗读脚本。",
                },
            },
            Risks = risks,
            Unverified = new List<string>
            {
                "未启动游戏：GameDialog/Laya 钩子实际命中与 NVDA aria-live 读出需真机复核。",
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
                Engine = GameCreatorHookCatalog.EngineId,
                EngineVersion = analysis.Detection?.Version,
                Bitness = analysis.Detection?.Bitness ?? 64,
            },
            Confidence = GameCreatorHookCatalog.DefaultConfidence,
            PatchPoints = GameCreatorHookCatalog.ToPatchPoints(GameCreatorHookCatalog.EngineId).ToList(),
            Artifacts = new List<GeneratedArtifact>
            {
                new() { RelativePath = PluginRelativePath, Kind = ArtifactKind.Source, Description = "GameCreator 无障碍注入脚本" },
                new() { RelativePath = "README-a11y.md", Kind = ArtifactKind.Documentation, Description = "GameCreator 无障碍安装与热键说明" },
                new() { RelativePath = "manifest.json", Kind = ArtifactKind.Config, Description = "生成清单" },
            },
            Risks = analysis.Risks.ToList(),
            ManualTodo = new List<ManualTodoItem>
            {
                new() { Id = "GC-M1", Title = "真机启动确认 NVDA 读出对话与选项", Detail = "确认 aria-live 或 Web Speech 能读出 GameDialog 台词与选项列表。", Blocking = false },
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

        var js = BuildRuntimeScript(plan.GameSlug ?? "gamecreator", repeatKey, navKey, screenKey);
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
                    engine = GameCreatorHookCatalog.EngineId,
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
                ["engine"] = GameCreatorHookCatalog.EngineId,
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
// 引擎：GameCreator（HTML5 / LayaAir / NW.js），零作品硬编码，自动跳过游戏已占用热键。
(function () {
    "use strict";
    if (window.__GALA11Y_GC_LOADED__) { return; }
    window.__GALA11Y_GC_LOADED__ = true;

    var KEYS = {
        repeat: {{System.Text.Json.JsonSerializer.Serialize(repeatKey)}},
        navToggle: {{System.Text.Json.JsonSerializer.Serialize(navKey)}},
        readScreen: {{System.Text.Json.JsonSerializer.Serialize(screenKey)}}
    };

    var SETTLE_MS = 320;
    var lastDialogue = "";
    var lastDialogueSeq = 0;
    var lastDialogueAt = 0;
    var lastGameDialogAt = 0;
    var pendingText = "";
    var pendingForce = false;
    var pendingTimer = null;
    var liveNode = null;
    var navActive = false;
    var navItems = [];
    var navIndex = 0;

    function isEditableTarget(el) {
        if (!el) { return false; }
        var tag = (el.tagName || "").toUpperCase();
        if (tag === "INPUT" || tag === "TEXTAREA" || tag === "SELECT") { return true; }
        if (el.isContentEditable) { return true; }
        try {
            if (window.Laya && window.Laya.Input && window.Laya.Input.isInputting) { return true; }
        } catch (_) {}
        return false;
    }

    function isHudNoise(text) {
        if (!text) { return true; }
        return /^[\d\s:\/.,%+-]+$/.test(text);
    }

    function ensureLiveRegion() {
        if (liveNode && document.body && document.body.contains(liveNode)) { return liveNode; }
        if (!document.body) { return null; }
        liveNode = document.createElement("div");
        liveNode.id = "gala11y-live-gc";
        liveNode.setAttribute("role", "status");
        liveNode.setAttribute("aria-live", "assertive");
        liveNode.setAttribute("aria-atomic", "true");
        liveNode.style.cssText = "position:fixed;left:-9999px;top:0;width:1px;height:1px;overflow:hidden;";
        document.body.appendChild(liveNode);
        return liveNode;
    }

    function cleanText(raw) {
        if (raw == null) { return ""; }
        return String(raw)
            .replace(/\[[^\]]*\]/g, "")
            .replace(/<[^>]*>/g, "")
            .replace(/\s+/g, " ")
            .trim();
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
                console.info("[GalA11y:GC][" + (tag || "朗读") + "] " + text);
            }
        } catch (_) {}
    }

    // UI 焦点、选项提示、菜单摘要绝不覆盖正文缓存 lastDialogue（F05）
    function announceUi(text) {
        var clean = cleanText(text);
        if (!clean) { return; }
        emitLive(clean, "界面");
    }

    function speakDialogue(text, explicitNewLine) {
        var clean = cleanText(text);
        if (!clean) { return; }
        var now = Date.now();
        if (!explicitNewLine && clean === lastDialogue && now - lastDialogueAt < 1800) { return; }

        // 打字机分段增量：只读新增段，避免重复朗读前半句
        var out = clean;
        if (!explicitNewLine && lastDialogue.length >= 2 && clean.length > lastDialogue.length && clean.indexOf(lastDialogue) === 0) {
            var delta = clean.slice(lastDialogue.length).trim();
            if (delta.length > 0) { out = delta; }
        }

        lastDialogue = clean;
        lastDialogueSeq++;
        lastDialogueAt = now;
        emitLive(out, "正文");
    }

    function enqueueTypewriter(text, explicitNewLine) {
        var clean = cleanText(text);
        if (!clean) { return; }
        if (pendingTimer) { clearTimeout(pendingTimer); }
        pendingText = clean;
        pendingForce = !!explicitNewLine;
        pendingTimer = setTimeout(function () {
            pendingTimer = null;
            var t = pendingText;
            var f = pendingForce;
            pendingForce = false;
            speakDialogue(t, f);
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

    function extractLayaLabel(node, depth) {
        if (!node || depth > 4) { return ""; }
        var direct = node.label || node.text || node.title || node.innerHTML || "";
        var cleaned = cleanText(direct);
        if (cleaned && !isHudNoise(cleaned)) { return cleaned; }
        var children = node._children || [];
        for (var i = 0; i < children.length; i++) {
            var sub = extractLayaLabel(children[i], depth + 1);
            if (sub) { return sub; }
        }
        return "";
    }

    function collectLayaNodes(root, list, depth) {
        if (!root || depth > 24 || list.length >= 128) { return; }
        if (root.visible === false || root.displayedInStage === false) { return; }
        var isClickable = false;
        try {
            if (root.mouseEnabled) {
                var ctorName = (root.constructor && root.constructor.name) || "";
                if (/Button|Tab|CheckBox|Radio|Option|Item/i.test(ctorName)) {
                    isClickable = true;
                } else if (typeof root.hasListener === "function" && (root.hasListener("click") || root.hasListener("mousedown"))) {
                    isClickable = true;
                }
            }
        } catch (_) {}

        if (isClickable) {
            var lbl = extractLayaLabel(root, 0) || cleanText(root.name) || "控件";
            list.push({ kind: "laya", node: root, label: lbl });
        }

        var children = root._children || [];
        for (var i = 0; i < children.length; i++) {
            collectLayaNodes(children[i], list, depth + 1);
        }
    }

    function collectInteractiveNodes() {
        var list = [];
        try {
            if (window.Laya && window.Laya.stage) {
                collectLayaNodes(window.Laya.stage, list, 0);
            }
        } catch (_) {}

        var domNodes = document.querySelectorAll("button, [role='button'], a[href], input, select");
        for (var i = 0; i < domNodes.length; i++) {
            var el = domNodes[i];
            if (el.offsetParent !== null) {
                list.push({ kind: "dom", node: el, label: cleanText(el.getAttribute("aria-label") || el.getAttribute("title") || el.textContent || el.value || "按钮") });
            }
        }
        return list;
    }

    function focusNavItem(idx) {
        var item = navItems[idx];
        if (!item) { return; }
        var beforeLabel = item.label;
        try {
            if (item.kind === "laya" && item.node && typeof item.node.event === "function") {
                item.node.event("mouseover");
                var afterLaya = extractLayaLabel(item.node, 0);
                if (afterLaya && afterLaya !== beforeLabel) { item.label = afterLaya; }
            } else if (item.kind === "dom" && item.node && item.node.dispatchEvent) {
                item.node.dispatchEvent(new MouseEvent("mouseenter", { bubbles: true }));
                var afterDom = cleanText(item.node.getAttribute("aria-label") || item.node.getAttribute("title") || item.node.textContent || beforeLabel);
                if (afterDom) { item.label = afterDom; }
            }
        } catch (_) {}
        announceUi(item.label + "，第 " + (idx + 1) + "/" + navItems.length + " 项");
    }

    function hookGameCreatorRuntime() {
        try {
            if (window.GameDialog && !window.GameDialog.__gala11yPatched) {
                window.GameDialog.__gala11yPatched = true;
                var origShow = window.GameDialog.showDialog;
                if (typeof origShow === "function") {
                    window.GameDialog.showDialog = function () {
                        try {
                            lastGameDialogAt = Date.now();
                            var name = arguments[1] || "";
                            var content = arguments[3] || arguments[2] || arguments[0] || "";
                            var line = cleanText(name) ? (cleanText(name) + "：" + cleanText(content)) : cleanText(content);
                            if (line) { enqueueTypewriter(line, true); }
                        } catch (_) {}
                        return origShow.apply(this, arguments);
                    };
                }
                var origOpt = window.GameDialog.showOption;
                if (typeof origOpt === "function") {
                    window.GameDialog.showOption = function () {
                        try {
                            var opts = arguments[1] || arguments[0];
                            if (Array.isArray(opts) && opts.length > 0) {
                                var labels = opts.map(function (o, idx) {
                                    var t = typeof o === "string" ? o : (o && (o.name || o.text || o.content)) || "";
                                    return (idx + 1) + "、" + cleanText(t);
                                }).filter(Boolean);
                                if (labels.length > 0) {
                                    announceUi("出现 " + labels.length + " 个选项：" + labels.join("；"));
                                }
                            }
                        } catch (_) {}
                        return origOpt.apply(this, arguments);
                    };
                }
            }
        } catch (_) {}

        try {
            if (window.Laya && window.Laya.Text && window.Laya.Text.prototype && !window.Laya.Text.prototype.__gala11yPatched) {
                var desc = Object.getOwnPropertyDescriptor(window.Laya.Text.prototype, "text");
                if (desc && typeof desc.set === "function") {
                    window.Laya.Text.prototype.__gala11yPatched = true;
                    Object.defineProperty(window.Laya.Text.prototype, "text", {
                        get: desc.get,
                        set: function (v) {
                            desc.set.call(this, v);
                            try {
                                if (Date.now() - lastGameDialogAt < 600) { return; }
                                if (this.displayedInStage && typeof v === "string" && v.length >= 2) {
                                    var cleaned = cleanText(v);
                                    if (cleaned.length >= 2 && !isHudNoise(cleaned)) {
                                        enqueueTypewriter(cleaned, false);
                                    }
                                }
                            } catch (_) {}
                        },
                        configurable: true
                    });
                }
            }
        } catch (_) {}

        try {
            if (window.Laya && window.Laya.HTMLDivElement && window.Laya.HTMLDivElement.prototype && !window.Laya.HTMLDivElement.prototype.__gala11yPatched) {
                var hdesc = Object.getOwnPropertyDescriptor(window.Laya.HTMLDivElement.prototype, "innerHTML");
                if (hdesc && typeof hdesc.set === "function") {
                    window.Laya.HTMLDivElement.prototype.__gala11yPatched = true;
                    Object.defineProperty(window.Laya.HTMLDivElement.prototype, "innerHTML", {
                        get: hdesc.get,
                        set: function (v) {
                            hdesc.set.call(this, v);
                            try {
                                if (Date.now() - lastGameDialogAt < 600) { return; }
                                if (this.displayedInStage && typeof v === "string" && v.length >= 2) {
                                    var cleaned = cleanText(v);
                                    if (cleaned.length >= 2 && !isHudNoise(cleaned)) {
                                        enqueueTypewriter(cleaned, false);
                                    }
                                }
                            } catch (_) {}
                        },
                        configurable: true
                    });
                }
            }
        } catch (_) {}
    }

    document.addEventListener("keydown", function (ev) {
        if (isEditableTarget(ev.target)) { return; }

        if (matchesHotkey(ev, KEYS.repeat)) {
            ev.preventDefault();
            emitLive(lastDialogue || "暂无可重读正文。", "重读");
            return;
        }
        if (matchesHotkey(ev, KEYS.readScreen)) {
            ev.preventDefault();
            var items = collectInteractiveNodes();
            var msg = "整屏朗读，可交互控件 " + items.length + " 个。" + (lastDialogue || "");
            announceUi(msg);
            return;
        }
        if (matchesHotkey(ev, KEYS.navToggle)) {
            ev.preventDefault();
            if (navActive) {
                navActive = false;
                announceUi("已退出控件导航。");
            } else {
                navItems = collectInteractiveNodes();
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
                if (cur && cur.kind === "laya" && cur.node && typeof cur.node.event === "function") {
                    cur.node.event("click");
                } else if (cur && cur.node && cur.node.click) {
                    cur.node.click();
                }
                announceUi("已点击：" + (cur ? cur.label : ""));
            }
        }
    }, true);

    var hookPollCount = 0;
    var hookTimer = setInterval(function () {
        ensureLiveRegion();
        hookGameCreatorRuntime();
        if (++hookPollCount > 60) { clearInterval(hookTimer); }
    }, 500);
})();
""";
    }

    private static string BuildReadme(PatchPlan plan, string repeatKey, string navKey, string screenKey)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# GameCreator 无障碍补丁说明（{plan.GameSlug}）");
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

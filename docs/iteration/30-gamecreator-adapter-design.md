# 0.2.90 GameCreator（橙光）适配器设计契约（预备）

> 状态：**预研**，不承诺朗读。依据：本机 LoveNest 只读实测（2026-11-23）+ 既有指纹 + LayaAir 证据。
> 关联：`21-engine-expansion-plan.md:51`（GC=GameCreator，canvas/DOM 待实测）；本目录 30 号文档为 0.2.90 实施依据。

## 0. 一句话

GameCreator = **NW.js + 加密 JS 包 + LayaAir 2D WebGL**；对话文本是 canvas 纹理，DOM 里没有。
→ 0.2.90 的诚实口径是「识别已可，捕获不做」：只识别 + 人工待办；只有一次 spike 证明引擎对象可达，才升级到注入朗读。

## 1. 目标 / 非目标

- 目标：① 校正检测证据；② 给出 spike 门与失败回退；③ 明确默认交付口径。
- 非目标：0.2.90 不朗读、不 patch `script.js`、不逆向 DLL、不含任何游戏资源、不提供解密包。

## 2. 许可证与署名（硬性）

- 引擎与游戏专有（`LoveNest0098.exe` VersionInfo：ProductName=Gamecreator，CompanyName=上海神炎网络科技有限公司 `[实测]`）。
- 只写**独立注入 JS**，不改引擎、不携带引擎代码/资源；解密后的 `script.js` 不落盘、不入库（spike 只在内存里读）。
- LayaAir 为 MIT：只用公开 API 名，不复制源码。

## 3. 引擎识别（Forge.Detection）

现有：`engine-fingerprints.json:961` 引擎 `gamecreator`（family Web/NW.js、difficulty B+、sample_verified=true）；`R19`(:1735) score 90 = all[`text index.html contains "GameCreator"`, `file_glob script.js`]；消歧 gamecreator↔electron_generic(:48-54)。

本次实测证据（LoveNest）：

| 证据 | 位置 | 强度 |
|---|---|---|
| 首行 `[GameCreator] http://www.gamecreator.com.cn` | `index.html:1` | 强 |
| `//<<JS加密 by GameCreator>` | `script.js:1` | 强 |
| `"name":"tool-Game"` + `main:index.html` + `nodejs:true` | `package.json` | 中 |
| `nw.dll`/`node.dll`/`resources.pak`/`libGLESv2.dll` 齐全 | 根目录 | 中 |
| `asset/json/startup.json` 实为 ZIP（`PK\x03\x04`） | `asset/json/startup.json` | 中 |
| `*.car` + `savedata/*.gcdata` | 子目录 | 弱 |

建议 0.2.90：**不改 R19**，补 `R19b` score 92 = all[`text script.js contains "JS加密 by GameCreator"`, `file_glob package.json`]；版本恒 `null`（引擎版本无静态来源，不编造）；证据行附 index.html 构建时间（本项目 `2026-10-02 21:55:55`）。

## 4. 捕获方案（spike 门）

已核实（解码后 5,308,649 字符）：`Laya.` 548 次、`Laya.init` 3、`Laya.stage` 146、`changeText` 22、`BitmapFont` 41、`fillText(` 21、`measureText(` 12、`getContext("2d")` 5；Laya 用 `for (var p in Laya) window[p]=t` 把类挂到 window `[实测]`。body 为空、无 DOM 文本 → **MutationObserver 不可行**。

- **A（0.2.90 默认）**：只识别 + 人工待办：「GameCreator 台词由 canvas 绘制，读屏需引擎级注入，本版本不自动安装」。
- **B（spike，限 30–60 分钟）**：`index.html` 追加 `<script src="./a11y/gala11y-gc.js">`；脚本探测 `typeof Laya/GameDialog/Game`，尝试包装 `Laya.Text.prototype.changeText`（或 `text` setter），先只写 `a11y_gc_probe.log` 判定可达性；可达再投隐藏 aria-live（polite）+ 500ms 去重。成功率中，未做。
- **C（不做）**：改 `script.js`（加密包），版本一更即废且涉许可。

## 5. 生成物（仅方案 B 通过后）

`a11y/gala11y-gc.js`（独立运行时）、`index.html` 追加一行、`index.html.gala11y.bak`、`a11y/gc-manifest.json`。

## 6. 安装 / 回滚

纯文件操作：追加 script + 写 JS + 备份；账本用 `DeployFileEntry`（sha256Before/After）；回滚按标记摘除 script 并删 JS，或整体还原备份。不动 DLL、不动资源。

## 7. verify 4 项（方案 B 落地时）

gc-01 `index.html` 含 `gala11y-gc.js` 且备份在位（P0）；gc-02 注入 JS 哈希与账本一致（P0）；gc-03 运行期 `a11y_speech.log` 有台词行（P0，未跑游戏→Skip）；gc-04 回滚后 `index.html` 与原件一致（P0）。Skip≠Pass。

## 8. 接口草案

- Detection：无代码（JSON）。
- `GameCreatorAnalyzer : IEngineAnalyzer`：读首行标记/加密标记 → `AnalysisReport`（Evidence+ManualTodo）。
- `GameCreatorPlanner : IPlanner`：`PatchPlan.Route=Unsupported`（0.2.90）/`SemiAutomatic`（B 通过后）。
- `GameCreatorDeployer : IDeployer`：复用 `RpgMakerDeployer` 的纯文件账本模式（不伪造 BepInEx `DeployManifest`）。
- `GameCreatorSpeechChecks`：4 项；CLI `BuiltInAdapters` 注册（install 无 deployer 时 `E_NOT_IMPLEMENTED`+人工待办）。

## 9. 风险 / 合规

Laya 版本不明；文本含 UI/调试噪声；加密包不可读；NW.js 旧版 aria-live 兼容未知；Steam 更新覆盖 `index.html`；专有许可（不重分发）。

## 10. 未验证边界

Laya/GameDialog 全局可达（未实测）；对话框容器过滤（未实测）；真实朗读（未实测）；其他 GC 作品/x64（未确认）。

## 11. 0.2.90 优先级

**识别保留、捕获后置**：0.5 人日做 R19b+口径文档；spike 0.5 人日（可并行）；不通过则明确「只识别+人工待办」。详见 `tmp/engine-research/R4-gamecreator-kkz.md` §5。

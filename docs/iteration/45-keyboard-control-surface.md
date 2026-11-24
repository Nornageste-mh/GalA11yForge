# 45 · 跨引擎键盘占用与控件面（round15）

日期：2026-11-25
代码基线：本轮完成后提交（0.2.89 源码树；发布包 8D0C4EEA 不含本功能）

## 1. 为什么做

上一轮 a11y-brief 已经有 Unity Mono 的控件/绑定/导航置信度，但：

- 键盘面完全没有检测：不扫 InputManager、Input System、Rewired、KeyConfig，选热键时可能和游戏键位冲突；
- 控件检测只在 Unity Mono，日系 Gal 更常见的 Ren'Py / RPG Maker / TyranoScript 没有控件面；
- 用户明确要求：**键盘占用覆盖所有已支持引擎；控件检测也扩到其它引擎**（Unity Gal 多为国 Gal，日 Gal 更流行）。

本轮把两件事做成“静态、可复核、不编造”的产物，并写进 a11y-brief 与人读/机读 JSON。

## 2. 产物

`forge analyze` 之后，游戏工作区 `games/<slug>/01-analyze/` 会多出：

- `analysis.json` 的 `keyboard`：`bindings`、`occupiedKeys`、`engineDefaults`、`unscannable`、`notes`、`keyboardOnlyEvidence`；
- `analysis.json` 的 `controlSurface`：`controls`、`bindings`、`navigation`、`notes`；
- `a11y-brief.md` 新增 §2.5「键盘占用」与 §2.5.1「静态不可读」，§2 控件面、§3 导航建议沿用；
- `a11y-brief.json` 的 `textCandidates` 旁新增 `keyboard` 与 `controlSurface` 计数，`summary.keyboard*` 字段；
- CLI stdout 增加一行「键盘占用：N 条绑定 / M 个键（引擎默认 X 个、静态不可读 Y 处）」。

键名统一约定：`F1..F12 / Enter / Escape / Tab / Space / Backspace / Delete / Shift / Ctrl / Alt / UpArrow / DownArrow / LeftArrow / RightArrow / KeyPad0..9 / A..Z / 0..9`；识别不了的原文保留（例如 `mystery key`、`KeyCode250`）。

## 3. 各引擎怎么扫

### 3.1 Unity Mono

只读扫描：

- `ProjectSettings/InputManager.asset`：YAML 里每个 axis 的 `positiveButton/negativeButton/altPositiveButton/altNegativeButton` → `input-manager` 0.8；
- `*.inputactions`：JSON 里 `<Keyboard>/*` 的 path → `input-actions` 0.7；
- 程序集 IL：Mono.Cecil 扫 `ldc.i4` + `Input.GetKey/GetKeyDown/GetKeyUp` → `il-keycode` 0.45（只证明代码写死该键，不保证分支可达）。

存在 Input System 但工程 `*.inputactions` 不可读时，写 `unscannable`（建议 `runtime-probe`），不猜绑定。

### 3.2 IL2CPP

`dump.cs` 只有签名、没有 IL，因此恰好写一条 `unscannable`：无法从 dump 恢复键位常量；不伪造绑定。

### 3.3 Ren'Py

- 可读 `.rpy`：`key "K_F5"` → `rpy-key` 0.8；`config.keymap[...]` 赋值/追加 → `keymap` 0.9；
- `EngineDefaults` 固定 10 项（方向键/Enter/Space/Escape/Tab/Ctrl/PageUp 等），只做对照，**不混入 Bindings**；
- `.rpyc`/`.rpa` 内 screen 与键位是编译字节码，静态不可读 → `unscannable`（DDLC 的 `game/scripts.rpa` 即此情况；菜单文本仍可从 rpyc 提取，已用 RenpyTextExtractor 提取 48 条菜单）；
- 控件：扫 screen 的 `textbutton/imagebutton/button/bar/key` 与 `menu:` 选项，产出控件/导航/标签绑定，置信度 0.7–0.9；循环/变量文本未展开写入 Notes。

### 3.4 RPG Maker MV/MZ

- `js/rpg_core.js`（MZ：`js/rmmz_core.js`）的 `Input.keyMapper = {13:'ok', 27:'escape', ...}` → `js-keymap` 0.85；
- `js/plugins/*.js` 的 `addEventListener('keydown')`/`keyCode === N` → `js-keydown` 0.5–0.6；数字 keyCode 映射常见键，无法映射的保留 `KeyCode<N>`；
- 控件：`Window_Command`/`Window_ChoiceList`/`addCommand(`/`setHandler(` 邻域字符串 → command/choice，review 为主；
- 无 `rpg_core.js` 时写 Notes 不猜。

### 3.5 TyranoScript

- `data/system/KeyConfig.tjs`/`KeyConfig.js`/`Config.tjs` 的键位映射 → `keyconfig` 0.8；
- `.ks` 的 `[key]` 标签（多数游戏没有）、插件 keydown → `js-keydown` 0.55；
- `EngineDefaults` 6 项（方向键/Enter/Space/Ctrl/Esc/PageUp/PageDown）；
- 控件：`.ks` 的 `[link]/[glink]/[button]/[cm]` → link/button/choice，`[jump]` 目标写绑定；真实样本里 `[cm]` 多为“点击等待/翻页”标记，因此 Kind=choice 但只给 review 0.55；
- 支持根目录与 `resources/app/...` 两种布局（Electron 打包样本）。

## 4. 真实样本实测（只读，未启动游戏）

| 样本 | 引擎 | 键盘绑定 | 占用键 | 引擎默认 | 静态不可读 | 控件 / 绑定 / 导航 |
|---|---|---|---|---|---|---|
| Doki Doki Literature Club | Ren'Py 6.99.12.4.2187 | 0 | — | 10 | 1（scripts.rpa 内 rpyc） | 26 / 44 / 26（include 26） |
| 游郭惊梦 | TyranoScript 5.00（Electron 打包） | 4 | Ctrl、Enter、Meta、Space | 6 | 0 | 178 / 149 / 100（include 100，截断） |
| Build | Unity Mono 6000.0.49f1 | 1 | Escape（il-keycode 0.45） | 0 | 1（Input System 不可读） | 24 / 84 / 24（include 15、review 8） |

样本 1 的键盘 0 不是“没有键盘操作”，而是 Ren'Py 编译字节码静态不可读；brief 明确写「这不能证明游戏没有键盘操作」并建议运行期探测。
样本 2 的 Tyrano 数据来自 `resources/app/data/system/KeyConfig.js`（keyCode 13→next、17→skip、32→hidemessage、91→skip），`[cm]` 计数 23 但只给 review。
样本 3 的 Unity 只读到一条 IL 常量调用 `InitMovieController::Update` → `GetKeyDown(KeyCode 27)`；Input System 配置不可读单独列出。

## 5. 测试与回归

- UnityMono 52/52（含 6 夹具 + 1 真实样本只读）
- IL2CPP 60/60
- Ren'Py 69/69（旧 44 + 新 25，含 3 个真实样本只读）
- Cli 184/184（新增 RPG Maker 5 + Tyrano 6）
- 全解决方案 `-warnaserror` 0 警告 0 错误；全量测试 **1481/1481 通过**。

夹具覆盖：InputManager+inputactions+IL 三来源 17 bindings/12 occupied；Ren'Py key/keymap 合并、EngineDefaults 不入 Bindings、覆盖层排除、120/40 截断；RPG Maker MV/MZ 与 Tyrano 缺文件 Unscannable、未映射 KeyCode250、插件覆盖降置信、Electron `resources/app` 布局、TJS 回退与 `[key]`。

## 6. 边界与未验证

- 全部是**静态推断**，不证明运行期按键真的生效；`KeyboardOnlyEvidence` 保持 false，不宣称“仅键盘可玩”。
- 引擎默认键写进 `engineDefaults`，只作热键避让参考，不当游戏自定义键。
- 加密/打包资源、运行时改键、手柄/鼠标/输入法层不计入键盘占用；鼠标/触屏映射只进 Notes。
- `GetKey(string)` 无法从 IL 恢复；条件分支里未执行的赋值无法判断。
- Ren'Py 真实样本没有松散 `.rpy`，键位/控件只能从 rpyc 提取菜单，键位需运行期探测；mei 的 19 个 pickle RevertableList/Dict 解析失败已列 Unscannable。
- RPG Maker 本机无真实样本，只有合成夹具；真实覆盖待用户样本。
- 不启动游戏、不写 `D:\steam`、不改原游戏目录。

## 7. 下一步

1. 运行期探测：`forge serve` 的 MCP 工具可把运行期按键/焦点日志回填为 verified，减少静态低置信度；
2. GUI 展示键盘面/控件面（目前 GUI 工具页与本功能独立）；
3. `forge_override` 支持直接改控件导航候选（不只是 mainHook/addHooks）；
4. RPG Maker 真实样本 + [cm] 邻域文本启发式提高 Tyrano 选项置信。

## 8. 代码位置

- 模型：`src/src/Forge.Core/Models/KeyboardSurface.cs`、`ControlSurface.cs`、`AnalysisReport.cs`
- Unity Mono：`src/src/Forge.Adapters.UnityMono/Internal/UnityMonoKeyboardScanner.cs`、`UnityKeyNames.cs`、`UnityMonoAnalyzer.cs`、`UnityMonoScanner.cs`
- IL2CPP：`src/src/Forge.Adapters.Il2Cpp/Internal/Il2CppAnalyzer.cs`
- Ren'Py：`src/src/Forge.Adapters.Renpy/Internal/RenpyKeyboardSurface.cs`、`RenpyControlSurface.cs`、`RenpyScriptInventory.cs`、`RenpyAnalyzer.cs`
- RPG Maker / Tyrano：`src/src/Forge.Cli/KeyboardScan/*`、`ControlScan/*`、`RpgMakerAdapter.cs`、`TyranoAdapter.cs`
- 简报/CLI：`src/src/Forge.Cli/A11yBriefWriter.cs`、`PipelineCommands.cs`
- 测试：`tests/Forge.Adapters.UnityMono.Tests/Keyboard*`、`tests/Forge.Adapters.Il2Cpp.Tests/KeyboardUnscannableTests.cs`、`tests/Forge.Adapters.Renpy.Tests/*Keyboard*/*Control*`、`tests/Forge.Cli.Tests/{RpgMaker,Tyrano}KeyboardControlTests.cs`

## 9. 证据

`docs/iteration/evidence/keyboard-control-surface/`：

- `counts.txt`（三样本计数摘要）
- `ddlc-analysis.json`、`tyrano-analysis.json`、`unity-analysis.json`（只读分析的 analysis.json 副本）
- `ddlc-a11y-brief.md`、`tyrano-a11y-brief.md`、`unity-a11y-brief.md`（含 §2.5 键盘占用的报告）
- `full-test-0.2.90-r15.log`（1481/1481）

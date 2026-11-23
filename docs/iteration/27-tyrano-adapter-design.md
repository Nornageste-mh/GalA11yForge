# 0.2.89 TyranoScript 适配器设计契约

状态：实施契约（2026-11-23）。依据 `tmp/engine-research/R2-html-engines.md` 与
`docs/iteration/21-engine-expansion-plan.md`。所有实现按本契约并行开发，不要自行改接口。

## 1. 目标与非目标

目标：对 TyranoScript（NW.js）游戏，生成/安装/回滚/自检一个**纯 JS 注入**的无障碍补丁
Demo：往页面隐藏区 `aria-live` 推当前台词/名字/选项，由屏幕阅读器朗读；不依赖 Tolk/SAPI，
不改游戏脚本/资源；可回滚、不读台词正文写日志。

非目标（本批不做）：WebGAL/GameCreator（另批）；Tyrano 的 RPG 式地图导航；OCR；
替换游戏自身文件（只新增文件 + 在 `index.html` 追加 1 个 `<script>` 标签，先备份）。

## 2. 检测指纹（Forge.Detection）

引擎族 `tyranoscript`（version 未知时 `null`，confidence 由证据数决定）：

| 证据 | 权重 |
|---|---|
| `data/scenario/*.ks`（或 `first.ks`） | 必须 |
| `tyrano/plugins/kag/kag.js` | 强 |
| `data/system/Config.tjs` 或 `data/system/KeyConfig.js` | 强 |
| `index.html` 含 `tyrano_base` 或 `TYRANO` | 强 |
| `package.json` 的 `main` 以 `app://` 开头 / 存在 `nw.pak`、`nw.dll` | 辅助 |

- 三件套（`.ks` + `kag.js` + Config/KeyConfig）全中 → confidence ≥0.9；
  双命中 → 0.7；只有 `.ks` → 0.5 且 `Unverified`。
- 与 RPG Maker 不冲突（`.ks` vs MV/MZ 的 plugins.js/rpg_core.js）。
- 输出 `EngineInfo`（family/version/evidence），分析阶段只读目录，不执行游戏。

## 3. 分析/规划（Forge.Cli 适配器 + 钩子目录）

`TyranoHookCatalog`（Forge.Detection/Tyrano）固定 6 条 `ts-*` 补丁点：

| Id | JS 层锚点 | 说明 | 主点 |
|---|---|---|---|
| `ts-msg-start` | `TYRANO.kag.ftag.master_tag.message`/`Window_Message` 显示 | 正文开始 | ✅ |
| `ts-msg-text` | `#root_layer_system .message_inner p` 文本变化（MutationObserver） | 正文逐字 | |
| `ts-namebox` | `.chara_name_area` | 名字 | |
| `ts-choice` | `div.glink_button` | 选项 | |
| `ts-backlog` | `b.backlog_chara_name` + `span.backlog_text` | 重读/兜底 | |
| `ts-scroll` | `#root_layer_system` 滚动文字 | 旁白/字幕 | |

plan route=`AutomaticWithConfirmation`（会改 index.html，二次确认）；plan.json 补丁点 target=
上面的 DOM/JS 锚点名（不是 Cecil 签名）；主点 `ts-msg-start`；无 `index.html` 时不生成、给人工待办。

## 4. 生成物（Forge.Generators/TyranoGenerator）

输出目录 `games/<slug>/03-generate/`，6 件：

1. `GalA11y_Tyrano.js` —— 单文件 IIFE，ES5 语法（NW.js 旧 Chromium 兼容）：
   - 创建隐藏容器 `<div id="gala11y-live" aria-live="polite" aria-atomic="true">`（assertive 用于选项）；
   - `MutationObserver` 监听 `#root_layer_system`（childList+subtree+characterData），
     按 `<p>`/消息块 120–200ms 防抖聚合；只取 `span.current_span`/文本节点，避免逐字重复；
   - 名字 `.chara_name_area`、选项 `div.glink_button` 文本变化时推 assertive；
   - backlog 兜底：`[speak]` 键（默认 `Ctrl+Alt+R`）从 `.backlog_text` 读最近一行；
   - 日志 `[A11ySpeech] t=<ms> len=<n> hash=<8hex> seq=<n>`（默认无台词，`textLog` 开关才写原文）；
   - 保护：不抢推进键/方向键；只加 Ctrl+Alt 组合键；
   - 去重：相同文本 500ms 内不重复播报。
2. `install.ps1` —— 备份 `index.html`→`index.html.gala11y.bak`；在 `</body>` 前注入
   `<script src="./data/others/gala11y/GalA11y_Tyrano.js"></script>`（已存在则跳过）；
   复制插件到 `data/others/gala11y/`；写 `forge.manifest.json`；不改其他文件；失败回退。
3. `uninstall.ps1` —— 逆序：删注入标签、还原备份、删插件目录（幂等）。
4. `forge.manifest.json` —— schemaVersion/files[{path,sha256}]/sources/planFingerprint。
5. `README-A11Y.txt` —— 中文安装/回滚/已知限制（无真机=未验证）。
6. `NOTICE-A11Y.txt` —— 自身 MIT + 参考方案许可（TyranoScript 引擎本体禁再分发，不随包）。

`buildMode="js-plugin-no-build"`（build 阶段跳过，exit 0）。

## 5. 安装/回滚（Forge.Build/TyranoDeployer）

- 安装到游戏目录：复制 `data/others/gala11y/GalA11y_Tyrano.js`、备份/改写 `index.html`、
  写 `<game>/.gala11y/install-manifest.json`（记录 index.html 原 SHA + 注入行、新增文件列表）。
- 已存在其他补丁的注入标记 → 返回冲突，需 `--force`（先归档旧账本，不删用户文件）。
- 回滚：按账本还原 `index.html`（先校验当前 SHA 是否仍等于安装后 SHA；不等则要求 `--force`），
  删新增文件，清账本；二次回滚幂等返回 `AlreadyClean`。
- 只写 `index.html`、`data/others/gala11y/**`、`.gala11y/**`；不碰 `.ks`/音频/图片。

## 6. 自检（Forge.Verify/TyranoSpeechChecks）

4 项，未提供日志一律 `Unverified`（不算通过）：

| Id | 检查 |
|---|---|
| `ts-installed` | `data/others/gala11y/GalA11y_Tyrano.js` 存在且 SHA 与 manifest 一致 |
| `ts-registered` | `index.html` 含注入 script 标签且备份存在 |
| `ts-backup` | `index.html.gala11y.bak` 存在且内容 SHA 与账本一致 |
| `ts-speech` | `--speech-log` 解析 `[A11ySpeech]`：0 行/坏行/无标记→Unverified；有效行>0 且文本长度>0→pass；le=0 全为 0→Fail |

证据只露文件名/计数/hash，不露台词或绝对路径；没有 JSON 信封时用控制台摘要。

## 7. CLI / GUI

- `detect/analyze/plan/generate` 路由到 `TyranoAdapter`；`build` 跳过（`skipped=js-plugin-no-build`）；
  `install/rollback` 路由 `TyranoDeployer`；`verify` 路由 `TyranoSpeechChecks`；
  未安装 → `E_NOT_INSTALLED` exit 3。
- 默认语音日志路径：`<game>/gala11y-speech.log`（未传 `--speech-log` 时自动找）。
- GUI：识别 Tyrano 后一键 = 识别→分析→生成→安装→自检（跳过构建），播报与 RPG Maker 一致；
  不改布局/快捷键。
- report/help/支持范围文案加 `tyranoscript`（L1 demo 级、未真机验证）。

## 8. 测试与夹具（禁真实游戏/引擎）

- 合成 Tyrano 夹具：`data/scenario/first.ks`（假台词如 `*test`）、`tyrano/plugins/kag/kag.js`
  （空壳）、`data/system/Config.tjs`、`index.html`（含 tyrano_base、`</body>`）、`package.json`
  （`main: app://./index.html`）。
- 单测覆盖 detect/plan/generate/deploy/rollback/verify 与反向（缺 index.html、重复安装、
  手改 index.html 后回滚拒绝、日志无标记、MV 夹具不误判）。
- E2E：脚本落 `tmp/tyrano-e2e/`，证据 `docs/iteration/evidence/tyrano-e2e/`，
  汇总 `docs/iteration/28-tyrano-evidence.md`；明确「未在真实 Tyrano 游戏验证、未在 NW.js/NVDA 实测」。

## 9. 文件归属（并行勿越界）

| 单元 | 文件 |
|---|---|
| Detection | `src/Forge.Detection/Tyrano/**`、`Fingerprints/engine-fingerprints.json`、`EngineDetector.cs` 最小接入、`tests/Forge.Detection.Tests/Tyrano*` |
| Generators | `src/Forge.Generators/TyranoGenerator.cs`、`Templates/Tyrano/**`、`tests/Forge.Generators.Tests/Tyrano*` |
| Build | `src/Forge.Build/TyranoDeployer.cs`、`tests/Forge.Build.Tests/Tyrano*` |
| Verify | `src/Forge.Verify/TyranoSpeech*.cs`、`tests/Forge.Verify.Tests/Tyrano*` |
| CLI/GUI | `src/Forge.Cli/TyranoAdapter.cs`、`BuiltInAdapters.cs`、`PipelineCommands.cs` Tyrano 分支、`Forge.Gui.Core/ForgeCommands.cs`、`src/Forge.Gui/MainForm.Commands.cs`、tests |
| 工具管理 | `src/Forge.Core/Tools/**`、`src/Forge.Cli/ToolsCommand*.cs`、`tools/tools-manifest.json`、`tests/Forge.Core.Tests/Tools*`、`tests/Forge.Cli.Tests/Tools*` |

## 10. 完成口径

各自项目测试全绿、`-warnaserror` 0 警告；不改别人的 scope；不跑全解决方案
（Lead 合并后统一跑）；不写 `D:\Steam`/`%LOCALAPPDATA%`/`releases`/`docs`（除各自允许的 tests）；
不 push。完成后 task completed + ≤400 字（文件:行号、测试数、风险）。

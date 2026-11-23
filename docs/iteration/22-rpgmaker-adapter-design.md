# 0.2.88 P0：RPG Maker MV/MZ 适配器设计契约（实施依据）

- 日期：2026-11-23
- 状态：已由用户确认方向（2026-11-23：GC=GameCreator、Noa=Silky's NOA、优先级按建议、允许 MIT 复用）
- 依据：`tmp/engine-research/R1-rpgmaker.md`、R2 报告、《fear-and-hunger-accessibility》MIT 代码、Craig Brett MV Access（MIT）
- 适用范围：0.2.88 波次 1（P0），只做 **RPG Maker MV/MZ**；HTML 系（Tyrano/GameCreator/WebGAL）与 KKZ 在波次 2/3，不在本契约内。

## 0. 一句话

把「RPG Maker MV/MZ 游戏目录」变成「装一个 JS 插件就能读屏」：自动识别 MV/MZ、生成插件与安装器、复制到 `plugins`、在 `plugins.js` 末尾注册、写清单与备份；`install/rollback/verify` 全走现有 CLI 流水线；不上 BepInEx、不编译 DLL、不读游戏台词写日志。

## 1. 目标 / 非目标

**目标**
1. `forge detect` 识别 MV/MZ（含版本/位宽线索），confidence 与依据写 JSON。
2. `forge plan` 产出自动路线（AutomaticWithConfirmation）+ JS 钩子补丁点清单 + 人工待办（版本/插件冲突/主钩子覆盖）。
3. `forge generate` 产出 `GalA11y_RPGMaker.js`、`install.ps1`、`uninstall.ps1`、`forge.manifest.json`、`README-A11Y.txt`、`NOTICE-A11Y.txt`。
4. `forge install` / `--rollback`：备份 `plugins.js` → 追加注册 → 复制插件 → 写安装清单；回滚按清单恢复，绝不改 `data/`、绝不删用户插件。
5. `forge verify`：文件/哈希/注册项/可选朗读日志四项检查；没跑过游戏时如实报“未验证”，不假通过。
6. 全链路有单元测试 + 合成夹具 E2E（日志级证据）；真实 MV/MZ 游戏本机没有样本，文档标注“未真机验证”。

**非目标**
- 不打包/再分发 RPG Maker 引擎本体或 RTP 资源；不下载商业游戏；不改游戏数据文件。
- 不做 MZ 之外的 RPG Maker（XP/VX/Ace 只识别，见 0.2.88 P2）。
- 不承诺插件冲突全兼容（Yanfly/VisuStella 等以“最后加载 + wrapper + 手动待办”处理）。

## 2. 许可证与署名（硬性）

- 复用 `aefren/fear-and-hunger-accessibility`（MIT，aefren）与 `craigbrett17/rpgmaker-mv-access`（MIT，Craig Brett）。生成物头部与 `NOTICE-A11Y.txt` 必须同时保留两段版权与 MIT 全文。
- 我们自己的 `GalA11y_RPGMaker.js` 作为衍生作品按 MIT 兼容处理（保留上游声明即可）。
- 不复制 F&H 的游戏专用逻辑（陷阱/地图音呐等可保留但默认关；本契约只取：aria-live 公告、窗口/对话/选项/战斗 hook、namebox、日志）。

## 3. 引擎识别（Forge.Detection）

新增 family：
- `rpgmaker_mv`：存在 `www/js/plugins.js` + `www/js/rpg_core.js` + `www/data/System.json`（或 `System.json` 中 `gameTitle`）；`package.json` 或 `nw.pak` 存在加分。
- `rpgmaker_mz`：存在 `js/plugins.js` + `js/rmmz_core.js` + `data/System.json`；`js/rmmz_managers.js` 加分。
- 两者同时命中 → 取更深路径/版本字符串（`rpg_core.js` / `rmmz_core.js` 头部注释）判版本；冲突时报 `candidates` 并给 confidence 0.5，不猜。
- 未知/缺文件 → 保持现有 unknown 行为；不许把普通 HTML 游戏误判成 MV/MZ。
- 输出 `EngineInfo { family, version, bitness?, evidence[] }`；`forge detect --json` 已有 schema 直接带上。

## 4. 分析与计划（Forge.Core / Forge.Cli）

- `analyze`：读取 `plugins.js`（解析 `$plugins` 数组：name/status/description），读 `rpg_core.js`/`rmmz_core.js` 版本串，读 `System.json`（gameTitle）；产出 `AnalysisReport`：
  - `candidates`：JS 钩子候选（固定目录，见 §5），每条带 `source`（如 `js/plugins/GalA11y_RPGMaker.js`）、`description`、`confidence`。
  - `risks`：插件冲突候选（Yanfly/VisuStella/其他重写 `Window_Message` 的插件名）、中文/日文文本、加密 plugins.js。
- `plan`：route=AutomaticWithConfirmation；`patchPoints` = §5 钩子目录（id、kind=Hook、target=JS 函数名、confidence 0.8）；`manualTodo` = 版本确认、若检测到冲突插件则“先备份再试”、真实游戏验证朗读。
- tuning.json 本轮**不**支持 JS 钩子级微调（0.2.88 P0 范围外；plan 中注明）。**0.2.89 round9 更新**：JS 引擎（RPG Maker MV/MZ、TyranoScript）支持 `mainHook`/`dropPoints`（数据级/日志级微调）；`addHooks` 会被明确拒绝（`E_PROFILE_INVALID`，JSON 引擎没有可编译方法证据）。

## 5. J S 钩子目录（生成器模板内置）

| id | target | 说明 |
|---|---|---|
| rm-msg-start | `Window_Message.startMessage` | 对话开始（主朗读点） |
| rm-msg-text | `Window_Message.processNormalCharacter` / MZ `convertEscapeCharacters` | 逐字/整句（兜底） |
| rm-choice | `Window_ChoiceList.start` + `Window_Selectable.select` | 选项朗读与数字键 |
| rm-selectable | `Window_Selectable.select` | 菜单/列表通用 |
| rm-namebox | `Window_NameBox.setName`（MZ）/ `Window_Message.drawNameBox`（MV） | 名字 |
| rm-mapname | `Window_MapName.open` | 地图名 |
| rm-save | `Window_SavefileList.select` | 存档列表 |
| rm-battle | `Window_BattleLog.addText` + `display*` | 战斗文字 |
| rm-scroll | `Window_ScrollText.startMessage` | 滚动文本 |

插件实现：先保存原函数，再 wrapper；`Window_Message.startMessage` 内把 `this._textState` 的整句在消息稳定后 `announce()`；CJK 清洗只用 Unicode 属性类（`\p{L}\p{N}`），namebox 不删中文；`document.documentElement.lang = 'zh-CN'|'ja-JP'` 由插件配置（默认 `zh-CN`）。

## 6. 公告层与朗读

- 隐藏容器：`div#gala11y-announce`（`aria-live=polite`，1px 裁剪）、`#gala11y-assert`（assertive，选项/错误用）、`#gala11y-log`。
- `window.GalA11y = { announce(text, interrupt), config }`；同文本 500ms 内去重；空/纯空白忽略。
- **双通道默认只开 aria-live**；`config.useSpeechSynthesis=false` 时可切 `speechSynthesis`（避免双读）。
- 日志（隐私）：默认**只写无台词日志** `GalA11ySpeech.log`：每行 `[A11ySpeech] t=<ISO8601> len=<int> hash=<sha1 前8位> seq=<n>`；调试模式（`config.textLog=true`）才写 `GalA11ySpeech.text.log`（含原文，默认关，README 提示含剧透）。
- `forge verify --speech-log <path>` 识别 `[A11ySpeech]` 行：`len>0` 计数、hash 去重、连续重复检测；0 行→ 未验证，不判通过。

## 7. 安装 / 回滚（新 RpgMakerDeployer）

- 目标文件：
  - MV：`<game>\www\js\plugins\<name>.js`、`<game>\www\js\plugins.js`
  - MZ：`<game>\js\plugins\<name>.js`、`<game>\js\plugins.js`
- 安装步骤（顺序固定，失败即中止并回滚本步）：
  1) 校验 family 与路径（禁止符号链接/junction 目标，沿用 PathGuard）；
  2) 备份 `plugins.js` → `plugins.js.gala11y.bak`（已存在则先校验哈希，不同则拒绝，需 `--force` 另存 `.gala11y.<时间戳>.bak`）；
  3) 复制 `GalA11y_RPGMaker.js` 到 plugins 目录（同名已存在：内容相同→跳过；不同→备份后覆盖）；
  4) 解析 `$plugins` 数组并在末尾插入 `{"name":"GalA11y_RPGMaker","status":true,"description":"GalA11y Demo"}`（已存在则不重复；解析失败→中止，不写）；
  5) 写 `<game>\.gala11y\install-manifest.json`：游戏指纹、文件 SHA、备份路径、时间、版本。
- 回滚：按 manifest 逆序：从 `plugins.js` 删除我们的注册项（精确匹配；找不到则恢复备份）、删除插件文件（哈希一致才删）、恢复备份、删 manifest 目录；重复回滚幂等；`verify --rollback` 复用现有链路。
- 绝不触碰：`data/`、`audio/`、`img/`、用户其他插件、存档目录。

## 8. 生成器（Forge.Generators）

- 新 `RpgMakerGenerator`（或 `Adapters.RpgMaker` 项目内，二选一由实现者按现有项目边界定，优先不新增项目以减少 sln 风险；若新增必须登记 sln）。
- 生成物固定 6 件（见 §1），全部 UTF-8 无 BOM；`forge.manifest.json` 记录每个文件 SHA-256 与 plan 指纹（沿用 `GeneratorManifest` 格式，schemaVersion=1）。
- `install.ps1` / `uninstall.ps1`：包装 `forge install/rollback --game <path>`（不复制安装逻辑，避免两套实现）；命令用 `& "<forge.exe 路径>"`，拿不到则提示 `.\app\forge.exe`。
- `README-A11Y.txt`：怎么开、怎么退、怎么确认在朗读（日志路径）、已知限制；不写“万能”。
- `NOTICE-A11Y.txt`：aefren + Craig Brett MIT 全文，BepInEx 不涉及。

## 9. CLI / Verify / Report 接线

- `PipelineCommands`：`IsRpgMakerMv/Mz` → build 阶段返回成功并标 `skipped: "js-plugin-no-build"`（不调用 dotnet build）；install 走 `RpgMakerDeployer`；verify 增 4 项检查：
  - `rm-installed`：插件文件存在且 SHA 与 manifest 一致；
  - `rm-registered`：`plugins.js` 含唯一注册项；
  - `rm-backup`：备份存在且哈希匹配；
  - `rm-speech`：`--speech-log` 给了就解析（同 §6），没给→ Unverified「未提供日志，朗读未验证」。
- `report`：支持范围表新增 `rpgmaker_mv`/`rpgmaker_mz`（L1 demo 级、未真机验证），并写“本机无真实 MV/MZ 样本”的边界。
- 退出码沿用现有；解析失败/冲突给 `E_ARG_INVALID` / `E_ARTIFACT_INVALID`；不静默。

## 10. GUI

- 无需新按钮：识别到 family 后支持表与结果区自动显示「RPG Maker MV/MZ（JS 插件，不用 BepInEx）」；`build` 跳过的原因要在结果区读出（复用现有播报）。
- 真机无样本，GUI 只做单元测试与 UIA 冒烟；不做人耳验收。

## 11. 测试与证据

- 单测：
  - Detection：MV/MZ 合成目录夹具各 1、缺文件/冲突各 1；
  - Generator：生成文件清单/SHA/NOTICE 内容/UTF-8 无 BOM；
  - Deployer：临时目录安装→幂等→回滚→哈希还原；缺 `plugins.js`、解析失败、备份冲突（--force）；
  - Verify：合成 `GalA11ySpeech.log`（有/无/重复）判定；
  - CLI：合成 MV/MZ 目录跑 detect/analyze/plan/generate/install/verify/rollback 全 exit0（日志级）。
- E2E 证据：`docs/iteration/evidence/rpgmaker-mv-mz/` + `docs/iteration/23-rpgmaker-evidence.md`；显著标注“未在真实 MV/MZ 游戏中验证”。
- 全量测试不允许回退；新增测试计入 TEST-SUMMARY。

## 12. 交付物与验收

- 代码：检测/生成/部署/CLI/verify 全部通过 `-warnaserror` 构建 + 全量测试。
- 文档：`docs/18` 支持表、`docs/139` 0.2.88 发布说明（草稿）、本契约、证据文档、README 快速开始。
- 验收（本轮可达到的上限）：合成夹具全链路 exit0 + 日志级证据 + 回滚哈希一致 + 文档诚实标注；**盲人无协助真机听辨仍未做**。

# 0.2.88 RPG Maker MV/MZ E2E 证据（task-44）

日期：2026-11-23 ｜ 执行：e2e-probe ｜ 黑盒对象：`src/src/Forge.Cli/bin/Release/net8.0/forge.exe`（`--version` → 「GalA11y Demo 0.2.88.0」，框架依赖单文件，138,752 B，测试期间未变）

## 1. 结论（先行）

- [实测] 在**合成 MV/MZ 夹具**上，detect→analyze→plan→generate→build→install→verify→rollback 全链跑通：**119 条断言 116 PASS / 3 FAIL**（MV 50/51、MZ 50/51、反向用例 16/17）。
- [实测] **2 个真实产品缺陷**（不影响状态安全，但违背契约/体验，建议修）：
  - **D-1 二次回滚不幂等**（MV-13b、MZ-13b FAIL）：已回滚干净后再跑 `verify --rollback` → **exit 2 + E_ARG_INVALID「找不到 RPG Maker 安装清单，无法回滚」**；设计文档 `docs/iteration/22-rpgmaker-adapter-design.md:85` 写「重复回滚幂等」，部署器 README 写「AlreadyClean」，`Forge.Build/RpgMakerDeployer.cs:668/687` 也有 AlreadyClean 成功分支，但 CLI 层 `Forge.Cli/PipelineCommands.cs:1437` 在调用部署器前就因 manifest 不存在抛错。
  - **D-2 坏 plugins.js 的 install 报错缺"下一步怎么修"**（NEG-06c FAIL）：exit 5 + `E_ARTIFACT_INVALID`「未找到 $plugins 赋值」+「该文件可能被编辑器或其他插件修改；未写入任何文件」，但无「修复后重试/还原备份」等可操作指引。
- [实测] 冲突路径守住了「不猜」：双命中时 detect 归并为 `rpgmaker_mv_mz`、confidence=0.5、version=null，analyze/plan/generate 一律 **exit 2 + E_ARG_INVALID** 并给人工确认建议（NEG-01..04 PASS）。**观察 O-1**：detect 人类可读摘要首行只写「识别为 rpgmaker_mv_mz（置信度 50%，低）」，冲突说明与「请人工确认」只在证据行/JSON 里，普通用户不易第一眼看到。
- [实测] Unverified 不假成功：无语音日志时 rm-speech=skip、overall=pass_with_skips，并明写「RPG Maker 朗读未验证，不判通过」；全 len=0 → fail；格式坏日志 → skip（MV/MZ-07/09/10 PASS）。带疑似台词/CG 路径的日志，verify 输出与报告只给计数/hash，无泄漏（MV-11b PASS，leaks 为空）。
- [实测] 回滚安全：plugins.js 字节级还原到安装前 sha256、插件/备份/`.gala11y` 账本全清、无 BepInEx 残留（MV/MZ-12 PASS）；回滚后 verify exit 3 + E_NOT_INSTALLED（MV-14a PASS）。
- [限制] **无真机 MV/MZ 游戏**（D:\Steam 只读且本机无 RPG Maker 标题）；夹具是自造 JS stub，**未在浏览器/NW.js 中运行**，**未实测 aria-live/NVDA 播报**，**无人耳验收**；语音证据是合成 `[A11ySpeech]` 日志。生成插件对 stub 游戏只能记录调用次数（build/install 均出现「补丁点没有字符串参数…不会朗读」警告），真实游戏的"读出正文"未被本证据覆盖。

## 2. 环境与方法

- [实测] 被测 exe：`01-galgame-a11y/gal-a11y-forge/src/src/Forge.Cli/bin/Release/net8.0/forge.exe`（0.2.88.0）。未使用 dotnet build/test，未写 `src/`、Steam、`%LOCALAPPDATA%`、`releases`。
- 合成夹具（`tmp/rpgmaker-fixture/`，`fixtures.ps1` 可重建，`fixture-meta.json` 记基线 sha256）：
  - `mv-synthetic/`：`www/js/plugins.js`（2 个用户插件 SampleUserPlugin/SampleTTSPlugin）、`www/js/rpg_core.js`（首行 `// rpg_core.js - ver1.6.2`，Window_Message 等 stub）、`www/data/System.json`、`www/index.html`、`www/package.json`（NW.js，`main:index.html`）、`www/nw.pak`。
  - `mz-synthetic/`：`js/plugins.js`、`js/rmmz_core.js`（`ver1.4.4`）、`js/rmmz_managers.js`、`data/System.json`、`index.html`、`package.json`。
  - `conflict-synthetic/`（MV+MZ 两套目录同时存在）、`unknown-synthetic/`（只有 index.html）。
  - 夹具全部为自造 stub，不含任何真实游戏资源/台词；版本号只来自头部注释（与产品探测逻辑一致）。
- 驱动：`tmp/rpgmaker-fixture/harness.ps1`（Process 级捕获 exit/stdout/stderr/耗时，日志格式同 `out/iteration-e2e/run-forge.ps1`）+ `mv-e2e.ps1`/`mz-e2e.ps1`/`neg-e2e.ps1`；每次重置 workspace 并从夹具重拷副本，**只写副本**。
- 证据：`docs/iteration/evidence/rpgmaker-e2e/` = `logs/` 37 份命令日志 + `checks-{mv,mz,negative}.json/.txt`。每条断言带关键字与关键输出，可直接复核。

## 3. 断言总表

### 3.1 MV 夹具（51 项，50 PASS / 1 FAIL）与 MZ 夹具（51 项，50 PASS / 1 FAIL，结论同构）

| 组 | 断言 | 结果 |
|---|---|---|
| MV-01a..e | detect exit0/JSON；family=rpgmaker_mv；version=1.6.2；confidence 0.92 + `rule:R27 score=92`；R17 兜底被抑制 | 5/5 PASS（`checks-mv.txt:3-7`） |
| MV-02a..d | analyze exit0；9 个 rm-* 钩子候选；source=`rpgmaker_hook:<target>`；写 analysis.json | 4/4 PASS |
| MV-03a..h | plan exit0；9 补丁点全 rm-*；主点唯一=rm-msg-start；route=`automatic_with_confirmation`；confidence 0.8；6 生成物；3 条人工待办（含 rm-listen） | 8/8 PASS（`checks-mv.txt:14`） |
| MV-04a..g | generate exit0；7 文件=6 件套+generation.json；无 BOM；不含夹具文本/用户插件名；manifest generator=rpgmaker/engine=rpgmaker_mv；files 5 条带 sha256；planFingerprint 64 hex | 7/7 PASS（`:20`） |
| MV-05a..c | build exit0；stdout 明写 `skipped: js-plugin-no-build`；阶段记录 skipped | 3/3 PASS（`:27`） |
| MV-06a..g | install exit0；插件入 `www/js/plugins/`；plugins.js 注册且保留用户插件；`.gala11y.bak` 与基线一致；账本写出、engine 正确、插件哈希与磁盘一致 | 7/7 PASS（`:37,39`） |
| MV-07a..d | 无语音日志：overall=pass_with_skips；rm-speech=skip；明写「未验证，不判通过」 | 4/4 PASS（`:45`） |
| MV-08a..b | valid.log：rm-speech=pass；metrics total=5/a11y=4/valid=4/unique=3/repeats=1/bad=0 | 2/2 PASS（`:48`） |
| MV-09a | zero.log（全 len=0）→ rm-speech=fail、failed=1、overall=partial | 1/1 PASS（`:49`） |
| MV-10a | bad.log（格式坏/无有效行）→ 保持 skip，不误判通过 | 1/1 PASS（`:50`） |
| MV-11a..b | dialogue.log（含台词/CG 诱饵）→ rm-speech=pass；输出/报告不含诱饵串 | 2/2 PASS（`:52`） |
| MV-12a..d | rollback exit0；plugins.js sha256 回到基线；插件/.bak/账本清理；无 BepInEx 残留 | 4/4 PASS（`:54`） |
| MV-13a..b | 二次回滚：不写盘 PASS；**幂等成功 FAIL** → exit 2 E_ARG_INVALID | **1/2 FAIL**（`:58`） |
| MV-14a | 回滚后 verify → exit 3 + E_NOT_INSTALLED | 1/1 PASS（`:60`） |

- MZ 组号同构（MZ-01a..MZ-14a，51 项），唯一 FAIL 同为 MZ-13b（`checks-mz.txt`）。MZ 实测路径为 `js/plugins.js` + `js/plugins/GalA11y_RPGMaker.js`、版本 1.4.4、规则 R28。

### 3.2 反向用例（17 项，16 PASS / 1 FAIL）

| 组 | 断言 | 结果 |
|---|---|---|
| NEG-01a..d | 双命中 detect exit0、family=rpgmaker_mv_mz、confidence=0.5、version=null、evidence 含 `conflict:`+2 个 suppressed+「不猜版本/请人工确认」 | 4/4 PASS（`checks-negative.txt:3`） |
| NEG-02a..b | 冲突 analyze exit 2 + E_ARG_INVALID；消息给「保留对应目录/移走另一套」建议 | 2/2 PASS（`:6-7`） |
| NEG-03a | 冲突 plan exit 2 + E_ARG_INVALID | PASS |
| NEG-04a..b | 冲突 generate exit 2 + E_ARG_INVALID；不产出 03-generate 文件 | 2/2 PASS（`:10`） |
| NEG-06a..f | 坏 plugins.js：install 非 0（exit 5）；E_ARTIFACT_INVALID；**缺下一步修复指引 FAIL**；坏文件字节未改；无新增/改动文件；无账本/.bak/插件 | **5/6 FAIL**（`:12-20`） |
| NEG-07a..b | 未安装 verify → exit 3 + E_NOT_INSTALLED + 「未安装≠通过」 | 2/2 PASS（`:22`） |

## 4. 关键实测输出（节选）

- [实测] detect（MV）JSON：`"family":"rpgmaker_mv"`、`"version":"1.6.2"`、`"confidence":0.92`、evidence 含 `rule:R27 engine=rpgmaker_mv score=92` 与 `suppressed:rm_mv_mz（rule=R17 score=90）`（`logs/MV-01-detect.log`）。
- [实测] 冲突 detect：`"family":"rpgmaker_mv_mz"`、`"version":null`、`"confidence":0.5`、evidence 含 `conflict:rpgmaker_mv 与 rpgmaker_mz 的结构指纹同时成立…不猜版本、不猜目录结构，请人工确认后再安装`（`logs/NEG-01-detect-conflict.log`；源码 `Forge.Detection/RpgMaker/RpgMakerResolution.cs:103`）。
- [实测] 冲突 analyze 原文：「检测到 RPG Maker MV 与 MZ 的目录结构同时命中（www/js/ 与 js/ 都在）：不猜版本，先人工确认。」+「确认游戏实际是 MV 还是 MZ（保留对应目录，移走另一套多余的 js/www 文件），再重跑 detect。」（`logs/NEG-02-analyze-conflict.log`；源码 `Forge.Cli/RpgMakerAdapter.cs:472`）。
- [实测] build 原文：「[完成] 构建已跳过（skipped: js-plugin-no-build）：RPG Maker 是纯 JS 插件，不需要 dotnet 构建。」（`logs/MV-05-build.log`）。
- [实测] install 原文：「已安装 RPG Maker JS 插件：www/js/plugins/GalA11y_RPGMaker.js／注册文件：www/js/plugins.js（$plugins 已追加 GalA11y_RPGMaker）／安装清单：…\.gala11y\install-manifest.json／备份：www/js/plugins.js.gala11y.bak／下一步：启动游戏听第一句；然后 forge verify…」（`logs/MV-06-install.log:1-5`）。账本含 `relativePath/action/sha256Before/sha256After/backupPath`，插件条目 sha256After 与磁盘一致。
- [实测] verify 无日志原文：「初检（Install）：overall=pass_with_skips，4 项检查，失败 0 项，跳过 1 项…语音证据：未提供语音日志（--speech-log）：RPG Maker 朗读未验证，不判通过。」（`logs/MV-07-verify-nolog.log`）。
- [实测] verify valid.log 原文：「overall=pass，4 项检查…语音证据：解析 4 行有效朗读记录：唯一 hash 3，连续重复 1 行，len=0 行 0。」（`logs/MV-08-verify-valid.log`）；JSON metrics 见 `checks-mv.txt:48`。
- [实测] 回滚原文：「初检（Rollback）：overall=pass_with_skips，3 项检查，失败 0 项，跳过 1 项…」（`logs/MV-12-rollback.log`）；plugins.js sha256 与安装前相等（`checks-mv.txt:54`）。
- [实测] 未安装 verify：「错误 [E_NOT_INSTALLED]…」exit 3（`logs/MV-14-verify-uninstalled.log`）。
- [实测] 坏 JSON install：「错误 [E_ARTIFACT_INVALID]：无法解析 www/js/plugins.js 的 $plugins 数组：未找到 $plugins 赋值／建议：该文件可能被编辑器或其他插件修改；未写入任何文件。」exit 5（`logs/NEG-06-install-badjson.log`）。

## 5. FAIL 详情与复现

### D-1 二次回滚不幂等（MV/MZ-13b）

- 复现（MV 副本，已 install 并 rollback 一次后）：
  `forge.exe verify --game <...>\install-copies\mv-copy --workspace <...>\tmp\rpgmaker-fixture\ws-mv --rollback`
- 期望：exit 0、AlreadyClean、「未找到部署账本（可能已回滚过），未写入任何文件」（`Forge.Build/RpgMakerDeployer.cs:668`、:687；设计：`22-rpgmaker-adapter-design.md:85`「重复回滚幂等」）。
- 实际：exit 2；stderr「错误 [E_ARG_INVALID]：找不到 RPG Maker 安装清单，无法回滚：…\.gala11y\install-manifest.json」（`logs/MV-13-rollback-again.log:1`、`logs/MZ-13-rollback-again.log:1`）。
- 定位：`Forge.Cli/PipelineCommands.cs:1437` 在调用部署器前判 `manifest` 不存在即抛 E_ARG_INVALID，部署器的 AlreadyClean 分支不可达（[文件:行]）。
- 影响：已回滚/未安装的重复操作被报成参数错误，脚本自动化（幂等重跑）会失败；状态安全（无写盘，MV-13a PASS）。
- 建议修法（未改代码）：RPG Maker 回滚分支在 manifest 不存在时调用部署器（或直接返回 AlreadyClean 成功 + 警告），与 BepInEx 路径口径一致。

### D-2 坏 plugins.js 的 install 缺可操作修复指引（NEG-06c）

- 复现：`forge.exe install --game <...>\install-copies\badjson-copy --workspace <...>\ws-neg`（副本 `www/js/plugins.js` 内容为 `var $plugins = [ this is not valid json/array ;`）。
- 期望：失败（不假成功）**且**给出「下一步怎么修」。
- 实际：exit 5 + E_ARTIFACT_INVALID +「未找到 $plugins 赋值」+「该文件可能被编辑器或其他插件修改；未写入任何文件」；无修复/还原/重试指引（`logs/NEG-06-install-badjson.log`；源码 `Forge.Build/RpgMakerDeployer.cs:1373`、:297）。
- 安全面：坏文件字节未改、无部分写入、无账本/.bak/插件（NEG-06d/e/f PASS）。
- 建议：建议行补「把 plugins.js 的 $plugins 还原为合法数组（可参考 .gala11y.bak 或游戏原版），再重跑 install」之类可执行动作。

### 观察（不判 FAIL）

- O-1 detect 人类摘要不提示冲突：首行仅「识别为 rpgmaker_mv_mz（置信度 50%，低）」，需读证据行或后续 analyze 拒绝才知要人工确认（`logs/NEG-01-detect-conflict.log`）。
- O-2 analyze/generate 对坏 `plugins.js` 仍能生成工程（9 候选择取容错），直到 install 才失败；建议 analyze 阶段提示"plugins.js 语法存疑"，早暴露。
- O-3 build/install 出现「补丁点没有字符串参数…不会朗读」警告是**合成 stub 的必然结果**（真实 MV 的 Window_Message 有 string 参数），不构成本次证据覆盖朗读能力的反证，但也说明"读出正文"未验证。

## 6. 未验证与限制（必须随证据一起引用）

1. 无真机 RPG Maker MV/MZ 游戏；夹具为自造 JS stub，不含真实游戏资源/台词。
2. 未在浏览器/NW.js 中实际加载 `GalA11y_RPGMaker.js`；未验证 DOM/aria-live 播报、NVDA/争渡/浏览器读屏；无人耳验收。
3. `[A11ySpeech]` 日志为合成；verify 的日志解析/计数/去重语义已测，但"游戏真的发声"未测。
4. 夹具版本号仅来自 rpg_core.js/rmmz_core.js 头部注释；未覆盖魔改目录、加密资源、插件名冲突等真实变体。
5. 未做多语言/括号路径/UNC 路径专项（本次范围外）。

## 7. 证据索引

- `docs/iteration/evidence/rpgmaker-e2e/checks-mv.json|.txt`（51 项）、`checks-mz.*`（51 项）、`checks-negative.*`（17 项）
- `docs/iteration/evidence/rpgmaker-e2e/logs/`：MV-01..14、MZ-01..14、NEG-01..07（共 37 份；含完整 CMD、EXIT、ELAPSED_MS、STDOUT、STDERR）
- 夹具与脚本：`tmp/rpgmaker-fixture/{fixtures.ps1,harness.ps1,mv-e2e.ps1,mz-e2e.ps1,neg-e2e.ps1,fixture-meta.json}`
- 被测 exe：`src/src/Forge.Cli/bin/Release/net8.0/forge.exe`（首轮 0.2.88.0；fix-task53 复跑见 §8：apphost 字节未变，`forge.dll` 18:20:51 新构建后 `--version` 报 0.2.89.0）

## 8. fix-task53 复跑（task-53 修复验证）

- 触发：task-53 修复 D-1（RPG Maker 二次回滚幂等）与 D-2（坏 `plugins.js` 的 suggestion 补「还原备份/forge diagnose」）。复跑时间 2026-11-23 18:31–18:33。
- EXE：`src/src/Forge.Cli/bin/Release/net8.0/forge.exe`（apphost 138,752 B，sha256 `91A4F769…E8C6` 与首轮一致；同目录 `forge.dll` 为 18:20:51 新构建，`--version` 报 **0.2.89.0**；见 `fix-task53/exe-sha256.txt`）。
- 驱动：同一套 `tmp/rpgmaker-fixture/{mv-e2e,mz-e2e,neg-e2e}.ps1`；`harness.ps1` 增加 `$env:GALA11Y_EVIDENCE_DIR` 覆盖，证据写入 `docs/iteration/evidence/rpgmaker-e2e/fix-task53/`。

### 8.1 结果总览

| 套件 | 首轮（0.2.88.0） | fix-task53 复跑（0.2.89.0） |
| --- | --- | --- |
| MV 正向（51） | 50 PASS / 1 FAIL | **51 PASS / 0 FAIL** |
| MZ 正向（51） | 50 PASS / 1 FAIL | **51 PASS / 0 FAIL** |
| 负向（17） | 16 PASS / 1 FAIL | **17 PASS / 0 FAIL** |
| 合计（119） | 116 PASS / 3 FAIL | **119 PASS / 0 FAIL** |

三个 driver 均 exit 0；首轮 3 个 FAIL 全部关闭，其余断言无回归。

### 8.2 目标断言复验

- **MV-13b / MZ-13b（D-1：二次回滚幂等）— PASS**
  - `forge.exe verify --game <...>\install-copies\mv-copy --workspace <...>\ws-mv --rollback`（已回滚一次后再跑）：exit **0**、667 ms（MZ 671 ms）、`STDERR_LEN=0`，stdout「[完成] RPG Maker 已是干净状态，无需回滚（未写入任何文件）。」
  - 证据：`fix-task53/logs/MV-13-rollback-again.log:1`、`fix-task53/logs/MZ-13-rollback-again.log:1`；MV-13a/MZ-13a（plugins.js 哈希不变）仍 PASS。
- **NEG-06c（D-2：坏 `plugins.js` 的下一步指引）— PASS**
  - `forge.exe install --game <...>\install-copies\badjson-copy --workspace <...>\ws-neg`：仍 exit **5** + `E_ARTIFACT_INVALID`（不假成功）；suggestion 现为：「该文件可能被编辑器或其他插件改坏了；未写入任何文件。先还原备份（`www/js/plugins.js.gala11y.bak`）或手改修好后再 install；也可以运行 `forge diagnose` 生成修复简报。」
  - 证据：`fix-task53/logs/NEG-06-install-badjson.log:1`；NEG-06d/e/f（坏文件字节未变、零新增/改动、无账本/.bak/插件）仍 PASS。

### 8.3 结论与限制

- D-1、D-2 修复有效并已复验，§5 两条 FAIL 关闭；task-44 的 119 条断言在当前构建上全绿。
- 限制不变：无真机 RPG Maker MV/MZ；未在浏览器/NW.js/NVDA 实测；`[A11ySpeech]` 日志为合成；无人耳验收。
- 证据索引（新增）：`fix-task53/checks-mv.{json,txt}`、`checks-mz.*`、`checks-negative.*`、`fix-task53/logs/`（37 份 MV/MZ/NEG 命令日志）、`fix-task53/exe-sha256.txt`。

# 0.2.89 TyranoScript E2E 证据（task-52）

日期：2026-11-23　执行：e2e-probe　被测：`src/src/Forge.Cli/bin/Release/net8.0/forge.exe`
两轮证据：**首轮**（task-52，apphost 138,752 B、exe SHA256=`91A4F769…E8C6`，17:39 构建，102 断言）与 **task-57/58 修复后复跑**（18:10 构建，107 断言，证据 `docs/iteration/evidence/tyrano-e2e/fix-task57/`）；真正逻辑在 `forge.dll`（复跑时 mtime 18:10:42、SHA256=`CDC851DA…E456`）。`--version` 两轮均报 **0.2.88.0**（任务卡称 0.2.89；releases 无 v0.2.89）。

## 结论（先行）

- [实测] 修复后复跑 **107/107 断言 PASS**（正向 83 + 反向 24），驱动 exit 0（`tmp/tyrano-e2e/tyrano-e2e.ps1`）：合成 TyranoScript 夹具上 detect→analyze→plan→generate→build→install→verify→rollback 全链可用，rollback 后 index.html 字节级还原、插件/备份/账本清理干净、二次回滚幂等。
- [实测] **P08b 已修复**：verify 无日志 = `pass_with_skips`（checks=4 / failed=0 / skipped=1），ts-installed、ts-registered、ts-backup 全部 Pass，仅 ts-speech 因无日志 Skip；overall 不再因账本契约降级（详见 §4.1）。
- [实测] task-57/58 修复项均经复跑验证：F-2 账本契约（§4.1）、F-1 误报警告消失（复跑 33 个日志中无「不能朗读/只会记录调用次数」文本）、F-3 stdout 改为「6 个补丁文件 + generation.json，共 7 个文件」、F-4 N14 回滚自检 exit 0 / overall=pass_with_skips、F-5 plan.json 与 JSON 信封 route 均为 `automatic_with_confirmation`。**复跑无新 FAIL**。
- [实测] 首轮 102 条与复跑 107 条 的差异仅在断言数（新增 P08e–h、N14b），首轮原始证据保留在 `docs/iteration/evidence/tyrano-e2e/`，未回改。
- **未覆盖**：无真实 TyranoScript 游戏样本（Steam 无此引擎样本），未在 NW.js/浏览器里启动夹具，未用 NVDA/读屏实测 aria-live 播报，语音日志均为手工合成（非插件运行期产生），**无人耳验收**；Tyrano 仅 L1 demo。
  - **round13 注（2026-11-24）**：本机已确认存在 Tyrano v5 + Electron7 打包的真实样本（Steam《游郭惊梦》），并已为“打包布局”新增指纹 R35（detect 0.92）；但**尚未**在该真实样本上做 install/朗读，因此本文件其余“无真实样本、无人耳”的结论仍适用于当时的 L1 合成夹具验证。

## 1. 夹具与方法

- 合成夹具 `tmp/tyrano-e2e/fixtures/`（`fixtures.ps1` 可重建，31 文件）：
  - `tyrano-synthetic/`：`index.html`（含 `tyrano_base` 与 `</body>`）、`package.json`（`main: app://./index.html`）、`nw.pak`、`data/scenario/{first,second}.ks`（假台词 `*test`）、`tyrano/plugins/kag/kag.js`（空壳）、`data/system/Config.tjs`、`data/others/keep.txt`。不含任何真实游戏资源/台词。
  - 反向夹具：`tyrano-no-index/`、`tyrano-no-body/`（无 `</body>`）、`not-tyrano-html/`、`not-tyrano-mv/`（MV 三件套）。
  - `speech-logs/{valid,zero,bad,dialogue}.log`：合成 `[A11ySpeech] t=… len=… hash=… seq=…` 日志；`dialogue.log` 另埋诱饵「合成台词-禁止泄漏-12345」、CG 路径「secret-cg-67890.png」、台词原文串，用于泄漏断言。
- 驱动：`tmp/tyrano-e2e/harness.ps1`（Run-Forge：进程直调、超时 180s、日志头含 CMD/EXIT/ELAPSED_MS/STDOUT/STDERR）+ `tyrano-e2e.ps1`（复跑 107 条断言：正向 83 / 反向 24；首轮 102 条）；前置闸门先跑 `plan`，若 Tyrano 未接线则 PREFLIGHT exit 2（task-51 保护）；`$env:TYRANO_EVIDENCE_DIR` 可覆盖证据目录。
- 每次 install 前把夹具复制到 `fixtures/copies/*` 操作，**不改夹具原件**；workspace 在 `tmp/tyrano-ws*`。

## 2. 正向主链（合成夹具，节选）

| 步骤 | 命令（节选） | exit | 耗时 | 关键结果 |
|---|---|---|---|---|
| detect | `forge detect --game <synthetic> --json` | 0 | 581ms | family=`tyranoscript`、confidence=0.92、version=null、known=true、filesScanned=8；evidence 含 `rule:R29`、`file:data/scenario/first.ks`、`file:tyrano/plugins/kag/kag.js`、`file:data/system/Config.tjs`、`confidence:92/100`、`unverified:version` |
| analyze | `forge analyze … --json` | 0 | 680ms | 6 个文本候选（高 6），候选全为 `ts-*` |
| plan | `forge plan … --json` | 0 | 1,013ms | 6 个补丁点；唯一主点 `ts-msg-start`；artifacts=6；manualTodo=3（`ts-listen` blocking=true）；route 信封与 plan.json 均 `automatic_with_confirmation`；stderr 仅人类摘要 633 B（无 F-1 警告） |
| generate | `forge generate …` | 0 | 949ms | 实盘 7 文件（6 件套 + `generation.json`）；stdout「（6 个补丁文件 + generation.json，共 7 个文件）」；manifest：generator=`tyrano`、engine=`tyranoscript`、planFingerprint=`0fec9472…85e0f5`；UTF-8 无 BOM；无诱饵串；stderr 0 B |
| build | `forge build …` | 0 | 853ms | `skipped: js-plugin-no-build`；stdout「TyranoScript 是纯 JS 注入，不需要 dotnet 构建」 |
| install（副本） | `forge install …` | 0 | 1,008ms | 插件落 `data/others/gala11y/GalA11y_Tyrano.js`；index.html 注入 1 处（注入点 368 < `</body>` 432）；备份 `index.html.gala11y.bak`；账本 `.gala11y/install-manifest.json`（kind=`gala11y.tyrano-deploy/1`，含 `indexHtmlShaBefore/After`、`backupSha256`、`newFiles[]`）；stdout 含注入行与下一步提示 |
| 重复 install | 同 | 0 | 893ms | 注入仍 1 处、index SHA 不变（幂等） |
| verify（无日志） | `forge verify …` | 0 | 827ms | overall=`pass_with_skips`，checks=4，failed=0，**skipped=1**（仅 ts-speech；三项账本检查均 Pass，见 §4.1） |
| verify（valid.log） | `--speech-log …\valid.log` | 0 | 953ms | overall=`pass`；ts-speech=Pass；metrics：Total=5 / A11y=4 / Valid=4 / Unique=3 / Repeats=1 / Bad=0 |
| verify（zero.log） | `--speech-log …\zero.log` | **5** | 842ms | ts-speech=Fail「len 全是 0」；overall=`partial`；failed=1、skipped=0 |
| verify（bad.log） | `--speech-log …\bad.log` | 0 | 813ms | ts-speech=Skip（3 行格式不符、有效 0 行） |
| verify（dialogue.log） | `--speech-log …\dialogue.log` | 0 | 823ms | ts-speech=Pass；stdout/报告不含台词、CG 路径、台词原文串 |
| verify（默认日志） | 不传 `--speech-log`，游戏目录放 `gala11y-speech.log` | 0 | 887ms | 自动发现并 Pass |
| rollback | `forge verify … --rollback` | 0 | 725ms | 「还原 1 / 删除 3 / 清理目录 2，哈希不一致 0」；index SHA 回到基线；用户日志未误删 |
| 二次 rollback | 同 | 0 | 676ms | 「已是干净状态，无需回滚（未写入任何文件）」 |
| verify（未安装） | `forge verify …` | **3** | 635ms | `E_NOT_INSTALLED`，明确「未安装不等于通过」 |

证据：首轮 `docs/iteration/evidence/tyrano-e2e/logs/P01-detect.log` … `P16-verify-uninstalled.log`；复跑 `docs/iteration/evidence/tyrano-e2e/fix-task57/logs/`（P01–P16 + PRE/N01–N14）；断言表两轮各自 `checks-positive.txt` / `checks-negative.txt`。

## 3. 反向用例（24 条全 PASS，含新增 N14b）

| 场景 | 命令 | exit | 结果 |
|---|---|---|---|
| 缺 index.html | detect | 0 | 仍 0.92，evidence 明确 `miss:index.html（没有入口页，无法注入脚本；plan 阶段应产出人工待办）` |
| 缺 index.html | plan | 0 | 人工待办 4 条，含 index.html |
| 缺 index.html | generate | **2** | `E_ARG_INVALID`「游戏目录里没有 index.html…这不是 TyranoScript 游戏的根目录」；03-generate 0 文件 |
| index.html 无 `</body>` | install | **5** | `E_ARTIFACT_INVALID`「找不到注入点 </body>，未写入任何文件」；零写入 |
| 安装后手改 index.html | rollback | **5** | 拒绝回滚并提示 `--force`；手改内容保留 |
| 手改后 `--force` | rollback | 0 | 回滚成功，index 还原到安装后基线 |
| 普通 HTML | detect | 0 | family=`unknown` |
| MV 三件套 | detect | 0 | family=`rpgmaker_mv`，无 tyranoscript 候选 |
| 外部注入、无账本 | install | **5** | `E_ARTIFACT_INVALID`「已包含 GalA11y 注入标记，但缺少本工具账本」+ `--force` 建议 |
| 外部注入 `--force` | install | 0 | 接管成功并备份 |
| 接管后卸载 | rollback | **0**（修复后；首轮为 5，见 F-4） | index 还原到接管前 SHA `8DFDE077…`；回滚自检 overall=`pass_with_skips`、失败 0、跳过 2（首轮误报 P0 已修） |

证据：`checks-negative.txt`、`logs/N01`–`N14*.log`。

## 4. P08b 账本契约：首轮现状（task-57 前）→ 修复后复跑

[实测] 首轮无日志 verify（`docs/iteration/evidence/tyrano-e2e/logs/P08-verify-nolog.log`，报告 `samples/verify-install-nolog.md:10-20`）：

| ID | 状态 | 说明 |
|---|---|---|
| ts-installed | Skip | 「没有安装账本（或账本里没有插件 SHA）：插件安装未验证，不判通过」 |
| ts-registered | Pass | index.html 含注入标签且备份存在 |
| ts-backup | Skip | 「账本里没有 index.html 的原 SHA：备份未验证，不判通过」 |
| ts-speech | Skip | 「未提供语音日志…朗读未验证，不判通过」 |

### 4.1 修复后复跑（task-57 之后，`fix-task57/`）

[实测] 无日志 verify（`fix-task57/logs/P08-verify-nolog.log`）：overall=`pass_with_skips`、checks=4、failed=0、**skipped=1**、unverified 仅 1 条（ts-speech）。

| ID | 首轮 | 复跑 | 复跑说明 |
|---|---|---|---|
| ts-installed | Skip | **Pass** | 账本 `newFiles[].sha256` 可读，插件 SHA 与磁盘一致 |
| ts-registered | Pass | **Pass** | index.html 含注入标签且备份存在 |
| ts-backup | Skip | **Pass** | 账本 `indexHtmlShaBefore`/`backupSha256` 可读，备份 SHA 与原件一致 |
| ts-speech | Skip | Skip（如实） | 「未提供语音日志…朗读未验证，不判通过」——**未真机验证，不升级为通过** |

[实测] 修复内容（task-57）：verifier 改为读真实账本字段 `Kind` / `IndexHtmlShaBefore` / `IndexHtmlShaAfter` / `BackupSha256` / `NewFiles[{RelativePath,Sha256}]`，并容错旧 `files[]`；复跑 107/107 断言含 P08e/f/g（三项 Pass）与 P08h（skipped=1）。

[历史] 首轮根因（已修）：部署器写 `newFiles[]`/顶层 `indexHtmlSha*`，而 verifier 读 `manifest.Files[].Sha256After`（`src/src/Forge.Verify/TyranoSpeechChecks.cs:33/:186/:365/:745`），故 ts-installed/ts-backup 恒 Skip。

## 5. 首轮产品发现（现已全部修复，task-57/58；本文件记录发现+修复验证）

- **F-1（medium，已修）误报「不会朗读」警告**：首轮 plan/generate/build/install 的 stderr 均出现「生成物只能记录调用次数，不会朗读」；但生成插件实际用 aria-live + MutationObserver 朗读（`03-generate/GalA11y_Tyrano.js:103` `setAttribute('aria-live', live)`、`:231` 写 `[A11ySpeech]`）。根因 `PatchPlanTextInspector.cs:46` 的 `RuntimeTextEngines` 仅 `["renpy"]`。[修复验证] 复跑 33 个日志中该警告文本 **0 次**；plan JSON 新增 `noDialogueEntry=false`。
- **F-2（high，已修）verify 与部署账本字段契约不一致**：见 §4.1；复跑 ts-installed/ts-backup 由 Skip → Pass。
- **F-3（low，已修）生成文件计数不一致**：首轮 stdout 写「6 个文件」而实盘 7（多 `generation.json`）。[修复验证] 复跑 stdout「（6 个补丁文件 + generation.json，共 7 个文件）」。
- **F-4（medium，已修）接管后回滚自检误报 P0**：首轮 N14 中 index 已精确还原到接管前状态，但 `ts-registered` 按「仍有注入标记」判 Fail、命令 exit 5。 [修复验证] 复跑 N14 exit **0**，自检 overall=`pass_with_skips`、失败 0、跳过 2（N14b 断言）。
- **F-5（low，已修）route 序列化不一致**：首轮 plan.json snake_case vs JSON 信封 `AutomaticWithConfirmation`。[修复验证] 复跑两者均 `automatic_with_confirmation`。
- 观察（非缺陷）：二进制版本串两轮均 0.2.88.0；help 已含 tyranoscript 与 L1 声明；无 `releases/v0.2.89`。

## 6. 限制与未覆盖

- 夹具为合成结构，非真实 TyranoScript 游戏；Steam 库 30 个目录中无 Tyrano 样本，无法真机安装。
- 未启动 NW.js/浏览器加载夹具，**未验证 aria-live 在真实读屏（NVDA）下的播报**；未验证 DOM 锚点在真实主题/魔改游戏上的命中率。
- 语音日志为手工合成（含有效/重复/len=0/坏行），**不是插件运行期产生**；「能读」仅证明检查器语义，不是朗读证据。
- **无人耳验收**；报告生成器实际只在 Tyrano plan 的 manualTodo 与风险里声明「真机朗读未验证」（R-TS-03/04）。
- 未跑 dotnet build/test（用 Lead 预构建 exe）；未改 src/、未写 Steam/%LOCALAPPDATA%/releases。

## 7. 复跑结果（已完成，2026-11-23 18:15–18:20）

1. task-57 完成后用同一 exe 路径重建夹具并复跑：**107/107 PASS**（正向 83 / 反向 24），`docs/iteration/evidence/tyrano-e2e/fix-task57/checks-positive.txt` 83 PASS、`checks-negative.txt` 24 PASS。
2. P08b 按 task-57 新预期验证通过：overall=`pass_with_skips`、checks=4、failed=0、skipped=1，ts-installed/ts-registered/ts-backup 均 Pass，ts-speech 仍 Skip（不升级为通过）。
3. F-1/F-3/F-4/F-5 修复均经断言验证（P03–P07 无警告文本、P04 计数文案正确、N14 exit 0、route 一致）；**复跑无新 FAIL**。

## 8. 证据索引

- 断言：首轮 `docs/iteration/evidence/tyrano-e2e/checks-{positive,negative}.{json,txt}`；复跑 `docs/iteration/evidence/tyrano-e2e/fix-task57/checks-{positive,negative}.{json,txt}`。
- 命令日志：首轮 `docs/iteration/evidence/tyrano-e2e/logs/`（34 个，P01–P16、N01–N14、PRE/SNAP）；复跑 `fix-task57/logs/`（33 个，同名）。
- 样本：首轮 `samples/install-manifest.json`、`samples/verify-install-nolog.{md,json}`；复跑证据中的 `06-verify/verify.json`（`tmp/tyrano-ws/games/tyrano-copy/`）含逐项 checks。
- 夹具与驱动：`tmp/tyrano-e2e/{fixtures.ps1,harness.ps1,tyrano-e2e.ps1,README.md,fixture-meta.json}`。

# 14 · 批评轮 round1b 结论与修复记录（0.2.87）

- 日期：2026-11-22
- 范围：0.2.87.0 本机发布包（`releases/GalA11yForge-v0.2.87-win-x64.zip`）的批评轮复核
- 依据：
  - `01-galgame-a11y/gal-a11y-forge/tmp/critic/round1b/REPORT.md`（黑盒复验，结论「不通过」）
  - `01-galgame-a11y/gal-a11y-forge/tmp/critic/round1/EVIDENCE.md`（证据细则：A/B/C/D 组）
  - 修复实现分布：CLI（task-27）、Verify（task-25）、Core/Tuning 与 Generators、GUI（task-28）
- 口径：本文件只记录「批评说了什么、改了什么、哪些仍没验证」。不写「已解决」除非有测试或证据；未复跑的一律标明。

---

## 1. 批评结论摘要

round1b 判定 **不通过**：功能骨架在，但「选目录 → 一键 → 能听 → 少量微调修好」的自证闭环没有成立，属 Demo 预览级。问题分级：P0 × 4、P1 × 5。

四条 P0（原样概括）：

| 编号 | 批评结论 |
|---|---|
| P0-1 | 缺钩子的唯一自动修复片段答非所问：REPAIR.md 缺的是 `UIText::PushButton`，片段却给 DisplayMessageBox 之类；重跑命令只有 verify，不重建。只在「把 hook-006 从 dropPoints 删掉」的特例下能对上。 |
| P0-2 | 构建被拦或构建失败后，diagnose 给「P0 = 0、卡在安装、让去 install」，与真实卡点（build）矛盾。 |
| P0-3 | `docs/139` 第 107–108 行教「改 tuning 后 `build --reuse`」，实测必报 `E_GENERATE_STALE`，且与发布包 README 的「不带 flag」说法互相打架。 |
| P0-4 | README 与 `docs/18` 的 `pp-001`/`pp-002` 示例照抄必失败（`E_PROFILE_INVALID`，真实 id 是 `hook-001..hook-006`）；错误里的「修正示例」又重复同一个错误值，照着改会死循环。 |

P1 摘要：P1-1 重复 `target` 未被拒；P1-2 生成工程 README 三套说法互斥、`--force` 备份路径仍写旧工程内路径、裸 `forge` 命令在发布包不可执行；P1-3 空工作区 diagnose 阶段标签与下一步矛盾；P1-4 未安装时 `verify --speech-log` 直接跳过并以 0 退出；P1-5 无语音后端/无日文音色/GUI 状态变化不播报。

---

## 2. 逐条修复与证据

### P0-1 缺钩子片段与重跑命令（Verify，task-25）

- 修复：改为 `BuildMissingHookSnippet`，从「计划里有、日志里没挂上」的缺失钩子里选 target，片段与缺失钩子对应；重跑命令补 `build`（含 `--force`/`--reuse` 分支）与 `install`，不再只给 `verify`。
- 证据：`src/src/Forge.Verify/RepairBriefBuilder.cs:1275-1310`（缺失钩子片段与命令）、`:453-477`（命令去重与 build 分支）；`tests/Forge.Verify.Tests/RepairBriefTests.cs`（缺失钩子场景，断言重跑命令含 `forge build --reuse`）。
- 仍存边界：片段给的是**骨架钩子**，真要朗读仍需人工/AI 到生成工程接线；本轮没有真机重跑「照片段改完 → 能听」的闭环（`[未验证]`）。

### P0-2 构建失败时的阶段与分级（Verify，task-25）

- 修复：`DetermineStageFromProblems` 让「有 P0 问题」时的阶段取最早出问题的阶段（不再被「缺安装」覆盖）；构建失败新增 P0 问题，并读 `04-build/build.json` 的日志尾部给证据。
- 证据：`src/src/Forge.Verify/RepairBriefBuilder.cs:326/330`（阶段由问题决定）、`:420-421`（最早缺失阶段）；`RepairBriefTests.cs`（构建失败 → P0、阶段为 build）。
- 仍存边界：只对现有 `build.json` 有效；如果构建失败前就崩、没有写 `build.json`，仍可能依赖上一次结果（`[未验证]` 的边角）。

### P0-3 文档里的「改 tuning → --reuse」错误指令（本轮，task-27）

- 已改：
  - `src/docs/139-发布说明-v0.2.87.md` §4.2：改 tuning 后走 `plan` + `build` + `install` + `verify`，**不带 `--reuse`**；`--reuse` 只用于「只改了 03-generate 代码、计划没变」。
  - `src/releases/v0.2.87/README.md` §3.2/§4：同步同一口径，并写明改过 tuning/profile 后加 `--reuse` 必报 `E_GENERATE_STALE`（退出码 5），去掉 `--reuse` 重新 build/install。
  - `src/docs/18-使用指南-v0.md` §4.2/§4.3：tuning 小节补「改完不要加 --reuse」，决策表原有「只改了 tuning.json → 不带 --reuse」保留并加粗提示。
  - `src/README.md` 快速开始：拆成「改 tuning → 正常 plan/build/install」和「只改生成代码 → --reuse」两段。
- 证据：全仓 grep `pp-00` 在 `docs/`、`README.md`、`releases/v0.2.87/README.md` 中为 0 命中；docs/139 与 release README 的 `--reuse` 相关段落均为「计划没变」前提。

### P0-4 示例 id 与错误提示（本轮 + Core/Tuning）

- 已改（文档）：`src/docs/18-使用指南-v0.md` 的示例改为《五天一夜》真实值（`mainHook pointId=hook-001`、`dropPoints=["hook-006"]`、`addHooks target=UIText:DisplayMessageBox`），并注明「换游戏用 plan 报错里的可用列表，不要照抄」；原「照着修正示例改」的段改为「按可用列表真实 id 改，错误里的示例只是格式示范」。
- 已改（发布包 README）：`src/releases/v0.2.87/README.md` §3.3 同步真实 id 与说明。
- 已改（Core，tuning-core）：`TuningApplier` 报错时给「可用」补丁点列表（mainHook 找不到 → `可用：{AvailablePoints}`；dropPoints 找不到 → `可用 id：...`），不会只给一个错误值。
- 证据：`src/src/Forge.Core/Tuning/TuningApplier.cs:274-280`（mainHook 可用点）、`:180-181`（dropPoints 可用 id）；`tests/Forge.Core.Tests/TuningApplierTests.cs:343`（`Apply_MainHookNotFound_ReportsAvailablePoints`）。
- 仍存边界：`TuningApplier` 的静态 `MainHookExample` 仍是 `pp-001`（只作格式示范，与真实游戏无关）；文档已提醒不要照抄，但这个静态示例值本身没换。

### P1-1 重复 target 被拒绝（Core）

- 修复：`addHooks` 的 target 与 plan 中已有补丁点重复时报 `E_PROFILE_INVALID`（「与 plan 中已有补丁点的 Target 重复」）；同批 addHooks 之间重复给警告。
- 证据：`src/src/Forge.Core/Tuning/TuningApplier.cs:92-100`、`:102-104`；`tests/Forge.Core.Tests/TuningApplierTests.cs:133`。
- 文档：`src/docs/18-使用指南-v0.md` 的 `E_PROFILE_INVALID` 说明已写「target 重复」会报错。

### P1-2 生成工程 README 与 --force 路径（Generators）

- 修复：生成工程模板统一为发布包路径 `.\app\forge.exe ...`（不再出现裸 `forge`）；`--force` 备份路径改为 `<工作区>/backup/generate-edits/<时间戳>/`；README 的「AI 改造指南」把「改 tuning 后不带 --reuse」与「只改代码用 --reuse」分开写，不再互相矛盾。
- 证据：`src/src/Forge.Generators/Templates/ReadmeTemplate.cs:33/127/143-157`（工作流与 --force 新路径）、`InstallGuideTemplate.cs:13-22`、`BuildScriptTemplate.cs:63-78`、`NoticeTemplate.cs:43-44`；grep `_edits_backup` 在 `src/src/Forge.Generators` 下为 0 命中。
- 仍存边界：生成工程 README 的模板改动只在单测里验证字符串，未重新生成一份工程逐句读（`[未验证]`）。

### P1-3 空工作区 diagnose（Verify）

- 修复：`DetermineStageFromProblems` 与空工作区处理一起改：没有保存的游戏时给出 `E_ARG_INVALID` 级说明，不再出现「阶段=安装、下一步=install」的自相矛盾。
- 证据：`src/src/Forge.Verify/RepairBriefBuilder.cs:326/330/420`；`tests/Forge.Verify.Tests/RepairBriefTests.cs` 的「空工作区」场景。
- 仍存边界：CLI 侧空工作区的 `diagnose` 需要 `--game` 或唯一已保存游戏；提示文字与阶段标签是否完全一致仍是单测口径（`[未验证]` 真机手动）。

### P1-4 未安装时 verify 以 0 退出（CLI，本轮）

- 修复：`verify` 未安装分支不再 `WriteSuccessAsync`，改为 `E_NOT_INSTALLED`（退出码 3）并提示先 `forge install`；`--json` 返回失败信封；帮助文本同步。
- 证据：`src/src/Forge.Cli/CliOptions.cs`（`CliErrorCodes.NotInstalled` 与 `FromError` 映射）、`src/src/Forge.Cli/PipelineCommands.cs`（RunVerifyAsync 未安装分支）、`src/src/Forge.Cli/CliApplication.cs`（WriteUsage）；`tests/Forge.Cli.Tests/VerifyCommandTests.cs` 3 条。
- 实测：`D:\dotnet\dotnet.exe test tests\Forge.Cli.Tests\Forge.Cli.Tests.csproj -c Release` → **33/33 通过**（2026-11-22）。

### P1-5 GUI 播报（GUI，task-28）

- 修复：状态行 `LiveSetting = Assertive`，状态变化走 UIA 自动播报；每个命令结束后统一走 `DiagnoseFlow` 念结论/错误码，失败提示「按 Alt+K 诊断」。
- 证据：`src/src/Forge.Gui/MainForm.cs:499-501`、`src/src/Forge.Gui/StatusNarrationSink.cs`、`src/src/Forge.Gui.Core/DiagnoseFlow.cs:14-15/63`；`tests/Forge.Gui.Tests/MainFormA11yTests.cs`、`DiagnoseFlowTests.cs`。
- 仍存边界：没有在真实 NVDA/争渡里听播报（`[未验证]`）；「无语音后端 / 无 ja-JP 音色」仍以状态行文字提示，未验证读屏是否听得清。

---

## 3. 本轮实际跑过的检查（只列我这次跑过的）

| 检查 | 命令 | 结果 |
|---|---|---|
| CLI 单测 | `D:\dotnet\dotnet.exe test tests\Forge.Cli.Tests\Forge.Cli.Tests.csproj -c Release` | 33/33 通过（含新增 verify 未安装 3 条） |
| CLI 构建 | `dotnet build src\Forge.Cli\Forge.Cli.csproj -c Release -warnaserror` | 0 警告 0 错误 |
| 文档残留 | grep `pp-00`、`{{...}}`、个人邮箱/手机号（docs + 两个 README） | 0 命中（历史发布说明的 `{{RESOLVE_EXPRESSION}}` 之类模板占位除外） |
| 旧指令残留 | grep「改 tuning → --reuse」「跳过安装后自检」 | docs/139、release README、docs/18、src/README 已无；历史发布说明不追改 |

已由 Lead 在修复轮 4 后全量复跑：`dotnet build -warnaserror` 0 警告 0 错误；`dotnet test` 全解决方案 **969/969 通过、0 失败、0 跳过**（含 `Framework/`），日志 `docs/iteration/evidence/final/full-test-suite-0.2.87-fix5b.log`（round2 修复后）。

---

## 4. 仍存风险与未验证（如实）

1. **没有人耳证据**：0.2.87 的朗读、GUI 播报都没有真人盲人用户验收；这是最大风险，不因本轮修复消失。
2. **修复的端到端闭环未在真机重跑**：P0-1 的「按缺口片段改 tuning → 重新 build/install → 真能读」、P0-2 的「构建失败 → diagnose 正确指到 build」都只有单测与代码证据，没有整链真机复验。
3. **发布包已按修复轮 4 重打**：`app/forge.exe` SHA256=`1A29568E…56CDD`、`gui/Forge.Gui.exe`=`D7C6111F…BC893`；docs/139 与发布包 README 已回填，以包内 `SHA256SUMS.txt` 为准。
4. **历史 git 提交里仍有个人邮箱**（round1 EVIDENCE D3）：工作树已脱敏，但公开历史未清；是否重写历史需要用户拍板，不在本轮改动范围。
5. **`--force` 备份会累积不清理**：已知限制，未做自动清理策略。
6. **测试口径**：干净 clone 仍因缺 `Framework/` 有 2 条 UnityMono 已知失败；本机完整工作区为 **969/969**。

---

## 5. 结论

- 批评的 4 个 P0 与 5 个 P1 都有对应改动：文档口径（P0-3、P0-4）、Verify 片段与阶段（P0-1、P0-2、P1-3）、Core 重复 target 与可用列表（P1-1、P0-4 补充）、Generators 模板（P1-2）、CLI verify 退出码（P1-4）、GUI 播报（P1-5）。
- 但「修好了」= 代码/单测/文档一致，**不等于**「真机闭环成立」：人耳、Ren'Py `--force` 全链、缺口片段真机复验仍未做。
- 下一步（优先级）：
  1. Lead 重打发布包 → 回填两个二进制 SHA 占位 → 复跑全量测试并记录最终数字；
  2. 用《五天一夜》副本跑一次「diagnose 缺钩子 → 按片段改 tuning → build/install → verify」的整链，留日志证据；
  3. 真人盲人耳验收材料包（M1/M2/M3/M9）——本轮唯一没有替代方案的一步。

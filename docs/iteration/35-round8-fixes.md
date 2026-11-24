> 历史文档：本文件记录 round8 当时的结果（1226 测试、旧包 SHA）。round9 收口后最终为 1235 测试与新包，见 docs/iteration/37-round9-fixes.md。

# 35 · 0.2.89 批评 round8 收口（2026-11-23）

## 结论

- critic round8 对 0.2.89 重打前候选包（1220 测试）判定 **conditional_pass：P0=0、P1=0**；
  P2×6、P3×2 已全部修复，全量测试 **1226/1226 通过**、构建 0 警告 0 错误。
- 本轮修复后重打发布包；round9 复审仍待跑，未宣称"全绿/已验收"。

## 逐条修复

| 编号 | 问题 | 修复 |
|---|---|---|
| R8-P2-01 | `tools list` 显示随包 BepInEx ready，`tools install bepinex5` 却按清单目录找 `tools/bepinex/` 失败（包布局资产在 `app/bepinex/`） | `ToolInstallRequest.ExtraCandidates`；`VerifyBundled` 先试清单路径、再试 `BuildExtraCandidates`（BepInExLocator/BepInEx6Locator/程序目录），与 list 同一套候选；错误消息列出已尝试路径 |
| R8-P2-02 | `tools install nope` 报 exit1 `E_INTERNAL` | 捕获 `ToolManifestException` → exit2 `E_TOOL_MANIFEST`，消息含清单无此 id，建议 `forge tools list` |
| R8-P2-03 | docs/141 引用的 `docs/iteration/27/28` 与 Tyrano E2E 证据不在仓库 | 27/28 及 21/22/23/30/31/33/34 入仓；`evidence/rpgmaker-e2e`、`evidence/tyrano-e2e/fix-task57` 入仓；141 的 102→107（83/24） |
| R8-P2-04 | docs/07 D1–D15 证据列全空 | D1–D15 逐项 `[x]` 并填证据（round5/round6/fix5 日志、单测、本机发布包冒烟）；D10 如实标"未真人读屏" |
| R8-P2-05 | RPG Maker/Tyrano 的 verify.md 覆盖段硬编码 BepInEx 文案 | `VerifyReportWriter.BuildCoverageText` 按 `rm-`/`ts-`/`b-` 检查族动态生成；单测覆盖三族 |
| R8-P2-06 | `install --rollback` 被静默忽略并照常安装 | CLI 校验层拒绝：exit2 `E_ARG_INVALID`，提示改用 `forge verify --rollback --game <目录>`；单测覆盖 |
| R8-P3-01 | `--help` tools 描述仍是旧 RE 工具文案 | help 改为 list/install/prune、`--yes`/`--from`/`--apply`、`--manifest`/`--cache-root`，并补选项行 |
| R8-P3-02 | `tools prune` 对 0 显示"未知"、缓存根固定 | `FormatSize(0)=0 B`；缓存根支持 `--cache-root`（已有选项口径） |

另修复：证据目录误落在 `src/docs/iteration/evidence`（qa 脚本相对路径）→ 归位到 `docs/iteration/evidence` 后删除错误树；
docs/07 的 E1–E8、F1–F11 也一并补齐证据列。

## 测试与证据

- 全量：**1226/1226 通过、0 失败、0 跳过**（Core 276、Verify 143、Gui 219、UnityMono 44、Generators 111、Detection 58、Ghidra 72、Cli 93、Il2Cpp 56、Build 110、Renpy 44）。
- 日志：`src/docs/iteration/evidence/final/full-test-suite-0.2.89-r8.log`、`build-warnaserror-0.2.89-r8.log`。
- 代码基线：clone commit `41429d8`（round8 收口）；发布重建与最终包 SHA 见 docs/141 与本项目 README。
- 新增回归：`ToolInstallerTests.Install_BundledTool_FallsBackToExtraCandidatesWhenManifestPathMissing`、`ToolsCommandTests.ToolsInstall_UnknownId_ReturnsArgumentErrorNotInternalError`、`Install_WithRollback_IsRejectedAndPointsAtVerify`、`ReportWriterTests.Coverage_declaration_follows_check_family`。

## 仍存边界

- 全部引擎（RPG Maker MV/MZ、TyranoScript）仍无真机、无浏览器/NW.js + NVDA/争渡实测、无人耳；工具 `install --yes` 联网下载未在干净机端到端。
- 本轮只到"合成夹具 + 命令级证据"；盲人玩家无协助能不能装/听/玩，仍需用户按 `docs/iteration/29-blind-acceptance-demo.md` 实测。
- 发布包未签名（SmartScreen 仍会提示）；根 LICENSE、发布签名需用户拍板。

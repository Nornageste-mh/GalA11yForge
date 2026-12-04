# 150 · Unity Mono 真实游戏验收记录（meikong · 2026-12-04）

> 作品：《妹控计划》（Steam 版）· 引擎 Unity 2022.3.43f1 64 位 Mono · 补丁 0.2.90.0 · BepInEx 5.4.23.5。
> 证据目录：`D:\DSHWorkspace\实验\gal-a11y-phase3\records\meikong-phase3e\20261204-090706\`
> 证据等级：**real_game_automated**（自动安装/启动/日志/验证/回滚全链路）· 人工 NVDA 验收：**PENDING**。

## 1. 测试对象

| 项 | 值 |
|---|---|
| Steam 原目录（只读） | `F:\Steam\steamapps\common\妹控计划` |
| 测试副本 | `D:\DSHWorkspace\实验\gal-a11y-phase3\games\meikong`（复制后移除原 BepInEx/winhttp/doorstop/nvdaControllerClient，得到干净副本） |
| 启动 exe | `MeiKongProject.exe` |
| Unity 版本 | 2022.3.43f1（日志 `Running under Unity v2022.3.43.8004226`） |
| 原补丁 | Steam 版自带 BepInEx 5.4.23.5 + MeiKongA11y，**已从副本移除**，本次由工具从零安装 |

## 2. 结果摘要

| 步骤 | 结果 | 证据 |
|---|---|---|
| `forge detect` | `unity_mono`，2022.3.43f1，64 位，置信度 95% | `detection/detect.json` |
| `forge auto`（含依赖/生成/构建/备份/安装/初检） | exit 5 `completed_with_todos`（自动通过 + 4 条人工待办），12 阶段成功、build skipped | `pipeline/auto.stdout.json` |
| 安装 | 23 个文件操作，事务 `dep-20261204-005622-b932464a5`，事务终态 committed | `workspace/txn.json` |
| 生成补丁 | `Meikong.A11y.dll`（0.2.90.0），6 个 Harmony Hook 挂载 | `workspace/install-manifest.json`、`runtime/runtime.log` |
| 初检 verify | `pass_with_skips`：17 项检查、0 失败、3 跳过 | `workspace/verify.json` |
| 真实启动 | 两段式：首启生成配置→改“详细日志=true”→二启；`launchCount=2`、`detailedLog.changed=true` | `runtime/runtime.json` |
| 运行期日志 | 64 行；BepInEx/插件/后端/Hook 行齐全 | `runtime/runtime.log` |
| 严格 `forge verify`（运行后） | `pass_with_skips`：23 项检查、0 失败、2 跳过 | `runtime/verify-runtime.stdout.json` |
| 回滚 | exit 0 `overall=pass`；23 个文件按账本还原 | `rollback/rollback.json` |
| 回滚后哈希 diff | 新增 0 / 修改 0 / 删除 0（相对安装前） | `rollback/hashes-after-rollback.json` |

## 3. 关键日志摘录

`runtime/runtime.log`（节选）：

```text
BepInEx 5.4.23.5 - MeiKongProject
Running under Unity v2022.3.43.8004226
Loading [meikong 无障碍补丁 0.2.90.0]
语音后端: SAPI（没检测到读屏软件，用系统语音朗读；语速=0，音量=100）
[Hook] 已挂载 Hook_hook_001 → Ending2DialogueManager::DisplayNextDialogue
[Hook] 已挂载 Hook_hook_002 → DialogueSceneManager::UpdateDialogueInfo
[Hook] 已挂载 Hook_hook_003 → Ending2DialogueManager::UpdateDialogueInfo
[Hook] 已挂载 Hook_hook_004 → PhoneDialogueManager::HandleChoiceMessages
[Hook] 已挂载 Hook_hook_005 → DialogueSceneManager::DialogueButtonClicked
[Hook] 已挂载 Hook_hook_006 → Ending2DialogueManager::DialogueButtonClicked
[Speech:watch] 兜底读到：和诗萌聊聊
[Speech] ...
[朗读] ...
[Speech:watch] 兜底读到：哥哥会不会在音乐软件的歌曲底下评论呀？
Chainloader startup complete
```

`runtime/verify-runtime.stdout.json` 语音指标：

```json
{"speech": {"check": "s-02", "status": "pass",
  "metrics": {"speechLogBytes": 5298, "speechLines": 64,
    "speechValidLines": 13, "speechUniqueLines": 12,
    "speechHookHitLines": 0, "speechHookMountedLines": 6,
    "speechWatchLines": 13}}}
```

- `s-01` 通过：BepInEx 日志存在且 5,298B/64 行；
- `s-02` 通过：有效朗读 13 行、去重 12 行、占位噪声 0；
- `s-03` 通过（样本数量足够）、`s-05` 通过（无错误行）、`s-06` 通过（6/6 Hook 挂载、无解析失败）；
- **`s-04` 跳过**：`speechHookHitLines=0`，13 行全部来自“兜底轮询”。报告明确写“可能只读到 UI/菜单文字，剧情正文未验证”。

## 4. 截图证据（人工交互）

- `artifacts\meikong-window.png`：主菜单，角色与“和诗萌聊聊”气泡可见；
- `artifacts\meikong-window2.png`：点击气泡后进入对话，正文“哥哥会不会在音乐软件的歌曲底下评论呀？”与“会 / 不会”选项可见。

这两张截图只证明“真实游戏画面与交互存在”，**不作为读屏可用的通过依据**；点击是通过 Win32 光标定位完成的，不代表键盘可操作（键盘验收在 `docs/153`）。

## 5. 回滚验证

`forge verify --game <副本> --workspace <工作区> --rollback --json`：

- exit 0、`mode=rollback`、`overall=pass`、失败 0、跳过 0；
- 再次执行仍 exit 0（幂等）；
- 回滚后检查：`BepInEx/`、`winhttp.dll`、`doorstop_config.ini`、`.doorstop_version` 全部不存在；`changelog.txt` 恢复为原版 338B；
- 账本 `workspace/install-manifest.json` 中 `rolledBack=true`、`rolledBackAt=2026/12/4 9:07:xx`。

## 6. 本轮发现并修复的问题

| # | 问题 | 处理 |
|---|---|---|
| 1 | Unity Mono 适配器只注册 Analyzer/Planner/Generator，无 Builder/Deployer，真实游戏被判 `human_required` | `src/Forge.Cli/BuiltInAdapters.cs` 增 `BuilderFactory`/`DeployerFactory`，Capability 判 `CanBuild/CanDeploy=true` |
| 2 | 安装后、启动前 verify 把“无 BepInEx 日志”当 P0 失败 → 首次安装必被自动回滚 | `VerifyOptions.TreatMissingBepInExLogAsUnverified=true`（仅 auto 路径），b-05/b-06 改 Skip+Unverified；`forge verify` 严格语义不变 |
| 3 | 回滚后重装被旧账本挡成“半装/被改动”（PF-08） | `PipelineCommands.Auto.cs:ExistingManifestPath()` 对 rolledBack/dryRun 账本返回 null；加回归测试 |
| 4 | 恢复“未提交事务”后账本仍 `rolledBack=false`，部署器守卫报 E_ARTIFACT_INVALID | 恢复时原子改写该事务账本 `rolledBack=true`；`InstallManifestStore.TryIsRolledBack` 兼容 recovered 事务；各补测试 |

## 7. 未完成 / 风险

1. **人工 NVDA 验收未做**：本机未运行 NVDA，且安装副本缺 x64 `nvdaControllerClient64.dll`（verify 环境探测：NVDA 进程在但缺 client → 不可用；Tolk 缺 Tolk.dll；争渡可用；SAPI5 5 个 voice token）。本次实际走的是 SAPI 兜底。
2. **正文朗读证据不足**：`s-04` 跳过，Hook 命中 0 行，全部来自兜底轮询；不能宣称“剧情正文可读”。
3. **一次性只验证了一款 Unity Mono 游戏**（妹控计划）；钟塔、Sister Other Paranoia 等未跑。
4. **自动推进剧情能力不足**：SendKeys/PostMessage 无法稳定翻页，首句后无更多正文样本；人工验收需按键推进。
5. **BepInEx 5 许可文本**曾误标 LGPL，本轮已改为 MIT + Doorstop LGPL-2.1（`docs/148`、`tools/bepinex/NOTICE-BepInEx.txt`）。
6. **配置默认值**：详细日志默认关闭，导致自动采证需要两次启动；是否把“首次运行自动开启诊断日志 1 次”做成产品行为需 Lead 决策（目前脚本侧处理，未改产品默认）。

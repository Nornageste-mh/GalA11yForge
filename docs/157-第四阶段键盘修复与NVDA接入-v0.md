# 157 · 第四阶段：纯键盘修复与 NVDA 接入（v0）

> 日期：2026-12-05 · 目标游戏：`TheWhisperingGodBoundGirl`（Steam，Ren'Py 8.5） · 产物：Ren'Py 覆盖层模板改动 + 真机回归证据 · 状态：P0–P4 主体完成，人工 NVDA 听读 PENDING。
> 详细过程：`docs/155`（P0 原始/v1 修订）、`docs/156`（P1/P2/P3/P4 记录）。本文是阶段总结与发布判断。

## 1. 用户要求（阶段四，m03215）

1. 不新增引擎、不大重构；先做 **P0 只读实测**：真实游戏里仅用键盘走完“启动→主菜单→焦点→Tab/方向键→新游戏→剧情→选项→分支→菜单→存档→退出→重启读档→回主菜单→退出”，逐步记录。
2. **P1** 通用修复 Ren'Py 图片按钮语义（textbutton/imagebutton/imagemap、screen language、alt/tooltip/action/focus/hovered/selected；优先游戏原生语义，禁止为单个作品硬编码）。
3. **P2** 统一控件语义优先级（明确名>原生文本>tooltip/alt>经验证上下文>文件名低可信>无名；焦点进入播报/离开停止/重复不重读/状态表达/不可操作不伪装）。
4. **P3** 完整流程回归（长文本、连续翻页、选项、分支、返回、存读档、快进、自动、回听、后端切换）。
5. **P4** NVDA 实际验收（区分 SAPI 调用/系统语音/NVDA 实际播报；不得把 SAPI 当 NVDA）。
6. **P5** 每次改动单测+真实游戏回归+旧功能回归+键盘验证+安装回滚验证+文档矩阵更新；不推送 GitHub。

## 2. 做了什么

### P1 键盘链路（`03_menu.rpy` / `04_focus.rpy` / `05_keys.rpy`）

- Tab/Shift+Tab 循环焦点、方向键空间移动（扩展键兼容）；F6 打开游戏菜单、F7 退出（Esc/Alt 组合在该作上下文不可用，保留但不依赖）。
- 图片按钮名称：优先游戏原生文本 → action 引擎语义（Start/ShowMenu/FileSave/MainMenu/Return/Preference/Skip/QuickSave/QuickLoad/VoiceReplay/Rollback…）→ 字段名（ToggleField 的 afm_enable/skip_unseen…）→ 同屏序号；不按文件名/作品名硬编码。
- 确认框语义：按“是否包含提交类动作”给 确认/取消；历史跳转的 `RollbackToIdentifier` 也算确认。
- 界面标题播报：保存存档/读取存档/系统设置/对话回顾；焦点失效清理、同名控件 `（n/N）`、滑杆按字段命名。

### P2/P3 真机验证

- 真机安装/回滚 15 轮（p0v1–p0v15），每轮都走真实 `forge auto` + `verify --rollback`，副本最终干净。
- 验证通过：主菜单 Tab 命名、开始游戏、剧情逐句朗读、F6 存档界面、存档/读档/退出/重启读档、返回主菜单、确认框、自动播放、快进、对话回顾、重听按钮、后端切换。
- 选项/分支：解包 `game_files.rpa` 证实该作 `script.rpy` 6,628 行只有 `label splashscreen/start`、**0 个 `menu:`**，为线性小说 → 选项/分支 **N/A（有脚本证据）**。

### P4 NVDA

- NVDA 2026.1.1 真实进程 + 官方 x64 `nvdaControllerClient64.dll`（263,832B，sha 598B7EC3…）放入游戏根目录。
- 真机日志：`[A11y后端] 链条 NVDA=True SAPI=True 日志=True → 采用 NVDA`；焦点/整屏/对话全部 `backend=NVDA`；F8/F10 正常。
- 额外修复：F5 重读误查 `A11yHost.history`（空）→ 改查 speaker 的 `self.history`，并加测试断言。

## 3. 证据等级

| 项 | 等级 | 说明 |
|---|---|---|
| 纯键盘启动→主菜单→新游戏→剧情→存读档→退出→重启读档→主菜单 | `real_game_automated` | 真实副本、真实进程、键注入+日志/截图；键注入不等于真实键盘硬件，见 §5 |
| NVDA 通道建立（controller 加载、文本发送） | `real_game_automated` | 真实 NVDA 进程；日志 backend=NVDA |
| NVDA 实际出声/人耳听清 | **PENDING** | 需用户戴耳机/读屏实测，不得代签 |
| 选项/分支 | N/A | 脚本无分支，非“未测” |
| 其他 Ren'Py 作品 | 未验证 | 本轮只在该作真机；通用性靠模板/单测，不代表所有作品 |

## 4. 验证与质量

- `tests/Forge.Adapters.Renpy.Tests`：**67 通过 / 3 跳过 / 0 失败**（跳过为需要真实游戏路径的用例）。
- 全量测试与 Release 构建在 P5 收尾时执行（见提交说明/`docs/154` 更新）。
- 覆盖层仍为 Ren'Py 单引擎改动；Unity Mono/IL2CPP/RPG Maker/Tyrano 未改。

## 5. 已知限制（必须写进交付说明）

1. **键注入 ≠ 用户键盘**：自动化用 `keybd_event`，能证明游戏接收键事件与焦点/播报链路，但不能完全替代真实键盘硬件；建议用户按 §6 手工复核一次。
2. **NVDA 未人耳验收**：只证明调用通道，不证明听清。
3. **Esc/Alt 组合在该作无效**：产品以 F6/F7 兜底；不是所有游戏都如此，后续可按游戏实测调整。
4. **音量/透明度滑杆部分无字段名**：真机只到“滑杆/文本速度/自动播放速度”，其余音量与透明度仍可能只播“滑杆”。
5. **历史屏滚动条偶发念“Bar”**：小瑕疵，未阻塞。
6. **NVDA client DLL 不随包**：需用户自备并放游戏根目录；安装器未做依赖提示。
7. **焦点默认位置**：确认框等界面初始无焦点，需先 Tab；这是 Ren'Py 原生行为与我们的补丁策略，未强行改引擎默认焦点。

## 6. 人工复核步骤（PENDING，需用户执行）

1. 用本机 NVDA 启动，打开实验副本 `D:\DSHWorkspace\实验\gal-a11y-phase3\games\whispering\TheWhisperingGodBoundGirl.exe`（若无补丁，先跑一次 `forge auto` 安装）。
2. 不碰鼠标：Tab 应播报“开始游戏/读取存档/鉴赏/系统设置/退出游戏”；Enter 进入；Space/Enter 推进剧情，应逐句听到正文。
3. F6 打开存档界面、Tab 选槽、Enter 存档；F7 退出确认，Tab 选 确认/取消。
4. 重启后 Tab→读取存档→Enter，确认读档与朗读。
5. 记录：能否听清、语速/打断是否可接受、哪里卡住；结果写入 `docs/153` 清单的 PENDING 项。

## 7. 发布判断

- 键盘链路的自动证据已提交；**NVDA 人耳验收为零**，因此对外只能说“Ren'Py 覆盖层在真实游戏上完成键盘与朗读通道验证”，不能说“NVDA 可玩验收通过”。
- 建议：先让用户按 §6 做一次人工听读；通过后再考虑把 Ren'Py 覆盖层标为“真实游戏可玩（人工验收通过）”。

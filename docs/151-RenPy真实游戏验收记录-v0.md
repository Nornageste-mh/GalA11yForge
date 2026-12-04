# 151 · Ren'Py 真实游戏验收记录（DDLC · 2026-12-04）

> 作品：《Doki Doki Literature Club!》（Steam 版）· Ren'Py 6.99.12.4.2187（32 位）· 覆盖层补丁 0.2.90.0。
> 证据目录：`D:\DSHWorkspace\实验\gal-a11y-phase3\records\ddlc-phase3\20261204-091122\`
> 证据等级：**real_game_automated**（安装/启动/朗读日志/验证/回滚）· 人工 NVDA 验收：**PENDING**。

## 1. 测试对象

| 项 | 值 |
|---|---|
| Steam 原目录（只读） | `F:\Steam\steamapps\common\Doki Doki Literature Club` |
| 测试副本 | `D:\DSHWorkspace\实验\gal-a11y-phase3\games\ddlc-rt`（286MB，重新从 Steam 复制） |
| 启动 exe | `DDLC.exe`（Ren'Py 启动器；真正的游戏子进程随后启动） |
| Ren'Py 版本 | 6.99.12.4.2187，32 位 |
| 旧副本 | `games\ddlc` 因 `log.txt` 被不明句柄占用（Get-FileHash 失败）弃用；未改 Steam 原目录 |

## 2. 结果摘要

| 步骤 | 结果 | 证据 |
|---|---|---|
| `forge detect` | `renpy` 6.99.12.4.2187，32 位，置信度 95% | `detection/detect.json` |
| `forge auto --dry-run` | exit 0 `dry_run_completed`；Capability text/choice/menu=strong，readiness 96，策略总分 89，`automatic_with_confirmation` | 本轮早前 dry-run 输出（未入最终记录） |
| `forge auto` | exit 5 `completed_with_todos`（4 条非阻断人工待办 C-19/P-mt-001/V-01），13 阶段：build 跳过，其余成功 | `pipeline/auto.stdout.json` |
| 安装 | 9 个文件操作，事务 `renpy-20261204-091128-72c93d69`，committed | `workspace/txn.json` |
| 生成覆盖层 | `game/a11y_platform/00_contract.rpy` … `05_keys.rpy`、`a11y_say.vbs`、`README-A11Y.txt`、`uninstall.ps1` | `workspace/install-manifest.json` |
| 初检 verify | `pass_with_skips`：17 项检查、0 失败、7 跳过 | `workspace/verify.json` |
| 真实启动 + 运行期 verify | exit 0、`pass_with_skips`；运行日志 14 行，含真实正文朗读 1 行 | `runtime/runtime.log`、`runtime/verify-runtime.stdout.json` |
| 回滚 | exit 0、`overall=pass_with_skips`；9 个文件全部删除，游戏目录回到干净状态 | `rollback/rollback.json` |
| 回滚后哈希 diff | 新增 0 / 修改 0 / 删除 0 | `rollback/hashes-after-rollback.json` |

## 3. 关键日志摘录

`runtime/runtime.log`（`a11y_speech.log`，节选）：

```text
[A11y接管] ...
[A11y自语音] 已强制 preferences.self_voicing=False
[A11y后端] 链条 NVDA=False SAPI=True 日志=True → 采用 SAPI
[A11y键位] F5 重听 / F8 语音开关 / F9 语速 / F10 详细 / F11 交互
[A11y对话] +4.314s backend=SAPI This game is not suitable for children or those who are easily disturbed.
```

- `s-02` 通过：有效朗读 1 行（首句），占位噪声 0；
- `s-03`、`s-06` 跳过（样本不足 / Ren'Py 无 Hook 指标）；
- 运行期日志证明：补丁被 Ren'Py 加载、后端选择走 SAPI、真实游戏正文进入朗读调用链。

## 4. 人工交互证据（更早一次运行）

用户手动启动副本并截图：

- 主菜单可见“和诗萌聊聊”等入口；
- 点击后进入对话，正文“哥哥会不会在音乐软件的歌曲底下评论呀？”与“会 / 不会”选项可见。

截图只能证明覆盖层在真实游戏中运行，**不能替代 NVDA 人耳验收**。本次自动采证未做人工点击推进，只有首句。

## 5. 回滚验证

- `forge verify --workspace <工作区> --rollback --json` exit 0；
- 9 个安装文件全部删除，`game/a11y_platform/` 移除；
- 回滚后哈希 diff 相对安装前为 0；
- 二次回滚幂等（此前 meikong4 已单独验证；Ren'Py 本轮只跑一次）。

## 6. 与 Unity Mono 的差异

| 项 | Ren'Py | Unity Mono |
|---|---|---|
| 构建 | 无需编译（build skipped） | 需要编译补丁 DLL |
| 依赖 | 无 BepInEx | BepInEx 5.4.23.5 + Doorstop |
| 朗读日志 | 游戏根目录 `a11y_speech.log` | `BepInEx/LogOutput.log`（需“详细日志=true”） |
| 运行期证据 | 首句正文，中文文本直接可读 | 13 行多为 UI/兜底轮询，正文钩子命中 0 |
| 进程模型 | 启动器 exe 早退，子进程继续 | 主进程即游戏进程 |
| 回滚 | 删除 9 个覆盖层文件 | 按 23 文件账本还原，含 BepInEx 全套 |

## 7. 未完成 / 风险

1. **人工 NVDA 验收未做**：自动化只到“调用了 SAPI”；NVDA 实际读屏、语速/打断/回听体验需人工（`docs/153`）。
2. **仅首句**：没有自动推进到多句正文，样本量不足以评价长文本朗读稳定性。
3. **旧副本锁文件问题**：`games\ddlc` 的 `log.txt` 被占用，说明运行中游戏会锁运行期文件；采证脚本已加哈希重试，但**不要在游戏运行时做全树哈希**。
4. **Ren'Py 版本覆盖**：DDLC 为 Ren'Py 6.99（32 位）；本记录补充的《TheWhisperingGodBoundGirl》为 Ren'Py 8.5（64 位），两代均真实启动并出现正文朗读（见 §8），但 Ren'Py 7 未单独验证。
5. **平台限制**：覆盖层是 Ren'Py 脚本层方案，不涉及二进制注入；若游戏使用自定义启动器/打包方式，需重新验证。
6. **`s-04` 类“正文 vs UI”区分**在 Ren'Py 侧同样存在，当前只有 1 行样本，无法判断朗读是否覆盖剧情主体。

## 8. 补充：TheWhisperingGodBoundGirl（Ren'Py 8.5，2026-12-04）

用户指定游戏：`F:\Steam\steamapps\common\TheWhisperingGodBoundGirl`（Steam 原目录只读）。复制到 `D:\DSHWorkspace\实验\gal-a11y-phase3\games\whispering`（3,348.0 MB / 1,398 文件）后测试。

### 识别与安装

- detect：`renpy` 8.5.0.25111603（64 位，置信度 95%，证据 `dir:renpy`、`*.rpa`、`vc_version.py`、PE Machine=0x8664）；
- `forge auto --json`：exit 5 `completed_with_todos`，13 阶段除 build（Ren'Py 无需编译）外全部成功；安装 9 文件（事务 `renpy-20261204-101254-646dc01f`）；严格 verify 17 检查 0 失败 6 跳过；回滚 exit 0、9 文件删除。
- 回滚后哈希 diff 出现 `game/cache/screens.rpyb`（修改）与 `game/cache/bytecode-312.rpyb`（新增）：这是 Ren'Py 启动后自己重建的缓存，不是覆盖层残留；说明采证脚本的哈希排除项还应包含 `game/cache/**`（避免把运行期缓存误记成回滚不干净）。

### 运行期人工/键鼠采证

记录目录：`D:\DSHWorkspace\实验\gal-a11y-phase3\records\whispering-phase3\20261204-101224\manual\`（`a11y_speech.log`、`main-menu.png`、`story.png`、`manual.json`）。

- 覆盖层加载：`[A11y启动] 补丁 0.2.0.1 / gala11y-forge-renpy 0.1.0.0`、`python=3.12.7`、`backend=SAPI`；
- 主菜单：`[A11y菜单] backend=SAPI 主菜单`；**按钮本身无可读文字**：`[A11y焦点] 按钮 （没有可读文字，按 Tab 换一个，回车执行）`（该作主菜单是图片按钮，覆盖层取不到标签）；
- 点击“开始游戏”后正文逐句朗读（SAPI），实测 7 句以上，例如：
  - “初秋的夜晚，薄雾笼罩着城市，灯火在视线中晕染开，像金黄色墨水浸透了宣纸。”
  - “少女站在天台边缘，从百米高空俯瞰脚下如蛛网般延伸的街道。”
  - “它渴望着、索取着，在意识深处尖啸——”
- 键位：F5 重读（`[A11y重读]`）、F9 整屏朗读（`[A11y整屏] 屏幕：…`）、F10 后端切换（SAPI↔日志↔SAPI）、F11 诊断快照（`[A11y快照] … enabled=True backend=SAPI errors=0`）；均写日志。
- 截图 `story.png` 与朗读文本一致（对话框“它渴望着、索取着，在意识深处尖啸——”）。

### 结论与限制

- 这是**第一款 Ren'Py 8 系**真实游戏证据：覆盖层可加载、正文可逐句朗读、热键可用；比 DDLC 的“仅首句”样本更强。
- 仍**不是**人工 NVDA 验收：日志只证明调用 SAPI；主菜单按钮无可读文字是明确的体验缺陷；未玩到选项分支/存档/回听，长文本稳定性未知。
- 证据等级：`real_game_automated` + 人工键盘/鼠标交互；`humanAcceptance = PENDING`。

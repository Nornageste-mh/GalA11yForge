# 47 · clarify 澄清表：生成前把「只有玩家知道」的问题问出来

- 日期：2026-11-25
- 范围：Core `Clarify/`、CLI `forge clarify`、analyze/plan 合并、MCP `forge_clarify`/`forge_clarify_answer`
- 不改变：发布包仍是 `D713635D…`（round16）；本功能未重打包

## 1. 为什么加

静态分析和实际游戏之间总有一层「只有玩家/AI 才知道」的信息：

- 检测到 Tyrano/Ren'Py，但游戏是不是纯 VN？
- 键盘扫描看到了部分按键，但游戏是否**完全**可键盘完成？有没有静态读不到的占用键（原生输入、运行时改键）？
- 有没有配音？需不需要跳过已配音台词？
- 有没有 QTE / 限时选项？需不需要降难度？

这些信息决定生成的补丁是「能听」还是「能玩」。clarify 把问题显式列出来，答案存进工作区，并在下一次 analyze/plan 真正参与生成；**工具做不到的（例如自动降 QTE 难度）不会假装做到**，只写进 `plan.json` 的人工待办。

## 2. 产物与位置

| 产物 | 位置 | 说明 |
|---|---|---|
| 澄清表 | `games/<slug>/clarify.json` | 问题、探测值、默认值、答案、派生说明 |
| 合并结果 | `games/<slug>/01-analyze/analysis.json` | `keyboard.keyboardOnlyEvidence`、`keyboard.bindings`（source=`user-clarify`） |
| 人工待办 | `games/<slug>/02-decide/plan.json` 的 `manualTodo` | 工具无法自动处理的项，如实列出 |

写入前会备份成 `clarify.json.bak-<时间戳>`，再用临时文件原子替换。

## 3. 问题清单（10 项）

| id | 问题 | 生效方式 |
|---|---|---|
| `engine-confirmed` | 探测到的引擎/版本对吗？ | 只记录 |
| `pure-vn` | 是纯视觉小说吗？ | 只记录（影响后续人工判断工作量） |
| `full-keyboard` | 能否全程只用键盘？ | **影响分析**：写回 `KeyboardOnlyEvidence` + 键盘面说明 |
| `occupied-keys` | 有没有未探测到的按键占用？ | 影响分析（确认/说明） |
| `occupied-keys-list` | 请补充按键（逗号分隔） | **影响分析**：写入 `source=user-clarify`、置信度 1.0 的按键绑定 |
| `voice-over` | 有配音吗？ | 只记录 |
| `avoid-voiced-lines` | 需要避开已配音台词吗？ | 人工待办（缺逐句配音元数据） |
| `multi-language` | 有多语言切换吗？ | 只记录 |
| `qte` | 有快速反应环节吗？ | 人工待办（如实说明不能自动降难度） |
| `qte-assist` | 需要降低 QTE 难度吗？ | 人工待办（人工评估配置/补丁/替代操作） |

默认值使用保守假设（如“不确定”），只作为当前假设记录，`confirmed=false`，不会被当成用户确认。

## 4. CLI 用法

```powershell
# 查看问题（会先跑一次 analyze，再生成/更新 clarify.json）
& "<发布包>\app\forge.exe" clarify --game "D:\games\某游戏" --workspace "$env:LOCALAPPDATA\GalA11yForge" --json

# 逐题交互（只在非 --json 下可用；答案立即保存）
& "...\forge.exe" clarify --game "..." --workspace "..." --interactive

# 记录答案（可重复；值可直接写选项文字）
& "...\forge.exe" clarify --game "..." --workspace "..." `
  --answer "full-keyboard=是（完全键盘可玩）" `
  --answer "occupied-keys-list=F5,回车" `
  --answer "qte=有快速反应环节"

# 之后照常分析/规划，答案会自动合并
& "...\forge.exe" analyze --game "..." --workspace "..."
& "...\forge.exe" plan --game "..." --workspace "..."
```

MCP 侧新增两个工具（总数 18→20）：

- `forge_clarify`：读问题清单（可把问题转述给用户）
- `forge_clarify_answer`：传入 `id` + `value`，写入 `clarify.json`

## 5. 验证

- CLI 冒烟（Tyrano 合成夹具）：`clarify --json` 生成 10 题；带 `--answer full-keyboard=是（完全键盘可玩）`、`--answer occupied-keys-list=F5,回车`、`--answer qte=有快速反应环节` 后：
  - `analysis.json`：`keyboardOnly=true`、`occupiedKeys` 含 `Enter,F5`、绑定 `source=user-clarify`；
  - `plan.json.manualTodo`：含 `clarify-qte`（已答、人工处理），未答项以“澄清未回答”列出；`occupied-keys` 已被键名列表覆盖，不再重复提示。
- MCP HTTP 冒烟：`tools/list` 20 个工具；`forge_clarify` → `exitCode=0`、`total=10`；`forge_clarify_answer` 后 `clarify.json` 里 `full-keyboard` 为 `source=user`、`confirmed=true`。
- 自动化测试：Core 澄清表 4 条、CLI 澄清 2 条；全量 **1552/1552 通过、0 失败 0 跳过**（Core 370、Cli 220、Verify 153、Gui 258、Generators 112、Build 110、Ghidra 72、Il2Cpp 70、Renpy 69、Detection 66、UnityMono 52）。

## 6. 边界（不夸大）

- 澄清只影响**真的实现了映射**的字段；`RecordOnly` 只进 `clarify.json`/报告，不改变生成物。
- QTE 降难度、配音逐句跳过、纯粹“是否纯 VN”的玩法判断，工具都**不能自动做到**；只能在 `plan.json` 里列为人工待办。
- 用户补报的按键是静态“已知占用”记录，不证明运行期一定被占用，也不证明没有遗漏。
- `--interactive` 依赖控制台输入，GUI/MCP 里没有逐题弹窗（GUI 走 CLI 或 MCP 工具）。

## 7. 下一步（打磨优先，不加引擎）

1. 把 `clarify` 摘要写进 `a11y-brief.md`（目前 brief 只含分析结果，不含澄清答案）；
2. GUI 增加“澄清”页签：问题列表 + 逐项选择 + 保存；
3. `forge diagnose`/`verify` 在报告中引用澄清答案（例如“用户已确认无额外按键占用”）；
4. 真实游戏跑一轮（妹控计划、SiliconHeart、游郭惊梦），把答案与人工待办写进演示报告；
5. 再决定是否重打包（round16 包 + clarify + round15 已在源码/测试里）。

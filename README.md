# Gal 无障碍辅助 Demo 快速生成工具（GalA11y Demo）

> ⚠️ **Vibe Coding 产物：代码不保证稳定可用。** 仅供学习、研究与试验，请勿用于生产环境或作为可靠工具依赖；问题以工作区日志和 `docs/` 为准。

目标：把 Galgame 安装目录变成"能读屏玩"的 Demo。流程为：识别引擎 → 分析文本管线 → 规划补丁点 → 生成补丁工程 Demo → 构建 → 安装 → 自检 → 回滚。机器无法处理的部分明确输出"人工待办"，不假装成功。

[![Windows CI](https://github.com/Nornageste-mh/GalA11yForge/actions/workflows/ci.yml/badge.svg)](https://github.com/Nornageste-mh/GalA11yForge/actions/workflows/ci.yml)

## 当前版本与安装

**0.2.93.0**：新增 **KiriKiri Z（x86）独立插件适配器**（`src/Forge.Adapters.KiriKiriZ/`），并将全仓主动语音输出统一收口至 **Prism v0.18.4 单一出口**（`src/Forge.Core/Speech/`），移除 `Forge.ExternalReader`、`Ren'Py`（`01_speech.rpy`）和 `Unity IL2CPP` 模板中的旧厂商直连与备用语音后端。详细变更与验收边界见 [v0.2.93.0 发布说明](docs/160-发布说明-v0.2.93.md)。

1. 在 [GitHub Release v0.2.93.0](https://github.com/Nornageste-mh/GalA11yForge/releases/tag/v0.2.93.0) 下载 Windows x64 **整包** `GalA11yForge-v0.2.93-win-x64.zip` 和对应的 SHA256 校验文件。不要把 GitHub 自动生成的 Source code 当成整包。
2. 用 `Get-FileHash .\GalA11yForge-v0.2.93-win-x64.zip -Algorithm SHA256` 与发布页的校验值（`958D92AC7C1D36B335BD5683968A12EE97E199A4C7ED90804B4AD9A4C1965DEA`）比对。不一致时不要运行。解压到空目录，确认 `app/`、`gui/`、`Framework/` 三个目录同级。
3. 双击 `gui\Forge.Gui.exe`，或在解压目录运行 `app\forge.exe version`。不要只拷贝 exe；Unity 补丁生成需要随包的语音桥源码。包未签名，包内全文件清单为 `SHA256SUMS.all.txt`。

<details>
<summary>早期版本和各阶段验收记录（仅描述当时的工作区，不代表当前测试结果）</summary>

- **0.2.92.0（2026-12-31，GitHub Release）**：新增 GameCreator 和 WebGAL 适配器、游戏占用键检查与自动跳过。两种新引擎已用合成样本验证部署和回滚；尚未完成人工 NVDA 听读。详见 `docs/158-第五阶段-幸运破解器式游戏库与质量加固-v0.md`。

- **0.2.91.0（2026-12-20，本机交付）**：在 0.2.90 第五阶段「幸运破解器」式游戏库（`forge scan`、GUI「游戏库」首页、可视化 `TuningEditorDialog`、实时进度条、统一 `SpeechRuntimeCollector`）基础上，针对 F 盘真实 Steam Galgame 的高频特殊场景完成通用化升级与运行期加固：现代 Unity `asmdef` 框架程序集（Naninovel/Fungus）自动发现；`SpeechGate` 打字机防抖稳定器、分段增量只读新增段、`CanvasGroup`/`maxVisibleCharacters`/Prefab 过滤与 Utage 说话人拼接；新增 `Platform/UniversalNav.cs` 三层控件导航（Selectable + 非 Selectable 指针控件 + 世界空间碰撞体热点）与两阶段悬停揭示选项捕获（`F2`/`F3`/`F4`），并统一走 `KeyEdge.Pressed`（兼容 New Input System、防回车/空格双触发、输入框打字保护）；Ren'Py 支持 `MixerValue` 滑杆命名与原生 `alt`/`tooltip` + 延迟 `hovered` 提示；修复跨程序集 `UnityMonoPlanner` 前缀。当时实测：F 盘 5 款真实游戏只读 `forge build` 全通过；隔离副本 `meikong` 真机短暂拉起零异常、6/6 钩子全挂载、`语音后端: NVDA`、回滚哈希 diff = 0。人工 NVDA 人耳验收仍为 PENDING。详见 `docs/158-第五阶段-幸运破解器式游戏库与质量加固-v0.md`。
- **0.2.90.0（2026-12-03，本机交付）**：一键流水线 `forge auto --game <目录>` —— 识别→分析→能力评估→策略选择→依赖解析→方案→生成→构建→安装前检查→备份→安装→运行期验证→报告，单进程内复用现有阶段实现（不再逐条命令拼接）。新增统一状态机（`games/<slug>/auto/state.json`）、结构化事件（`events.jsonl`）、`--resume` 断点续跑、`--confirm` 人工确认节点、安装后 P0 失败自动按账本回滚、规则式诊断与安全重试、能力评估/策略评分/依赖解析、JSON+Markdown 报告，并把“自动检查通过”与“人工体验验收”分开声明。MCP 新增 `forge_auto`；GUI 新增「一键流水线(Alt+W)」「续跑流水线(Alt+Z)」，直接呈现流水线状态，旧一键保留。合成 Ren'Py 夹具上完成 13 阶段安装闭环；Unity/IL2CPP/RPG Maker/Tyrano 的一键链路未在本轮真机复验，GUI 未做 NVDA 人工走查。详见 `docs/142-一键流水线-审计与改造-v0.md`、`docs/143-发布说明-v0.2.90.md`。
- **0.2.90.0 第二阶段（2026-12-03，同日加固）**：独立复核并修复 AutoPipeline 的 resume/回滚/确认/幂等缺陷；新增 Core 统一安装事务 WAL（`transactions/<id>/{txn.json,journal.jsonl,backups,active.lock}`），五个部署器全部接入，支持崩溃恢复、用户改动保护、重复执行/并发互斥；新增故障注入测试（写一半崩溃、写后账本未提交、日志失败、文件占用、用户改后恢复等）；新增依赖下载来源策略（版本+sha256+许可+授权+官方域名白名单，默认仍离线）；产出真实游戏验收矩阵与明确的“不可公开发布”判断。详见 `docs/144-真实游戏验收矩阵-v0.md`、`docs/145-第二阶段-可靠性加固与事务设计-v0.md`。
- **0.2.90.0 第三阶段（2026-12-04，真实验证与收尾）**：Unity Mono（《妹控计划》干净副本）与 Ren'Py（DDLC 副本）在**真实游戏**上跑通 auto→安装→启动→插件加载/朗读日志→严格 verify→回滚+逐文件哈希还原（妹控计划 23 文件/6 Hook/SAPI 13 行，DDLC 9 文件/首句）；新增 `tools/realgame/Invoke-RealGameValidation.ps1` 一条命令采证；WAL 做 6 个真实进程强杀场景（非断电）并修复回滚后重装、未提交事务恢复账本、部署器账本守卫三个缺陷；BE5 许可文本改 MIT、生成器文档同步、Framework 清单按实测修正；新增 KiriKiri Z 可行性报告。人工 NVDA 验收仍为零，当时不建议公开发布。详见 `docs/149`–`docs/154`。
- **0.2.90.0 第四阶段（2026-12-05，纯键盘与 NVDA 接入）**：在真实 Ren'Py 游戏（TheWhisperingGodBoundGirl）上按 P0 只读实测→P1 通用修复→P2 语义→P3 流程→P4 NVDA 的顺序闭环。覆盖层新增 Tab/Shift+Tab/方向键焦点导航、F6 游戏菜单、F7 退出、图片按钮 action 语义命名（Start/ShowMenu/FileSave/Preference/ToggleField/确认框 确认·取消 等）、界面标题播报、去重序号、滑杆字段名；修复 F5 重读空读 bug。真机验证：主菜单→开始→剧情朗读→F6 存档→F7 退出→重启读档→返回主菜单全键盘闭环；自动播放/快进/对话回顾/后端切换通过；确认框与历史跳转确认可读；NVDA 通道真实建立（`backend=NVDA`），但**人耳听读仍 PENDING**；选项/分支经解包证实该作为线性小说（N/A）。详见 `docs/155`–`docs/157`。
- **0.2.90.0 第五阶段（2026-12-19，「幸运破解器」式游戏库与质量加固）**：新增只读游戏库扫描 `forge scan`（自动解析 Steam `libraryfolders.vdf` + 自定义目录 + 工作区历史，按已安装/可一键/需前置/已有外部补丁/需人工/运行库受限分级）与 MCP `forge_scan`；新增 `forge tuning show/apply/reset`；GUI 升级为三页结构，首页即为「游戏库」（状态筛选、搜索、右键/键盘无障碍菜单、可视化「自定义补丁微调」窗口 `TuningEditorDialog`，告别手写 JSON），`forge auto` 输出实时阶段进度并驱动确定百分比进度条；新增共享 `SpeechRuntimeCollector`，将自备 NVDA/Tolk DLL 按 PE 位数对齐部署并纳入 Unity Mono 与 Ren'Py 的 WAL 事务与回滚；补齐 IL2CPP `BuilderFactory` 接线；优化 Ren'Py 混音器音量/透明度滑杆语义与百分比播报。当时实测：本机 Steam 只读扫描 31 款游戏；`whispering`（Ren'Py）与 `meikong`（Unity Mono）副本均跑通带 NVDA DLL 部署的 `auto → scan → tuning → rollback` 全链路且哈希 diff = 0。详见 `docs/158-第五阶段-幸运破解器式游戏库与质量加固-v0.md`。
- **0.2.89.0（2026-11-23，本机交付）**：引擎扩展第二批 —— TyranoScript 适配器（识别/6 钩子/6 件套 JS 注入/`build` 跳过/安装改写 `index.html`+.gala11y 账本/verify 4 项/幂等回滚，合成夹具 E2E 107/107）；工具管理 MVP（`forge tools list/install/prune`，默认离线、`install --yes` 才联网、`prune --apply` 才删、哈希去重；Ghidra 固定版本，BepInEx5/6/Framework 随包校验，dotnet/JDK 只发现；`doctor` 增加工具段）；修 RPG Maker E2E 的二次回滚幂等与坏 `plugins.js` 指引、Tyrano E2E 的 F-1/F-3/F-4/F-5；收口 0.2.87 round7。详见 `docs/141-发布说明-v0.2.89.md`。未真机：RPG Maker、TyranoScript 均只有合成夹具，未在 NW.js/浏览器 + NVDA 实测 `aria-live`；TyranoScript 未真机、无人耳。
- **0.2.88.0（2026-11-23，本机交付）**：引擎扩展 —— RPG Maker MV/MZ 适配器（识别/分析/规划/生成 6 件套 JS 插件/build 跳过/安装回滚/verify 4 项），复用 MIT 方案（F&H/F&H 核心插件、Craig Brett MV Access），并收口 0.2.87 批评 round7 的 P2/P3。详见 `docs/140-发布说明-v0.2.88.md`。
- **0.2.87.0（2026-11-22，本机交付）**：AI 微调闭环——`build`/`install --reuse` 保留生成工程改动、`games/<slug>/tuning.json` 微调、`forge diagnose` 修复简报、GUI「复用构建 (Alt+U)」「诊断/修复简报 (Alt+K)」、`doctor` 语音后端检查、Ren'Py 一键跳过构建、改为 生成→安装→自检；发布改为整包 zip（含 `Framework/`）。详见 `docs/139-发布说明-v0.2.87.md`。
- **0.2.86.0（2026-11-19）**：改名 GalA11y Demo，统一"生成工程 Demo"文案，README 增加 Vibe Coding 警告；行为不变。
- 近期版本：0.2.85 校验钩子挂载对账；0.2.84 verify 新增 s-06；0.2.83 同名重载钩子修复；0.2.82 `--speech-log` 相对路径修复；0.2.80 发布包全文件校验清单。

</details>

## 能力现状（如实）

| 引擎 | 识别 | 分析/生成 | 真机朗读 |
|---|---|---|---|
| **一键流水线（0.2.90 起）** | 复用各引擎识别 | 按能力→策略→依赖自动决策；无法自动处理时停在人工待办 | 真实游戏：妹控计划/DDLC 自动链路通过（见下）；Unity IL2CPP 等未真机复验 |
| Unity Mono | 已覆盖 | 有（BepInEx5，自动接线朗读；选项+数字键） | **真实游戏自动验收**：《妹控计划》安装 23 文件、6/6 Hook、SAPI 朗读 13 行、严格 verify 0 失败、回滚哈希 diff 0/0/0（`docs/150`）；`s-04` 跳过（正文未验证）；**无人工 NVDA** |
| Ren'Py | 已覆盖 | 有（覆盖层）；install/rollback 已接 CLI；键盘导航/语义修复（0.2.90 第四阶段） | **真实游戏自动验收**：DDLC 安装 9 文件、首句朗读、严格 verify 0 失败、回滚哈希 0/0/0（`docs/151`）；TheWhisperingGodBoundGirl 纯键盘存读档/退出/回主菜单闭环 + NVDA 通道 `backend=NVDA`（`docs/156`/`157`）；**NVDA 人耳听读 PENDING** |
| 统一语音出口（0.2.93 起） | 复用各引擎与外部读屏器 | `Forge.Core/Speech/` 统一封装 Prism v0.18.4（MPL-2.0）；`KiriKiriZ`、`ExternalReader`、`Ren'Py`、`Unity IL2CPP` 已迁至 `prism.dll` 单一出口，`SpeechRuntimeCollector` 优先收集单一 `prism.dll`；`Framework/` 保持只读，Web 类保留原生 `aria-live` | 本机已实测 x64 `prism.dll` v0.18.4 加载与 NVDA 受理（`PRISM_OK`）；各迁移旧引擎的真机 NVDA 人耳回归仍待补测 |
| Unity IL2CPP | 已覆盖 | 有（interop/dump.cs，BepInEx6；0.2.93 起语音模板改调 Prism v0.18.4，移除 Tolk 直连） | 合成测试；真机朗读仅有文字转述，原始日志不在仓库，不能视为已验收（`docs/144`） |
| KiriKiri Z（0.2.93 起） | 已覆盖（仅限 x86；KiriKiri 2 与 x64 明确拒绝） | 有（独立 `.tpm` 适配器 `Forge.Adapters.KiriKiriZ`，MSVC x86 原生构建 + WAL 部署/回滚 + 命名管道接 x64 Prism 桥；不替换游戏原件，不放厂商 DLL） | 合成端到端（F01–F15 / PR01–PR08 / R01–R07 / 命名管道）23/23 通过；授权真机（KKZ 1.4.0.8）已完成独立 `.tpm` 加载、KAG 挂钩与零差异回滚；自动化 5 句脱敏正文对账待补齐，暂不宣称全引擎兼容（见 `docs/160`） |
| RPG Maker MV/MZ（0.2.88 起） | 已覆盖（MV/MZ 指纹，双命中不猜） | 有（6 件套 JS 插件；build 跳过 js-plugin-no-build） | 未验证（合成夹具；无真机样本、未在浏览器/NVDA 实测 aria-live） |
| TyranoScript（0.2.89 起） | 已覆盖（.ks + kag.js 等证据；版本不编造） | 有（6 件套 JS 注入；备份并改写 index.html；build 跳过） | 未验证（合成夹具 E2E 107/107；未真机、未在 NW.js+NVDA 实测 aria-live） |
| GameCreator（0.2.92 起） | 已覆盖 | 有（6 钩子纯 JS 注入 + WAL 部署/回滚 + 占用键跳过；build 跳过） | 合成夹具部署/回滚通过；F 盘真实游戏 `LoveNest~V0.098~` 通过只读 scan/plan；**真机 NW.js + NVDA PENDING** |
| WebGAL（0.2.92 起） | 已覆盖 | 有（6 钩子 React DOM `MutationObserver` 纯 JS 注入 + WAL 部署/回滚 + 占用键跳过；build 跳过） | 合成夹具部署/回滚通过；**真机 Electron/浏览器 + NVDA PENDING** |
| 工具管理（`forge tools`） | 以 `tools/tools-manifest.json` 为准，包括 BepInEx、Framework 和 .NET 等 | `list` / `install [--yes\|--from]` / `prune [--apply]`（默认离线、默认只报告） | 按本机环境探测；联网安装未在干净机端到端验证 |
| 其他未知引擎 | 兼容模式 / Ghidra 兜底 | 无补丁 | 未验证 |

加载器兼容性预检会拦住"运行库被裁剪、BepInEx 必崩"的游戏，build/install 提前拒绝。

## 仓库地图

| 位置 | 内容 |
|---|---|
| `docs/` | 方案、决策、架构、合规、使用指南、发布说明、阶段证据 |
| `src/GalA11yForge.sln` | 产品与测试的统一入口；不包含 `src/experiments/` 下的实验及生成的样例工程 |
| `src/Forge.Core/` | 领域模型、统一语音出口（`Speech/`，Prism v0.18.4）、只读游戏库扫描（`Scanning/`）、一键流水线（`Auto/`）、工作区和安装事务 |
| `src/Forge.Adapters/`、`src/Forge.Adapters.*/` | 内置注册表及 8 个适配器类库：UnityMono、Il2Cpp、Renpy、RpgMaker、Tyrano、GameCreator、WebGal、KiriKiriZ |
| `src/` 其他工程 | CLI、GUI、检测、生成、构建部署、验证、Ghidra 和外部读屏器原型 |
| `tests/` | 单元测试、合成夹具和显式启用的 CLI 黑盒测试（`Forge.E2E`） |
| `tools/` | 仓库检查、发布、验证脚本和第三方声明。整包发布入口是 `tools/release.ps1` |

## 快速开始

先在解压目录打开 PowerShell，将 `$game` 改成**可回滚的游戏副本**。只想了解支持情况时，先运行只读扫描。

```powershell
$forge = '.\app\forge.exe'
$game  = '.\GameCopy'
$ws    = "$env:LOCALAPPDATA\GalA11yForge"
& $forge scan --game $game --no-steam --workspace $ws
```

> **推荐：一键流水线（0.2.90 起）**
>
> ```powershell
> & $forge auto --game $game --workspace $ws
> # 默认自动安装；失败会诊断、安全重试，验证 P0 失败会自动回滚。
> # 停在人工待办后，处理好再续跑：
> & $forge auto --game $game --workspace $ws --resume
> # 先看方案、不写游戏目录：
> & $forge auto --game $game --workspace $ws --dry-run
> # 要求安装前人工确认；验证阶段自动启动游戏（试验性）：
> & $forge auto --game $game --workspace $ws --confirm
> & $forge auto --game $game --workspace $ws --launch
> ```
>
> 退出码：0 完成；3 需人工（依赖/确认/能力证据不足）；4 引擎不支持；5 已完成但有人工验收项/已回滚；130 取消。
> 每次运行的完整状态在 `$ws\games\<slug>\auto\state.json`，事件在 `auto\events.jsonl`，报告在 `$ws\reports\<slug>\auto-report.{json,md}`。

仍保留分阶段命令（排障/调试用，语义与以前一致）：

详见 `docs/18-使用指南-v0.md`。以下命令沿用上方变量：

```powershell
& $forge detect  --game $game
& $forge analyze --game $game --workspace $ws
& $forge plan    --game $game --workspace $ws
& $forge generate --game $game --workspace $ws
& $forge build   --game $game --workspace $ws
& $forge install --game $game --workspace $ws
# 启动游戏、听声音后：
& $forge verify  --game $game --workspace $ws
# verify 只对已安装的补丁有意义：没安装/刚回滚会报 E_NOT_INSTALLED（退出码 3），先 install

# 哪里不对：先看诊断简报；能改配置就改 $ws\games\<slug>\tuning.json
& $forge diagnose --game $game --workspace $ws
# 改完 tuning.json 后正常重新生成（**不要加 --reuse**，计划指纹变了必然 E_GENERATE_STALE）
& $forge plan    --game $game --workspace $ws
& $forge build   --game $game --workspace $ws
& $forge install --game $game --workspace $ws

# --reuse 只用于「只改了 03-generate 里的代码、计划没变」的情况
& $forge build   --game $game --workspace $ws --reuse
& $forge install --game $game --workspace $ws --reuse

# 回滚：
& $forge verify  --game $game --workspace $ws --rollback --force

# 生成工程被手改、又一定要重新生成时：
#   不加 --force：默认拒绝覆盖（E_GENERATE_EDITS，退出码 5）
#   加 --force：先把被改文件备份到 $ws\backup\generate-edits\<时间戳>\（生成工程外），
#              并移走原文件，再重新生成；备份失败会中止
& $forge generate --game $game --workspace $ws --force

# 工具管理（0.2.89 起；默认离线）
& $forge tools list                                    # 按工具清单列出可用性
& $forge tools install ghidra --from .\ghidra_12.2.zip  # 从离线包安装；联网需加 --yes
& $forge tools prune                                   # 只报告；加 --apply 才真正删除旧缓存
```

RPG Maker MV/MZ、TyranoScript、GameCreator 和 WebGAL 使用 JS 插件或脚本注入：`build` 会成功跳过（`skipped: js-plugin-no-build`），直接 `install` → `verify`；它们没有 C# 补丁点，所以 `tuning.json` 的钩子级微调不适用（见 `docs/18` 第 4.2 节说明）。

## 安全与合规

- 只对自己拥有的单机游戏使用；不碰在线/反作弊、不绕 DRM、不下载盗版。
- 安装前备份、写清单、可一键回滚；发布包不含游戏资源或台词。
- 详见 `docs/10-合规与保护边界-v0.md`、`docs/34-发布说明-v0.2.4.md`。
- 源码授权范围见 [LICENSE](LICENSE)。如发现隐私或安全问题，请按 [SECURITY.md](SECURITY.md) 私下报告。

## 开发

在 Windows x64 安装 .NET 8 SDK 和 PowerShell 7，确认 `dotnet --version` 可用。在仓库根目录运行：

```powershell
pwsh -NoProfile -File tools/check-repo.ps1
dotnet restore src/GalA11yForge.sln
dotnet build src/GalA11yForge.sln -c Release --no-restore -warnaserror
dotnet test src/GalA11yForge.sln -c Release --no-build
```

测试结果以对应提交的 [Windows CI](.github/workflows/ci.yml) 和本次命令输出为准。普通构建和单元测试不要求游戏、语音桥或离线包。缺少真实环境的用例会跳过，**跳过不等于通过**。`Forge.E2E` 已加入解决方案，默认跳过；CI 另行生成合成夹具，显式运行检测、分析、规划、生成测试（最小语音桥夹具），详见 [E2E 说明](tests/Forge.E2E/README.md)。

真实样本只读回归仅在显式提供游戏副本时运行。`FORGE_TEST_BUILD`、`FORGE_TEST_DDLC`、`FORGE_TEST_SENREN`、`FORGE_TEST_MEI`、`FORGE_TEST_OBE` 分别指向五天一夜、DDLC、千恋万花、mei、永恒与星辰与日常的测试副本。不要指向唯一的游戏原目录。

源码包不含 `Framework/` 和第三方离线压缩包。生成 Unity 补丁或制作整包时，请使用有权使用的配套 `Framework/`，设置 `GALA11Y_FRAMEWORK_DIR`，或向 `tools/release.ps1` 传入 `-FrameworkDir`。目录须有 `platform/Speech.cs`、`contract/A11yHost.cs` 和 `tools/l1-files.txt`。版本以 `src/Forge.Core/ForgeInfo.cs` 为准，发布命令示例见 [发布与协作说明](docs/134-版本库与协作-v0.md)。

贡献前请读 [CONTRIBUTING.md](CONTRIBUTING.md) 和 [AGENTS.md](AGENTS.md)。

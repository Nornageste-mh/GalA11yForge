# GalgameSample 无障碍补丁

由 Gal 无障碍辅助 Demo 快速生成工具（GalA11y Demo）生成 · 生成器版本 0.2.92.0
目标游戏：GalgameSample · 引擎：Unity Mono（BepInEx 5 / HarmonyX）

## 这是什么

这是一个**可编译的补丁工程 Demo**（Vibe Coding 产物，代码不保证稳定和可用）：把游戏的 BepInEx 插件壳、语音桥（屏幕阅读器/系统语音）和
分析阶段给出的 Harmony 钩子拼在一起。生成器会按分析证据里每个钩子的完整签名，把带
字符串参数的钩子接到朗读出口（主钩子朗读，其余只进重读缓冲）；没有字符串参数、但证据
给出实例文本字段（TMP_Text/UI.Text）的钩子，会反射读字段兜底朗读；两者都没有的目标只做
命中计数。

它**不是**「一键让这个游戏完全可读屏」的成品：菜单、图片描述、UI 导航不在本工程
范围；选项列表只有在分析证据给出选项钩子时才接线（见下方能力表）；哪些调用才是真正
的台词，仍要靠真机日志与人工验收确认。

## 推荐用法：一条命令完成构建与安装

发布包里的 `app\forge.exe` 会替你完成「生成 → 构建 → 写入游戏目录（写之前逐文件备份，可回滚）」。
在发布包根目录打开 PowerShell：

```powershell
.\app\forge.exe install --game "D:\Games\你的游戏"
```

- 第一次运行会重新生成当前工程、构建并安装；之后每次改完配置或代码再运行它即可。
- 如果生成工程里有你手改过的文件，默认会拒绝覆盖并报 `E_GENERATE_EDITS`（不会静默覆盖）；两条正确的路见下面的「AI 改造指南」。
- 安装后自检：`.\app\forge.exe verify --game "D:\Games\你的游戏"`；想撤销：加 `--rollback`。
- 失败时先运行 `.\app\forge.exe diagnose --game "D:\Games\你的游戏"`，会生成 `REPAIR.md` 与 `repair-brief.json` 告诉你下一步。
- 图形界面：打开发布包里的 GUI，按 `Alt+D` 识别、`Alt+A` 分析、`Alt+G` 生成、`Alt+B` 构建、`Alt+I` 安装、`Alt+Y` 校验（`Alt+K` 诊断、`Alt+R` 回滚、`Alt+V` 环境自检）。

默认工作区是 `$env:LOCALAPPDATA\GalA11yForge`；需要放到别处时给命令加 `--workspace "目录"`。

## 现在能做什么

| 能力 | 状态 |
|---|---|
| BepInEx 5 插件加载、配置项生成 | 已生成，可编译 |
| 语音桥初始化（NVDA/Tolk → 系统语音的降级链） | 已内嵌，来自 Framework（MIT） |
| `=` 键重读上一段 | 已接线，可在配置里改键 |
| 钩子目标存在性校验 + 命中日志 | 已生成 2 个钩子 |
| 把游戏台词自动送进朗读 | 分析证据里带字符串参数或实例文本字段的钩子已接线（是否真的读出来以 `forge verify --speech-log` 的真机日志为准）；其余只记命中，需人工 |
| 选项列表朗读 | 分析证据给出选项钩子时生成 `Platform/ChoiceReader.cs` 与数字键选择（补丁点清单里会标“已接线”）；没有该钩子时未实现 |
| 菜单、图片描述、UI 导航 | **未实现**（不在本工程范围） |
| 构建并安装到游戏目录 | 已支持：`app\forge.exe install`（逐文件备份、可回滚）；也保留 `build.ps1` 供手动构建 |

## 目录里有什么

| 路径 | 作用 |
|---|---|
| `ForgeGolden.A11y.csproj` | 插件工程（netstandard2.1，引用 BepInEx/UnityEngine，不引用 Assembly-CSharp） |
| `Plugin.cs` | 插件入口：配置、语音桥初始化、钩子挂载、重读键 |
| `Hooks/Hook_*.cs` | 每个 Hook 补丁点一个钩子：带字符串参数或实例文本字段的按签名/字段接朗读，其余只记命中 |
| `Platform/*.cs` | 内嵌语音桥（Framework 的 L1 + A11yHost 契约层 + 生成的 SpeechGate 朗读闸门），命名空间已替换为 `GalA11y.ForgeGolden` |
| `profile.json` | 生成结果清单：钩子、主朗读钩子 id（`settings.primaryHookPointId`）、跳过的补丁点、待人工项计数、配置默认值 |
| `forge.manifest.json` | 生成器账本：本次写了哪些文件、各自 SHA-256；重新生成时据此清理旧文件，并据此判断工程有没有被手改 |
| `build.ps1` | 手动构建脚本：只编译、不写游戏目录（推荐直接用 `app\forge.exe build` / `install`） |
| `README.md` / `安装说明.md` / `卸载说明.md` / `NOTICE.md` | 说明与许可 |

## 补丁点清单

| 补丁点 | 目标 | 状态 |
|---|---|---|
| dialogue-set-text | GameNS.ADV.Dialogue::SetText | 已接线朗读（主通道 → SpeechGate.Say） |
| advance-on-click | GameNS.ADV.Advance::OnClick(string) | 已生成骨架（无文本参数，仅计数） |
| config-volume | — | 未实现（config），需人工 |

## 构建（想手动来一份时）

推荐直接用发布包里的工具：`.\app\forge.exe build --game "D:\Games\你的游戏"`（重新生成并构建，只写工作区，不写游戏目录）。

如果想完全手动构建：

1. 自行安装 **BepInEx 5.4.x x64** 到游戏根目录（本工程不附带 BepInEx，许可见 `NOTICE.md`）。
2. 安装 **.NET SDK 8**（`dotnet --version` 能看到 8.x）。
3. 在本目录执行：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -GameDir "D:\Games\你的游戏"
```

构建产物：`bin\Release\ForgeGolden.A11y.dll`。

## 安装与卸载

- 推荐安装（自动备份、可回滚）：`.\app\forge.exe install --game "D:\Games\你的游戏"`。
- 想撤销安装：`.\app\forge.exe verify --rollback --game "D:\Games\你的游戏"`，或按 `卸载说明.md` 手动删插件目录与配置文件。
- 手动安装（不推荐，容易漏文件）：见 `安装说明.md`。

## 怎么确认它真的生效了

1. 启动游戏，看 BepInEx 控制台/日志里应出现 `[Hook] 已挂载 ...`，说明钩子挂上了。
2. 对话时日志应出现 `[Speech] ...`；没有的话先确认这个钩子的目标是否带字符串参数（见 `profile.json` 的 `hooks[].status`）。
3. 若出现 `目标不在当前游戏程序集里，已跳过`：说明游戏版本和分析时不一致，**不要**当成成功。
4. 按 `=` 应该重读上一段；没声音时先看日志里的「语音后端」一行。
5. 配置在 `BepInEx\config\09789c27-ba82-2a51-abdf-195685135660.cfg`；把「诊断 → 详细日志」设为 `true` 可看到钩子命中与朗读细节。
6. 也可以直接运行 `.\app\forge.exe verify --game "D:\Games\你的游戏"` 做一次安装后初检。

## AI 改造指南（让 AI 或人改一次就能听）

本工程是生成出来的**起点**，不是成品。改配置优先，改代码也行；两条路都不会丢掉你的改动。

### 第一条路：只改配置（先试这个）

编辑工作区里的 `games/forge-golden/tuning.json`（默认工作区是 `$env:LOCALAPPDATA\GalA11yForge`），三个字段：

```json
{
  "schemaVersion": 1,
  "mainHook": { "target": "GameNS.ADV.Dialogue:SetText" },
  "dropPoints": ["不想要的补丁点 id"],
  "addHooks": [
    {
      "target": "GameNS.ADV.Dialogue:SetText",
      "signature": "System.Void GameNS.ADV.Dialogue:SetText(System.String text)",
      "description": "主朗读出口"
    }
  ]
}
```

- `mainHook`：主朗读出口，写 `pointId`（plan 里的补丁点 id）或 `target`，二选一；命中的钩子会优先接到朗读出口。
- `dropPoints`：要排除的补丁点，写 id 或 candidateId（不区分大小写）；也可以删 `addHooks` 本次加出来的 `tuning_*`。
- `addHooks`：分析阶段没给出、但你想补的钩子；`signature` 必须是 Cecil 完整签名（生成器靠它取文本参数）。

改完重新生成并走完整调用链（tuning 变了，计划指纹会变，所以第一步的 build **不能**带 `--reuse`）：

```powershell
.\app\forge.exe build --game "D:\Games\你的游戏"
.\app\forge.exe install --reuse --game "D:\Games\你的游戏"
.\app\forge.exe verify --game "D:\Games\你的游戏"
```

`build`（不带 `--reuse`）重新生成并构建；`install --reuse` 复用刚生成好的工程安装，不再生成；`verify` 做安装后初检。

### 第二条路：改生成出来的代码

- `Hooks/Hook_*.cs`：改取文本的时机和方式（换更强的取文本入口、加过滤条件）。
- `Plugin.cs`：改配置项、朗读开关、初始化顺序。
- `Platform/*.cs`：改语音桥与 `SpeechGate`（朗读去重、打断策略）；改之前先复制一份。

改完用 `--reuse` 保留改动，只重新构建和安装（计划没变才可用）：

```powershell
.\app\forge.exe build --reuse --game "D:\Games\你的游戏"
.\app\forge.exe install --reuse --game "D:\Games\你的游戏"
.\app\forge.exe verify --game "D:\Games\你的游戏"
```

### 三条正确的路（改过生成工程之后）

1. **只改了生成代码**：`build --reuse`——保留改动，直接构建，不重新生成（要求计划没变）。
2. **改了 tuning.json / profile / 重新分析过**：`build`（不带 `--reuse`）——重新生成并构建；计划变了就该重新生成。
3. **确实要丢弃改过的生成代码**：`build --force`——先把被改文件备份到 `<工作区>/backup/generate-edits/<时间戳>/`（在生成工程之外，不会被工程编译），再重新生成。

直接改生成工程里的文件后跑不带 `--reuse` 的 `build`，会被拒绝并报 `E_GENERATE_EDITS`（列出被改文件、给出上面的路）。`--reuse` 报 `E_GENERATE_STALE`：说明 plan 在生成后变了，该重新生成，而不是拿旧工程冒充新计划。

### 失败了先看哪里

先运行 `.\app\forge.exe diagnose --game "D:\Games\你的游戏"`：结论写进 `reports/forge-golden/REPAIR.md` 与 `repair-brief.json`——缺哪个钩子、日志里有没有朗读、下一步改哪里。按建议改 `tuning.json` 或上面的代码：改配置用不带 `--reuse` 的 `build`，只改代码用 `build --reuse`，然后重新 `install`、`verify`。

## 已知限制（如实说明）

- 自动朗读只覆盖「分析证据里给出字符串参数或实例文本字段」的钩子；主朗读钩子优先用 plan 里 `isPrimary=true` 的点（对应 `tuning.json` 的 `mainHook`），没有声明时取第一个带字符串参数的钩子（没有则取第一个带实例文本字段的）。若游戏真正的台词来自别的方法或别的字段，需要人工按日志补钩子或用 `tuning.json` 调整后重新生成。
- 证据里既没有字符串参数、也没有实例文本字段的钩子只做命中计数，**不会**把台词送去朗读。
- 计划里有 1 个非 Hook 补丁点（配置/脚本/资源等）本生成器未实现，见 `profile.json` 的 `skippedPatchPoints`。
- 钩子目标来自分析阶段的反编译证据；游戏更新后目标可能改名/消失，需要重新分析生成。
- 不含任何游戏台词、图片、音频、字体或游戏原始文件；也不捆绑 BepInEx、Tolk、NVDA 控制客户端、ZDSR 等第三方二进制。
- 生成器不写游戏目录：`build` 只写工作区；`install` 才写游戏目录，且写之前逐文件备份、可用 `verify --rollback` 回滚。

## 来源与许可

- 语音桥来自GalA11y Demo Framework（MIT，Copyright (c) 2026 Nornageste-mh）；
  本次内嵌内容的指纹（按文件排序后取 SHA-256）为 `6df64c9ac3a3247493ed29bebdc73b4b3417579cd201d09c7c559677a9aa00b2`。
- BepInEx 5.x 本体：MIT（用户自行下载安装，本工程只引用其 DLL 编译，不随附也不修改 BepInEx 本体）；BepInEx 5 包内 UnityDoorstop（winhttp.dll）：LGPL-2.1；HarmonyX：MIT。详见 `NOTICE.md`。
- 本工程由 Gal 无障碍辅助 Demo 快速生成工具（GalA11y Demo） 生成，不包含游戏厂商资源；游戏本身仍需你合法拥有。

## 生成参数（便于复现）

| 项 | 值 |
|---|---|
| 游戏 slug | `forge-golden` |
| 命名空间 | `GalA11y.ForgeGolden` |
| 程序集 | `ForgeGolden.A11y` |
| 插件 GUID | `09789c27-ba82-2a51-abdf-195685135660` |
| 插件版本 | `0.2.92.0` |
| 生成器版本 | `0.2.92.0` |
# 17 · 批评 round3 收口与 0.2.87 最终包

- 日期：2026-11-23
- 分支/提交：`main`，修复提交 `7e89750`（在其之前为 `694d471`、`5df696f`）
- 被测产物：`src/releases/v0.2.87/` 整包（最终重打）
  - `app/forge.exe` SHA256 `F9AC2ED94B8186D0292B2D0261F1EDB72C6EF9F5A43214943F9F4F94FCD62499`
  - `gui/Forge.Gui.exe` SHA256 `D7C6111FFAD84333AFE3AB0B62EE8633638C48DF16E3BCFF6F8EB901E0BBC893`
  - `GalA11yForge-v0.2.87-win-x64.zip` 129,775,261B，SHA256 `CCC33EB2F00DC7044AE63DB8CD0E5D195A191986C95103B57905416FCF549686`（100 文件条目，`SHA256SUMS.all.txt` 98 行，解包逐文件复核 98/98）

## 1. 批评 round3 判决（摘要）

`conditional_pass`：P0=0、P1×2、P2×4。发布包完整性、构建守卫/备份/回滚、tuning 三字段、重复 addHooks 拒绝、删除文件检测、坏 csproj 诊断、未安装 verify 退出码均实测通过；剩下的是"诚实性与可操作性"问题：

| 级别 | 问题 | 状态 |
|---|---|---|
| P1-1 | `tuning.json` 的 `addHooks` 只校验格式不校验目标是否存在；不存在的 target 仍 exit 0，生成一个运行期永远挂不上的钩子 | 已修 |
| P1-2 | `REPAIR.md` 的下一步命令用 `%USERPROFILE%`，复制到 PowerShell 会报路径错误 | 已修 |
| P2-1 | 生成工程 `README.md` 能力表与钩子表自相矛盾（选项朗读"未实现"却有 ChoiceReader） | 已修 |
| P2-2 | 生成工程 `安装说明.md` 仍教"手动复制 dll" | 已修 |
| P2-3 | `docs/139` 快速开始用 `%LOCALAPPDATA%`（PowerShell 不展开） | 已修 |
| P2-4 | 证据日志引用 fix5 / fix5b 不一致 | 已修（统一 fix6） |

## 2. 修复内容

- **存在性校验**（`src/src/Forge.Core/Tuning/TuningApplier.cs`、`src/src/Forge.Cli/PipelineCommands.cs`）：
  - `plan/generate/build/install` 会把 `analyze` 得到的方法表传给 `TuningApplier.Apply`；`addHooks` 的 target 不在表中即 `E_PROFILE_INVALID`（退出码 2），消息给出「可用方法（前 8 个）」与修正示例。
  - 新增 `--allow-missing-hook`（仅 plan/generate/build/install 可用，其他命令 exit 2）：显式放行后该点置信度 0.5、写警告、生成文档标「存在性未校验」，运行期解析不到会跳过，需真机日志确认。
  - target 与签名方法名不一致也报错（签名必须来自分析证据，不允许手改方法名）。
- **REPAIR 命令可执行**（`src/src/Forge.Verify/RepairBriefBuilder.cs`）：下一步命令与验收命令改用 `$env:USERPROFILE` / `$HOME`，PowerShell 直接粘贴可跑；展示性证据仍匿名。
- **生成工程模板**（`src/src/Forge.Generators/Templates/`）：`README.md` 能力表按证据拆三行（台词朗读 / 选项列表朗读条件接线 / 菜单与图片描述与 UI 导航未实现）；`安装说明.md` 删除手动复制 DLL 整段，改为只 build + `forge install`；`HookTemplate.cs` 注释不再断言"未凭空编造"。
- **文档**：`docs/139` 快速开始改 `$env:LOCALAPPDATA`、新增 §3.7 批评 round3 收口；`docs/18` 补存在性校验与逃生门说明；`src/README.md` 证据日志指向 fix6。

## 3. 验证

- 本机全量：`dotnet build src\GalA11yForge.sln -c Release -warnaserror` → 0 警告 0 错误；`dotnet test ... -c Release` → **976/976 通过、0 失败、0 跳过**
  - Core 221、Verify 99、Gui 210、UnityMono 44、Generators 80、Detection 30、Ghidra 72、Cli 38、Il2Cpp 56、Build 82、Renpy 44
  - 日志：`docs/iteration/evidence/final/full-test-suite-0.2.87-fix6.log`、`build-warnaserror-fix6.log`
- CLI 黑盒（clone 构建的 exe）：`docs/iteration/evidence/tuning-loop-fix6/logs/`，`checks-fix6.txt` 全 PASS
- **发布包黑盒**（包内 `app/forge.exe`，独立工作区）：`docs/iteration/evidence/tuning-loop-fix6-pkg/logs/`，覆盖：
  - `--version`/`doctor`/`detect`/`analyze`/`plan`/`generate` 全 exit 0；包内 `Framework/` 被自动发现
  - 未知 target → plan exit 2，消息含「在分析结果里找不到方法」「可用方法」「allow-missing-hook」
  - `--allow-missing-hook` → exit 0、`tuning_001` confidence 0.5、stdout 含「存在性未校验」
  - 已知 target（先 dropPoints 掉已有 hook-006 再 addHooks）→ exit 0、无警告
  - 坏 csproj → `build` exit 5、`diagnose` exit 5，`REPAIR.md`/`repair-brief.json` 全为 `$env:USERPROFILE`、无字面 `%`
  - 把 REPAIR.md 里的 `forge verify` 行原样交给 PowerShell（`pwsh -File` 包装）→ exit 3 `E_NOT_INSTALLED`，证明路径展开可执行
  - 生成工程 README 能力表无旧矛盾行、安装说明无「手动安装（可选」且含「不要手工往游戏目录复制 DLL」
  - `detect --allow-missing-hook` → exit 2（错误命令被拒）

## 4. 仍存的边界（诚实申报）

- 没有真人盲人耳验收；GUI 的 LiveSetting/播报只做了代码级与单测级验证。语音后端本机只有 SAPI5，Tolk/NVDA/争渡探针均为"没有"。
- 日语朗读仍受音色限制（无 ja-JP 音色时按中文/英文读）。
- `build --reuse`/`--force` 的 Ren'Py 全链未真机复跑；`--allow-missing-hook` 放行的点需要真机日志确认是否真正挂上。
- 发布包未代码签名；Windows SmartScreen 可能提示。
- 备份目录 `backup/generate-edits/` 只按时间戳累积，暂无自动清理。
- 公开仓库历史里仍有个人邮箱（需用户决定是否改写历史），本机未 push。

## 5. 给下一轮 critic 的入口

- 最终包：`src/releases/v0.2.87/GalA11yForge-v0.2.87-win-x64.zip`，先核对 `.sha256` 与 `SHA256SUMS.all.txt`。
- 复现脚本：`tmp/qa-fix6.ps1`（clone 构建版）/ `tmp/qa-fix6-pkg.ps1`（发布包版）；脚本只写 `%TEMP%` 工作区与副本，不写 Steam / `%LOCALAPPDATA%`。
- 修复证据：`src/docs/iteration/evidence/tuning-loop-fix6*`；批评报告：`tmp/critic/round3/`。

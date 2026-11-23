# 0.2.87 批评 round5 收口（fix8）

日期：2026-11-23
前置：critic round5 对 0.2.87 最终包（zip DE4FEDBE、exe 92756640、981 测试）给出 **FAIL**：P0=0、P1×3、P2×7。
本轮处理全部 P1 与可复现 P2，并重跑黑盒证据；包级复验与新一轮批评见后续记录。

## 1. round5 指出的问题

- **P1-1 大小写绕过存在性校验**：`addHooks.target` 写 `uitext:animatetext`（全小写）时 plan exit0、生成 90% 置信度钩子，但运行期 `MethodResolver` 用 `StringComparer.Ordinal`，永远挂不上 → 假成功。
- **P1-2 REPAIR.md 的 cmd 版命令必败**：头部只说“cmd 把前缀换掉”，参数里仍是 `$env:USERPROFILE`，cmd 不认 → 语法错误。
- **P1-3 修正示例不可照抄 / docs 自相矛盾**：drop-all 仍给静态 `Game.Text:SetText`；签名不匹配示例不带 dropPoints，照抄会撞重复 target；docs/18 一处说“可原样粘贴”、一处说“别照抄”。
- P2：未定义 `%VAR%` 静默落到当前目录；发布 README 过度承诺 `$env:` 展开；doctor 与 verify 的争渡口径不一致；mainHook 指向无文本参数的点无告警；TEST-SUMMARY 的 Framework 数 84/83 不一致；源码/包不同步；verify 用“通过但有跳过项”开头（P0 项其实被跳过）。

## 2. 修复

- `src/Forge.Core/Tuning/TuningApplier.cs`
  - `TargetsEqual`/`NormalizeTargetForCompare` 改 `Ordinal`；`knownSignatures` 改 `StringComparer.Ordinal`；`knownTargets` 始终并入 plan 的全部 target。
  - 存在性校验前加大小写检查：精确匹配失败但忽略大小写命中 → `E_PROFILE_INVALID`，消息给出真实写法并附证据示例。
  - 新增 `CecilSignatureMarker`（`完整签名（Cecil）：`），修掉“plan/分析描述里的签名解析不到”的根因（原先依赖 tuning 前缀，导致 plan 点的签名表一直为空）。
  - 签名不一致/方法名不一致示例：若 target 对应 plan 点则给 `dropPoints + addHooks`，不再让用户连撞两次错误。
  - `BuildHookExample` 优先用证据签名；无证据时明确要求“从 analyze 输出复制完整参数表”，不再给空参数 `()`。
  - mainHook 无 `System.String` 形参 → 写 warning、stdout 打 `[tuning 提示]`，提示可能只剩轮询兜底。
- `src/Forge.Verify/RepairBriefBuilder.cs`
  - cmd 说明补全映射：`$env:USERPROFILE`→`%USERPROFILE%`、`$env:LOCALAPPDATA`→`%LOCALAPPDATA%`、`$env:TEMP`→`%TEMP%`。
  - 人读版问题按 P0→P1→P2 排序（`SeverityRank`），避免“P1 管线未完成”排在最前面盖住真正的 P0。
- `src/Forge.Cli/CommandLineParser.cs`：路径参数展开后仍含 `%` → `E_ARG_INVALID`（“环境变量没有展开”），不再静默建目录。
- `src/Forge.Cli/CliApplication.cs`：doctor 的 speech-backend 改用 `WindowsEnvironmentProbe`（进程/DLL/注册表只读探测），与 verify e-01 同口径；注明“不加载、不实际发声”。
- `src/Forge.Verify/Reporting/VerifyReportWriter.cs`：`PassWithSkips` 文案改为“未完全验证（有跳过项，见未验证项；跳过不等于通过）”。
- 文档：docs/18 统一“示例取自本次证据、可原样粘贴后再改”；docs/139 与发布 README 改为准确表述（CLI 只展开 %VAR%；`$env:` 由 PowerShell 展开）；TEST-SUMMARY 的 Framework 84→83。

## 3. 验证

- 全解决方案 `build -warnaserror`：0 警告 0 错误。
- `dotnet test`：**987/987 通过、0 失败、0 跳过**（Core 229、Verify 100、Gui 210、UnityMono 44、Generators 80、Detection 30、Ghidra 72、Cli 40、Il2Cpp 56、Build 82、Renpy 44）；日志 `docs/iteration/evidence/final/full-test-suite-0.2.87-fix8.log`。
- CLI 黑盒证据 `tmp/qa-round5.ps1` → **17/17 PASS**，证据 `docs/iteration/evidence/tuning-loop-round5/`；最终发布包用 `tmp/qa-round5-pkg.ps1` 复跑 → **17/17 PASS**，证据 `docs/iteration/evidence/tuning-loop-round5-pkg/`（包内 exe，含 REPAIR 的 PowerShell 与 cmd 命令实际执行）：
  - 小写 target → exit2，消息含“大小写”与真实写法 `UIText:AnimateText`；
  - drop-all → exit2，“至少保留一个钩子”+ 真实证据签名示例；
  - mainHook=hook-002 → exit0 且有“轮询兜底”提示；
  - 未定义 `%GALA11Y_NO_SUCH_VAR%` → exit2，不建目录；
  - 坏 csproj：build exit5 → diagnose exit5、P0 `generated-project-invalid`、REPAIR 的 PowerShell 与 cmd 两版命令都能执行/不报语法错；
  - doctor 与 verify 争渡口径一致；install exit0；verify 报告不再以“通过”开头；rollback exit0。

## 4. 仍存边界

- 没有人耳证据：本轮仍是 CLI/日志级验证，未证明“盲人玩家听到且听得懂”。
- REPAIR 命令前缀在发布包里写绝对路径（`& "C:\...\forge.exe"`）；换机器/移动目录后需用 `.\app\forge.exe` 或重新 diagnose。README 已写两种写法，但未做“换一台机器”实测。
- `backup/generate-edits/` 只增不清理（已知限制）。
- 签名核对比较“返回类型 + 参数类型表”，不比较参数名；参数名不同不会报错。

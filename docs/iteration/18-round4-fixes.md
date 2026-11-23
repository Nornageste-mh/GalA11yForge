# 批评轮 4 收口记录（0.2.87）

- 日期：2026-11-23
- 针对：`releases/v0.2.87`（旧包 `CCC33EB2…`，exe `F9AC2ED9…` / `D7C6111F…`）
- 结论：批评轮 4 判 **fail（P0=0、P1×2、P2×4）**；本轮把 6 条全部修掉，全量 **981/981**，重打整包 `DE4FEDBE…`。

## 1. 批评轮 4 判决与证据

- 报告与证据：`tmp/critic/round4/REPORT.md`（195 行）、`findings.json`、`logs/`。
- 发布包完整性：全 PASS（旧包 100 条目 / 98 校验对象 / 98/98、exe 版本、Framework 83 文件、README 与磁盘一致）。
- 已确认真修好：上一轮 addHooks 存在性校验（未知 target 被拒、`--allow-missing-hook` 放行、0.5 置信度 + 警告）。

未通过项：

| 编号 | 问题 | 复现要点 |
|---|---|---|
| P1-1 | `REPAIR.md` / `repair-brief.json` 的命令仍是裸 `forge` | 发布包内没有 `forge.cmd`、不在 PATH；原样执行报 `CommandNotFoundException`，脚本整体 `EXIT=0`，盲人用户/AI 会被误导 |
| P1-2 | `E_PROFILE_INVALID` 的“修正示例”是空参数签名 | 抄 `System.Void UIText::AnimateText()` 后 plan exit0、90% 置信度、无警告，generate 出 `skeleton_unwired` 只计数不朗读 |
| P2-1 | `REPAIR.md` 文案称默认 build 会覆盖 | 实测默认 build 以 `E_GENERATE_EDITS` 拒绝并保留现场 |
| P2-2 | 坏 csproj 的 rerun/acceptance 并列 `build --reuse` | 工程修好前 `--reuse` 必失败 |
| P2-3 | junction 可绕过工作区限制 | `analyze --workspace <junction>\ws` exit0 且写入游戏目录 |
| P2-4 | `%LOCALAPPDATA%` 仍出现在包内 README / GUI 占位符 / 多处提示 | 工具不展开 `%VAR%`，字面路径会被当相对目录静默创建 |

## 2. 本轮修复

1. **REPAIR 命令前缀可执行**（`RepairBriefBuilder.cs`）
   - `RepairBriefInput.ForgeExecutablePath`，`DiagnoseCommand` 用 `Environment.ProcessPath`（仅 `forge` 进程）或 `AppContext.BaseDirectory\forge.exe` 解析；
   - `BriefState.ForgePrefix`（`& "C:\...\forge.exe"`，拿不到时为 `forge`），`BuildCommand/BuildReuseCommand/InstallCommand/Command/DoctorCommand/VerifyCommand` 统一使用；
   - `repair-brief.json` 的 next/rerun/acceptance 与 `REPAIR.md` 正文同源；Markdown 头部说明 PowerShell 与 cmd 两种写法。
2. **签名与证据核对**（`TuningApplier.cs` + `PipelineCommands.cs`）
   - `Apply(..., IReadOnlyDictionary<string,string>? knownMethodSignatures = null)`；从 analyze 证据 `签名：…` 与 plan 补丁点 `完整签名（Cecil）：…` 建表；
   - 目标存在时校验返回类型 + 参数类型表（忽略参数名/空白）；空参数或参数不符 → `E_PROFILE_INVALID`，报错里给出证据完整签名与可抄的示例；
   - 证据缺失时 warning；`BuildHookExample` 不再生成空 `()` 示例。
3. **junction/符号链接防护**（`PathSafety.EnsureNoReparsePointsInPath` + `ForgeWorkspace` 构造）
   - 工作区路径向上检查 reparse point，命中报 `E_PATH_UNSAFE`；`detect` 不实例化工作区，故以 `analyze` 验证。
4. **环境变量展开**（`CommandLineParser`）
   - `--game/--out/--workspace/--bepinex/--speech-runtime/--speech-log` 统一 `Environment.ExpandEnvironmentVariables`；`$env:` 与 cmd `%VAR%` 两种写法都能落位。
5. **文案清理**：包内/临时 README、GUI 占位符（中性路径）、`RepairBriefBuilder`、`UnityMonoGenerator`、`CliApplication` 帮助、`docs/18` 中的 `%LOCALAPPDATA%` 全部改为 `$env:LOCALAPPDATA` 或中性写法；解释 cmd 写法的注释除外。
6. **REPAIR 语义与重跑收敛**：P2-1 文案改为“默认拒绝并保留现场”（`--reuse`/`--force` 各是什么），P2-2 坏 csproj 的 rerun 只留 `build --force`、acceptance 为 install+verify。

## 3. 验证

- 构建：`dotnet build src\GalA11yForge.sln -c Release -warnaserror` → 0 警告 0 错误（11.67s）。
- 测试：`dotnet test src\GalA11yForge.sln -c Release --no-build` → **981/981 通过、0 失败、0 跳过**
  - Core 224、Verify 100、Gui 210、UnityMono 44、Generators 80、Detection 30、Ghidra 72、Cli 39、Il2Cpp 56、Build 82、Renpy 44；
  - 日志：`src/docs/iteration/evidence/final/full-test-suite-0.2.87-fix7.log`。
  - 新增回归：空参数签名被拒、未知 target 示例用证据签名、REPAIR 命令前缀、`%VAR%` 展开、junction 被拒；golden/evidence 已刷新。
- CLI 黑盒（clone 构建 exe，17/17 PASS）：`src/docs/iteration/evidence/tuning-loop-fix7/`（`checks-fix7.txt`）。
- 发布包黑盒（包内 exe，`src/docs/iteration/evidence/tuning-loop-fix7-pkg/`，`checks-fix7-pkg.txt`）：
  - `REPAIR.md` 首条命令以 `& "…forge.exe"` 开头，复制执行不再“找不到命令”，并成功完成 `build --force`（备份到 `<工作区>\backup\generate-edits\<时间戳>`）；
  - 空参数签名 → `exit 2` + `E_PROFILE_INVALID`（含证据完整签名）；按报错示例改完整签名 + `dropPoints` → `plan`/`generate` exit 0；
  - junction 工作区 → `exit 2` `E_PATH_UNSAFE`；`--workspace '%TEMP%\...'` → 展开后真实创建；
  - 生成工程 README 能力表、安装说明文案检查通过。
- 包：`releases/v0.2.87/GalA11yForge-v0.2.87-win-x64.zip` = 129,778,254B，SHA256 `DE4FEDBE4FE37803E850A440C0BC68E6EE538EDBB98F6B4A2811E8CDEDA8C054`（100 条目 / 98 校验对象 / 98/98 逐文件一致）；`app/forge.exe` = `92756640…327D41`，`gui/Forge.Gui.exe` = `07EBDB4A…4AC4FD92`。
- 代码基线：`528b145`（在 `694d471`、`5df696f`、`7e89750` 之上）；工作区已提交、未 push。

## 4. 仍存边界（下一轮候选）

- 没有真人 NVDA/争渡人耳验收；「能听」仍只有日志/loopback 级证据。
- Ren'Py `--force` 全链未在真机跑；IL2CPP 无 Tolk 直读。
- 历史 git 提交里的个人邮箱（用户未拍板是否重写历史）。
- 备份目录只增不清理（未列为问题，但长期会占空间）。

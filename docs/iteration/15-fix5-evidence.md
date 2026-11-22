# 修复轮 5 证据：critic round2 三个问题真机复核（0.2.87）

- 日期：2026-11-22
- 被测发布包：`src/releases/v0.2.87/GalA11yForge-v0.2.87-win-x64.zip`（129,772,453B，SHA256=`7465DC93E18BC1125EFC3D1398A718F0F6EE3F9C23B81CD7D4A0B797DD1FB163`）
- 包内 `app/forge.exe` SHA256=`1A29568E66E44F7A406604CF2A4AFC21CBF9A338182183707A51BD988A756CDD`，`--version` 输出 `GalA11y Demo 0.2.87.0`
- 代码基线：commit `694d471`（round2 收口）+ `5df696f`（提示空格修复）
- 测试基线：`969/969 通过、0 失败、0 跳过`，日志 `src/docs/iteration/evidence/final/full-test-suite-0.2.87-fix5b.log`
- 样本：《五天一夜》副本 `out/iteration-e2e/games/fivedays`（Unity Mono）；工作区 `out/iteration-e2e/ws-fix5`
- 方法：解压最终包到 `tmp/qa3/pkg`，全部用包内 exe 跑；日志在 `src/docs/iteration/evidence/tuning-loop-fix5/logs/`

## 结论

critic round2 的两个 P0 与相关 P1 已用最终发布包复核：

| # | 检查项 | 期望 | 实测 |
|---|---|---|---|
| A | `tuning.json` 重复 `addHooks`（plan 带 `Assembly-CSharp.dll!/` 前缀，tuning 写裸 `Type:Method`） | 拒绝、退出码 2 `E_PROFILE_INVALID`、提示先 dropPoints | **PASS**（07-duplicate-addhooks.log） |
| B | 生成工程里删除文件后再 `build` | 退出码 5 `E_GENERATE_EDITS`，消息点名"缺少/删除"的文件 | **PASS**（09-build-deleted.log：`1 个文件被删除/缺失`、`missingFiles: Hooks/Hook_hook_002.cs`） |
| C | 同上再加 `--force` | 退出码 0；备份目录有 `DELETED-FILES.txt` | **PASS**（10-build-force-deleted.log；`backup/generate-edits/20261122-181345/DELETED-FILES.txt`） |
| D | 坏 csproj 后 `diagnose` | 退出码 5；P0 `generated-project-invalid`；阶段=生成；所有 next/rerun 命令带 `--workspace` | **PASS**（11/12/14 日志 + REPAIR-corrupt.md） |
| E | 未安装补丁时 `verify` | 退出码 3 `E_NOT_INSTALLED`，明确"未安装不等于通过" | **PASS**（15-verify-uninstalled.log） |
| F | 包内自带 `README.md`、Framework 可被自动发现 | 是 | **PASS**（01-version/02-doctor + package_readme=True） |
| G | 基线链 detect/analyze/plan/generate | 全退出码 0 | **PASS**（03–06 日志） |

## 已知残余（如实记录，不影响本轮交付）

1. `diagnose` 在"手改 csproj 后被 build 拦截"的现场给出的是 P0 `generated-project-invalid`（阶段=生成、退出码 5），而不是单独的 `build-blocked` P0；两者都指向"先修生成工程再 build"，对用户指令一致。`build-blocked` 只在"手改未损坏的文件"场景出现。
2. REPAIR.md 里的命令把用户目录写成 `%USERPROFILE%\...`（匿名化红线）：cmd.exe 可展开，PowerShell 需手动替换为字面路径。
3. 仍未有人耳/读屏人耳证据；本证据全是 CLI 级黑盒验证（无人值守）。
4. `backup/generate-edits/` 目前只按时间戳累积，没有自动清理策略。

## 复现命令

```powershell
Expand-Archive -Path src\releases\v0.2.87\GalA11yForge-v0.2.87-win-x64.zip -DestinationPath tmp\qa3\pkg -Force
& tmp\qa3\pkg\app\forge.exe doctor --workspace out\iteration-e2e\ws-fix5
& tmp\qa3\pkg\app\forge.exe detect  --game out\iteration-e2e\games\fivedays --workspace out\iteration-e2e\ws-fix5
& tmp\qa3\pkg\app\forge.exe analyze --game out\iteration-e2e\games\fivedays --workspace out\iteration-e2e\ws-fix5
& tmp\qa3\pkg\app\forge.exe plan    --game out\iteration-e2e\games\fivedays --workspace out\iteration-e2e\ws-fix5
& tmp\qa3\pkg\app\forge.exe generate --game out\iteration-e2e\games\fivedays --workspace out\iteration-e2e\ws-fix5
# 删一个生成文件 -> build（应 exit 5 并点名 missingFiles）-> build --force（应 exit 0 + DELETED-FILES.txt）
# 重复 addHooks 的 tuning.json -> plan（应 exit 2 E_PROFILE_INVALID）
# 把 csproj 改坏 -> diagnose（应 exit 5 + P0 generated-project-invalid + --workspace 命令）
# 未 install 时 verify（应 exit 3 E_NOT_INSTALLED）
```

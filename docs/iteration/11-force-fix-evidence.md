# T21 修复复验证据：`--force` 备份 / generate 闸门 / diagnose 坏 csproj

结论先行（全部为 [实测]，取证 2026-11-22 15:08–15:14，本机）：

- **5 项必做断言全部 PASS**：T14 的 3 个 FAIL 已修 —— `generate --force` 备份到工程树外、`build --force` 不再产生 CS0101、`diagnose` 对坏 csproj 报 P0 `generated-project-invalid` 且 REPAIR.md 有「最小修改面」。
- **新发现 2 个中等问题（不阻塞本卡断言，未改代码，仅记录）**：N-1 repair-brief 的证据文案仍指旧 `03-generate/_edits_backup/` 路径；N-2 REPAIR.md「最小修改面」的 tuning 片段按原文写会 `E_PROFILE_INVALID`（target 用了 plan 展示形式 `Assembly-CSharp.dll!/…`）。
- 回滚/还原到位：`03-generate` 与基线 **28 个文件哈希全部一致**，`tuning.json` 已还原 T14 现场，`build --reuse` 最终 exit 0（指纹 `4e09ba5d…`）。
- 证据目录：`src/docs/iteration/evidence/tuning-loop-fix2/`（logs/01–12、checks-fix2.txt、REPAIR/简报副本、基线哈希、exe-sha256）。

## 被测与环境 [实测]

- 被测：`src/releases/v0.2.87/app/forge.exe`，69,741,848 B，SHA256 `CB4D502297D126241A0AFE60CAE654FB1C3B7FCCC9DE9041F8FE93E1DA9E7806`（与 Lead 给的值一致，见 `evidence/tuning-loop-fix2/exe-sha256.txt`）；`--version` exit 0「GalA11y Demo 0.2.87.0（Gal 无障碍辅助 Demo 快速生成工具）」。
- 现场复用 T14：副本 `out/iteration-e2e/games/fivedays`（Steam《Build》=5omeday，Unity Mono 6000.0.49f1 64 位）+ `out/iteration-e2e/ws-tuning`；`tuning.json` = mainHook `hook-004` / dropPoints `[hook-006]` / addHooks `UIText:DisplayMessageBox`；工程计划指纹 `4e09ba5da46c69919256e99203cfe914f763f85b5308e02127bf0401f25c1207`。
- 约束：未跑 `dotnet build/test`（`forge build` 内部调用 dotnet 属产品行为）；只写副本、工作区与 `src/docs/iteration/evidence/tuning-loop-fix2/`；未写 Steam 原目录 / `%LOCALAPPDATA%` / `D:\DSHWorkSpace`；未 git push、未改代码。

## 逐项断言

| # | 断言 | 结果 | 关键证据 |
|---|---|---|---|
| A1 | `generate --force` 备份到 `<workspace>/backup/generate-edits/<时间戳>/`，含被改文件，`03-generate` 无 `_edits_backup` | **PASS** | `logs/02-generate-force-edited.log:4` EXIT 0、`:5` 2344 ms、`:11` 备份路径 `…/backup/generate-edits/20261122-150801`；备份内 `Hooks/Hook_hook_001.cs` 1,147 B sha256 `2B1B2680…`（=手改后哈希），手改标记可读；`_edits_backup` 递归目录数 0；重新生成后该文件回到基线 `1332A81F…`，27 文件 |
| A2 | `generate` 无 flag 遇手改 → exit 5 + `E_GENERATE_EDITS`，说明 generate 无 `--reuse`、可改用 `build --reuse` | **PASS** | `logs/03-generate-noreuse-edited.log:4` EXIT 5、`:13` 错误原文、`:14`「generate 没有 --reuse 选项…改用 forge build --reuse 或 forge install --reuse…加 --force（会先把被改文件备份到 …backup/generate-edits/20261122-150832/）」、`:17` editedFiles `Hooks/Hook_hook_002.cs` |
| A3 | `build --force` 备份在工程树外、构建成功（无 CS0101）、产物存在 | **PASS** | `logs/04-build-force-edited.log:4` EXIT 0、`:5` 8211 ms、`:11` 备份 `…/backup/generate-edits/20261122-150850`（03-generate 之外）、`:12` 构建完成 `work/build-20261122-070850-060713a8`；备份内 hook_002 1,294 B sha256 `2C80FF5D…`、标记可读；dotnet 日志 `logs/build-force-dotnet.log` 中 CS0101 **0** 次、` error ` **0** 次（仅 56 条 CS8632 警告）；产物 `Fivedays.A11y.dll` 57,344 B |
| A4 | 坏 csproj → `diagnose` exit 5、repair-brief 有 P0 id `generated-project-invalid`、REPAIR.md 有字面「最小修改面」、无台词/CG/用户名泄漏 | **PASS** | `logs/06-diagnose-bad-csproj.log:4` EXIT 5、`:10`「P0 2、P1 1」、`:13` P0 坏 csproj；`repair-brief-diagnose-bad-csproj.json` problems[] 含 `"id":"generated-project-invalid","severity":"P0"`；`REPAIR-diagnose-bad-csproj.md:120`「## 最小修改面」；泄漏检查双文件均为 False（`秘密台词-不应泄漏-12345` / `secret-cg-67890` / `C:\Users\` / `\user\`）；简报 8,910 B、REPAIR.md 7,477 B |
| A5 | `build --reuse` 正常路径仍 exit 0 | **PASS** | `logs/01-build-reuse-baseline.log:4` EXIT 0（7180 ms）、`logs/05-build-reuse-after-force.log:4` EXIT 0（8414 ms）、`logs/12-build-reuse-final.log:4` EXIT 0（11373 ms），三次均「[复用] 计划指纹一致（4e09ba5d…）」 |

补充实测（A1/A4 相关）：`generate --force` 恢复坏工程也走新备份路径 —— `logs/07-generate-force-recover.log:4` EXIT 0、`:11` 备份 `…/backup/generate-edits/20261122-151043`、`:12` 27 文件；恢复后与基线 28 文件哈希全匹配。

## 新增问题（本轮发现，仅记录，未修代码）

- **N-1（中）** repair-brief 的 `generated-project-invalid` 证据文案仍写旧备份路径：`repair-brief-diagnose-bad-csproj.json` 的 `problems[1].evidence[2]` 写「`forge build --force` 重新生成（会先把被改文件备份到 `03-generate/_edits_backup/`，不会直接丢改动）」，与 T19 起实际路径 `<workspace>/backup/generate-edits/<时间戳>/` 不一致 → 按建议去旧路径找不到备份。建议改文案或从常量取路径。
- **N-2（中）** REPAIR.md「最小修改面」的 tuning JSON 片段不可直接运行：片段 target 用 plan 展示形式 `Assembly-CSharp.dll!/UIText:PushButton`、signature 带 `[Assembly-CSharp.dll]` 前缀；按原文写 `games/fivedays/tuning.json` 后 `plan` → `logs/08-plan-repair-snippet.log:4` EXIT 2、`:12` `E_PROFILE_INVALID`「与 plan 中已有补丁点的 Target 重复」；补上 `dropPoints:["hook-006"]` 仍 EXIT 2（`logs/09-plan-repair-snippet-merged.log:4`）；改成 `"target":"UIText:PushButton"` + `"signature":"System.Void UIText::PushButton(System.Boolean isSpace)"` 后 `logs/10-plan-repair-snippet-noprefix.log:4` EXIT 0（新增 1、删除 1）。片段也未含 dropPoints，整体覆盖 tuning.json 时同样会因 hook-006 仍存在而重复。建议按 TuningApplier 要求的 target/signature 形式生成片段，并明确「追加到现有 tuning.json」。
- **N-3（低）**「最小修改面」对 `generated-project-invalid` 只给目标文件与定位（第 3 行第 3 列），未给具体手改/恢复步骤；其证据文案的备份路径错误见 N-1。
- **N-4（低，[推断]）** `<workspace>/backup/generate-edits/` 只按时间戳累积、未见过期清理；多次 `--force` 会持续占空间（本轮 3 个目录各 <2 KB，长期规模待评估）。

## 复现命令（变量示例）

```powershell
$EXE = "<repo>\src\releases\v0.2.87\app\forge.exe"
$GAME = "<repo>\out\iteration-e2e\games\fivedays"
$WS   = "<repo>\out\iteration-e2e\ws-tuning"
& $EXE build   --game $GAME --workspace $WS --reuse    # A5 基线
# A1：手改 03-generate/Hooks/Hook_hook_001.cs 后
& $EXE generate --game $GAME --workspace $WS --force   # 期望 exit 0 + backup/generate-edits/<ts>/
# A2：再手改 Hook_hook_002.cs 后
& $EXE generate --game $GAME --workspace $WS           # 期望 exit 5 + E_GENERATE_EDITS
# A3：同一被改工程
& $EXE build   --game $GAME --workspace $WS --force    # 期望 exit 0，无 CS0101
# A4：把 03-generate/Fivedays.A11y.csproj 首行改坏（去掉行尾 '>'）后
& $EXE diagnose --game $GAME --workspace $WS --speech-log "src/docs/iteration/evidence/tuning-loop-fix2/speech-logs/sample-missing-hook.log"  # 期望 exit 5
```

## 证据文件

`src/docs/iteration/evidence/tuning-loop-fix2/`：`logs/01`–`12-*.log`（run-forge 格式，含 CMD/EXIT/ELAPSED_MS/STDOUT/STDERR）、`logs/build-force-dotnet.log`、`checks-fix2.txt`（断言汇总）、`baseline-generate-sha256.txt`（28 行）、`REPAIR-diagnose-bad-csproj.md`、`repair-brief-diagnose-bad-csproj.json`、`tuning-baseline-backup.json`、`speech-logs/sample-missing-hook.log`、`exe-sha256.txt`。

## 局限

- 单机单样本（Unity Mono / fivedays），未覆盖 IL2CPP、Ren'Py 的 `--force` 与 diagnose 分支；
- 未跑 GUI 与真机安装/回滚（T14 已覆盖副本安装/回滚；本轮只测构建与简报）；
- 被测 exe 由 Lead 构建，本轮未自行构建/测试；发布 zip 仍会再变，故证据只记 exe SHA256；
- N-2 只验证到「片段不可直接用」，未验证「按正确形式修改后」端到端跑通 build（`plan` 已 exit 0）。

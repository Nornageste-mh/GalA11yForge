# T23 修复复验：0.2.87 新 exe（N-1/N-2/N-3）

结论先行（2026-11-22 15:30–15:37 [实测]）：**全部 PASS**。N-1（evidence 文案旧 `_edits_backup` 路径）、N-2（REPAIR.md tuning 片段不可执行）、N-3（坏 csproj 无修法提示）均确认修复；泄漏为零；现场已还原。

被测：`src/releases/v0.2.87/app/forge.exe`，SHA256 `87BDC00EFB38A32F0E427C392642AA2BB9C303A9AC99D75E6EF4B2AA8488C9C6`（69,742,360 B），`--version` exit 0「GalA11y Demo 0.2.87.0（Gal 无障碍辅助 Demo 快速生成工具）」（`logs/01-version.log:4,10`）。

| # | 断言 | 结果 | 关键证据 |
|---|---|---|---|
| A1 | 坏 csproj → diagnose exit 5、P0 `generated-project-invalid`、brief/REPAIR 不含 `_edits_backup`、备份路径为 `<工作区>/backup/generate-edits/<时间戳>/` 形式 | **PASS** | `logs/02-diagnose-bad-csproj.log:4` EXIT 5、`:10` P0 2/P1 1；brief `problems[]` 含 `generated-project-invalid`/P0；文案「备份到 `<工作区>/backup/generate-edits/<时间戳>/`」且非绝对路径（`REPAIR-diagnose-bad-csproj.md:50,126`）；`_edits_backup` 两文件出现 0 次 |
| A2 | REPAIR.md 片段 target 无 `dll!/`、signature 无 `[` 前缀；追加到现有 tuning.json 后 `plan` exit 0 | **PASS** | 片段 3 条（`REPAIR.md:133-142`）：`target=UIText:PushButton, signature=System.Void UIText::PushButton(System.Boolean isSpace)` 等；格式断言 0/0；追加后 `logs/03-plan-with-repair-snippet.log:4` EXIT 0、`:10`「tuning 已应用：主钩子 hook-004、新增 4、删除 1」、9 个补丁点 |
| A3 | REPAIR.md 有「最小修改面」与「改回合法 XML/重新 generate」提示 | **PASS** | `REPAIR.md:120`「## 最小修改面」；`:126`「改回合法 XML；或重新 generate（`forge build --force`…备份到 `<工作区>/backup/generate-edits/<时间戳>/`）」；`:127` 明确「追加…不要整体覆盖」 |
| A4 | 台词/CG/用户名泄漏为零 | **PASS** | REPAIR.md 与 repair-brief.json 双文件四串（`秘密台词-不应泄漏-12345`/`secret-cg-67890`/`C:\Users\`/`\user\`）均 False |
| A5 | 现场还原 | **PASS** | `tuning.json` sha256 与备份一致 `E67F8DC8…`；csproj 恢复（`logs/04-plan-restored.log:4` EXIT 0）；`logs/05-build-reuse-restored.log:4` EXIT 0、`:11` 复用指纹 `4e09ba5d…`；manifest.planFingerprint 仍 `4e09ba5da46c69919256e99203cfe914f763f85b5308e02127bf0401f25c1207`；03-generate 与基线 27/28 文件哈希一致，唯一差异 `generation.json` 的 `metadata.reused` false→true（构建记录，非生成内容） |

片段示例（可直接用）：
```json
{"target":"UIText:PushButton","signature":"System.Void UIText::PushButton(System.Boolean isSpace)"}
```

证据：`src/docs/iteration/evidence/tuning-loop-fix3/`（`logs/01`–`05`、`checks-fix3.txt`、`repair-snippet.json`、REPAIR/brief 副本、`baseline-generate-sha256.txt`、两份现场备份、诱饵语音日志）。

局限：单样本（Unity Mono / fivedays）；未跑 dotnet build/test 与 GUI；未写 Steam/%LOCALAPPDATA%/D:\DSHWorkSpace。

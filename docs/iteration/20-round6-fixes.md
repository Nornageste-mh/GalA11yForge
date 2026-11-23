# 0.2.87 批评轮 6 收口（round6）

日期：2026-11-23
被测包：`releases/v0.2.87`（round5 修复后版本，整包 `66960733…`）
结论：critic round6 **fail**（P1×3、P2×5、P3×1，无 P0、无数据丢失）；本轮已全部修复并重打包。

## 一、round6 发现与处理

| 编号 | 级别 | 问题 | 处理 |
|---|---|---|---|
| R6-09 | P1（按数据安全应视作 P0 级） | `install` → `install --force` 重装 → `verify --rollback` 只“还原 23/删除 0”exit0，游戏目录仍 234 文件；重复回滚把补丁“恢复”回去。根因：`--force` 重装把已装状态当成安装前基线 | `PluginDeployer` 现在合并最初账本：加载旧账本（:531）、复用旧备份原始字节（:859）、`MergePreviousBaseline` 合并条目（:1013）；`--force` 不覆盖 `baseline.json`；已回滚账本早退 `AlreadyClean`。实测 211→234→（force）→rollback **211**（还原 0/删除 23，逐文件哈希 diff=0），二次回滚幂等 |
| R6-01 | P1 | 包内 README 称 signature 不带程序集前缀，实测必须带；报错把含「依据：」散文的整段当“完整签名”；plan.json 无 signature 字段；`)` 后加垃圾仍通过 | `TuningApplier.ExtractCecilSignature` 只取纯 Cecil 签名（跳前缀/散文）；签名比较两边剥 `[程序集] `；`)` 后非空白报 E_PROFILE_INVALID；`plan.json` 每个补丁点新增纯 `signature`；裸签名与带前缀都可用 |
| R6-02 | P1 | 7 个错误场景中 5 个“修正示例”只有 addHooks，原样粘贴与 plan 中 hook-001 重复而失败 | 示例生成改为“撞 plan 点就带 `dropPoints`、全删光给 drop 第一个 hook + add 同 target、重复 addHooks 给可用 drop+add”；7 场景全部原样粘贴→plan exit0（回归测试 + 黑盒双验证） |
| R6-03 | P2 | console 与 repair-brief.json 的 problems 顺序 P1 在 P0 前 | `RepairBriefBuilder` 在 `FinalizeBrief` 前按 P0→P1→P2 稳定排序，三处输出同序（:1901） |
| R6-04 | P2 | exe 改名后 REPAIR 命令前缀退化为裸 `forge` | `DiagnoseCommand.ResolveForgeExecutablePath`：ProcessPath 是非宿主 .exe 即用（不再要求文件名 forge）；可注入重载；定位不到时 REPAIR.md 头部明确提示替换前缀 |
| R6-05 | P2 | 工作区复制后 `generation.json.projectDirectory` 是旧绝对路径，diagnose 静默检查旧路径 | `RepairBriefBuilder.ResolveProjectDirectory` 校验属于当前 WorkspaceRoot 且存在，否则按 `<workspace>/games/<slug>/03-generate` 重算并写 Unverified 说明 |
| R6-06 | P2 | 重复 install 文案建议不存在的 `AllowRedeploy=true` | 文案改为「加 `--force` 重新部署（会归档旧账本，不会删除旧备份）」 |
| R6-07 | P2 | build-missing 的 rerun 一律 `build --reuse`，计划变更后必 E_GENERATE_STALE | 改为普通 `forge build` |
| R6-08 | P3 | `version --json` 仍输出纯文本 | `version`/`--version` 支持 `--json`（单行 JSON：ok/product/productName/version/chineseName），help 同步 |

## 二、验证

- 全解决方案 `dotnet build -c Release -warnaserror`：**0 警告 0 错误**。
- 全量测试：**1014/1014 通过、0 失败、0 跳过**（UnityMono 44、Verify 103、Detection 30、Generators 80、Core 234、Gui 210、Cli 58、Ghidra 72、Il2Cpp 56、Renpy 44、Build 83），日志 `evidence/final/full-test-suite-0.2.87-fix9.log`。
- clone 构建 exe 黑盒：`evidence/tuning-loop-round6/`（30/30 PASS），覆盖 version --json、基线链、plan.json 纯 signature、裸签名通过/尾随垃圾拒绝、7 个错误示例可照抄、坏 csproj→build exit5→diagnose P0 且 P0 在 P1 前、工作区复制后仍报 P0、改名 `forge2.exe` 后 REPAIR 前缀正确、build-missing 的 rerun 不带 --reuse、重复 install 文案、install→force→rollback 回到 211 且逐文件哈希一致、二次回滚幂等。
- 发布包黑盒：`evidence/tuning-loop-round6-pkg/`（17/17 PASS），用包内 `app/forge.exe` + 包内 BepInEx 复跑关键项。

## 三、产物与 SHA

- 代码基线：`2cdb303`（round6 收口）。
- `app/forge.exe` SHA256：`1055A6BD9A211B7AD0765FCC027D5605169092C3F31DE14EC5967F0FE74028A0`（PE 版本 0.2.87.0）。
- `gui/Forge.Gui.exe` SHA256：`07EBDB4AFF337FACEC7ADCA227E6197F0E5DE91EF14EBF76D125362CAAC4FD92`。
- 整包：`GalA11yForge-v0.2.87-win-x64.zip` 129,785,954B，SHA256 `674B0B34C0D7873E9CE2FC212C4C2FCEF0FE8DA8BF30C95AC6CED9E912C735BD`（100 文件条目、98 校验对象、解包自检 98/98）。

## 四、仍然存在的边界

- 仍无真人/盲人佩戴耳机听辨证据；用户口径「AI 自己觉得能用不算、盲人玩家无协助能装能听能玩才算」尚未满足。
- 发布包仍未代码签名（SmartScreen）。
- REPAIR 命令前缀包含构建机用户名，换机复制需按 REPAIR.md 提示替换。
- 备份目录只增不清理；`--force` 归档账本会累积。
- 签名校验是文本级（返回类型+参数类型表），不做完整 Cecil 参数名/泛型解析；`--allow-missing-hook` 示例仍是占位参数表。
- 日语 TTS 仍只有中文/英文音色可选；GUI 未做真人 NVDA/争渡流程复核。

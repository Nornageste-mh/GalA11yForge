# 0.2.87 批评 round7 收口

- 日期：2026-11-23
- 前置：round6 最终包 `674B0B34C0D7873E9CE2FC212C4C2FCEF0FE8DA8BF30C95AC6CED9E912C735BD`（1014 测试）
- 结论：round7 的 1 个 P2、3 个 P3 全部修复；本轮全量 **1072/1072 通过**（含 0.2.88 引擎第一批 1069 基线 + round7 新增 3 例），包内/CLI 级证据 `evidence/tuning-loop-round7/` 15/15 PASS。

## round7 发现与修复

| 编号 | 级别 | 问题 | 修复 |
|---|---|---|---|
| R7-01 | P2 | 复制工作区后 `verify --rollback` 报“backupRoot 疑似篡改”、`install` 报通用“已有部署账本”，形成“先回滚→回滚被拒”死循环 | `Forge.Build/InstallManifestValidation.cs:38-47` 先校验 `workspacePath`，给出“用原工作区/删 `05-deploy/install-manifest.json`/`--force` 接管”同一套诊断；`InstallManifestStore.cs:202-229` 新增 `TryIsRolledBack` 区分“不存在/坏账本/异工作区”；`PluginDeployer.cs:319/544/580`、`OverlayDeployer.cs:274/523` 统一；`--force` 接管提示“不合并旧基线” |
| R7-02 | P3 | 未启动游戏时控制台“未验证 6 项”与报告“跳过 4”不是同一集合 | `Forge.Cli/PipelineCommands.cs` 控制台改为“失败 N 项，跳过 S 项，运行期未验证 U 项”，`pass_with_skips` 文案同口径；verify JSON `data` 增 `skipped`（`SkipCount`）与 `engineInfo`（family/version/evidence） |
| R7-03 | P3 | `{"mainHook":"hook-002"}` 被误报“tuning.json 不是合法 JSON”，透传英文异常，且修正示例用不存在的 `pp-001` | `Forge.Core/Tuning/TuningStore.cs` 改为先 `JsonNode.Parse` 做语法检查（错误带行/列中文），再按形状校验；`mainHook` 允许对象或字符串（字符串等价 `{"pointId":"…"}`）；`dropPoints`/`addHooks` 字段类型错误给中文说明；最小示例改真实 `hook-001` 并注明要替换 |
| R7-04 | P3 | `--allow-missing-hook` 放行的点没有进人工待办，违反“机器搞不定→人工待办” | `Forge.Core/Tuning/TuningApplier.cs`：放行点在 `appliedPlan.ManualTodo` 追加非阻断待办「运行期确认钩子「id」真的挂上」，详情含 `[Hook] 已挂载` 的核对方法 |

## 验证

- 全量构建：`dotnet build src\GalA11yForge.sln -c Release -warnaserror` → 0 警告 0 错误。
- 全量测试：`dotnet test src\GalA11yForge.sln -c Release` → **1072/1072 通过、0 失败、0 跳过**（Core 238、Verify 116、Gui 210、UnityMono 44、Generators 94、Detection 43、Ghidra 72、Cli 58、Il2Cpp 56、Build 97、Renpy 44）。
- CLI/副本证据脚本 `tmp/qa-round7.ps1` → **15/15 PASS**，证据 `evidence/tuning-loop-round7/`：
  - 基线 detect/analyze/plan/generate/install/rollback 全 exit0，回滚后游戏 211/211 文件；
  - `mainHook` 字符串简写 plan exit0；坏 JSON exit2 且消息含“不是合法 JSON（第 1 行，第 19 列）”；`mainHook:5` exit2 且含“必须是对象或字符串，实际是 Number”；
  - `--allow-missing-hook` 放行点置信度 0.5，`plan.json.manualTodo` 出现“运行期确认钩子”待办；
  - verify 控制台同句出现“跳过 4 项，运行期未验证 6 项”，`verify.md` 有对应记录；
  - 复制工作区后 `verify --rollback` 与 `install` 同一 `E_PATH_UNSAFE` 诊断（含账本/当前两路径与三条指引），原工作区回滚仍正常。

## 仍未验证 / 已知边界

- `cmd` 的 `%VAR%` 路径、junction/只读工作区、`--force` 接管双账本：本轮未做真机黑盒（critic round7 亦未验证）。
- 复制工作区场景 `install` 错误码由 5 改为 2（有意，脚本如依赖旧退出码需调整）。
- 回滚基线：`--force` 接管不可读/副本账本时只 warning“不合并旧基线”，回滚恢复到本次部署前状态（安全止损，不是迁移）。
- 0.2.87 包内最终 SHA 与 0.2.88 引擎改动的关系见 `docs/139`；本文件只记录 round7 代码与证据。

## 关联

- 批评报告：`tmp/critic/round7/REPORT.md`（不随仓库分发）
- 证据：`evidence/tuning-loop-round7/checks-round7.json`、`logs/01..12`
- 设计：`docs/18-使用指南-v0.md` §4（tuning 报错与人工待办）

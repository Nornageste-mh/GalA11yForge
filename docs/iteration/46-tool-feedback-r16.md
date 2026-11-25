# 46 · 工具反馈修复（round16）：A1/A2/A3/A4/A5 + B1/B4/B6

## 0. 背景与结论

用户在《SiliconHeart》（Naninovel / Unity IL2CPP / BepInEx 6）上实际交付了一次读屏补丁，并在
`TOOL-FEEDBACK.md` 里指出阻断交付的 5 个 A 类问题和一批 B 类效率问题。本轮把 A 类全部修完，
并顺手完成 B1/B4/B6；A3 在真实 IL2CPP 游戏上又暴露出一个只有真机才看得见的目标归一化缺陷，
一并修掉并用真实游戏只读复验。

结论：**A1/A2/A3/A4/A5 已闭环；B1/B4/B6 已闭环；B2/B3/B5/C 留作下一轮。**
全解决方案 `-warnaserror` 0 警告 0 错误，全量测试 **1546/1546**。

## 1. 逐条修复

| 编号 | 问题 | 修复 | 真实验证 |
| --- | --- | --- | --- |
| A1 | `install --force` 重生成吞掉手工钩子 | 约定 `Hooks/User/**` 为用户文件：重生成不报 `E_GENERATE_EDITS`、不备份、不移动、恢复后随工程编译；新增 `install --reuse-build`，可直接部署最近一次 `work/build-*` | SiliconHeart：放 `Hooks/User/MyCustomHook.cs`，重生成输出 `[保留] 已恢复 1 个用户钩子文件…`，文件仍在；`build --reuse` exit0 |
| A2 | 钩子上限 6，第 7 个静默丢弃 | `maxHooks` 1..32 可配（tuning `maxHooks` → plan.generation → 各阶段继承）；plan/generate 写 `skippedHooks` 逐条 target 与 warning | SiliconHeart `maxHooks=8` → 7 个 Hook 全部生成，`hook_count=7`、`skipped_hooks=0` |
| A3 | 已知但未被 plan 选中的方法不能 addHooks | `BuildKnownMethods`/`NormalizeTargetForCompare`/`CanonicalTargetSpelling` 统一支持 `il2cpp:Assembly!Type::Method(参数)`、`assembly:Assembly.dll!/Type::Method`、`Assembly!Type::Method`、裸 `Type:Method`；IL2CPP 短形式自动升级为生成器要求的全形式；保留用户原文用于 Unity 的 `::`/`:` 方言 | SiliconHeart：短 target `Naninovel.UI.UITextPrinterPanel:set_PrintedText(...)` → plan 自动落成 `Elringus.Naninovel.Runtime.dll!Naninovel.UI.UITextPrinterPanel::set_PrintedText(System.String|value)`，`tuning_001` source=tuning；`Hook_007.cs` 生成 |
| A4 | allowMissingHook 要四个阶段各传一次 | `tuning.json` 顶层 `allowMissingHook` 持久化；写进 `plan.generation`，generate/build/install 从 plan 继承 | Core 测试覆盖 tuning 持久化与 plan 继承；全量绿 |
| A5 | 无 `forge.manifest.json` 的手工工程 `build --reuse` 恒 `E_GENERATE_STALE` | IL2CPP 生成器补写与其它生成器同 schema 的 `forge.manifest.json`（files+sha256，重生成按旧账本清理旧文件、绝不删 `Hooks/User`）；无 manifest 时退化为普通 build 并 warning | SiliconHeart：manifest 2527B/schemaVersion 1/13 文件 sha；`build --reuse` exit0 产出 `siliconheart.il2cpp.a11y.dll`（20992B） |
| B1 | csproj 引用集写死，TMPro/UI 不可用 | interop 存在即无条件引用 `UnityEngine.UI`/`UIModule`/`Unity.TextMeshPro`；`tuning.extraReferences` 经 plan 接线进生成器，裸名/相对/绝对均可，缺失仅构建期 `<Warning>` | SiliconHeart：`extraReferences=["UnityEngine.AssetBundleModule.dll","Missing.Example.dll"]` → csproj 出现两条引用 + `A11yExtraReferenceWarnings` target；TMPro/UI 引用常驻 |
| B4 | 运行期日志不足以自动验收 | 每通道 `[a11y] first-hit`、钩子调用即计数、退出输出 `[a11y] stats dialogue/speaker/choice/total/empty/spoken`（不含台词正文）；`verify` 新增 s-07（stats dialogue>0 → Pass）/s-08、s-09（缺失只 Skip+Unverified） | Verify 153/153、Il2Cpp 70/70 |
| B6 | dumper 退出码不可靠 / doctor 误报 NVDA / 旧 Hook 残留 | 产物有效即成功（note 记录异常退出码）；`doctor` 新增 `nvda-client` 四态（进程/客户端 DLL/路径建议）；残留钩子只报告并给出 CLI 清理补丁建议 | b6 报告 `tmp/toolfeedback-b6/report.md`；定向 12/12 |

## 2. 关键代码位置

- `src/Forge.Core/Tuning/TuningApplier.cs`：A2/A3/A4 + `IsIl2CppPlanTarget`
- `src/Forge.Cli/PipelineCommands.cs`：`BuildKnownMethods` / `NormalizeKnownTargetSource`
- `src/Forge.Adapters.Il2Cpp/Internal/Il2CppGenerator.cs`：manifest、maxHooks、extraReferences 接线
- `src/Forge.Adapters.Il2Cpp/Internal/Il2CppTemplates.cs`：无条件 UI/TMP 引用、extraReferences（含 warning target）
- `src/Forge.Core/Models/PlanGenerationSettings.cs`：`MaxHooks/AllowMissingHook/ExtraReferences`
- `src/Forge.Build/GenerationReuse.cs`：`Hooks/User` 豁免、无 manifest 退化
- `src/Forge.Generators/Templates/*/A11yRuntime.cs`：first-hit / stats
- `src/Forge.Verify`：s-07/s-08/s-09

## 3. 验证证据

- 全量：`-warnaserror` 0/0；**1546/1546**（Core 366、Cli 218、Verify 153、Detection 66、Gui 258、Generators 112、Ghidra 72、UnityMono 52、Il2Cpp 70、Renpy 69、Build 110）。
- SiliconHeart 只读：detect `unity_il2cpp` 0.95/2021.3.15f1；analyze 40 候选；plan 7 点（含 tuning_001）；
  generate 14 文件 + manifest（hook_count=7、max_hooks=8、skipped=0）；`Hooks/User` 保留；`build --reuse` exit0。
- 手改守卫：改 `Hooks/Hook_001.cs` 后 `generate` → exit5 `E_GENERATE_EDITS`，suggestion 明示 `Hooks/User/` 与 `--force`；
  `generate --force` → 备份 `backup/generate-edits/20261125-132432`、14 文件、用户钩子保留。
- 证据目录：`docs/iteration/evidence/tool-feedback-r16/`（plan/csproj/manifest/build 日志/守卫输出）。

## 4. 边界与未验证

- `Hooks/User/**` 目前按“目录约定”豁免，不是逐文件账本；若用户把生成文件复制进该目录，工具不会清理。
- `install --reuse-build` 的证据来自单元测试 + build 产物存在；本轮未在真实游戏目录上执行 install（避免写 Steam 原目录）。
- A3 的 IL2CPP 短形式升级依赖 analyze 证据里的 Source 形式（`il2cpp:Assembly!Type::Method`）；其它引擎若给出别的前缀需补归一化。
- B1 的 `UnityEngine.AssetBundleModule.dll` 引用验证只确认 csproj 文本与 MSBuild target；缺失引用会构建期 warning，不阻断。
- B4 的 stats 需要新生成工程（旧工程没有 first-hit/stats 行）；缺 stats 只 Skip+Unverified，不假装通过。

## 5. 下一轮

- B2 `forge_probe`：candidates 运行期命中探测（只记日志不朗读）。
- B3 语义钩子模板：Naninovel/Utage/Fungus/TMP 的说话人与选项入口。
- B5 `verify --interactive`：启动/点击/抓日志的自动化（或 Tolk 输出回环自检）。
- B6③ 生成器侧清理残留 `Hooks/Hook_00N.cs`（报告已给 CLI 最小补丁）。
- C：`forge_status`、`forge_run --autopilot`、manualTodo 可执行骨架。

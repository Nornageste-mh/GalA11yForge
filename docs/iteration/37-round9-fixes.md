# 0.2.89 批评 round9 收口（最终修复轮）

- 日期：2026-11-24
- 批评轮：round9（第十个对话历史干净的子代理；被测包 0A573D2D）
- 判决：**conditional_pass**，P0=0、P1=0、P2×8、P3×7
- 处理结果：P2-1..P2-8 与 P3-1/P3-3/P3-4 全部修复；P3-2/5/6/7 记录为已知限制
- 回归：本机全量 **1235/1235 通过、0 失败 0 跳过**（`-warnaserror` 0 警告 0 错误）
- 最终包：`GalA11yForge-v0.2.89-win-x64.zip` 129,972,976B，SHA256 `8B1D0331A3F5DF31BD31F2E13598F52B52999B9B5D3CA65508B3181C8D32EFB4`（102 entries/101 文件/99 校验对象/0 bad）

## 1. round9 指出的问题与修复

| 编号 | 问题 | 修复 |
|---|---|---|
| P2-1 | `docs/iteration/evidence/tyrano-e2e/fix-task57/` 被多份文档引用但未入仓 | 36 个原始日志入 clone 仓库；docs/141、07、34、TEST-SUMMARY 的引用可复核 |
| P2-2 | E2E 数字矛盾（107/107 vs 102/102） | 统一为 **107/107（正向 83、反向 24）**；docs/18、README、docs/28、docs/33 残留清零 |
| P2-3 | 文档称 tools help 未同步（实际已同步） | 改为“help 已同步 list/install/prune 与 --yes/--from/--apply；子命令专属 help 待补（P3）” |
| P2-4 | clone 的 docs/34 仍是旧包值 | 用最终包值回填（129,972,976B / 8B1D0331 / 18903AE2 / 1235） |
| P2-5 | tuning 边界写反；JSON 引擎 addHooks 假成功 | 代码：RPG Maker/Tyrano 的 `addHooks` 明确拒绝 `E_PROFILE_INVALID`；文档同步（Unity/IL2CPP/Ren'Py 三字段全支持；JS 引擎只支持 mainHook/dropPoints） |
| P2-6 | `tools prune --apply` 无可删版本时不清理 `.tmp` | 改为始终调用 `ToolPruner.Apply`（清理临时目录）；新增回归 |
| P2-7 | 回滚后 verify.md 的「清理与还原」写“不适用/未比对” | `VerifyReportWriter` 按回滚/安装模式生成真实数字；新增 5 条测试 |
| P2-8 | MV 插件被篡改时 verify 误报“尚未安装” | 安装清单损坏 → `E_ARTIFACT_INVALID`；插件篡改 → `rm-installed` Fail（exit 5）；新增回归 |
| P3-1 | 随包工具加 `--from` 被静默忽略 | bundled + `--from` → exit 2 `E_ARG_INVALID` 并说明原因 |
| P3-3 | `install --rollback --json` 的 command 为空 | `WriteError` 支持 `command` 参数；CLI 前置校验分支传入 |
| P3-4 | prune 字节口径与 plan 不一致 | `bytes = Entry.Intact ? SizeBytes : 0`，与 `DeletableBytes` 一致 |

已知限制（不修，记录）：子命令专属 help（`forge tools --help` 仍打印全局 help）、生成物/verify.md 含本机路径用户名、非 ASCII 游戏目录 slug 退化、`tools list --json` probes 噪音。

## 2. 新增回归测试

- `Forge.Cli.Tests` 93→97（4 条）：MV 插件篡改→exit 5 / Tyrano addHooks→`E_PROFILE_INVALID` / prune 清 `.tmp` / bundled+`--from`→exit 2。
- `Forge.Verify.Tests` 143→148（5 条）：回滚/安装两种模式的「清理与还原」文案。
- 分项：Core 276、Verify 148、Gui 219、UnityMono 44、Generators 111、Detection 58、Ghidra 72、Cli 97、Il2Cpp 56、Build 110、Renpy 44 = 1235。

## 3. 最终包与冒烟

- 包内 `app/forge.exe` SHA256 `18903AE20158E075BF45D061A4C953CCB321D53F5112B7A03B5B698F11941545`（FileVersion/ProductVersion=0.2.89.0）。
- 包内冒烟：`tools list` / `tools install bepinex5`（随包路径）成功、`tools install nope` exit 2 `E_TOOL_MANIFEST`、`install --rollback` exit 2 `E_ARG_INVALID`；Tyrano 合成夹具全链 exit 0、`verify.md` 覆盖段为 TyranoScript 文案（无 BepInEx）、`verify --rollback` 哈希 diff=0。

## 4. 边界（未验证）

- RPG Maker MV/MZ、TyranoScript 均无真实游戏样本：只有合成夹具；**未在浏览器/NVDA 实测 aria-live，无人耳验收**。
- 0.2.87 AI 微调闭环的“真机能装能听”仍需用户本人在真实游戏与读屏软件里走一遍 `docs/iteration/29-blind-acceptance-demo.md`。
- Ghidra 543MB 真实下载与注册表探测未端到端（工具管理只做了离线优先与发现逻辑）。

## 5. 下一步

- critic round10 复审最终包（P0/P1 即失败；P2 清零或明确接受）。
- 0.2.90 计划见 `docs/iteration/36-0.2.90-plan.md`：KKZ v0（复用用户 MIT 代码）→ GameCreator 检测补强/限时 spike → WebGAL 等用户样本；需用户确认真实样本与优先级。

## 6. 追加：批评 round10 收口（0.2.89 最终包前）

- 判决：fail，P0=0、P1=1、P2=4、P3=5（报告 `src/tmp/critic/round10/REPORT.md`）。
- P1：删除 `.gala11y/install-manifest.json` 后 `verify --rollback` 报“已是干净状态”，插件/注册/备份/注入仍在；已加只读残留扫描 + `--force` 接管（MV/Tyrano），普通 verify/install 同状态报 `E_ARTIFACT_INVALID`；回归 2 条。
- P2-1 包内 README 102/102→107/107；P2-2 GUI/CLI 支持 `$env:VAR`（`EnvironmentPathExpansion`）；P2-3 r9/r10 日志入仓、docs/07 D9 死路径修正；P2-4 `release.ps1` 自动保留 README 与 tools 清单。
- P3：docs/33 提交占位、docs/34 现状、Tyrano install 计数、verify 无日志文案已修。
- 回归：CLI 101、Gui 223，全量 **1243/1243**；代码提交 `30baf1e`。
- 最终包：129,975,370B / SHA256 `FB99E48046CB9E18A76D73912918EA0CC360DCEFB4E061A861D093B4E963E530`；`app/forge.exe` `25625B50519F5A03CEEB88F928411DD7C6836F7F8FF9291768F87206E7A6E242`；包内冒烟 14/14 + 19/19 全 PASS（含删账本回滚 exit5/--force 接管、`$env:` 路径；证据 `docs/iteration/evidence/final/package-smoke-0.2.89-r10.txt`）。

## 7. 批评 round11 收口（历史）

- 判决：fail，P0=0、P1=1（RPG Maker 生成物 `README-A11Y.txt`/`uninstall.ps1` 调用不存在的 `forge rollback`）、P2=4、P3=8（`tmp/critic/round11/REPORT.md`）。
- 修复：生成物统一 `forge verify --rollback --game ...`；生成 README 说明生成目录无 `app\`、双击 `uninstall.ps1` 需 `-ForgeExe "<发布包>\app\forge.exe"`；新增真正执行 `uninstall.ps1` 的回归（stub forge 断言命令）；包内 README 证据日志改 r10；TEST-SUMMARY 只保留一个当前最终；账本缺失 vs 损坏分开；去掉 `102/102` 字面旧值；`release.ps1` NOTICE 兼容 `NOTICE.md`；E2E 提示改 `verify --rollback`。
- 安全残留：`--force` 接管留 `*.before-force.bak`（可人工删）；`.gala11y.bak` 被改过时回滚保留并提示，普通 `install` 需 `--force` 归档旧备份。
- 回归：全量 **1244/1244**（Generators 112）；代码提交 `99b5a1c`。
- 最终包：129,976,273B / SHA256 `A6B0E009F9D1F38A6CB51CB25F30789E5DB009864DA962355CDCDC7F5B509DD6`；`app/forge.exe` `CC24A80243CC9D705FA953709E441A892E528BB4DC09B57F8CA8CFB532DC8AAB`；包内 README 378 行。
## 8. 批评 round12 收口（当前最终）

- 判决：fail，P0=0、P1=2、P2=7、P3=3（`tmp/critic/round12/REPORT.md`）。
- P1-1（Tyrano）：注入补 begin/end 标记；生成 `uninstall.ps1` 确认还原后才删备份/账本，认不出注入 exit 非 0；回归真正执行生成卸载脚本。
- P1-2（RPG Maker）：`--reuse` 计划指纹忽略本工具自己的注册项，已安装游戏可继续微调。
- P2：回滚先还原注册再删插件、失败 `E_PARTIAL` 保账本/备份；备份被改显式警告；generation.json 文案；TEST-SUMMARY 唯一当前最终；`docs/iteration/29` 盲测脚本入仓；包内 README 基线行。
- P3（接受）：生成物本机绝对路径；参数解析失败 JSON command 空；历史死链标注。
- 回归：本机全量 **1247/1247**（Cli 104）；`-warnaserror` 0/0；代码提交 `eef3ecf`。
- 最终包：129,978,488B / SHA256 `1A160F35C2C30E551F04794F60AB406FCFB86E6308498DC2C2491E286E92BC1A`；`app/forge.exe` `8D46D320BA687CDA69E12933F3F2B7451D35CAA6C194FECD29A625B119EA7436`。

---

round13/round14 的修复与验证见 docs/iteration/40–44 与 docs/iteration/evidence/final/。


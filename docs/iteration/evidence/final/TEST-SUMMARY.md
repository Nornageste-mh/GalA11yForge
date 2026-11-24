# 全量测试证据（0.2.87.0）
> 说明：本文件按批评轮次追加记录（早期小节保留当时数字与旧包 SHA，属于历史证据）；**当前最终值以文末「0.2.89 批评 round12 收口（当前最终）」一节为准**。


- 命令：D:\dotnet\dotnet.exe test src\GalA11yForge.sln -c Release --no-build
- 时间：2026-11-22（Asia/Shanghai）
- 结果：total=926 passed=926 failed=0 exit=0
- 原始日志：full-test-suite-0.2.87.log（本目录）
- 注：本机 clone 根已放置 Framework/（83 文件，来自 D:\DSHWorkBase\Framework，未入库），UnityMono 两条真实生成测试因此通过。


## 修复轮（T18–T21，2026-11-22 15:00 后）
- 触发：T14 真机证据链发现 generate --force 不备份、build --force 备份被 SDK 通配编译 CS0101、diagnose 识别不了坏 csproj。
- 修复：Core 备份可外部根；CLI generate 闸门 + 备份移出工程树；Verify 新增 P0 generated-project-invalid 与 REPAIR「最小修改面」。
- 复跑：dotnet build src\GalA11yForge.sln -c Release -warnaserror → 0 警告 0 错误（19.1s）；dotnet test … --no-build → **926/926 通过、0 失败、0 跳过**，日志 full-test-suite-0.2.87-fix2.log。

## 修复轮 3（T22，2026-11-22 15:27 后）
- 变更：Verify 修 N-1（repair-brief 证据引用 <工作区>/backup/generate-edits/<时间戳>/）、N-2（「最小修改面」tuning 片段改为 TuningApplier 可直接接受的形式，并补 dropPoints/追加说明）、N-3（坏 csproj 修法提示）。
- 复跑：dotnet build src\GalA11yForge.sln -c Release -warnaserror → 0 警告 0 错误；dotnet test … -c Release → **927/927 通过、0 失败、0 跳过**（Verify 95），日志 full-test-suite-0.2.87-fix3.log。
- 真机复验：docs/iteration/12-fix3-evidence.md，5 项 PASS。


## 修复轮 4（T25–T28，2026-11-22 16:40 后）
- 变更：Verify 假修复/阶段错判/build-failed 证据；Core 删除文件检测、tuning 去重与 drop tuning_*；GUI LiveSetting 自动播报/禁用原因/AutomationId；CLI verify 未安装改 E_NOT_INSTALLED(exit 3)；生成工程模板与发布文档收口。
- 复跑：dotnet build src\GalA11yForge.sln -c Release -warnaserror → 0 警告 0 错误；dotnet test 全解决方案 -c Release → **953/953 通过、0 失败、0 跳过**（Core 204、Verify 98、Gui 210、UnityMono 44、Generators 80、Detection 30、Ghidra 72、Cli 33、Il2Cpp 56、Build 82、Renpy 44），日志 full-test-suite-0.2.87-fix4.log。
- 发布包：app/forge.exe SHA256=632EA238…4EF05、gui/Forge.Gui.exe=D7C6111F…BC893（批评修复后重打）。

## 修复轮 5（critic round2 后，2026-11-22 17:40 后）
- 触发：tmp/critic/round2/REPORT.md（判决 conditional_pass；P0=2：diagnose 命令漏 --workspace、重复 addHooks 未拒绝；P1=4）。
- 变更：Verify 命令统一带 --workspace（Markdown/JSON 同源）、空工作区阶段对齐、no-speech 先 doctor；Core target 归一化后判重、错误示例动态生成；CLI 纯删除 --force 写 DELETED-FILES.txt；docs/18 工作流口径修正。
- 复跑：dotnet build src\GalA11yForge.sln -c Release -warnaserror → 0 警告 0 错误（29.7s）；dotnet test 全解决方案 -c Release → **969/969 通过、0 失败、0 跳过**（Core 216、Verify 99、Gui 210、UnityMono 44、Generators 80、Detection 30、Ghidra 72、Cli 36、Il2Cpp 56、Build 82、Renpy 44），日志 full-test-suite-0.2.87-fix5.log，代码基线 commit 待补（见 docs/139）。

## 修复轮 5b（提示文案修复后，2026-11-22 18:10 后）
- 变更：E_GENERATE_EDITS 提示「生成工程里 1 个文件被删除/缺失」补空格；commit 5df696f。
- 复跑：dotnet build src\GalA11yForge.sln -c Release -warnaserror → 0 警告 0 错误；dotnet test 全解决方案 -c Release → **969/969 通过、0 失败、0 跳过**（分布同修复轮 5），日志 full-test-suite-0.2.87-fix5b.log。
- 最终发布包：129,772,453B，SHA256=7465DC93E18BC1125EFC3D1398A718F0F6EE3F9C23B81CD7D4A0B797DD1FB163；exe SHA256=1A29568E…56CDD；真机复核 docs/iteration/15-fix5-evidence.md。
## 修复轮 6（批评 round3 收口）

- 全量测试：**976/976 通过、0 失败、0 跳过**（本机完整工作区，含 `Framework/`；命令 `dotnet test src\GalA11yForge.sln -c Release`）。
- 分布：Core 221、Verify 99、Gui 210、UnityMono 44、Generators 80、Detection 30、Ghidra 72、Cli 38、Il2Cpp 56、Build 82、Renpy 44。
- 构建：`dotnet build src\GalA11yForge.sln -c Release -warnaserror` → 0 警告 0 错误；日志 `docs/iteration/evidence/final/build-warnaserror-fix6.log`。
- 新增回归：tuning addHooks 存在性校验（5 例）、`--allow-missing-hook`（2 例）、REPAIR 命令 `$env:USERPROFILE`（RepairBriefTests 更新）、生成模板能力表/安装说明（golden/evidence 刷新）。
- 测试日志：`docs/iteration/evidence/final/full-test-suite-0.2.87-fix6.log`。
- 代码基线：commit `7e89750`（在 `694d471`、`5df696f` 之上）。
- CLI 黑盒证据：`docs/iteration/evidence/tuning-loop-fix6/`（`checks-fix6.txt` 全 PASS）。
## 修复轮 7（批评 round4 收口，2026-11-23 09:00 后）

- 触发：`tmp/critic/round4/REPORT.md`（判决 fail；P0=0、P1×2、P2×4）。
- 变更：REPAIR 命令改可执行前缀 `& "…\forge.exe"`；`addHooks.signature` 与 analyze/plan 的完整 Cecil 签名核对（空参数/参数不符报 `E_PROFILE_INVALID`）；工作区拒绝 junction/符号链接（`E_PATH_UNSAFE`）；CLI 路径参数统一 `ExpandEnvironmentVariables`；`%LOCALAPPDATA%` 文案清理（含 GUI 占位符、docs/18）；坏 csproj 的重跑只给 `build --force`；REPAIR「默认 build 会覆盖」文案改为「默认拒绝并保留现场」。
- 复跑：`dotnet build src\GalA11yForge.sln -c Release -warnaserror` → 0 警告 0 错误（11.67s）；`dotnet test src\GalA11yForge.sln -c Release --no-build` → **981/981 通过、0 失败、0 跳过**（Core 224、Verify 100、Gui 210、UnityMono 44、Generators 80、Detection 30、Ghidra 72、Cli 39、Il2Cpp 56、Build 82、Renpy 44）；日志 `full-test-suite-0.2.87-fix7.log`。
- 新增回归：`TuningApplierTests` 2 例（空参数签名被拒、未知 target 示例用证据签名）、`RepairBriefTests` 1 例（命令前缀/两种 shell 说明）+ 坏 csproj 断言更新、`CommandLineParserTests` 1 例（`%VAR%` 展开）、`WorkspacePathSafetyTests` 1 例（junction 被拒）；golden/evidence 已刷新（HookTemplate 注释）。
- 代码基线：commit `528b145`（在 `694d471`、`5df696f`、`7e89750` 之上）。
- 发布包：`releases/v0.2.87/GalA11yForge-v0.2.87-win-x64.zip` = 129,778,254B、SHA256 `DE4FEDBE4FE37803E850A440C0BC68E6EE538EDBB98F6B4A2811E8CDEDA8C054`；`app/forge.exe` = `9275664086A463AFD7E5423E2EDBC81A98DF847F2A528607D1765DBD3C327D41`，`gui/Forge.Gui.exe` = `07EBDB4AFF337FACEC7ADCA227E6197F0E5DE91EF14EBF76D125362CAAC4FD92`。
- CLI 黑盒证据：`docs/iteration/evidence/tuning-loop-fix7/`（clone exe，17/17 PASS）与 `docs/iteration/evidence/tuning-loop-fix7-pkg/`（发布包 exe；REPAIR 命令可执行并修好坏工程、空参数签名被拒、完整签名被接受、junction 被拒、`%TEMP%` 展开、模板文案 OK）。

## 修复轮 5（critic round5 收口，2026-11-23 11:00 后）

- 触发：`tmp/critic/round5/REPORT.md`（判决 fail；P0=0、P1×3、P2×7）。
- 变更：`addHooks.target` 大小写严格匹配证据（Ordinal）并报真实写法；签名解析改用 `完整签名（Cecil）：` 标记、签名与证据核对、示例带 dropPoints 可直接照抄；REPAIR cmd 变量映射补全、人读版问题按 P0 优先排序；未定义 `%VAR%` 报参数错误；doctor 改用 `WindowsEnvironmentProbe` 与 verify 同口径；mainHook 无文本参数告警；verify “通过但有跳过项”→ “未完全验证（跳过不等于通过）”；docs/18 与发布 README 口径统一。
- 复跑：`dotnet build src\GalA11yForge.sln -c Release -warnaserror` → 0 警告 0 错误；`dotnet test src\GalA11yForge.sln -c Release --no-build` → **987/987 通过、0 失败、0 跳过**（Core 229、Verify 100、Gui 210、UnityMono 44、Generators 80、Detection 30、Ghidra 72、Cli 40、Il2Cpp 56、Build 82、Renpy 44）；日志 `full-test-suite-0.2.87-fix8.log`。
- 新增回归：大小写绕过拒绝、mainHook 无文本告警、签名错误示例带 dropPoints、`RepairBrief` 命令前缀/排序、`%VAR%` 未定义报错、junction（既有）等。
- CLI 黑盒证据：`docs/iteration/evidence/tuning-loop-round5/`（clone exe，17/17 PASS）。
- 发布包（round5 收口后重打）：`releases/v0.2.87/GalA11yForge-v0.2.87-win-x64.zip` = 129,780,212B、SHA256 `66960733C6E0B53CD3B768445E5C22EB44B5881B67AD889BD80C24D63BCB2015`；`app/forge.exe` = `9CF442324A47372CB44F941A040A061624FA72D34C512479932FAC0DDB393866`，`gui/Forge.Gui.exe` = `07EBDB4AFF337FACEC7ADCA227E6197F0E5DE91EF14EBF76D125362CAAC4FD92`；98 校验对象、100 文件条目、0 bad。
- 代码基线：commit `04ee915`（在 `528b145` 之上）。

## 修复轮 6（2026-11-23，critic round6 收口）

- round6 判决：fail（P0=0、P1×3、P2×5、P3×1）；修复见 `docs/iteration/20-round6-fixes.md`。
- 全量：**1014/1014 通过、0 失败、0 跳过**（UnityMono 44、Verify 103、Detection 30、Generators 80、Core 234、Gui 210、Cli 58、Ghidra 72、Il2Cpp 56、Renpy 44、Build 83）；`-warnaserror` 0 警告 0 错误；日志 `full-test-suite-0.2.87-fix9.log`。
- 新增回归：`--force` 重装后回滚回最初基线、签名纯 Cecil/尾随内容拒绝、7 个错误示例可原样 apply、problems P0 排序、改名 exe 前缀、工作区复制、version --json 等。
- 代码基线 commit `2cdb303`（其上 `54848ab` 为文档）；发布包 `app/forge.exe` `1055A6BD…4028A0`、`gui/Forge.Gui.exe` `07EBDB4A…4AC4FD92`；整包 129,785,954B、SHA256 `674B0B34C0D7873E9CE2FC212C4C2FCEF0FE8DA8BF30C95AC6CED9E912C735BD`。
- 证据：clone 黑盒 `evidence/tuning-loop-round6/`（30/30 PASS）、发布包黑盒 `evidence/tuning-loop-round6-pkg/`（17/17 PASS）。
## 0.2.88 引擎扩展批（2026-11-23）

- 内容：RPG Maker MV/MZ 适配器（检测/分析/规划/生成/构建跳过/安装回滚/verify 4 项）+ CLI/GUI 接线 + 版本号 0.2.88.0。
- 全量：**1088/1088 通过、0 失败、0 跳过**（Core 238、Verify 116、Gui 215、UnityMono 44、Generators 94、Detection 43、Ghidra 72、Cli 69、Il2Cpp 56、Build 97、Renpy 44）；`dotnet build -warnaserror` 0 警告 0 错误。
- 关键文件：`src/Forge.Cli/RpgMakerAdapter.cs`、`src/Forge.Generators/RpgMakerGenerator.cs`、`src/Forge.Build/RpgMakerDeployer.cs`、`src/Forge.Verify/RpgMakerSpeech*.cs`、`src/Forge.Detection/RpgMaker/**`、`src/Forge.Core/Tuning/**`（R7 修复）。
- 边界：无真机 MV/MZ 样本；合成夹具证据待 task-44；未在浏览器/NVDA 实测 aria-live；无人耳。
- 发布包：`releases/v0.2.88/GalA11yForge-v0.2.88-win-x64.zip` = 129,858,634B、SHA256 `1F66EF711D0A5439C38B8648DCFE6A723B0AF19B757B13D54FAC28BC207BB3CE`；`app/forge.exe` = `8955A0C04DFA8DB6A8F9F65F208E6080C3D3E6BFEC70D6619B73A3898BF414D0`、`gui/Forge.Gui.exe` = `425C299D603BED271DBB472CD6B28BABC89D7E2206BB1D0DCED76715E3CDF330`；98 校验对象、100 文件条目、0 bad；代码基线 `9f7be32`。
## 0.2.89 引擎扩展批 + 工具管理（2026-11-23）

- 全量：**1226/1226 通过，0 失败，0 跳过**（Core 276、Verify 143、Gui 219、UnityMono 44、Generators 111、Detection 58、Ghidra 72、Cli 93、Il2Cpp 56、Build 110、Renpy 44）；构建 `-warnaserror` 0 警告 0 错误。
- 代码基线 commit `d1e878e`（0.2.89：TyranoScript 适配 + forge tools MVP + 版本 0.2.89.0）。
- 发布包：`releases/v0.2.89/GalA11yForge-v0.2.89-win-x64.zip` = 129,970,109B、SHA256 `0A573D2D69BB497FC8900EF0483EC836FE22666E7B755D9BE71976C4FDA18E45`；`app/forge.exe` = `C93FDA33EBF559D1994A114679F64BC487CFFCD8F537C874CCBFBABB15B51178`、`gui/Forge.Gui.exe` = `E0BB2B3F5C471917C11BBB0143D98A4AE63CBEE5CAD583712E9093BEDBF719BA`、`app/Fingerprints/engine-fingerprints.json` = `7AF2342769D77A5B1E2178147A1CBF616A6148BFCFE6BB53093C174780857BA0`；102 entries、101 文件、99 校验对象、0 bad；包内含 `tools/tools-manifest.json`。
- 证据：Tyrano E2E `docs/iteration/evidence/tyrano-e2e/fix-task57/`（107/107）、RPG Maker `docs/iteration/evidence/rpgmaker-e2e/fix-task53/`（119/119）、round7 `docs/iteration/evidence/tuning-loop-round7/`（15/15）。
- 边界：Tyrano/RPG Maker 均无真机、未在浏览器/NW.js/NVDA 实测 aria-live、无人耳；`forge tools install` 的 Ghidra 真实下载未端到端。

## 0.2.89 批评 round8 收口（历史）

- 全量：**1226/1226 通过，0 失败，0 跳过**（Core 276、Verify 143、Gui 219、UnityMono 44、Generators 111、Detection 58、Ghidra 72、Cli 93、Il2Cpp 56、Build 110、Renpy 44）；构建 `-warnaserror` 0 警告 0 错误。
- 日志：`docs/iteration/evidence/final/full-test-suite-0.2.89-r8.log`、`build-warnaserror-0.2.89-r8.log`。
- round8 修复：tools install 随包资产路径与 list 口径统一（ExtraCandidates）、未知 id → exit2 `E_TOOL_MANIFEST`；`install --rollback` → exit2 `E_ARG_INVALID` 并提示 `verify --rollback`；JS 引擎 verify.md 覆盖段按引擎动态生成；`tools prune` 0 字节显示 `0 B`；help/选项补齐；证据与 21/22/23/27/28/30/31/33/34 文档入仓；docs/07 D1–D15、E1–E8、F1–F11 证据列补齐。
- 复跑后最终包 SHA 以 `releases/v0.2.89/` 与 docs/141 为准（本轮发布重建后回填）。
## 0.2.89 批评 round9 收口（历史）

- 全量：**1235/1235 通过，0 失败，0 跳过**（Core 276、Verify 148、Gui 219、UnityMono 44、Generators 111、Detection 58、Ghidra 72、Cli 97、Il2Cpp 56、Build 110、Renpy 44）；构建 `-warnaserror` 0 警告 0 错误。
- 日志：`docs/iteration/evidence/final/full-test-suite-0.2.89-r9.log`、`build-warnaserror-0.2.89-r9.log`。
- 代码基线 commit `8766133`（round9 收口）；发布包：`releases/v0.2.89/GalA11yForge-v0.2.89-win-x64.zip` = 129,972,976B、SHA256 `8B1D0331A3F5DF31BD31F2E13598F52B52999B9B5D3CA65508B3181C8D32EFB4`；`app/forge.exe` = `18903AE20158E075BF45D061A4C953CCB321D53F5112B7A03B5B698F11941545`；102 entries/101 文件/99 校验对象/0 bad；包内 README 与 `tools/tools-manifest.json` 均在。
- round9 修复：tools 安装路径/未知 id/bundled+--from、install --rollback 拒绝、prune 清 `.tmp`、MV 篡改错误分类、JSON/DOM 引擎 addHooks 拒绝、verify.md 清理段真实数字、证据与 docs/07 证据列补齐。
- 边界：Tyrano/RPG Maker 仅合成夹具、无真机、未浏览器/NVDA 实测 aria-live、无人耳；Ghidra 真实下载未端到端。

## 0.2.89 批评 round10 收口（历史）

- 全量：**1243/1243 通过，0 失败，0 跳过**（Core 276、Verify 148、Gui 223、UnityMono 44、Generators 111、Detection 58、Ghidra 72、Cli 101、Il2Cpp 56、Build 110、Renpy 44）；构建 `-warnaserror` 0 警告 0 错误。
- 日志：`docs/iteration/evidence/final/full-test-suite-0.2.89-r10.log`、`build-warnaserror-0.2.89-r10.log`。
- round10 修复：P1 账本缺失时回滚不再假“干净”（残留扫描 + `--force` 接管，MV/Tyrano 回归 2 条）；包内 README 102/102→107/107；GUI/CLI 支持 `$env:VAR`；r9/r10 日志入仓、docs/07 D9 死路径修正；release.ps1 自动保留 README/tools；Tyrano install 计数、verify 无日志文案。
- 发布包与 SHA 以 docs/141 第 5 节和 releases/v0.2.89 为准。

## 0.2.89 批评 round11 收口（历史）

- 全量：**1244/1244 通过，0 失败，0 跳过**（Core 276、Verify 148、Gui 223、UnityMono 44、Generators 112、Detection 58、Ghidra 72、Cli 101、Il2Cpp 56、Build 110、Renpy 44）；构建 `-warnaserror` 0 警告 0 错误。
- 日志：`docs/iteration/evidence/final/full-test-suite-0.2.89-r11.log`、`build-warnaserror-0.2.89-r11.log`。
- round11 修复：P1 RPG Maker 生成物 `README-A11Y.txt`/`uninstall.ps1` 的 `forge rollback` 改为 `forge verify --rollback`，新增真正执行生成 `uninstall.ps1` 的回归测试；P2 包内 README 证据日志指 r10、TEST-SUMMARY 唯一 current-final、账本缺失 vs 损坏表述分开、去掉 102/102 字面旧值；P3 release.ps1 NOTICE 兼容 NOTICE.md、E2E 失败提示改 `verify --rollback`、日期更新。
- 发布包与 SHA 以 docs/141 第 5 节和 `releases/v0.2.89/` 为准。
## 0.2.89 批评 round12 收口（当前最终）

- 审查轮次：critic round12 判 fail（P0=0、P1=2、P2=7、P3=3）；round12 修复见 docs/iteration/37 第 8 节。
- 全量：**1247/1247 通过，0 失败，0 跳过**（Core 276、Verify 148、Gui 223、UnityMono 44、Generators 112、Detection 58、Ghidra 72、Cli 104、Il2Cpp 56、Build 110、Renpy 44）；构建 `-warnaserror` 0 警告 0 错误。
- 日志：`docs/iteration/evidence/final/full-test-suite-0.2.89-r12.log`、`build-warnaserror-0.2.89-r12.log`。
- round12 修复：Tyrano 注入 begin/end 标记 + 生成的 uninstall.ps1 真正还原 index.html、删账本并保留无法识别的备份；RPG Maker `--reuse` 指纹忽略本工具注册项；generation.json 旧 `forge rollback` 文案；账本备份被篡改时 install/rollback 显式警告且不删备份；回滚顺序改为先还原注册文件再删插件，失败不再产生半完成状态；盲测脚本入仓。
- 发布包：129,978,488B / SHA256 `1A160F35C2C30E551F04794F60AB406FCFB86E6308498DC2C2491E286E92BC1A`；`app/forge.exe` `8D46D320BA687CDA69E12933F3F2B7451D35CAA6C194FECD29A625B119EA7436`；包内 README 387 行。

## 0.2.89 round13 / round14（本版最终包）

- round13（源码 `29765cc`）：检测补强 31 引擎/36 规则，3 个真实 unknown 游戏全部转已知；Ren'Py 静态文本 MVP（DDLC 35 rpyc / 10,821 Say 验签）；全量 **1324/1324**；日志 `full-test-suite-0.2.89-r13.log`。
- round14（源码 `33d2358`）：MCP `forge serve` 30705/18 工具 + 真实干预（默认 hook-001 → `forge_override` 改 hook-002 → plan.json isPrimary 变为 hook-002）；工具清单 8 项（新增 il2cppdumper/melonloader）；`forge tools selfcheck` 16 项 + 三处自动自检；GUI「工具与 AI 接口」页签；全量 **1435/1435**；日志 `full-test-suite-0.2.89-r14.log`。
- 最终包：130,090,914B / SHA256 `8D0C4EEABE0172BCCE483FCF2CD1B20EF7268BF6D8AD84266E86ED7EC7A8135E`；`app/forge.exe` `154D8AEDAFAB1167102DA24C57D99478A52566846AA87C957B8710815119B696`；`gui/Forge.Gui.exe` `E32DA224667211A7FC5535B0A499B8451A99EA94D2AAFA76544A6199F324264D`；包内 README 395 行、tools 清单 8 项。

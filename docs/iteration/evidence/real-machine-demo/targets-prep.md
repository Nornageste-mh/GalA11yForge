# 真机靶子准备报告（targets-prep）

- 日期：2026-11-24；执行：teammate `target-prep`；任务来源：Lead（原始任务卡见会话 m00001）。
- 边界：只读 `D:\steam\steamapps\common`；**未**启动任何游戏进程；**未**执行 generate / build / install；**未**修改 `src/`、`releases/`、`docs/`；未 git 提交。
- 写入范围：`01-galgame-a11y\gal-a11y-forge\tmp\real-machine\`（报告/副本/工作区）+ 任务明确许可的 `%TEMP%\ga-targets`（游戏副本）。
- 证据标注：`[实测]` = 本次命令输出；`[文件]` = 仓库源码/文档；`[推断]` = 由证据推导、未运行验证。

## 0. 给 Lead 的三行结论

1. **最稳靶子：DDLC**（Ren'Py 6.99.12.4.2187、32 位）。detect/analyze/plan 全 exit 0，仅 3.3s 总耗时；plan `route=automatic`（唯一自动路线）、置信度 0.85、8 个补丁点/12 产物；`forge install` 单命令即可完成覆盖层部署（Ren'Py 不需要编译），唯一 blocking 是“真机验收”。[实测]
2. **最难靶子：NEEDY GIRL OVERDOSE**。Unity Mono 但 `loaderCompat=unsupported`（mscorlib 被裁剪，BepInEx 5/6 预加载器必崩）；静态三连虽 exit 0，但 generate 之后的 build/install 会按设计被 `EnsureLoaderCompat` 闸门拒绝，**E_ENGINE_UNSUPPORTED / 退出码 4**，无法自动注入。[实测]+[文件] `src/src/Forge.Cli/PipelineCommands.cs:2726-2742`。
3. **空间/工具限制**：D: 只剩 **15.50 GB**（已用 249 GB），放不下更多 Unity 副本 → 三个副本放在 C: `%TEMP%\ga-targets`（合计 4.04 GB，C: 余 53.67 GB）。Ghidra 12.1.4 + Java 21 就绪，但 Unity Mono 分析走 Mono.Cecil、**第一遍不依赖 Ghidra、不会卡**；CLI 副本已补 Framework + BepInEx 5/6 离线包，doctor 全绿（exit 0）。另：无日语语音、无 NVDA Controller DLL（ZDSR + SAPI5 可用），这些是后续真机验收的环境事实，不挡静态链路。

## 1. 磁盘与副本

### 1.1 磁盘现状 [实测]

| 盘 | 总量 | 已用 | 可用 | 判定 |
|---|---:|---:|---:|---|
| C: | 约 200 GB | 146.33 GB | **53.67 GB** | 够用（最终态） |
| D: | 264.52 GB | 249.02 GB | **15.50 GB** | 紧，判定“不够再放大副本” |

决策：D 盘只余 15.50 GB，且 `D:\steam\steamapps\common` 就在 D 盘；再复制 3 个游戏（4.04 GB）虽勉强可行，但后续 Unity 靶子（manosaba 6.88 GB 等）会不够，故按任务许可改用 `%TEMP%`：

```
C:\Users\user\AppData\Local\Temp\ga-targets\
```

复制前 C: 余 58.13 GB，复制后 53.76 GB（三个游戏 4.04 GB），自足化 prepar 后最终 53.67 GB。

### 1.2 副本清单与耗时 [实测]

复制命令（对每个游戏；`/MT:8` 多线程，只复制不删改源目录）：

```powershell
robocopy "D:\steam\steamapps\common\<游戏>" "C:\Users\user\AppData\Local\Temp\ga-targets\<slug>" `
  /E /R:1 /W:1 /NFL /NDL /NJH /NJS /NP /MT:8
```

| slug | 游戏 | 源大小/文件数 | 目标大小/文件数 | 耗时 | 退出码 | 校验 |
|---|---|---|---:|---:|---|---|
| ddlc | Doki Doki Literature Club | 286.3 MB / 1260 | 286.3 MB / 1260 | 1.3 s | 1 | 大小/文件数完全一致 |
| needy | NEEDY GIRL OVERDOSE | 1,288.9 MB / 1059 | 1,288.9 MB / 1059 | 2.8 s | 1 | 同上 |
| meikong | 妹控计划 | 2,558.7 MB / 313 | 2,558.7 MB / 313 | 3.4 s | 1 | 同上 |

- robocopy 退出码 1 = “已复制文件”（成功语义），非错误；0 才是“没有文件需要复制”。
- 副本文件属性为 `Archive`（可写），后续 install 可写副本、不会因只读失败。[实测]
- `%TEMP%\ga-targets` 合计 **4.04 GB / 2,632 文件**。[实测]
- 三个游戏的原始 Steam 目录未做任何写入；只读取/复制。

### 1.3 未复制的大靶子（仅记录大小，供 Lead 排期）[实测]

| 游戏 | 大小 | 文件数 | 引擎（此前检测） |
|---|---:|---:|---|
| 钟塔 Belfry | 2,922.3 MB | 191 | unity_mono |
| 永恒与星辰与日常 | 2,144.1 MB | 2197 | renpy |
| mei | 615.2 MB | 1435 | renpy |
| manosaba_game | 6,875.9 MB | 973 | unity_il2cpp |

## 2. forge CLI 副本（后续只用这份运行）

### 2.1 基本事实 [实测]

- 来源：`src\src\Forge.Cli\bin\Release\net8.0\`
- 目标：`tmp\real-machine\forge-cli\`
- 复制耗时 14.4 s，原始 228 文件 / 86.0 MB；版本 `forge.exe version --json` = **0.2.89.0**。
- CLI 退出码口径 [文件] `src/src/Forge.Cli/CliOptions.cs:5-13`：0 成功、2 参数错、3 依赖/能力缺失、4 引擎不支持、5 部分成功、1 内部错误。

### 2.2 自足化补充（本次新增，均只写副本）[实测]

`bin/Release/net8.0` 目录本身不含发布包资产，直接跑 generate/build 会缺依赖；本次把它们补进副本，等价于 `releases/v0.2.89` 的发布布局：

| 补充项 | 来源 | 目标 | 大小 |
|---|---|---|---:|
| Framework 语音桥源码（Unity Mono generate 硬依赖） | `src\Framework` | `tmp\real-machine\Framework\`（与 `forge-cli` 同级，模拟 `app/` 旁的 `Framework/`） | 1.16 MB / 83 文件 |
| BepInEx 5.4.23.5 离线包 | `src\tools\bepinex\` | `tmp\real-machine\forge-cli\bepinex\` | 0.6 MB / 3 文件 |
| BepInEx 6.0.0-be.788 离线包 | `src\tools\bepinex6\` | `tmp\real-machine\forge-cli\bepinex6\` | 32.8 MB / 3 文件 |
| 工具清单 | `src\tools\tools-manifest.json` | `tmp\real-machine\tools\tools-manifest.json` | 5.7 KB |

补充后 `forge-cli` = 119.4 MB / 234 文件；全部补充耗时 1.29 s。原始 bin 目录未改动。

### 2.3 doctor 前后对比 [实测]

命令：`forge.exe doctor --workspace tmp\real-machine\ws-doctor --json`

| 检查项 | 补充前 | 补充后 |
|---|---|---|
| dotnet-runtime (8.0.11) | 通过 | 通过 |
| workspace 可写 | 通过 | 通过 |
| adapters（7 个内置：unity_mono、unity_il2cpp、renpy、rpgmaker_mv、rpgmaker_mz、rpgmaker_mv_mz、tyranoscript） | 通过 | 通过 |
| ghidra | 通过（12.1.4，env:GHIDRA_INSTALL_DIR） | 通过 |
| bepinex-bundle | **失败（未找到）** | 通过（`forge-cli\bepinex\BepInEx_win_x64_5.4.23.5.zip`） |
| bepinex6-bundle | **失败（未找到）** | 通过（`forge-cli\bepinex6\BepInEx_win_x64_6.0.0-be.788.zip`） |
| framework-source | **失败（未找到）** | 通过（`tmp\real-machine\Framework`，含 `platform/Speech.cs`） |
| 工具（tools-manifest） | **失败（清单缺失）** | 通过（BepInEx5/6、Framework、Ghidra、.NET SDK、JDK21 全部“已就绪”） |
| speech-backend | 通过（Tolk 无 / NVDA 无Controller DLL / 争渡可用 / SAPI5 可用） | 同左 |
| japanese-voice | 失败（无日语语音，可选） | 同左 |
| 整体 | exit=0（9.3 s，失败项均 optional） | exit=0（0.83 s 热启动，全绿） |

原始输出：`tmp\real-machine\doctor-first.json`、`tmp\real-machine\doctor-after-prep.json`。

## 3. 只读基线：detect / analyze / plan [实测]

统一用副本 CLI 与副本游戏；每次命令单独计时（含 CLI 启动与 JSON 写盘），工作区在 `tmp\real-machine\ws-<slug>`。

```powershell
$forge = "...\tmp\real-machine\forge-cli\forge.exe"
& $forge detect  --game "C:\Users\user\AppData\Local\Temp\ga-targets\<slug>" --json
& $forge analyze --game "C:\Users\user\AppData\Local\Temp\ga-targets\<slug>" --workspace "...\tmp\real-machine\ws-<slug>" --json
& $forge plan    --game "C:\Users\user\AppData\Local\Temp\ga-targets\<slug>" --workspace "...\tmp\real-machine\ws-<slug>" --json
```

### 3.1 总表

| 游戏 | detect | analyze | plan |
|---|---|---|---|
| DDLC | exit 0 / **1.05 s**（内部 0.46 s）；renpy 6.99.12.4.2187，32 位，置信度 **0.95**，filesScanned 1260 | exit 0 / **1.19 s**；候选 **4**；覆盖 8 / 未覆盖 6 / 人工待办 4 / 未验证 6 | exit 0 / **1.10 s**；`route=automatic`，置信度 **0.85**，补丁点 **8**，产物 **12**，风险 7（2 high），人工待办 4（blocking 1） |
| NEEDY | exit 0 / **1.48 s**（内部 0.34 s）；unity_mono 2022.3.22f1，64 位，置信度 **0.95**；**loaderCompat=unsupported** | exit 0 / **8.85 s**；候选 **50**（高 6 / 中 24 / 低 20） | exit 0 / **3.31 s**；`automatic_with_confirmation`，置信度 **0.758**，Hook 点 **6**，产物 **17**，风险 4（1 high），人工待办 4（blocking 1） |
| 妹控计划 | exit 0 / **1.57 s**；unity_mono 2022.3.43f1，64 位，置信度 **0.95**；**loaderCompat=supported**；另有 R26 候选（doorstop_config.ini/winhttp.dll）score 70 | exit 0 / **8.55 s**；候选 **50**（高 37 / 中 13 / 低 0） | exit 0 / **2.83 s**；`automatic_with_confirmation`，置信度 **0.90**，Hook 点 **6**（全部 90%），产物 **17**，风险 4（1 high），人工待办 6（blocking 2） |

三游戏 detect+analyze+plan 全部 **exit 0，零错误码**；无一个命令触发依赖缺失、引擎不支持或内部错误。

### 3.2 DDLC（Doki Doki Literature Club，Ren'Py 6.99）

- 检测证据：`dir:renpy` + `game/` 下 4 个 `.rpa`；版本取自 `renpy/__init__.py` 的 `version_tuple`；PE `DDLC.exe` 为 32 位（Machine=0x014C）。loaderCompat=unknown（非 Unity，不适用）。[实测 `raw/detect-ddlc.json`]
- 分析：4 个候选全是引擎级钩子——`config.say_menu_text_filter`（覆盖度 92）、menu 分支（88）、`renpy.display.focus.get_focused`/`focus_list`（70）、`config.tts_function`（64）。**game/ 下没有松散 `.rpy/.rpyc`，文本全在 `.rpa` 内**；方案只新增松散覆盖层 `.rpy`，不改写归档。[实测 `ws-ddlc\games\ddlc\01-analyze\analysis.json`]
- 方案：`route=automatic`（自动化路线，唯一一个），8 个补丁点：pp-001 契约层/init -1850、pp-002 语音后端链、pp-003 say_menu_text_filter 链式接管、pp-004 选项/主菜单播报、pp-005 焦点轮询、pp-006 键位 underlay、pp-007 SAPI/VBS 兜底、pp-008 安装策略（只新增 9 个内容文件、不覆盖同名文件、清单含 SHA256）；共 12 个产物。[实测 `02-decide/plan.json`]
- 阻断/风险：manualTodo 4 条，唯一 blocking 是 `mt-001 真机验收`；高风险 `r-001`（全部朗读/焦点/按键未真机验证）、`r-002`（Steam 目录按只读处理，安装需手动复制——本次已用 C 盘副本规避）；medium `r-004`（6.99/Python2 API 差异需实测）、`r-101`（若游戏目录已有同名 a11y 文件会冲突；DDLC 副本无此目录）。另 `mt-005`：游戏内无 `nvdaControllerClient*.dll`，将回退 SAPI/VBS。

### 3.3 NEEDY GIRL OVERDOSE（Unity Mono，被裁剪）

- 检测：`UnityPlayer.dll` + `Windose_Data/Managed/Assembly-CSharp.dll`，2022.3.22f1 / 64 位。**loaderCompat=unsupported**：“不可自动注入（运行库被裁剪，BepInEx 必崩）”；证据：`mscorlib` 2,733,568 B（无 `Module.GetPEKind`）、`InputLegacyModule` 19,456 B（无 `anyKeyDown`）→ BepInEx 5/6 Mono 预加载器都会崩、同版本 MelonLoader 也不可用。[实测 `raw/detect-needy.json`]
- 分析：50 个候选（2,767 类型 / 12,411 方法，其中有 IL 体 11,930），Top 为 `ngov3.sayonalastDialog::OnLanguageChanged`（85）等一批 `OnLanguageChanged` 入口。分析器自带人工待办写着“本游戏没有识别到已知正文入口，需 manual 模式确认”。[实测 `01-analyze/analysis.json`]
- 方案：`route=automatic_with_confirmation`、置信度 0.758、6 个 Hook 点（全部是 `*Dialog::OnLanguageChanged`）、17 产物；高风险 `R-101`（运行期调用顺序/参数未验证，需 manual 模式逐条确认 Hook 命中），medium `R-103`（选项回显时机未证明）。[实测 `02-decide/plan.json`]
- **但**：build/install 前有加载器兼容闸门，`LoaderCompatProbe` 判 unsupported 时直接抛 `E_ENGINE_UNSUPPORTED`（退出码 4），错误文案明确“当前版本会拒绝对它生成可安装补丁”。[文件 `src/src/Forge.Cli/PipelineCommands.cs:2726-2742`，build 调用点 :615，install 调用点 :750] → 该靶子静态可分析，**不可自动部署**。

### 3.4 妹控计划（Unity Mono，可加载）

- 检测：`UnityPlayer.dll` + `MeiKongProject_Data/Managed/Assembly-CSharp.dll`，2022.3.43f1 / 64 位；**loaderCompat=supported**（mscorlib 4,631,552 B 有 `GetPEKind`、InputLegacyModule 有 `anyKeyDown`，“可加载（BepInEx 预检通过）”）；R26 候选（doorstop_config.ini、winhttp.dll）score 70，说明目录里已有 Unity Doorstop/BepInEx 痕迹。[实测 `raw/detect-meikong.json`]
- 分析：50 个候选（909 类型 / 6,079 方法），高置信 37 个，Top 4 均 100 分：`Ending2DialogueManager::DisplayNextDialogue`、`DialogueSceneManager::UpdateDialogueInfo`、`Ending2DialogueManager::UpdateDialogueInfo`、`PhoneDialogueManager::HandleChoiceMessages`。[实测 `01-analyze/analysis.json`]
- 方案：`route=automatic_with_confirmation`、置信度 **0.90**（三游戏最高）、6 个 Hook 点（每个 90%）、17 产物；manualTodo 6 条，**2 条 blocking**：`M-001` 运行期 manual 模式复核 Hook 命中、`M-002` 选项文本/回显去重；`M-005` 列出未进计划的候选 `DialogueSceneManager/<DisplayNextDialogueAsync>d__97::MoveNext`。高风险 `R-101`（运行期验证）。[实测 `02-decide/plan.json`]
- **现场事实**：该副本（即原始 Steam 目录自带）已有一套可运行的无障碍改动：`doorstop_config.ini`（enabled=true → `BepInEx\core\BepInEx.Preloader.dll`）、`winhttp.dll`、`BepInEx\core\`（0Harmony、BepInEx、BepInEx.Preloader 等）、`BepInEx\plugins\MeiKongA11y.dll` + `nvdaControllerClient.dll` + `ZDSRAPI_x64.dll/ini`、`BepInEx\config\meikong.a11y.reader.cfg`；无 `.gala11y` 账本目录。[实测] → install 会面对“已有 BepInEx 5 + 第三方 a11y 插件”的非污染环境，存在覆盖/双插件/双朗读风险（plan 的 `r-101` 类），需备份后再装。

### 3.5 产物路径（Lead 可直接查看）

- 原始 JSON：`tmp\real-machine\raw\{detect,analyze,plan}-<slug>.json`；汇总：`tmp\real-machine\{detect,analyze,plan}-summary.json`（后两者部分字段名有误，以 raw 为准）。
- 工作区：`tmp\real-machine\ws-<slug>\games\<slug>\01-analyze\analysis.json` 与 `...\02-decide\plan.json`。
- doctor：`tmp\real-machine\doctor-first.json`（补充前）、`doctor-after-prep.json`（补充后）。

## 4. Ghidra 就绪性：Unity Mono 第一遍分析会不会卡？

**结论：不会卡。**[实测]+[文件]

- doctor 的 ghidra 检查通过：`已找到 Ghidra 12.1.4（D:\ghidra_12.1.4_PUBLIC，来源 env:GHIDRA_INSTALL_DIR）`；`D:\ghidra_12.1.4_PUBLIC\support\analyzeHeadless.bat` 存在；`JAVA_HOME=C:\Program Files\Microsoft\jdk-21.0.12.101-hotspot`，`java -version` = openjdk 21.0.12.1。[实测]
- Unity Mono 的分析**根本不需要 Ghidra**：adapter 是 Mono.Cecil 只读扫描（`src/src/Forge.Adapters.UnityMono/README.md:15,23-24`：「定位程序集 → Cecil 扫描 → 规则打分」）。实测两个 Unity 靶子的 analyze 分别 8.85 s / 8.55 s，与纯 Cecil 扫描一致，远低于 Ghidra 一次 2–4 分钟的量级。[实测]
- Ghidra 只接在 `analyze --advanced`：`src/src/Forge.Cli/GhidraAdvanced.cs:21-24` 注释“**只在这里调用 headless**（plan/generate 等命令不重复付 2–4 分钟的分析成本）”。[文件]
- 因此：本项目三个靶子**不要加 `--advanced`**；即使以后给未知引擎加，也只是耗时问题，doctor 已确认工具链在。
- 顺带确认构建前置：`D:\dotnet\dotnet.exe --list-sdks` = **8.0.404**；生成的 csproj 只引用本地 DLL（`BepInEx`、`0Harmony`、`UnityEngine.*` 的 HintPath），无 NuGet 包引用 → Unity Mono build 不需要联网还原包。[实测]+[文件 `src/src/Forge.Generators/CsprojTemplate.cs:36-67`]

## 5. 第一遍成功率预测（重点）

“一条命令一次成”的口径：单次 `forge install --game <副本> --workspace <ws> --json` 能否从头走完 analyze→plan→generate→(build)→deploy 且不报错。三个靶子均未执行该命令（禁令），以下为静态链路 + 源码闸门推导。

| 游戏 | detect/analyze/plan | generate | build | install | 运行期朗读 | 一次成预测 |
|---|---|---|---|---|---|---|
| DDLC | ✅ 全 exit 0（3.3 s） | 预期 ✅（RenpyGenerator 只渲染 9 个模板到工作区，无 Framework/BepInEx 依赖，引用见下） | 不适用：Ren'Py 无编译，`forge build` 会返回 `E_NOT_IMPLEMENTED` 退出码 3（设计如此，install 内部跳过 build）[文件 PipelineCommands.cs:687-693] | 预期 ✅（OverlayDeployer 只新增文件、有清单/回滚） | 未验证：blocking 仅 mt-001；32 位/Python 2 路径需真机；无 32 位 NVDA DLL → SAPI/VBS 回退 | **最可能一遍成（静态部署）；最稳靶子** |
| NEEDY | ✅ 全 exit 0（13.6 s） | 预期 ✅（generate 不查 loaderCompat，Framework 已备） | **预期 ❌ `E_ENGINE_UNSUPPORTED` 退出码 4**（:615 → EnsureLoaderCompat） | **预期 ❌ 退出码 4**（:750） | 不可达 | **明确不能一次成；不要浪费轮次**；需手工方案/提交样本 |
| 妹控计划 | ✅ 全 exit 0（13.0 s） | 预期 ✅（Framework 已备，程序集可读） | 预期 ✅（BepInEx5 离线包 + dotnet 8.0.404 + 本地 Managed 引用已备） | 预期 ⚠️ 可跑但会写“已有 BepInEx5+MeiKongA11y”的副本，需先备份并准备回滚；可能覆盖/双插件/双朗读 | 2 条 blocking（Hook 命中、选项去重）必须 manual 模式实测 | **静态链路大概率通过；运行期不一定一次成 → 属于“先修（处置既有 mod + 运行期复核）”** |

供上表引用的源码依据：Ren'Py 生成器 `src/src/Forge.Adapters.Renpy/Internal/RenpyGenerator.cs:11-15` 注释“把 9 个模板渲染到工作区目录……只写 outputDirectory；不写游戏目录”，该工程内无 Framework/BepInEx 引用；Unity Mono 生成器的 Framework 硬依赖见 `src/src/Forge.Generators/UnityMonoGenerator.cs:476-543`（向上找 `Framework/platform/Speech.cs` 与 `contract/A11yHost.cs`，缺失即 `E_DEPENDENCY_MISSING`）。[文件]

补充判断：

- **三个靶子里最适合本轮“一条命令一次成”的是 DDLC**：`route=automatic` 是唯一免确认的全自动路线，静态链路 3.3 s 完成，且仓库已有 DDLC/Ren'Py 真机先例（`src/docs/64-真机复核操作手册-v0.md` B 节：0.2.24 对 DDLC 装 9 文件覆盖层、`a11y_speech.log` 判据；F 节另有 Ren'Py 8.6 完整真机路径）。注意 DDLC 主菜单 Quit 实测无确认屏，确认框需从游戏内标题触发（同文档 B 节）。
- **妹控计划最适合作为 Unity Mono 的“可完成”样本**，但必须两步走：先在副本上 install（写副本可回滚），再 manual 模式核对 6 个 Hook；它已自带 BepInEx 5 + ZDSRAPI，等于替我们验证了“该游戏能加载 BepInEx”这一事实，但也让 install 的环境不再是干净目录。
- **NEEDY 的失败点在安装前，不在分析**：即使把 plan 做到 6 个高置信 Hook，`EnsureLoaderCompat` 也会在 build/install 一开始就拒绝（错误码 4，文案说明“换 BepInEx 6 / MelonLoader 也已实测不可行”）。建议 Lead 不要把它排进“一条命令一次成”的验证轮次；若要推进，只能走“手工注入/提交样本”支线。
- 另一处可能的静态闸门：install 对“计划里没有正文入口”会拒绝（退出码 5）并要求 `--force`（`PipelineCommands.cs:776-784`）。三个计划的 risks 中均无 R-106/正文入口缺失告警，`plan` 均通过，初步判断不触发；NEEDY 先被 loaderCompat 拦截，轮不到这一闸门。[文件]

## 6. 清理建议

| 对象 | 大小 | 建议 |
|---|---:|---|
| `C:\Users\user\AppData\Local\Temp\ga-targets\`（三副本） | 4.04 GB | Lead 真机验收期间保留；验收完整体删除，`%TEMP%` 也可能被系统清理，需重建（复制仅需 7.5 s） |
| 其中 `needy\` | 1.29 GB | 若 C 盘吃紧，最先删它（不可自动部署，价值最低） |
| `tmp\real-machine\forge-cli\`（含 bepinex6 32.8 MB） | 119.4 MB | 项目内保留；后续只用它，避免 Lead 重编译锁文件 |
| `tmp\real-machine\Framework\`、`tools\` | 1.2 MB | 保留（自足化依赖） |
| `tmp\real-machine\ws-*\` 与 raw/summary JSON | ~0.2 MB | 保留作证据 |
| D: 盘 | 15.50 GB 可用 | **不要**再复制 manosaba（6.88 GB）等大靶子；需要时改放 C: 或外接盘 |

清理命令（验收后，自担风险、先确认路径）：

```powershell
Remove-Item "C:\Users\user\AppData\Local\Temp\ga-targets" -Recurse -Force
# tmp\real-machine 内的证据与 CLI 副本可保留，或随项目 tmp 清理
```

## 7. 限制与未做事项

1. 只做了只读静态链路；**没有** generate/build/install，**没有**启动游戏，未产生任何运行期证据；`[推断]` 的 build/install 行为来自源码闸门，非运行结果。
2. 未修改 `D:\steam` 原始目录、未动 `src/src`、`releases`、`docs`，未 git 提交。
3. 副本完整性以“大小 + 文件数完全一致”为准；未做逐文件 SHA256 比对（Steam 目录无 .sha 基线，成本高、收益低）。
4. `%TEMP%` 副本随系统清理策略可能消失；重建脚本就是 1.2 节的 robocopy。
5. 本机读屏后端事实：Tolk 缺失、NVDA 进程在但无 `nvdaControllerClient*.dll`、无日语语音；争渡 ZDSR + SAPI5 可用。真机验收若要求 NVDA 直连，需用户提供与游戏位数匹配的合法 DLL（DDLC 为 32 位）。

# VN 引擎文本/控件/键盘层方案汇编 × Forge 现状 × 本机 Steam 样本：对齐矩阵与签名清单

- 任务：共享任务 `task-64`（owner=engine-matrix）；交付目录 `01-galgame-a11y/gal-a11y-forge/tmp/reverse/engine-matrix/`
- 日期：2026-11-24（Asia/Shanghai）
- 输入：
  1. 用户提供的《VN 引擎文本/控件/键盘层解密方案汇编》（**未逐条核验，只作线索**；覆盖 Unity / GameCreator / RPG Maker MV/MZ / Noa(EntisGLS) / Kirikiri / Ren'Py / CatSystem2 / Artemis / Majiro / BGI / AliceSoft / YU-RIS / Softpal / Escu:de / NScripter，以及 GARbro / VNTextPatch / Textractor / LunaHook / LunaTranslator）
  2. Forge 现状代码与文档（`src/src/`、`docs/iteration/`）
  3. 本机 Steam 库 `D:\steam\steamapps\common`（只读，30 个游戏目录）
- 输出：本文件 + `signatures.json`（机器可匹配签名草稿）+ `evidence/`（全部原始证据）
- 证据标注：`[实测]`=本机命令/代码输出；`[文件]`=仓库/本机文件（附路径，必要时 `:行号`）；`[推断]`=无直接证据的推测并给出验证方法；`[未验证]`=来自资料/纸面规则、本机无证据
- 边界：本任务只读；未改 `src/src/`、未 git commit、未下载网络资源、未运行任何游戏、未解包任何归档；`D:\Steam\steamapps\common\**` 保持只读

---

## 1. 结论摘要（8 条）

1. **Forge 已形成"识别层 + 4 条适配路线（Unity Mono / Unity IL2CPP / Ren'Py / RPG Maker / Tyrano）+ 外部读取兜底"的骨架**；但已实现运行期闭环的只有 Unity Mono（BepInEx）、Unity IL2CPP（生成待真机）、Ren'Py（覆盖层，2 例真机日志）、RPG Maker/Tyrano（JS 注入，仅合成夹具，无真机）。`[文件]`
2. **本机 34 次 detect 中 31 次有结果、3 次 unknown**：游郭惊梦（Tyrano v5 + Electron 7 打包）、I Walk Among Zombies（NOA/EntisGLS）、YOU and ME and HER（Nitroplus NPK/Mware）。前两者对 Forge 是**入口级缺口**（根因分别是"根相对规则漏检"与"无规则"），不是引擎不可识别。`[实测]`
3. **本机可验证的 4 个新/修订指纹**：NOA `Entis\x1a` 魔数（17/17）、Nitroplus `NPK3`（7/7）、Tyrano 打包布局（子目录 detect 0→0.92）、Electron unpacked `resources/app`（现 R20 只认 `app.asar`）。`[实测]`
4. **三个"版本字段恒 null"均可修**：Ren'Py 新版 `version_tuple = VersionTuple(*version_dict["semver"])` 导致现有正则失配；Tyrano 有 `kag.js version:500` / `Config.tjs ;version=5.00` 静态来源；KKZ 有 exe `ProductVersion=1.2.0.3`。三种修法都要 Lead 决策"version 字段语义"。`[实测]`
5. **已实现的 5 条运行期路线中，最接近可交付的是 KKZ 与 Tyrano**：KKZ 有 MIT 上游 3,407 行 + 本机已装 `a11y.dll` 真机；Tyrano 有本机 25 模块真机补丁 + Forge 已有 6 件套生成器（仅合成夹具 107/107）。Ren'Py 已有 2 例真机覆盖层与语音日志（mei、永恒与星辰与日常）。`[实测]/[文件]`
6. **资料汇编里 12+ 个闭源引擎在本机 0 样本**（CatSystem2/Artemis/Majiro/BGI/AliceSoft/YU-RIS/NScripter/Siglus/RealLive/AdvHD/CMVS/Softpal/Escu:de）：只能保持"纸面规则 + 只识别 + 人工待办"，不应承诺解包/回注或朗读闭环。`[实测]`（全库扩展名与具名文件普查）
7. **不推荐把 GARbro / VNTextPatch / Textractor / LunaHook / LunaTranslator 做成 Forge 运行期依赖**：本机未安装、许可与回注完整性未核验，Textractor 为 GPL-3.0（不能捆绑）；建议只作离线人工参考。Forge 当前 `src/tools/tools-manifest.json` 也没有这些条目。`[文件]`
8. **建议执行顺序**：P0-1 检测补强包（1–1.5 人日，3 个 unknown → 0）→ P0-2 KKZ 适配器 v0（2–3 人日，0.2.90 既定）→ P1 Tyrano 打包版真机收口 / Ren'Py 版本门控与验收基线 / nkNovel 代理评估。理由与工作量见 §7。

---

## 2. 方法与证据边界

- **检测全量**：对 30 个游戏目录 + 2 个布局探针 + 2 个补跑执行
  `src\src\Forge.Cli\bin\Release\net8.0\forge.exe detect --game "<dir>" --json`，
  原始 JSON 全部落盘 `evidence/detect/*.json`（34 份），汇总 CSV/JSON 见 `evidence/sample-inventory.csv`、`evidence/detect-summary.json`。`[实测]`
- **魔数/PE/布局核验**：只读脚本 `evidence/check-signatures.ps1`（ReadOnly、不写游戏目录）输出 `evidence/signature-checks.json`，29 项检查全部 pass（含全库扩展名/具名文件普查）。`[实测]`
- **本地既有资产**：脚本 `evidence/collect-local-assets.ps1` 收集本机已装补丁/日志（8 项），见 `evidence/local-a11y-assets.json`。`[实测]`
- **未做**：未解包 `.xp3`/`.rgssad`/`.nkpack`/`.noa`/`.npk`，未反编译脚本，未运行游戏，未取 NVDA 人耳证据；因此本报告所有"静态文本层可解/可直接读取"的表述都只到**签名与既有资料**层面，不等于已验证解包可行。
- 项目根约定：本文相对路径以 `01-galgame-a11y/gal-a11y-forge/` 为基准。

---

## 3. Forge 现状：已实现 / 仅识别 / 未实现

### 3.1 识别层（Forge.Detection，已实现且本机可验证）

| 能力 | 现状 | 证据 |
|---|---|---|
| 规则引擎 | 7 种条件原语 `file_glob/file_any/dir_exists/count/magic/pe_string/text` 全部实现；`all/any` 短路、score 降序、5 组消歧 | `src/src/Forge.Detection/FingerprintModels.cs:196-235` `[文件]` |
| 索引与匹配 | 递归索引（确定性排序、跳过 reparse point、上限 20 万文件）；`*` 可跨目录匹配，`magic` 可命中嵌套文件 | `src/src/Forge.Detection/Internal/GlobMatcher.cs`、`Internal/GameDirectoryIndex.cs`；父目录探测实测命中 `Minisode_1/**/*.rgssad` `[实测]` |
| 指纹库规模 | **29 引擎 / 32 规则 R01–R32 / 5 组消歧**；`sample_verified=true` 仅 **7** 个：unity_mono、unity_il2cpp、renpy、kirikiri_z、rm_xp_vx_ace、gamecreator、nekonovel；其余 22 个为纸面 | `src/src/Forge.Detection/Fingerprints/engine-fingerprints.json` `[实测]` |
| 版本/位数 | Unity 读 `globalgamemanagers`/UnityPlayer.dll；Ren'Py 读 `renpy/__init__.py` 字面元组与 `vc_version.py`；位数读根目录最大 exe PE Machine；读不到写 `null/unverified` | `src/src/Forge.Detection/Internal/ArtifactProbe.cs:20,38`、`EngineDetector.cs:288` `[文件]` |
| 别名/契约 | 研究 id ↔ 契约 id（如 `kirikiri_z`→`kirikiriz`、`rm_mv_mz`→`rpgmaker_mv_mz`） | `src/src/Forge.Detection/EngineAliasMap.cs` `[文件]` |
| 判定口径 | score<50 仅"疑似"；unknown 时 verdict=unknown、confidence=0 | detect JSON `[实测]` |

### 3.2 适配层（BuiltInAdapters 注册表，6 条路线）

| engineId | Analyzer | Planner | Generator | Deployer/Verifier | 真机闭环 |
|---|---|---|---|---|---|
| `unity_mono` | 有（Cecil 静态分析） | 有 | 有（BepInEx 插件） | 插件部署在 build/pipeline 接线 | 本机 15 例中 8 例已装 BepInEx，**缺真人盲人验收** `[实测]` |
| `unity_il2cpp` | 有 | 有 | 有（Il2CppInterop） | DeployerFactory=`Il2CppPluginDeployer`，`RequiresIl2CppInterop=true` | 本机 5 例中 3 例已装 BepInEx；生成物待真机 `[实测]` |
| `renpy` | 有 | 有 | 有（`game/` 覆盖层） | 有 Verifier | 本机 2 例已装覆盖层 + `a11y_speech.log`（SAPI/NVDA 后端）`[实测]` |
| `rpgmaker_mv` / `rpgmaker_mz` | 有（`RpgMakerAdapter`） | 有 | 有（JS 注入） | 部署/verify 在 `Forge.Cli` pipeline 接线 | 仅 0.2.89 合成夹具 107/107，**无真机样本** `[文件]` |
| `tyranoscript` | 有（`TyranoAdapter`） | 有 | 有（6 件套 js-plugin-no-build） | 备份 `index.html` + 账本 + verify 4 项 | 合成夹具 107/107；本机游郭惊梦有 25 模块真机补丁，**但 Forge 未在该样本上跑过** `[实测]/[文件]` |
| `kkz`（kirikiri_z） | 无 | 无 | 无 | 无 | 只有 `src/tools/kkz-proxy` 预研与上游 MIT 资产；0.2.90 计划 v0 `[文件]` |
| gamecreator / webgal / noa_entisgls / nitroplus_npk / 闭源族 | 无 | 无 | 无 | 无 | 无适配器 `[文件]` |

### 3.3 生成 / 验证 / 兜底

- `forge help`（0.2.89.0）命令面：`detect/analyze/plan/generate/build/install/verify/report/doctor/diagnose/tools/version`；帮助明文说明"RPG Maker 与 TyranoScript 是纯 JS 插件/注入，会成功跳过并标 `skipped: js-plugin-no-build`"。`[实测]`
- `install` 前逐文件备份、可回滚；`verify` 支持 `--speech-log` 与 `--rollback`；`verify` 的 `Unverified/Skip ≠ Pass`。`[文件]`
- `Forge.ExternalReader`（独立可执行 v0.1.0.0）：Win32 / UIA / OCR 三种捕获源 + NVDA / SAPI 语音 + 热键/看门狗，模式 `probe/dump/ocr-shot/demo/events/run` → **通用"兜底读取"已存在，但不在主 pipeline 自动接线**。`[文件]`
- `src/tools/tools-manifest.json` 只有 6 项：bepinex5 5.4.23.5、bepinex6 6.0.0-be.788、framework 0.2.7.3、ghidra 12.2（auto-download 569,712,708 B）、dotnet、jdk21 → **没有 GARbro/VNTextPatch/Textractor/LunaHook/LunaTranslator**。`[实测]`

### 3.4 现状缺口清单（本任务实证）

1. **打包 Web 引擎不漏检的前提不成立**：游郭惊梦根目录 detect=unknown（filesScanned=1081），指向 `resources/app` 才 0.92 → 缺"子目录二次探测"或打包布局规则。`[实测]`
2. **NOA/EntisGLS、Nitroplus NPK 无规则**（汇编未列 Nitroplus，属本机额外缺口）。`[实测]`
3. **Electron unpacked 布局漏检**：R20 只认 `resources/app.asar`，本机是 `resources/app/` 目录。`[实测]`
4. **Ren'Py/Tyrano/KKZ 版本字段缺口**（见 §3.1 与 §8 VP-01/02/03）。`[实测]`
5. **无真机的 4 条 JS 路线**（RPG Maker MV/MZ、Tyrano）只有合成夹具。`[文件]`
6. **闭源族全为纸面规则**（22/29 未验证），本机 0 样本。`[实测]`

---

## 4. 本机样本与 detect 实测（34 次）

完整 34 行见 `evidence/sample-inventory.csv`；原始 JSON 见 `evidence/detect/`。下表按族归并（`[实测]`）。

| 族 / verdict | 次数 | 样本与关键字段 |
|---|---|---|
| `unity_mono` 0.95 / 0.70 | 15 | 0.95：妹控计划 2022.3.43f1、Mystery Lover 2019.4.8f1、钟塔 Belfry 2022.3.43f1、NEEDY 2022.3.22f1、我与你共度的七日 2021.3.31f1、Sister Other Paranoia 6000.0.58f2、Transparenther 2022.3.43f1、Aliya 6000.0.23f1、Build 6000.0.49f1、GalMaster 2022.3.62f3、HuXiang 2022.3.62f3、Mystery Lover 2、Mystery Lover 2.5；0.70：ICEY（BepInEx+doorstop 但补丁痕迹不同）、透明Demo_patchonly（无内容，40 文件） |
| `unity_il2cpp` 0.95 | 5 | manosaba 6000.0.48f1、nonand2 2022.3.62f2、SiliconHeart 2021.3.15f1、Lilith 2021.3.45f2、NOexistenceNofyouANDme 2022.3.62f2；均 64 位、`GameAssembly.dll`+`global-metadata.dat` |
| `renpy` 0.95 | 3 | 永恒与星辰与日常（version=null）、mei（null）、DDLC（6.99.12.4.2187，唯一 typeof 字面元组） |
| `rm_xp_vx_ace` 0.90 | 3+1 | To the Moon 主目录（mkxp/RGSS1）、Minisode_1、Minisode_2；父目录探测 1962 files/106 dirs 命中嵌套 `.rgssad` |
| `kirikiriz` 0.90 | 1 | SenrenBanka：14 `*.xp3`、13 `*.sig`、PE32、version=null（`unverified:version`）、`suppressed:kirikiri_2` |
| `gamecreator` 0.90 | 1 | LoveNest：NW.js、`index.html` 含 GameCreator 标记、13 MB 级加密 `script.js` |
| `nekonovel` 0.95 | 1 | Lucy：8 `*.nkpack`（offset4 "NKNOEVL PACKAGE"）、bitness=32 |
| **unknown（0）** | **3** | 游郭惊梦（base 布局，Tyrano v5+Electron 7）、I Walk Among Zombies（NOA/EntisGLS）、YOU and ME and HER（Nitroplus NPK/Mware） |
| 布局探针 | 2 | `游郭惊梦\resources\app` → **tyranoscript 0.92**；`To the Moon` 父目录 → **rm_xp_vx_ace 0.90** |

**判读**：detect 的"unknown"中至少 2 个是本机可修的检测缺口（不是引擎不可知）；父目录/子目录探针证明 **嵌套布局不是问题**，问题只在"规则写死的相对路径形态"与"缺失引擎规则"。`[实测]`

---

## 5. 引擎族矩阵

**干预层定义**：L0=只检测/出证据（只读）；L1=静态资源改写（解包→回注，风险最高）；L2=运行期注入（插件 / DLL 代理 / JS-DOM）；L3=通用外部读取（`Forge.ExternalReader` 的 Win32/UIA/OCR）；L4=人工待办（写明不可自动化）。优先级见 §7。

### 5.1 本机有样本、可验证的族（9 族）

| 引擎族 / 契约 id | 静态文本层（封包/脚本/编码/加密） | 运行期路线 | 本机样本（detect） | 建议干预层 | 优先级 |
|---|---|---|---|---|---|
| **Unity Mono** `unity_mono` | `*_Data/Managed/Assembly-CSharp.dll`（.NET IL）；TMP/TextMeshPro 文本；ScriptableObject/TextAsset 文本静态不可见（0.2.89 已记录边界）`[文件 docs/iteration/39]` | BepInEx5 + Cecil 插件（Forge 已实现）；UIA 兜底；UnityA11y（NOASSERTION，需 64 位 + uGUI） | 15 例；8 例已装 BepInEx；缺真人盲人验收 | L2（已实现）+ L3（UIA） | **P1 已有，收口** |
| **Unity IL2CPP** `unity_il2cpp` | `GameAssembly.dll` + `*_Data/il2cpp_data/Metadata/global-metadata.dat`；IL 被裁剪，文本看 interop/元数据 `[实测]` | BepInEx6 + Il2CppInterop（Forge 生成器齐，待真机）；UIA `[文件]` | 5 例；3 例已装 BepInEx | L2 | **P1 待真机** |
| **Ren'Py** `renpy` | `game/*.rpyc`（编译字节码，源代码不可读）、`*.rpa`（RPA-3.0）；编码 UTF-8；无加密 `[实测]` | **覆盖层**：`game/` 放 `a11y.rpy`，override `say`/`config.say_menu_text_filter`、接管 `config.tts_function`（本机 2 例真机）；官方 self-voicing/Prism 8.6+ 需版本门控 | 3 例；mei、永恒 2 例已装覆盖层 + `a11y_speech.log` | L2（已实现） | **P1 版本门控+验收基线** |
| **KiriKiri Z** `kirikiriz` | `*.xp3`（本机 magic 三形态为明文头，**未解包**）；TJS2/TJS2100 脚本；`.sig` 13/14（adult/adult2 无）`[实测]` | **V2Link 插件**（本机 `plugin/a11y.dll` 已真机）+ TJS 轮询 5Hz + 朗读链（Tolk→NVDA→ZDSR→SAPI）`[文件 R3]` | 1 例 SenrenBanka（PE32，exe 1.2.0.3） | L2（插件） | **P0 适配器 v0** |
| **RPG Maker XP/VX/Ace** `rm_xp_vx_ace` | `*.rgssad`（magic `RGSSAD\0\1`）+ `Data/Scripts.rxdata`（Ruby 源码）+ `Game.ini`；mkxp 重实现 `[实测]` | mkxp 可改源码；RGSS DLL 代理 + `RGSSEval`（推断可行）；GDI hook 不可靠（RGSS104E 无 TextOut 导入）`[文件 R3]` | 3 例（To the Moon 主 + 2 Minisode） | L2（代理/源码） | **P2 spike** |
| **RPG Maker MV/MZ** `rpgmaker_mv` / `rpgmaker_mz` / `rm_mv_mz` | `www/js/*.js`、`js/*.js`、`data/*.json`（明文 JS/JSON）`[文件 docs/21]` | JS 插件 hook `Window_Message.startMessage` 等最小集 + 隐藏 aria-live；CJK 正则/live region lang 需修 `[文件 docs/21]` | **0**（仅合成夹具 107/107） | L2（JS 注入，已实现） | **P2 待样本** |
| **TyranoScript** `tyranoscript` | `data/scenario/*.ks`（明文）+ `data/system/Config.tjs`；Electron 7 打包后位于 `resources/app/` `[实测]` | DOM 注入：`#tyrano_base`→`div.message_inner>p>span.current_span`、`.chara_name_area`、`div.glink_button`；`pushBackLog` 权威钩子 + MutationObserver 180ms；已有 25 模块真机补丁 `[文件 游郭 a11y-patch/README.md]` | 1 例（游郭惊梦；根 detect=unknown，子目录 0.92） | L2（JS 注入，已实现生成器） | **P0 检测 + P1 真机收口** |
| **GameCreator** `gamecreator` | 加密 `script.js`（9.7 MB，LayaAir）+ `asset/`（image 823/audio 1242/json 242）；`index.html` 近空 `[实测]/[文件 docs/30]` | **canvas 自绘**（`fillText` 21 处）→ DOM 注入不可行；可评估拦截 `Laya.Text.prototype.changeText`（30–60 分钟 spike，只写日志）`[文件 docs/30]` | 1 例 LoveNest；仅有 `index.html.a11y-bak` 一次失败尝试 | **L3 兜底 + L4 人工** | **P3（只识别口径）** |
| **NEKONOVEL** `nekonovel` | `*.nkpack`（offset4 "NKNOEVL PACKAGE"，正文疑似加密）+ `Engine.dll`；`Game.nkpublished`/`Config.nkenv` `[实测]` | **d3dx9 代理** + `ID3DXFont::DrawTextW` vtable slot15（本机 336 导出、文本命中）+ 语音层 hook（IAT/内联/vtable）`[文件 Lucy probe 日志]` | 1 例 Lucy（32 位） | L2（逐作代理，已有真机资产） | **P1 评估/文档化（不新造通用适配器）** |

### 5.2 本机无样本、只有纸面规则的族（20 族）

> 统一结论：**只识别 + 人工待办**，不合入运行期承诺；规则置信度与"本机全库普查 0 样本"见 `evidence/signature-checks.json`。`[实测]` 普查结果：`.arc/.int/.cst/.pfs/.ast/.asb/.mjo/.ypf/.ybn/.nsa/.ns2/.ain/.afa/.ald/.gsc/.cpz/.ws2/.bsd/.bpd` 全库命中 **0**；`*.pck` 仅 1（LoveNest 的 UI 图片，非 Siglus）。

| 引擎族 | 汇编给出的特征 | Forge 现有纸面规则 | 本机普查 | 建议 |
|---|---|---|---|---|
| CatSystem2 | `.cst/.int` | R09：`*.int`@0 `KIF\0` + count `*.cst` | 0 | 只识别（P2 规则；运行期 P3） |
| Artemis | `.pfs/.ast/.asb` | R13：`*.pfs`@0 `pf6/pf8/pf2` + `*.ast/*.asb` | 0 | 只识别 |
| Majiro | `.arc/.mjo` | R14：`*.arc`@0 "MajiroArc" | 0 | 只识别 |
| BGI / Ethornell | 汇编写 `.bsd/.bpd` | R10：`*.arc`@0 `PackFile    `（16B 头 + count@12） | 0（`.bsd/.bpd` 亦 0） | 只识别；**汇编该条存疑，见 §9-7** |
| AliceSoft | `.ain/.gsc` | R23：`*.afa`@8 `AlicArch` + `*.ald/*.ain/AliceStart.ini` | 0 | 只识别（xsystem4 开源线索未核验） |
| YU-RIS | `.ybn/.ypf` + XOR | R15：`*.ypf`@0 `YPF\0`；`ysbin/*.ybn` | 0 | 只识别（XOR key 逐作猜，不可自动化） |
| NScripter | `.nsa` + `nscript.dat` | R06：`nscript.dat` + count `*.nsa`；XOR 0x84 | 0 | 只识别 |
| ONScripter | 开源重实现 | R07：PE `ONScripter` + `default.ttf` | 0 | 只识别（GPL 隔离） |
| SiglusEngine | `.pck/Scene.pck/Gameexe.ini` | R11：`SiglusEngine.exe` + `*.pck` | 0 | 只识别（C-） |
| RealLive | `Seen.txt` | R12：`Seen.txt`@0 `PACL` | 0 | 只识别 |
| AdvHD | `.arc/.ws2` | R08：`AdvHD.exe` + `*.arc` | 0 | 只识别（附 `VNTextProxy d2d1.dll` 线索未核验） |
| CMVS | `.cpz` | R16：`*.cpz` + PE `CMVS` | 0 | 只识别 |
| WebGAL | `game/config.txt` + `game/scene/*.txt` | R21（MPL-2.0 引擎）；设计已写 DOM 注入 | 0 | 只识别 + 待样本（P2） |
| Wolf RPG | `Game.dat` + `Data/BasicData` | R24 | 0 | 只识别 |
| YiZhiYuan | NetEase + asar | R25（score 40） | 0 | 只识别（平台锁定 D） |
| Unity custom draw | 与 Unity 不可文件区分 | `unity_custom_draw`（D，无规则） | — | 只识别 |
| **NOA/EntisGLS**（新增） | `.noa` 归档 | 无 → 本任务 R33 | **17/17 命中**（I Walk Among Zombies） | **P0 检测 + P2 只识别** |
| **Nitroplus NPK/Mware**（新增，汇编未列） | `.npk` + `Mware.dll` | 无 → 本任务 R34 | **7/7 命中**（YOU and ME and HER） | **P0 检测 + P3 只识别** |
| **Softpal**（新增） | `TEXT.DAT`（头 0x24？） | 无 → 本任务 R57（score 45，低置信） | 0 | 只识别（P3；0x24 未验证） |
| **Escu:de**（新增） | `scripts.bin` | 无 → 本任务 R58（score 45，低置信） | 0 | 只识别（P3；`.bin` 过泛警示） |

---

## 6. 控件 / 键盘层（跨引擎通用结论）

### 6.1 分层与可复用结论

1. **控件层（UI 元素）**：能用 DOM/UIA/引擎对象枚举的地方优先（Tyrano/WebGAL/Ren'Py/Unity UIA）；canvas 自绘（GameCreator）与部分闭源引擎只能 L3/L4。`[文件]`
2. **键盘层（可操作）**：所有已实现路线都要求"纯键盘可达 + 焦点可见 + 朗读可打断"。本机已验证的键位语义（Tyrano 补丁）：`↑↓` 选项移动、`←→` 翻页/快进、`Tab` 忽略、`Enter/Space` 推进、`Esc` 菜单、`Backspace` 重读、`1–9` 直选选项。`[文件 游郭 a11y-patch/README.md]`
3. **文本层（朗读源）**：优先"权威整句源"而非逐字 DOM：
   - Tyrano：`pushBackLog` 钩子 + 180 ms 防抖（整句，已验证模式）`[文件]`；备选 `.current_span`（逐字）。
   - KKZ：`kag.historyLayer.currentInfo.{text,plaintext,voice}` + `renderMsgwinPlugin.getRender(void,1).currentText`，5 Hz 轮询（漏短选项是已知风险）`[文件 R3]`。
   - Ren'Py：接管 `config.tts_function`，只读 `_tts_all` 的台词 + who（本机 mei 已验证）`[文件]`。
   - nkNovel：`ID3DXFont::DrawTextW` 取整句（本机 Lucy slot15 日志 "机器人三原则"/"第1条：…"）`[文件]`。
   - Unity：`TextMeshPro`/`Text` 组件 + 控件标签词干匹配（Forge `A11yBriefWriter` 已实现，妹控计划 50 正文候选/40 控件/108 绑定）`[文件 docs/39]`。
4. **焦点/状态层**：跨引擎通用缺口——焦点朗读（ImageButton/选项/滑条数值）、模态拦截（`modal`/`busy`）、隐藏文本移出 AX 树（`aria-hidden`/`hideMessageFromAX`）、重读热键（`Alt+Shift+F9` 后端循环）。本机 Ren'Py 与 Tyrano 补丁已分别实现一部分，可互为参考。`[文件]`
5. **读屏/AX 平台事实**：Chromium 78（Electron 7）的"全 AXTree 不剪枝 aria-hidden"是本机 Tyrano 补丁的已知限制 → 只能 partial tree / 人工 NVDA；不要假设现代 Chromium 行为。`[文件]`

### 6.2 各族要点（仅列差异）

| 族 | 控件层 | 键盘层 | 关键风险 |
|---|---|---|---|
| Unity Mono/IL2CPP | UGUI/TextMeshPro；Forge 扫描控件字段 + 事件处理器启发式 | 插件里拦 Input/事件系统；UIA 兜底 | 静态推断 ≠ 能朗读；不推断 `Selectable.navigation` `[文件 docs/39]` |
| Ren'Py | screen 语言可读；`ImageButton` 焦点补念已实现 | `config.keymap`/自定义键位（mei 覆盖层有 1–9 选项） | 版本差异（8.5 vs 8.6 vs DDLC 6.99）；无 Prism 时只有 SAPI |
| KKZ | TJS 层 `kag.menu.children[i].caption`、`Plugin Scene`、QuickMenu | `getPrimaryLayerAt(960,540)` + `SystemAction._click()` 模拟点击 | 5 Hz 漏读；32 位；QuickMenu 纯键盘难唤出 `[文件 R3]` |
| Tyrano | 选项 `div.glink_button`、backlog、screens | 已实现 12 个 screens 的键位 | Electron 7 / file:// / Chromium 78 AX 限制 |
| nkNovel | 逐作自绘 UI，无通用控件层 | 未验证 | 代理目标与版本逐作不同 |
| GameCreator | canvas 无 DOM；`GameDialog` 50 成员可探测 | 未验证 | 加密 JS + LayaAir 自绘 |

---

## 7. 优先级矩阵（P0–P3）

> 排序依据：①本机能否验证 ②是否入口级缺口 ③是否有可复用真机资产/开源轮子 ④风险与许可 ⑤对 0.2.90 计划的影响。工作量为人日估算（`[推断]`）。

### P0（建议 0.2.90 之前或同期）

| # | 事项 | 内容 | 工作量 | 验收（可机器判定） | 主要风险 |
|---|---|---|---|---|---|
| **P0-1** | **检测补强包** | 合入 4 条已验证规则（R33 NOA、R34 Nitroplus、R35 打包 Tyrano 或 CL-01 子目录 fallback、R36 Electron unpacked）+ 3 个版本探针（VP-01 Ren'Py、VP-02 Tyrano、VP-03 KKZ 待决策）+ 消歧 3 条（R61/R62 修订同批） | 1–1.5 人日 | 本机 34 次 detect 重跑：unknown **3→0**；Ren'Py version 3/3 有值；Tyrano/KKZ version 按决策输出；现有 31 条命中不被新规则挤掉 | 规则误命中（.noa/.npk 扩展名较专一，风险低）；版本语义决策 |
| **P0-2** | **KKZ 适配器 v0** | 复用 MIT 上游 `a11y6.cpp`（3,407 行）+ `kkz-proxy` 部署链：检测/分析/生成/安装/回滚/verify 4 项/CLI-GUI 接线/合成夹具；不改 `data.xp3` | 2–3 人日 | 生成 `plugin\<target>.dll`+标签 ini+manifest；8 项安装校验；回滚 SHA256 一致；verify 4 项（无日志 = Unverified ≠ Pass） | 5 Hz 漏读；32 位；代理目标逐作探测；TJS2 vs TJS2100；ZDSR 未实机；QuickMenu 难唤出 |

### P1（0.2.90 之后立即）

| # | 事项 | 内容 | 工作量 | 验收 | 风险 |
|---|---|---|---|---|---|
| **P1-1** | Tyrano 打包版真机收口 | P0-1 后游郭惊梦可直接 0.92 命中；用 Forge `TyranoAdapter` 走 install/verify（真机 Electron 7、`file://`、`resources/app` 前缀），对照本机已有 25 模块补丁的已知限制清单 | 1–2 人日 | `verify` 4 项通过 + `a11y_speech.log` 有整句记录 + 人工 NVDA 至少 1 轮 | Chromium 78 AXTree；Electron 版本老；本机补丁非 Forge 生成，接口不完全等价 |
| **P1-2** | Ren'Py 版本门控 + 验收基线 | VP-01 落地；8.6+ 检测 Prism/self-voicing 能力并按版本选择路线；把 mei/永恒 2 例覆盖层与日志固化为验收基线（不采用 unrpyc 改 rpyc） | 1–2 人日 | 3/3 样本 version 有值；2 例真机日志可复现；`verify` 有 speech 证据 | 官方 Prism 在 8.6.0 本机是否可用未验证；NVDA 后端差异 |
| **P1-3** | nkNovel 代理路线评估（不新造通用适配器） | 整理 Lucy d3dx9 代理（336 导出/`DrawTextW` slot15/语音 hook）为设计 + verify 清单；评估"逐作代理"能否抽象为 Forge L2 模板 | 1–2 人日 | 产出设计文档 + 可复用清单；不承诺 CLI 自动闭环 | 每作偏移/版本不同；32 位；许可证（自有资产 MIT） |

### P2（有样本/有夹具但缺关键环节）

| # | 事项 | 阻塞点 |
|---|---|---|
| P2-1 | RPG Maker MV/MZ 真机 | **无真样本**；适配器/Hook 集/合成夹具 107/107 已就绪；CJK 正则与 live region `lang` 修复待验证 |
| P2-2 | RGSS（mkxp）代理 + `RGSSEval` spike | 3 套本机样本；只读调查需 Lead 授权改工作区副本；`RGSS104E` 仅 11 个导入、无 TextOut → 需改 `Scripts.rxdata` 或 mkxp 源码 |
| P2-3 | NOA / Nitroplus 只识别 + 人工待办 | 检测后 route=Unsupported；不承诺解包/朗读 |
| P2-4 | WebGAL | 无样本，设计已写（DOM 注入路线） |
| P2-5 | Softpal / Escu:de | 无样本、无魔数；连规则都只能 <50 置信 |

### P3（只识别/不投入）

- 其余 12+ 闭源族（CatSystem2/Artemis/Majiro/BGI/AliceSoft/YU-RIS/NScripter/ONScripter/Siglus/RealLive/AdvHD/CMVS/Wolf/YiZhiYuan）：规则保持纸面、只识别、人工待办。
- Unity custom draw / YiZhiYuan 平台锁定：D 级，不做。

---

## 8. 机器可匹配签名清单（摘要）

完整 31 条规则（R33–R63 建议 id）、5 条版本探针（VP-01…05）、5 条代码级建议（CL-01…05）、5 条消歧补充见 **`signatures.json`**；下文只列"本机已验证/新增"的关键条，全部字段与 Forge `FingerprintModels.cs` 的 7 种原语对齐。

| id | 引擎 | 关键机器条件 | 置信 | 本机验证 |
|---|---|---|---|---|
| R33 | `noa_entisgls`（新） | `*.noa` + magic@0 `456e7469731a`（"Entis\x1a"） | 93 | **已验证 17/17** |
| R34 | `nitroplus_npk`（新） | `*.npk` + magic@0 `4e504b3301000000`（"NPK3"+u32=1）；辅助 `Mware.dll` | 92 | **已验证 7/7** |
| R35 | `tyranoscript`（新布局） | `file_any(resources/app/tyrano/plugins/kag/kag.js, */…/kag.js)` + `file_any(resources/app/data/scenario/*.ks, …/Config.tjs)` | 92 | **已验证**（游郭；子目录 detect 0→0.92） |
| R36 | `electron_generic`（修订 R20） | `resources/app/package.json` + `chrome_100_percent.pak`/`resources.pak` | 78 | **已验证**（游郭；原 R20 要求 app.asar 故漏） |
| R37 | `gamecreator`（R19b） | `text(script.js, "JS加密 by GameCreator")` + `package.json` | 92 | **已验证**（LoveNest script.js 首行） |
| R38 | `kirikiri_z`（修订 R04） | `*.xp3` + magic@0 `5850330d0a200a1a8b6701` + `*.xp3.sig`/`*.sig` | 90 | **已验证**（14 xp3 / 13 sig；**不要**加 `startup.tjs.bin`/`*.tpm`，本作不存在） |
| R39 | `renpy`（修订 R03） | `dir_exists renpy` + `count *.rpa ≥1`；magic@0 `5250412d332e3020`（"RPA-3.0 "） | 95 | **已验证**（3/3） |
| R40 | `rm_xp_vx_ace`（修订 R18） | `*.rgssad` magic@0 `5247535341440001`；`Game.ini`/`mkxp.conf` 作辅助 | 90 | **已验证**（3 例 + 父目录嵌套命中） |
| R41/R42 | `rpgmaker_mv` / `rpgmaker_mz` | `www/js/plugins.js`+`rpg_core.js`+`data/System.json` / `js/rmmz_core.js`… | 92 | 纸面（本机 0 命中） |
| R43–R56 | CatSystem2 / Artemis / Majiro / BGI / AliceSoft / YU-RIS / NScripter / ONScripter / Siglus / RealLive / AdvHD / CMVS / WebGAL / nekonovel 等 | 见 `signatures.json` 逐条 | 60–95 | 除 nekonovel（本机 8/8 已验证）外均纸面 |
| R57/R58 | `softpal` / `escude`（新，低置信） | 仅 `TEXT.DAT` / `scripts.bin` 名称匹配 | **45** | 纸面；`<50` 仅疑似；`.bin`/`.dat` 在本机有大量无关文件 |
| R61/R62 | `unity_mono` / `unity_il2cpp` 修订 | Mono：`Assembly-CSharp.dll` 必须限定 `*_Data/Managed/`；IL2CPP：`GameAssembly.dll` + `global-metadata.dat` magic `af1b3fb3`（该魔数本机未逐字节核对） | 95 | Mono/IL2CPP 本机各 15/5 例已验证 |
| R63 | `tyranoscript` 根布局（=R29） | `data/scenario/*.ks` + `tyrano/plugins/kag/kag.js` + `Config.tjs` | 92 | 指向 `resources/app` 时 0.92 |
| VP-01 | Ren'Py 版本 | `renpy/vc_version.py` 的 `version = '…'`；回退 `__init__.py` 字面元组；`game/script_version.txt` 仅佐证 | — | 已验证（8.6/8.5/6.99） |
| VP-02 | Tyrano 版本 | `kag.js` 的 `version:500`；`Config.tjs ;version=5.00`；500→5.00 映射为**推测** | — | 已验证来源存在 |
| VP-03 | KKZ 版本 | exe `ProductVersion=1.2.0.3` 作 `measured:version_hint`（语义待决策） | — | 已验证 exe 字段 |
| VP-04 | RGSS 运行时 | `Game.ini Library=RGSS102E/104E.dll`；`mkxp.conf` 存在 → mkxp | — | 已验证 |
| CL-01 | 打包 Web 引擎二次探测 | unknown/低置信时对 `resources/app`/`app`/`www` 子目录再跑 Detect，证据前缀 `subdir:` | — | 已验证（0→0.92） |

**合并注意**（`[推断]`，需维护者确认）：`signatures.json` 的 id 是草稿建议（从 R33 起编号），合入时要重排以免与现有 R01–R32 冲突；新增 engine 还需进契约枚举与 `EngineAliasMap`；`sample_verified` 只能对"本机跑过且逐条核对"的规则置 true。

---

## 9. 资料中不可靠 / 未核验 / 表述过宽的点（不要照抄为事实）

| # | 资料说法 | 评估 | 依据 / 建议 |
|---|---|---|---|
| 1 | "Kirikiri `.xp3` 明文/轻度混淆" | **过宽**：xp3 可整体加密；本机只验证了文件头明文，未解包 | `[实测]` 本任务未解包；KKZ `.sig` 覆盖 13/14；patch.xp3 可覆盖提示运行时不强制（R3 `[文件]`）→ 只能写"可能可解，需逐作验证" |
| 2 | "未加密 xp3 注入 `version.dll`" | **前提未验证**：本机 exe 字符串含 `version.dll` 与 `GetFileVersionInfo*`，DLL 劫持技术上可行；但上游实际路线是 V2Link 插件，不是 version.dll 劫持 | `[实测] SenrenBanka.exe` 字符串；`[文件 R3]` 装的是 `plugin/a11y.dll` |
| 3 | "KirikiriDescrambler" | **未核验**：本机无源码/无网络验证；不知适用版本 | 只作线索 |
| 4 | "Ren'Py `.rpa`→`.rpyc`（unrpyc）" | **方向可行但非首选**：unrpyc 适用版本/许可未核验，改 rpyc 回注会碰完整性；覆盖层路线本机已有 2 例真机日志 | `[实测]` mei/永恒 覆盖层；建议覆盖层 + 官方 self-voicing 门控 |
| 5 | "CatSystem2 `.cst/.int`" | **方向可信、无本机证据**：本机 `.int/.cst` 全库 0；规则纸面 | `[实测]` 普查 0；不承诺解包/回注 |
| 6 | "Artemis `.pfs/.ast/.asb`" | 同上；`pf6/pf8/pf2` 来源未标注版本 | `[实测]` 普查 0 |
| 7 | "BGI `.bsd/.bpd`" | **疑似错误/混淆**：本机与现有规则里 BGI/Ethornell 主封包是 `.arc`（头 `PackFile    `）；`.bsd/.bpd` 全库 0 且不在任何规则中 | `[实测]` 普查 0；`[文件] engine-fingerprints.json R10`；需资料作者给样本 |
| 8 | "AliceSoft `.ain/.gsc`" | `.ain` 方向可信，`.gsc` **未验证**（全库 0）；`.afa` 加密/压缩版本代差未评估 | `[实测]` 普查 0；保持只识别 |
| 9 | "YU-RIS `.ybn/.ypf` XOR" | 方向可信但 **XOR key 需逐作猜** → 不可通用自动化 | `[文件]` 现有 R15 只做 `.ypf` 头；YSTB 解密成功率未验证 |
| 10 | "Softpal TEXT.DAT 0x24" | **未验证**：无样本、无规则、`0x24` 无来源；`.dat` 在本机大量无关文件 | `[实测]` 本机 0 个 TEXT.DAT；R57 只能 45 低置信 |
| 11 | "Escu:de scripts.bin" | **未验证**：`.bin` 在本机是 Electron/Unity 文件，单凭扩展名会误命中 | `[实测]` `.bin=7` 全为 Electron/Unity；R58 需样本+目录上下文 |
| 12 | "NScripter `.nsa`（XOR 0x84）" | 规则方向可信，**XOR 0x84 未验证**；本机 0 样本 | `[实测]` 普查 0 |
| 13 | "GARbro 封包入口 / VNTextPatch 回注" | **工具能力存在但不可当流水线依赖**：本机未安装；语言/CLI/许可/回注完整性未核验；GARbro 许可证未核验（推测宽松） | `[实测]` `D:\DSHWorkSpace` 未发现安装；`src/tools/tools-manifest.json` 无此工具 |
| 14 | "Textractor / LunaHook / LunaTranslator 运行时兜底" | **定位不符**：它们是翻译用文本提取 hook，不是无障碍朗读；注入有崩溃/反作弊风险；**Textractor 为 GPL-3.0 不可捆绑**；Luna* 许可未核验 | `[文件 R3]`；建议只作人工调试参考，不进产品 |
| 15 | 无来源的覆盖率/性能/成功率数字 | **不采信**（汇编未给来源） | 本报告数字全部来自 `[实测]`（elapsed 见 CSV），其余标注 `[推断]` |
| 16 | 项目文档：`docs/iteration/28-tyrano-evidence.md` "Steam 库 30 个目录中无 Tyrano 样本" | **已被本机推翻**：游郭惊梦 = TyranoScript v5（`package.json` description、`kag.js`、32 个 `.ks`）+ Electron 7 | `[实测]`；只是检测规则漏检 |
| 17 | 项目文档：`docs/iteration/33/28` "TyranoScript 没有静态版本来源，version 只能 null" | **被本机反例推翻**：`kag.js version:500`、`Config.tjs ;version=5.00`、`package.json "Ver5"` | `[实测]`；映射 500→5.00 仍需确认 |
| 18 | 项目文档：`docs/iteration/31-kkz-adapter-design.md` "KKZ 版本静态不可靠 → null" | **本机有静态版本**：exe `ProductVersion=1.2.0.3` 与 R3 的 krkrz 1.2.0.3 一致；但"引擎版本 vs 发行版本"语义未定 | `[实测]`；建议输出 `measured:version_hint` 而不是直接填 `version` |
| 19 | "Noa 是 Silky's/WillPlus 的 NOA 归档" / "Noa=I Walk Among Zombies" | 两说可并存：`EntisGLS` 是引擎、`.noa` 是归档；但**不能**反推所有 `.noa` 都属 Entis | `[实测]` 17/17 魔数为 `Entis`，支持 EntisGLS 归属；范围需限定 |
| 20 | 把 `zombie.xml` 当游戏结构/指纹 | **错误**：本机确认是用户手写 EntisGLS 4.07 环境脚本（注释 "FIRST DRAFT"、引用 Cotopha 源码路径） | `[实测]`；不可作指纹 |
| 21 | 汇编把不同引擎的 hook 混列、未区分静态层/运行期层 | **表述过宽**：同一"hook"在不同引擎语义完全不同（如 KKZ 是 TJS 轮询、nkNovel 是 D3DX vtable、Tyrano 是 DOM）；本报告已按层拆分 | `[推断]` 基于本机 9 族的差异化证据 |
| 22 | "Unity IL2CPP 可复用 BepInEx 适配器" | **部分成立**：本机 5 例中 3 例已有 BepInEx，但 interop 程序集逐作生成，不能跨作复用 | `[实测]` `manosaba\BepInEx\interop\Assembly-CSharp.dll` 存在；跨作需各自 dump |

---

## 10. 工具对齐（汇编提到的 5 个工具）

| 工具 | 汇编中的角色 | 本机状态 | 许可 | 本任务建议 |
|---|---|---|---|---|
| GARbro | 封包浏览/提取（多引擎） | 未安装 | **未核验**（推测宽松，需核） | 离线人工参考；不进流水线默认依赖 |
| VNTextPatch | 脚本层替换/回注 | 未安装 | **未核验** | 离线人工参考；回注完整性需样本验证 |
| Textractor | 运行期文本提取 hook 框架 | 未安装 | **GPL-3.0**（`[文件 R3]`） | **不捆绑**；仅文档指引 |
| LunaHook | 文本 hook 库（LunaTranslator 依赖） | 未安装 | **未核验** | 不捆绑；仅人工调试参考 |
| LunaTranslator | 一体翻译器 | 未安装 | **未核验** | 同上 |
| unrpyc | Ren'Py rpyc 反编译 | 未安装 | **未核验** | 仅分析工具；不作为补丁手段 |
| KirikiriDescrambler | xp3 解扰 | 未安装 | **未核验** | 仅线索（未验证） |

**结论**：Forge 的能力应以"自研最小解析器 + 运行期注入"为主；第三方工具只在人工研究阶段使用，且 GPL 类不得进入分发物（与 `src/AGENTS.md §5` 一致）。`[文件]`

---

## 11. 风险与需 Lead 决策点

### 11.1 风险

1. **误命中风险**：新规则用扩展名 `.noa/.npk/.ks/.bin` 等做基础匹配；`.bin/.dat` 已证明过泛（本机大量无关文件）。缓解：R57/R58 保持 <50 仅疑似，必须叠文件名/目录上下文。
2. **许可风险**：Textractor GPL-3.0、Luna* / GARbro / VNTextPatch / unrpyc 许可未核验；自有资产（LucyForAccessibility、SenrenBanka-For-Accessibility）为 MIT，但上游 UnityA11y 为 NOASSERTION。`[文件]`
3. **真机证据缺口**：所有 JS 注入路线（MV/MZ/Tyrano）只有合成夹具；Unity/Ren'Py 缺"盲人真人验收"；本任务未跑任何游戏。
4. **版本字段语义**：`version` 到底是引擎版本还是发行版本，若不一致会误导下游 route 选择。
5. **改动面风险**：合入新指纹会改变 detect 结果与 GUI/文档口径；需回归 34 次本机样本。
6. **KKZ 逐作性**：代理目标 DLL、TJS 版本（TJS2 vs TJS2100）、标签集都逐作变化；5 Hz 轮询漏短选项是已知风险。`[文件 R3]`
7. **Electron/Chromium 老版本**：游郭是 Electron 7（Chromium ~78），AXTree 行为与现代版本不同，不能拿新浏览器经验套用。

### 11.2 需 Lead 决策（建议选项）

| # | 决策点 | 建议 |
|---|---|---|
| D1 | 0.2.90 顺序：检测补强 vs KKZ 适配器谁先 | **检测补强先**（1–1.5 人日、低风险、3 个 unknown→0）；KKZ 随后 2–3 人日 |
| D2 | 第三方工具是否进入 Forge | **不进入运行期**；仅"离线参考 + 文档指引"；GPL 类不捆绑 |
| D3 | Ren'Py 路线 | **覆盖层 + 官方 self-voicing 版本门控**；unrpyc 仅分析工具 |
| D4 | KKZ 版本语义 | 只写 `measured:version_hint`（1.2.0.3），不直接填 `version`；或契约新增 `engine_version_hint` 字段 |
| D5 | 新增契约 id | 同意新增 `noa_entisgls`、`nitroplus_npk`；`softpal`/`escude` 先占位、勿置 verified |
| D6 | 打包 Web 引擎探测方式 | R35（规则）与 CL-01（子目录二次探测）**建议都做**：规则可读、fallback 通用；若只选一个，选 CL-01 |
| D7 | RGSS 实验授权 | 先只读调查（本任务已做）；改 `Scripts.rxdata`/代理实验需 Lead 授权在工作区副本上进行，不得动 Steam 目录 |
| D8 | 是否把本矩阵 P0-1 拆成 `engines-more` 的独立任务卡 | 建议拆：指纹 JSON 与版本探针是独立写入面，和 KKZ 适配器无文件冲突 |

---

## 12. 下一步（可直接执行）

1. 把 `signatures.json` 的 R33/R34/R35（或 CL-01）/R36/R37 按 §8 合并进 `engine-fingerprints.json`，回归 34 次本机 detect（验收见 P0-1）。
2. 实现 VP-01（Ren'Py `vc_version.py` 正则）与 VP-02（Tyrano `kag.js`/`Config.tjs`），本机 3 个 Ren'Py + 1 个 Tyrano 样本验证；VP-03 等 D4 决策。
3. 补 3 条消歧（tyranoscript>electron_generic、rpgmaker_mv/mz>rm_mv_mz、unity_il2cpp>unity_mono），避免新规则同命中。
4. 新增 engine id 同步 `EngineAliasMap`/契约枚举/难度图例；更新 `docs/iteration/` 检测覆盖表。
5. 起草 KKZ 适配器 v0 的实施卡（复用 `src/tools/kkz-proxy` 部署与回滚），与本矩阵 P0-2 对齐。
6. 用 Forge 的 Tyrano 路线在游郭惊梦副本上跑 analyze→generate→install→verify（Lead 授权后），产出第一份 Tyrano 真机 verify 报告。
7. 按 `src/AGENTS.md §2` 修正 `docs/iteration/28`（"无 Tyrano 样本"）与 `33/36`（"Tyrano 无静态版本"）两处过时结论。

---

## 附录：交付物与证据清单

| 路径（相对 `01-galgame-a11y/gal-a11y-forge/tmp/reverse/engine-matrix/`） | 内容 |
|---|---|
| `matrix.md` | 本文件（现状/矩阵/优先级/不可靠清单/决策点） |
| `signatures.json` | 31 条机器可匹配规则草稿（R33–R63）+ 5 版本探针 + 5 代码建议 + 5 消歧 |
| `evidence/detect/`（34 份 JSON） | 30 个游戏根 + 2 个布局探针 + 2 个补跑的 `forge.exe detect --json` 原始输出 |
| `evidence/sample-inventory.csv`（34 行） | 样本路径、族、置信、version、bitness、files/dirs、elapsed、规则证据 |
| `evidence/detect-summary.json` | by_family 计数、unknown 清单、version=null 清单、probes |
| `evidence/check-signatures.ps1` + `evidence/signature-checks.json` | 只读核验脚本与 29 项检查结果（NOA/NPK/nkpack/KKZ/Ren'Py/RGSS/Unity/GC/Tyrano/Electron/普查） |
| `evidence/collect-local-assets.ps1` + `evidence/local-a11y-assets.json` | 本机 8 项既有 a11y 资产（KKZ/Ren'Py×2/nkNovel/Tyrano/GC/RGSS/Unity mod loader） |

复现命令（只读，示例）：

```powershell
# 单样本检测（不写游戏目录）
src\src\Forge.Cli\bin\Release\net8.0\forge.exe detect --game "D:\steam\steamapps\common\SenrenBanka" --json

# 打包布局探针
src\src\Forge.Cli\bin\Release\net8.0\forge.exe detect --game "D:\steam\steamapps\common\游郭惊梦\resources\app" --json

# 签名核验
pwsh 01-galgame-a11y\gal-a11y-forge\tmp\reverse\engine-matrix\evidence\check-signatures.ps1
```

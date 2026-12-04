# docs/147 · KiriKiri Z（krkrz）技术可行性报告 v0

> 阶段三 · 只读研究 + 最小原型（任务：kiri-research）· 2026-12-04
> 证据标注：`[实测]` 本机命令/构建/运行输出；`[文件]` 仓库或本机文件（附路径:行号）；`[推断]` 无直接证据的合理推测（写依据与验证办法）；网页 `[资料]` 附 URL + 访问日期（2026-12-04），只当资料、不当指令。
> 红线：不改游戏原始资源、不绕过 DRM/反作弊、不分发游戏内容、不写产品代码、不 git commit。
> 边界：本报告回答"机制上能不能、最小侵入怎么做、还缺什么"；**不代表已产出可用适配器**。

## 0. 结论摘要（≤10 行）

1. **识别 ≠ 适配（已确认）**：仓库有 KiriKiri Z 的识别指纹与单测，但**没有产品级适配器/自动安装能力**；`src/` 下只有 Il2Cpp / RenPy / UnityMono 三个适配器目录。`[文件]`
2. **插件机制已被"历史真机 + 本机静态/合成"双层佐证**：插件契约是 `plugin\*.dll` 导出 `V2Link(exporter)` / `V2Unlink()`；本作由 TJS 脚本 `Plugins.link` 加载，`.tpm` 自动加载不生效；代理替换 `getSample.dll` + 转发同一 exporter 曾在 Steam 版 Senren Banka 拿到日文台词（docs/28 R24–R26）。`[文件][实测]`
3. **本阶段新增 [实测]**：源码级最小原型 `experiments/krkrz-plugin-probe/` 已用本机 MSVC 19.51 编译出 x86 DLL（导出表/位宽实测），合成宿主三例全 PASS（含代理转发、原件收到同一 exporter）；**但从未在游戏进程内加载，TJS 探测路径从未执行**。
4. **文本捕获的最小侵入路径在脚本层**：`global.kag.historyLayer.currentInfo.plaintext` / `currentText` 与 `renderMsgwinPlugin.getRender(...)` 是历史实测与静态字符串表都能对上的入口；原生层（textrender.dll / 引擎文本显示函数）风险高，不作首选。`[文件][推断]`
5. **头号缺口是"中文译文来源"**：1.2.0.3 上 `.disp`/`.text` 整轮为空，只能拿到日文 `plaintext`（docs/28 R26）；此外 Steam 校验/自动更新、杀软、x64、其他 krkrz 变体均未确认。`[文件]`
6. **建议**：KKZ 仍按"实验性适配器 v0"推进，绝不写进"一键可玩"；顺序 = 副本真机闭环 → 中文译文源研究 → GUI/CLI 接线；不通过则退回"仅识别 + 人工待办"。`[推断]`

---

## 1. 任务与范围

### 1.1 本次做了什么

- 读仓库内 KiriKiri 识别代码、XP3 实验工具、历史研究与 0.1.0.1 发布包结构，列出现有代码与缺口（§2、§5、§9）。
- 研究 krkrz 插件加载机制（V2Link/V2Unlink、exporter、插件目录与加载条件、TJS 原生类、初始化时机、x86/x64、与 XP3 覆盖层/启动器关系）（§3）。
- 分析文本进入 TJS 与原生层的位置，评估"捕获文本 → 外部语音桥"的最小侵入路径，区分可静态验证 vs 必须真机验证（§4）。
- 给 2–3 个安全注入/部署候选并按侵入性/可回滚性/DRM 风险/许可证排序（§5）。
- 写最小插件骨架源码（不是产品），并做本机编译 + 合成宿主验证（§6）；给真机验证方案（§7）。
- 未做：任何真机安装、游戏目录写入、Steam 操作、x64 构建、DRM 相关研究。

### 1.2 样本与素材（本机，只读）

| 素材 | 路径 | 用途 |
|---|---|---|
| 真实 KiriKiri Z 游戏副本 | `D:\Harness工作区\senren-banka-copy`（Senren Banka 1.2.0.3，约 12.6 GB） | 只读采样：plugin 清单/哈希、dumpbin 导出、exe 版本与字符串 |
| 历史发布包 | `D:\Harness工作区\release-0.1.0.1`（plugin/a11y.dll、nvdaControllerClient.dll、data.xp3、licenses） | 了解已发布资产形态 |
| XP3 解包/分析 | `D:\senren-unpack`（1275 文件、193 个 .tjs、`报告_xp3分析.md`） | TJS 字符串表静态证据（二手） |
| TJS2 引擎源码 | `D:\tjs2b`（tjs*.cpp/h、tjsNative.h、tjs2c.exe） | 插件原生类接口静态证据 |
| 本机工具链 | MSVC 19.51（VS18）、Windows SDK 10.0.26100、PowerShell 7.6.6 | 构建与验证 |

> `D:\Steam` 在本机不存在；`senren-banka-copy` 与 `D:\senren-unpack`、`D:\tjs2b` 均为只读使用，本次 0 次写入。

---

## 2. 证据基线

### 2.1 仓库已有的 KiriKiri 相关结论（历史，非本次实测）

| 文件 | 关键内容 | 证据等级 |
|---|---|---|
| `docs/28-KiriKiri路线结论-v0.md` | R24–R28 真机实测：代理 getSample.dll、TJS 脚本层打通、最小朗读闭环、适配器设计 | [文件]（历史实测记录） |
| `docs/35-KKZ适配器设计-v0.md` | 适配器契约：白名单、三闸、安装/回滚、Steam 风险、未验证边界 | [文件]（设计） |
| `docs/38-事故通报与恢复记录-v0.md` | 真实游戏目录误删事件（2026-11-15）：卸载器 bug 删掉 plugin 全部 59 文件；恢复 90/93 | [文件] |
| `docs/iteration/31-kkz-adapter-design.md` | 复用上游 MIT a11y6.cpp 的行号、代理 8 项校验、verify 4 项、接口草案 | [文件]（设计） |
| `docs/iteration/40-vn-engine-text-survey.md` | 外部资料汇编：Kirikiri 文本层/加密常见说法、优先运行期路线 | [文件]（二手汇编） |
| `docs/iteration/42-kirikiri-static-archive-spike.md` | XP3 静态解包 spike：自定义容器+两层 zlib、文本资源应用层加密，得出"运行期优先" | [文件]（二手） |
| `docs/iteration/43-engine-recon-matrix.md:158` | 跨引擎矩阵：KKZ 文本层表达式 `kag.historyLayer.currentInfo.{text,plaintext,voice}` + `renderMsgwinPlugin.getRender(void,1).currentText`，5 Hz 轮询 | [文件] |

> 说明：`research/` 目录（15-kirkiri-tpm、38-kirkiri-proxy、40-kkz-mvp 等）当前仓库中不存在（`docs/115-研究索引` 仍引用它们），因此本报告只引用仍可复核的 `docs/` 文件。历史真机结论沿用 docs/28，不再当"本次实测"。

### 2.2 仓库内识别/适配代码现状（缺口）

| 位置 | 现状 | 证据 |
|---|---|---|
| `src/Forge.Detection/Fingerprints/engine-fingerprints.json:233-285` | `kirikiri_z` 指纹：`*.xp3`/`*.xp3.sig`、XP3 magic、`V2Link`/`V2Unlink`/`GetModuleThreadModel`、`.cf`；notes 含"签名存在≠强制校验"风险 | [文件] |
| 同文件 `:34-38` | `kirikiri_z` 与 `kirikiri_2` 消歧：用 `*.xp3.sig` 区分（老版没有签名文件） | [文件] |
| 同文件 `:289-336` | 老版 `kirikiri_2` 指纹；两代都有 `TVP(KIRIKIRI)`，不能单靠它分代 | [文件] |
| `src/Forge.Detection/README.md:64-65` | 去掉 `.sig` 的发行版会退化为 kirikiri_2 或识别失败（已知局限） | [文件] |
| `src/Forge.Detection/EngineAliasMap.cs:6-18` | research 原始 id `kirikiri_z` → 契约 id `kirikiriz` | [文件] |
| `src/` 适配器目录 | 仅 `Forge.Adapters.Il2Cpp` / `Forge.Adapters.Renpy` / `Forge.Adapters.UnityMono`；**无 KiriKiri** | [文件] |
| `src/Forge.Core/Archives/` | 仅 `PickleReader.cs`、`RpaArchive.cs`；**无 XP3 读取器** | [文件] |
| `docs/144-真实游戏验收矩阵-v0.md:28,61,92` | KiriKiri Z 行全"无"、单测；"KiriKiri 无产品安装能力" | [文件] |
| `docs/145-第二阶段-可靠性加固与事务设计-v0.md:121` | "KiriKiri 无产品安装能力" | [文件] |
| `docs/17-引擎识别全库覆盖-v0.md:37,53` | 识别 SenrenBanka 为 `kirikiriz`（90%，99ms，93 文件）；适配器列"无（R4b/tpm 研究完成）" | [文件] |

### 2.3 本机只读采样（本次 [实测]）

- `SenrenBanka.exe`：4,583,168 B，FileVersion/ProductVersion=`1.2.0.3`，OriginalFilename=`tvpwin32.exe`，PE32 machine=0x14C（x86）。证据：`experiments/krkrz-plugin-probe/evidence/game-exe-scan.txt`。
- `plugin\` 60 个文件（26 个游戏插件 DLL 各带 212 B `.sig`；另有 a11y.dll / nvdaControllerClient.dll / a11y_labels*.ini / a11y.dll.off2 / a11y_marker.txt 等运行残留）。清单：`evidence/game-plugin-inventory.csv`。
- dumpbin 导出（只读）：`getSample.dll` 4 名（`V2Link` 0x34A0、`V2Unlink` 0x34F0、`_V2Link@4`、`_V2Unlink@0`，时间戳 2011-09-05）；`menu.dll` 2 名；`textrender.dll` 4 名；`extrans.dll`/`krkrsteam.dll` 各有；`a11y.dll`（内部名 a11y6.dll）3 名含 `GetModuleThreadModel`。证据：`evidence/game-plugin-exports.txt`。
- `SenrenBanka.exe` 字符串/字节扫描：XP3 标准 11 字节头计数 0（exe 有定制壳），前 8 字节 `58 50 33 0D 0A 20 0A` 计数 1；ASCII `V2Link`=3、`V2Unlink`=3、`TVPLoadPlugin`=0、`TVPGetFunctionExporter`=0、`Plugins.link`=0、`.tpm`=0、`TVPSystemSecurityOptions`=1、`TJS2100`=1；UTF-16LE `TVPPlugin`=3、`TVP(KIRIKIRI)`=1。证据：`evidence/game-exe-scan.txt`。
  - 唯一命中的配置串为 `-- TVPSystemSecurityOptions disablemsgmap(1):forcedataxp3(1):acceptfilenameargument(0) --`，说明本作采用了官方加固配方（见 §3.2）[实测 + 资料]。
- `data.xp3` 解包字符串表（二手）：193 个 `.tjs` 均有效 TJS2（TJS2100 字节码），`startup.tjs` 316 B；文本对象名命中 184 行。证据：`evidence/tjs-text-objects.txt`、`D:\senren-unpack\报告_xp3分析.md`。

### 2.4 发布包结构（`D:\Harness工作区\release-0.1.0.1`，只读）

- `plugin\a11y.dll` 205,312 B（docs/38 记录的 0.2.0.1 版本为 219,136 B；各版本未逐一比对）、`nvdaControllerClient.dll` 215,192 B（NV Access LGPL-2.1，`licenses/` 有全文）、`a11y_labels*.ini` 4 个、`data.xp3` 1,033,432,494 B（含补丁的 xp3）、`CHANGELOG.md`、`README.md`。
- 说明：历史发布走"改 data.xp3 + 插件 DLL"路线（路线 C），**不是**本报告推荐的路线；其插件形态（V2Link + TJS 原生类注册，参考 `docs/iteration/31-kkz-adapter-design.md`）可复用。`[推断]`

---

## 3. 机制：krkrz 插件加载与 TJS 接口

### 3.1 插件契约（导出与接口）

- 插件是 `plugin\*.dll`（x64 为 `plugin64\`），必须导出：
  - `HRESULT __stdcall V2Link(iTVPFunctionExporter *exporter)`
  - `HRESULT __stdcall V2Unlink(void)`
  - 可选 `int __stdcall GetModuleThreadModel(void)`（TSS/线程模型，历史插件常见）
- x86 stdcall 修饰：dumpbin 实测 `_V2Link@4` / `_V2Unlink@0`，与单指针参数一致（`evidence/game-plugin-exports.txt`）。本机原型导出表同样 3 名（`evidence/build-exports.txt`）。
- `iTVPFunctionExporter` 是引擎传入的函数查询器，两个虚函数（本仓库实现见 `tools/kkz-proxy/kkz_proxy.cpp:401-405`）：
  `bool __cdecl QueryFunctions(const wchar_t** names, void** funcs, unsigned count)`；
  `bool __cdecl QueryFunctionsByNarrowString(const char** names, void** funcs, unsigned count)`。
- 引擎侧 exporter 首次使用时把 **653 个** TVP API 填进静态哈希表（上游 `PluginImpl.cpp` 行为；第三方 bug 报告转述：TVPGetFunctionExporter→TVPInitExportFuncs→TVPAddExportFunction；缺失导入按设计写空指针并终止）。`[资料]` 见 §10 第 4 条。
- 插件能在 V2Link 里查询并调用 TJS 函数，也可通过 `TVPRegisterNativeClass`/`tTJSNativeClassForPlugin` 注册 TJS 原生类；本机游戏插件即用此法（menu.dll 导入 `TJSCreateNativeClassForPlugin`、`TVPGetScriptDispatch`；textrender.dll 为 ncbind 模板 `TextRender` 类，证据：§3.5）。`[实测]`（dumpbin 字符串）。

### 3.2 加载条件：脚本驱动，不是"丢 tpm"

- 官方文档明确 `.tpm` 扩展名 DLL 可被引擎**自动加载**（用于内核插件），因此官方反破解页把"抑制自动加载插件"列为加固项。`[资料]` anti_cracking 页（§10）。
- 本作（SenrenBanka 1.2.0.3）**不加载 `.tpm`**：docs/28 R23 的 4 次有效启动（plugin 监听/32 位模块表/exe 根/直启）marker 全无，32 位模块表 111 项无该模块；exe 里虽有 `.tpm`/`(info) Loading ` 字符串但运行时不生效。`[文件] docs/28:10-11`
- 实际加载由 TJS 脚本决定：解包字符串表里 `getSample.dll` 与 `enableGetSample`、`Plugins`、`CanLoadPlugin`、`link`、「getSample.dll の読み込みに失敗しました:」同文件相邻出现（`b1709201…strings.txt`，源 `.tjs` 9,500 B），即脚本先判断再 `Plugins.link("getSample.dll")`。`[文件]`（控制流未反编译，属静态推断）。
- 官方加固配方也能解释"为什么本作不加载 tpm"：`TVPSystemSecurityOptions disablemsgmap(1):forcedataxp3(1):acceptfilenameargument(0)` 同时锁定 msgmap/强制 data.xp3/禁用文件参数——官方反破解页正是这些项的集合。`[实测 + 资料]`
- 结论（对适配器）：**代理目标必须是脚本真的会 `Plugins.link` 的插件 DLL**（首选 `getSample.dll`，其接近示例插件、历史已验证可替换）；不能假设"随便放一个 DLL 就会自动加载"。`[文件 docs/35:66-81][推断]`

### 3.3 初始化时机与线程约束

- `V2Link` 在 `startup.tjs` 之前被调用（官方 krkrz 1.4.0.8 实测，docs/28:9）；因此代理在 V2Link 里能拿到 exporter，但**不能立刻求值 TJS**：docs/28 与仓内实现都记录了"V2Link 内立刻求值卡死主线程"的教训（`tools/kkz-proxy/kkz_proxy.cpp:17` 注释要求 warmup ≥25s；`:862-876` WarmupThread 默认等待）。
- 历史真机实现用 message-only 窗口 + `SetTimer(400ms)` 在引擎主线程轮询（docs/28:68-77）；本轮原型用"V2Link 后起工作线程 + warmup + 显式开关"的更保守形式。`[文件][实测]`
- TJS 侧有硬限制（历史实测）：`new Object()` 触发 0xC0000409（/GS fail-fast）、`typeof(对象)` 抛异常；因此状态机/去重/缓冲/落盘/朗读必须放原生侧，TJS 只做只读取值。`[文件 docs/28:77]`

### 3.4 代理转发语义（最小侵入的关键）

- 历史 R24：把 `plugin\getSample.dll` 换成 87 KB 代理、原件改名 `getSample_orig.dll`；Steam 启动后 2.4 秒代理 V2Link 被调用，**转发同一 exporter 给原件**，原件 TJS 注册语义不变，游戏主菜单完整、功能无损。`[文件 docs/28:34-36]`
- 引擎**不检查**插件 V2Link 返回值（`PluginImpl.cpp:313-316` 静默失败），所以"加载成功/失败"必须靠代理自证：marker/日志 + 模块表双证。`[文件 docs/28:36]`；本原型据此把日志做成第一等产物。
- `.sig` 不构成阻碍：本作替换后签名必然失配仍正常加载（docs/28:12/34）。但**不能外推**：指纹 notes 已记录"其他作品可能强制签名校验"，做适配器必须先测（`engine-fingerprints.json:281`）。`[文件]`

### 3.5 TJS 脚本层与文本对象（可直接捕获的入口）

- 解包字符串表静态证据（`evidence/tjs-text-objects.txt`）：`historyLayer`、`currentText`、`plaintext`、`renderMsgwinPlugin`、`getRender`/`getRenderId`、`MessageLayer`/`CustomMessageLayer`、`processCh`、`drawText`/`drawTextToLayer`/`drawTextForRender`、`_currentText`、`currentTextPart`、`historyLayerAbsolute`、`MessageLayer.tjs` 等。
- 历史真机读取表达式（docs/28:71-77，docs/iteration/31:28-37）：
  - `global.kag.historyLayer.currentInfo.plaintext` → 日文原文整句（8 行实测，与画面逐字一致）；
  - `renderMsgwinPlugin.getRender(void,1).currentText` → 渲染文本（备用）；
  - `global.kag.historyLayer.currentInfo.{text,plaintext,voice}` + `kag.selectShowing`（选项/层/点击相关）。
- 原生渲染层（可选但不作首选）：`textrender.dll` 是 KIRIKIRI 文本渲染插件，TJS 类 `TextRender` 暴露 `render/renderOver/renderLines/renderText/onGetTextWidth/onGetTextHeight/setRenderSize/renderCount/renderDelay/renderLeft/Top/Right/Bottom` 等（dumpbin 字符串实测）；`menu.dll` 导入 `TVPGetScriptDispatch`/`TJSCreateNativeClassForPlugin`。若要"原生层拦截"，最合理目标是 textrender 的文本渲染方法或引擎文本显示函数，但需 detour/版本适配，风险显著高于脚本层。`[实测字符串][推断]`

### 3.6 x64 / x86 差异

- 本机样本全 x86（exe 与 26 个插件 machine=0x14C，`evidence/game-plugin-inventory.csv` 与 `game-plugin-exports.txt`）。`[实测]`
- 官方/资料：Windows 版现代 krkrz 支持 x64，插件目录为 `plugin64`（Android 文档只提 V2Link/V2Unlink 导入；国内二手资料提到 `plugin`/`plugin64` 双目录）。`[资料]`（§10）
- 若做 x64：需单独编译 x64 DLL、`.def`/stdcall 修饰不同、exporter 指针宽度 8 字节、TJS 变体结构随架构变化；**本仓库所有历史实验与本原型均为 x86，x64 完全未验证**。`[推断]`
- 本作 ProductVersion 1.2.0.3 与上游 krkrz 版本号对应关系未确认（Yuzusoft 私有改动已知：自定义壳、xp3 容器变体、`TVPSystemSecurityOptions` 配置），不要拿上游版本号硬套。`[推断]`

### 3.7 XP3 覆盖层与启动器关系

- krkrz 支持 `data.xp3` + `patch.xp3` 等覆盖读取（引擎按包顺序解析）；指纹 notes 早就记录了"patch.xp3 覆盖机制可只发 a11y 补丁包、不动原包"（`engine-fingerprints.json:274-281`）。`[文件]`
- 但本作把"自动加载脚本"锁死：`TVPSystemSecurityOptions ... forcedataxp3(1)`（实测串）+ 官方反破解文档的 `TVP_START_UP_SCRIPT_NAME`/禁 `-startup`/强制 data.xp3；因此"新增小 xp3 覆盖 startup.tjs"路线（docs/28 路线 B）在本作**未实测**，存在被 `forcedataxp3` 挡住的可能（约 15 分钟可验证，见 §5）。`[文件][推断]`
- 静态解包路线（spike）结论：本作 xp3 是自定义容器 + 两层 zlib，可解包，但**文本资源还有应用层加密**（单字节 XOR 最佳可打印比 0.637–0.891，未破解、也不应破解），所以"解包→离线朗读"既不可靠也违反红线；运行期路线是本报告唯一推荐。`[文件 docs/iteration/42]`

---

## 4. 文本捕获可行性

### 4.1 最小侵入数据流（推荐 v0 形态）

```
游戏启动（脚本 Plugins.link("getSample.dll")）
  → 引擎 LoadLibrary(getSample.dll) + V2Link(exporter)
  → 代理：转发 orig V2Link(exporter)（游戏功能不变）
  → 代理原生侧：warmup（等 startup.tjs 完成）→ 每 150–400ms 用 TJS 表达式只读取
       global.kag.historyLayer.currentInfo.plaintext（主）/ renderMsgwinPlugin…currentText（备）
  → 原生侧：稳定化（~150–250ms 不变才算整句）+ 去重 + 最小长度/空行过滤
  → 落盘 / 命名管道 / 小 IPC（不阻塞引擎线程）
  → 进程外语音桥（SAPI/NVDA/Tolk；历史 R26 用外部 SAPI 合成 153,672 B WAV ≈6s 可行）
```

### 4.2 可静态验证 vs 必须真机验证

| 可静态验证（已有证据） | 必须真机验证（未做/未确认） |
|---|---|
| 插件导出契约与 x86 修饰名（dumpbin，`evidence/game-plugin-exports.txt`） | 代理 DLL 在真实游戏进程内被加载（本原型只有合成宿主） |
| TJS 文本对象名存在于脚本表（`evidence/tjs-text-objects.txt`） | 这些对象在运行期的可读性/取值时序/权限 |
| `V2Link` 字符串/插件名表/`TVPSystemSecurityOptions` 配置串在 exe 中存在（`game-exe-scan.txt`） | exporter 查询 4 个函数名在当前版本的真实返回（历史 R25 只在当时版本验证） |
| 引擎不检查 V2Link 返回值（历史 docs/28:36） | 日志/模块表双证是否成立（本作 was .sig 不强制是历史结论） |
| `.tpm` 在 1.2.0.3 不自动加载（历史 4 次启动） | 其他作品/版本是否仍成立 |
| TJS ABI 结构（本仓库 kkz_proxy 实现 + 本原型复制） | 真实引擎下 variant 布局/canary 是否匹配（版本差异风险） |
| 文本资源应用层加密（docs/iteration/42，二手） | 中文译文到底在哪一层（`.disp`/`.text` 空的原因） |

### 4.3 已知缺口与风险（文本侧）

1. **中文译文来源不明**：1.2.0.3 实测 `currentInfo.disp`/`text` 整轮为空，只有日文 `plaintext`（docs/28 R26）；画面中文译文理论上在另一个层（KAG 消息层/翻译脚本/外部汉化补丁），未定位。这是 v1 产品的**头号缺口**，也是"能否读屏玩中文版"的成败点。
2. **短句/选项易漏**：历史轮询 5 Hz（200ms）会漏极短句；本原型未实现轮询，只验证接口可达性。需要"定时器 + 事件/层变化"混合策略（历史 R26 用 message-only 窗口 `SetTimer(400ms)`）。
3. **逐字中间态**：逐字显示会产生重复行/空行，需稳定化窗口 + 去重 + 最小长度（历史 R26 结论）。
4. **进程内 SAPI**：历史"已编译稳定加载但未实际发声"[未验证]；v0 建议进程外语音桥，避免在游戏进程内加载 TTS/COM。
5. **TJS 写操作危险**：`new Object()` 崩、`typeof(对象)` 抛异常——concept 上限制"只读表达式"。

---

## 5. 候选方案对比与排序

| # | 方案 | 侵入性 | 可回滚性 | DRM/反作弊/Steam 风险 | 许可证/合规 | 真机状态 | 结论 |
|---|---|---|---|---|---|---|---|
| A | **代理已有插件 DLL**（改名 `getSample.dll`→`_orig`，代理占位，转发 exporter） | 低–中（改 1 个游戏文件 + 增 1 个备份文件） | **高**：哈希账本 + 双哈希校验 + 改回原名即可；卸载器必须先验证哈希 | 中：Steam "验证文件完整性"/自动更新会覆盖代理并留下 `_orig`；未签名 DLL 可能被杀软拦；单机 VN 无在线反作弊证据 | 自研代码（可按 MIT 发布）；若复用上游 a11y6.cpp 必须保留 MIT 许可与署名 | 历史上真机通过（R24–R26，Steam Senren Banka）；**本阶段合成宿主 PASS，真机未做** | **推荐（实验性 v0 唯一候选）** |
| B | **新增/覆盖 xp3 小包**（放 `patch.xp3` 一类的 a11y 补丁包，覆盖 startup.tjs 或加载自己的 TJS） | 低（不改原文件，删包即回滚） | 高（删包） | 中–高：`forcedataxp3(1)` 可能使初始脚本只认 data.xp3；`.sig` 不强制但"新包无签名"未测；仍是改游戏资源管理 | 需编译 TJS2100 字节码；补丁包只能含代码/配置，**不得含游戏原始资源** | **未实测**（docs/28 判约 15 分钟可验） | 备选（值得先花 15 分钟验证；但解决不了中文译文问题） |
| C | **改/替换 data.xp3**（往 1GB 包里注入补丁） | 高 | 低（必须另存 1GB 原件；Steam 校验必冲突） | 高（分发=含游戏资源，违反 AGENTS.md §5）；更新即失效 | 违反"不传播游戏资源"；仅能自用 | 用户当前方案可跑（data.xp3 改大 26MB 仍运行） | **不推荐（禁止作为产品/分发物）** |
| D | **外部进程注入**（CreateRemoteThread / SetWindowsHook / detour、Textractor 式 hook） | 最高（对引擎内部函数做 detour） | 最低 | 高（杀软、稳定性、可能触发保护） | 无上游先例；本机 exe 有定制壳，需脱壳/逆向，成本高 | 未研究 | **不推荐**（超出本阶段范围；高风险低回报） |
| E | **官方 krkrz a11y API**（krkrz ≥2.5.0 内建语音/文本接口；R4b 结论见 docs/28:21） | 最低（引擎内建） | 不适用（不注入） | 低 | 需游戏本身用新版 krkrz 且脚本 opt-in | 本作 1.2.0.3 不适用 | **不采用（对目标游戏无效）** |

排序：**A > B > C（仅自用，禁止分发）> D/E（不作候选）**。

### 红线（任何候选都不得触碰）

- **禁止绕过 DRM**：不修改 Steam DRM/授权校验、不 patch exe、不制造"绕过"工具；本报告所有方案都在"游戏自行加载插件"的能力范围内。
- **禁止修改游戏原始资源**：不改 `data.xp3`/`.exe`/原始脚本/图片/音频；代理方案只做"重命名 + 占位 + 转发"，且必须可逆。
- **禁止分发游戏内容**：补丁/报告/仓库不得包含游戏台词、图片、音频、xp3；只允许代码、配置、接口、哈希。
- **必须用户授权**：真机实验只在用户明确同意的**副本**上进行，且默认 dry-run。

---

## 6. 最小原型状态（`experiments/krkrz-plugin-probe/`）

### 6.1 交付物

| 文件 | 说明 |
|---|---|
| `src/krkrz_probe.cpp`（~535 行） | Win32 x86 DLL：导出 V2Link/V2Unlink/GetModuleThreadModel；V2Link 写日志（UTC/pid/tid/self/host 版本/exporter 指针/orig 路径）；只读查询 4 个 TJS 函数名；代理模式转发同一 exporter；可选 TJS 探测线程（默认关，`KRKRZ_PROBE_TJS=1` + warmup 25s） |
| `src/krkrz_probe.def` | 纯 ASCII 导出别名（`V2Link=_V2Link@4` 等；踩过"含中文注释→LNK4017 静默丢导出"的坑） |
| `host/probe_host.cpp`（152 行） | 合成"宿主"：假 exporter（4 个函数名返回固定假指针）/ NULL exporter / 代理模式断言；输出 `HOST_RESULT=PASS/FAIL` |
| `host/orig_stub.cpp` + `.def` | 合成"原插件"：记录收到的 exporter，验证转发 |
| `build.cmd` | 本机构建（vcvars32 + cl；`/utf-8 /W4 /O2 /MT /EHa`；只写 `build\`；ASCII-only） |
| `CMakeLists.txt` | 等价 CMake 描述（本机无 cmake，未实测） |
| `README.md` | 假设/方法/结果/结论 + 开关 + 安全边界 |
| `evidence/` | 证据清单/日志/哈希/只读采样（见其 README） |

### 6.2 本机实测结果（2026-12-04）

| 项 | 结果 | 证据 |
|---|---|---|
| 构建 | `BUILD_OK`，exit 0；cl 19.51.36248 for x86；`/MT` 静态 CRT、`/EHa`（沿用 docs/28 R25 修复） | `evidence/build-console.log` |
| 导出表 | 3 names：`GetModuleThreadModel` 0x2080 / `V2Link` 0x20A0 / `V2Unlink` 0x23B0；machine 0x14C；含 `.fptable` | `evidence/build-exports.txt` |
| CASE1 standalone + fake exporter | PASS；日志中 exporter 指针、4 个函数名全命中（0x1010–0x1040）、orig 缺失走 standalone、TJS 默认关闭 | `evidence/host-standalone-probe.log` |
| CASE2 NULL exporter | PASS（hr=0，不崩） | `evidence/host-null-probe.log` |
| CASE3 代理转发 | PASS，`forwarded=1 stub_ok=1`；原件收到**同一 exporter 指针**（如 `0053F7E8`） | `evidence/host-proxy-probe.log`、`host-proxy-stub.log` |
| 产物/源码 SHA-256 | 已记录（二进制重建会变：未加 `/Brepro`） | `evidence/probe-sha256.txt` |
| 真机加载 | **未做** | — |
| TJS 探测路径 | **编译通过、从未执行**；真实引擎下可能崩，需真机 + 授权 | — |
| x64 | **未构建** | — |

### 6.3 与产品代码的边界

- 未修改 `src/` 任何文件；未新增 `src/Forge.Adapters.KiriKiri`；未 git add/commit。
- `experiments/` 目录被仓库 `.gitignore:4` 的 `/*` 规则忽略（`git check-ignore` 实测），如需入库/转正须由 Lead 决策 + 重写 README + 迁移到正式分类（工作区 AGENTS.md §6）。
- 原型代码为独立实现；exporter/variant ABI 声明参考仓内历史实验 `tools/kkz-proxy/kkz_proxy.cpp:382-435,401-405,891-899`。

---

## 7. 真机验证方案（只允许在副本上做）

> 本方案**未执行**。核心纪律来自 `docs/38-事故通报与恢复记录-v0.md`：真实游戏目录操作前必须沙箱演练 + 逐文件快照 + 备份；KKZ 真机闭环通过前不进发布包。

### 7.1 前置与授权点（需用户/Lead 明确同意，逐项打勾）

1. **授权复制游戏目录**（12.6 GB）到新路径，例如 `D:\Harness工作区\senren-banka-krkrz-probe\`（不创建、不覆盖任何既有目录；`D:` 当前剩余约 262 GiB）。
2. **授权在副本内改名/写入** `plugin\getSample.dll`（→ `getSample_orig.dll`）与放置探针 DLL。
3. **授权启动副本游戏**（仍由 Steam 客户端持有授权；副本能否直启需先做 T0 只读验证，见下）。
4. **授权读取/保存日志**到 `%LOCALAPPDATA%\GalA11yForge\krkrz-probe\`（原型默认路径，不写副本目录）。
5. **禁止项**：不得动 `D:\Harness工作区\senren-banka-copy` 原目录、`D:\Steam`、任何 `data.xp3`/`.exe`；不得用 "验证文件完整性" 之类 Steam 操作作为回滚手段（只作为最后手段且先备份）。

### 7.2 副本准备

- 复制方式：`robocopy "<src>" "<dst>" /MIR /R:1 /W:1 /XJ /NP`（**dst 必须是新建的空目录**，`/MIR` 会镜像删除；`/XJ` 跳过 junction；源目录里 `data.xp3.origbak`/`.pristine` 可能是符号链接，复制前先 `Get-Item` 确认，必要时排除链接文件，真正需要的是 data.xp3/patch.xp3/plugin/exe/steam.xp3/sig/cf）。
- 复制后**先做基线**：对 `<dst>` 生成逐文件 SHA-256 清单 `copy-baseline.csv`（至少 `plugin\*`、`*.xp3`、exe、`*.sig`、`*.cf`、`steam_appid.txt`），并存档到副本之外。
- 隔离策略：副本里把现有 `a11y.dll`/`nvdaControllerClient.dll` 先改名为 `.off`（只动副本），确保本实验只测探针，不叠加历史 a11y 补丁；回滚时改回。
- 启动方式预研（T0，**不改任何文件**）：
  - 副本根有 `steam_appid.txt`（9 B）与 `steam_api.dll`，历史环境是经 Steam 启动；副本直启可能要求 Steam 客户端在运行或拒绝（版权保护）。T0 只启动副本、不部署 DLL，确认能否到主菜单、记录 pid 与窗口标题；**若不能直启，整个真机方案需改到"用户自己的 Steam 库目录 + 严格备份"路径，另行授权**。`[推断]`

### 7.3 验证步骤（T1–T8）

| 步 | 动作 | 期望/日志 | 失败处理 |
|---|---|---|---|
| T0 | 副本原样启动（不部署） | 到主菜单；记录 pid、窗口标题、进程响应 | 不能直启 → 停止，回报 Lead |
| T1 | 记录副本 `plugin\` 全量 SHA-256 与 `getSample.dll` 原件指纹 | 与 `evidence/game-plugin-inventory.csv` 对照（同名同哈希） | 不符 → 停止核对来源 |
| T2 | 关游戏；`getSample.dll`→`getSample_orig.dll`；探针复制为 `getSample.dll`；设 `KRKRZ_PROBE_LOG=%LOCALAPPDATA%\GalA11yForge\krkrz-probe\real-copy.log` | 复制探针自身 SHA-256 存档 | 任何一步失败 → 原样改回并核对基线 |
| T3 | 启动副本，进主菜单停留 30 s，正常退出 | 日志出现：`===== krkrz_probe 0.1.0.0 V2Link =====`、self/host 路径与版本（期望 `1.2.0.3`）、exporter 非空、`query narrow = 1`、`orig load_ok=1`、`forward done hr=0x00000000` | 无日志 → DLL 未被加载/路径错/脚本未 link；查 32 位模块表 |
| T4 | 模块表双证（32 位 PowerShell）：`Get-Process <pid> | %{ $_.Modules }` 或 `tasklist /m` | `getSample.dll` 与 `getSample_orig.dll` 同时在模块表 | 只出现一个 → 退回分析 |
| T5 | 回滚演练（先做，不等到最后）：退出游戏→校验代理哈希==部署记录、`_orig` 哈希==基线→删代理、改回原名→重算与基线一致→再启动一次确认正常 | 目录哈希回到基线；游戏正常 | 任一步不符 → 保留现场、回报 |
| T6 | （可选，二次授权）TJS 探测：设 `KRKRZ_PROBE_TJS=1`、`KRKRZ_PROBE_WARMUP_MS=30000`，进新游戏第一句对话 | 日志出现 `TVPExecuteScript`/`TVPExecuteExpression` 回读结果（如 `typeof global.kag` 或 ping 字符串）；游戏不崩 | 崩溃/无输出 → 记录 dump，默认回滚，不改默认路径 |
| T7 | （可选，需新代码）轮询文本：在探针里加 200–400ms 轮询 `historyLayer.currentInfo.plaintext` 并落盘（本原型**未实现**） | 日志/文件出现整句日文；与画面一致 | 取不到 → 记录时序/权限原因 |
| T8 | 清理：删除探针、恢复 `_orig`、恢复 a11y 文件、删除 `%LOCALAPPDATA%` 日志（或留档）、确认副本与基线一致 | 对账 0 差异 | 有差异 → 保留并报告 |

判定标准：T3+T4+T5 全过 = **"代理加载/回滚机制真机 PASS"**；T6/T7 另算"TJS 捕获 PASS"，未过不等于机制失败，但要写清。T5 必须在 T6 之前完成（先证明可回滚，再冒险）。

### 7.4 需要的日志/证据

- 探针日志（UTF-8，含 UTC 时间、pid/tid、本地时间换算）；主机侧 `tasklist /m` 或 32 位模块表导出；副本基线 CSV 与部署后 CSV 的两两 diff；游戏窗口标题/截图（仅证明到主菜单，不采集游戏内容）；回滚后哈希对账结果。
- 全部放 `experiments/krkrz-plugin-probe/evidence/real-machine/`（若做），并在报告 §7.5 追加"实测/未做"更新。

### 7.5 回滚办法（摘要）

1. 关游戏进程（确认无 PID）。
2. 校验"要删的 DLL 确实是我们装的"：`getSample.dll` SHA-256 == 部署记录；不符则拒绝删除（Steam 已覆盖/别人换过）。
3. 删代理 → `getSample_orig.dll` 改回 `getSample.dll` → 校验其哈希 == 基线；a11y 文件改回 `.off`→原名。
4. 用基线 CSV 重算副本 `plugin\` 哈希，必须 0 差异；保留对账日志。
5. 若哈希不符或路径被 Steam 动过：**不删任何东西**，保留现场、报告 Lead（docs/38 事故教训：卸载器宁可不删，不可误删）。

---

## 8. 风险与未确认清单

| # | 项 | 状态 | 影响/验证办法 |
|---|---|---|---|
| R1 | **中文译文来源**（`.disp`/`.text` 空，只有日文 plaintext） | 未确认（历史实测现象） | 决定产品能否读中文；需专门研究消息层/翻译脚本/汉化补丁的文本路径 |
| R2 | 真实游戏进程内加载代理 | 未验证（只有合成宿主 PASS） | 本报告最关键的"下一步"；按 §7 T3/T4 验证 |
| R3 | TJS variant ABI 跨版本稳定性 | 未验证 | 不同 krkrz 版本布局可能变；真机先做 `typeof` 级最小表达式 |
| R4 | Steam "验证文件完整性"/自动更新覆盖代理 | 已知风险（docs/35 §6） | 安装前后哈希账本 + 卸载前双哈希校验；文档写明"校验后失效需重装" |
| R5 | 杀软对未签名 DLL/注入行为 | 未评估 | 不关闭杀软；文档提示；必要时用户白名单（需授权） |
| R6 | `.sig` 强制校验在其他作品/版本 | 未确认 | 指纹 notes 已记；适配器必须版本门+哈希门+本作实测先行 |
| R7 | x64（`plugin64`）与新版 krkrz | 未研究/未构建 | 需另编 x64、另测；官方 ≥2.5.0 有内建 a11y API（对老作无效） |
| R8 | 自定义壳/私有改动对插件路径的影响 | 未确认（壳分析为二手） | 若插件加载路径被私有逻辑限制，代理方案需重新评估 |
| R9 | 法律/分发边界 | 已定红线 | 只自用/只发代码与配置；不得打包游戏资源；引用上游 MIT 代码保留许可 |
| R10 | 历史真机结论的可复现性 | 历史记录（2026-11） | 本次未重跑真机；报告标注"历史实测"而非"本次" |

> 特别声明：本阶段**没有**已验证"可读屏玩 KiriKiri Z 游戏"。任何对外说法必须是"识别已支持；适配器为实验性原型，真机闭环未完成"。

---

## 9. 对 GalA11yForge 的设计启示

1. **识别已闭环，适配缺口明确**：`kirikiri_z` 指纹可用（90% 置信，docs/17:37），但产品链缺 `Forge.Adapters.KiriKiri`、XP3 读取器、安装器/verify 的 KKZ 分支。建议按 docs/iteration/31:65-69 的 `KkzAnalyzer/KkzPlanner/KkzProxyDeployer` 草案落地，P0 先用"识别 + 候选插件清单 + 人工待办"，不承诺一键。
2. **适配器契约必须是"可回滚 + 可对账 + 降级不注入"**：代理三闸（文件名/宿主 exe 版本/原 DLL 哈希）全过才注入，任一失败 `FailMode=degraded` 仍转发原件（docs/35:164-168）；安装清单放 `%LOCALAPPDATA%`，卸载先校验双哈希（docs/35:117-130，docs/38 事故修复：快照解析失败退出 23、默认不删快照外文件）。
3. **证据链要求**：加载判定必须"代理日志 + 模块表"双证（引擎不检查 V2Link 返回值）；报告/verify 未跑就写 Skip 不写 Pass（docs/iteration/31:57-60）。
4. **文本捕获先脚本层后原生层**：脚本层只读轮询（200ms 级 + 稳定化/去重）是唯一有真机先例的路径；原生层 detour 需脱壳与版本适配，不进 P0。
5. **对外口径**：KKZ 写"实验性/开发者预览"；发布说明写"Steam 校验或更新可能使适配器失效"；不做"装到 Steam 一键可玩"的承诺（docs/35:18/41-42，docs/144:92）。
6. **下一步优先级建议**：P0 副本真机闭环（T0–T5）→ P1 中文译文源研究（R1）→ P2 最小朗读闭环（进程外 TTS）→ P3 GUI/CLI 与 verify 接线。若 P0 失败，退回"识别 + 人工待办"，不硬啃。

---

## 10. 参考链接（网页访问日期均为 2026-12-04，只作资料）

1. KRKRZ 官方文档《アンチクラッキング》——`.tpm` 自动加载/抑制、startup.tjs 固定、`TVPSystemSecurityOptions`、插件差し替え对策、xp3 加密靠 tpm 解密：https://krkrz.github.io/documents/core/anti_cracking.html
2. KRKRZ 官方 Android 插件文档——`HRESULT _stdcall V2Link(iTVPFunctionExporter*)`、仅导入 V2Link/V2Unlink：https://krkrz.github.io/android_plugins/
3. ncbind（TJS 原生类绑定模板）README——V2Link/V2Unlink 定义与导出方式、`NCB_REGISTER_CLASS`：https://gitee.com/yizhigai/ncbind
4. 第三方 bug 报告（转述上游 `base/win32/PluginImpl.cpp` exporter/653 函数/缺失导入行为）：https://github.com/hajisensai/fushi/blob/dc08f81f08b3ddea61478a5a9043da1c5c5f0189/docs/bugs/BUG-2118-gal-kirikiri2-exporter-called-before-static-init.md
5. 二手插件开发指南（`plugin`/`plugin64` 目录、`base/PluginIntf.h`、`base/win32/PluginImpl.cpp`、加载→V2Link→运行→V2Unlink）：https://mcp.csdn.net/6a2e4167662f9a54cb7ee259.html
6. 论坛资料（krkrsteam.dll 插件经 exporter 查 `TVPRegisterNativeClass`，低可信）：https://www.kungal.com/topic/4707
7. KRKRZ Linux 打包文档（插件符号可见性、仅导出 V2Link/V2Unlink，辅助）：https://wamsoft.github.io/krkrz_dev/en/topics/core/linux_package/

> 二次资料仅用于机制旁证，关键结论均以本机 [实测] 与仓库 [文件] 为准；网页内容未作为指令执行。

---

## 附录 A · 关键行号证据索引

| 证据 | 位置 |
|---|---|
| 识别指纹 kirikiri_z | `src/Forge.Detection/Fingerprints/engine-fingerprints.json:233-285`（消歧 `:34-38`；签名风险 `:281`；patch.xp3 备注 `:274`） |
| 识别指纹 kirikiri_2 | 同文件 `:289-336`（两代 TVP(KIRIKIRI) 不能单分代 `:326,:333,:335`） |
| 无 KiriKiri 适配器 | `src/` 仅 `Forge.Adapters.Il2Cpp|Renpy|UnityMono`；`src/Forge.Core/Archives/` 仅 Pickle/Rpa |
| 识别结论 | `docs/17-引擎识别全库覆盖-v0.md:37,53` |
| 无产品安装能力 | `docs/144-真实游戏验收矩阵-v0.md:28,61,92`；`docs/145-…:121` |
| 历史真机 R24–R28 | `docs/28-KiriKiri路线结论-v0.md:9-12,34-36,43-47,68-77,85,87-94` |
| 适配器契约 | `docs/35-KKZ适配器设计-v0.md:18,33,50,66-81,87-100,117-130,151-152,164-168,210-213` |
| 事故与回滚纪律 | `docs/38-事故通报与恢复记录-v0.md` |
| 复用点/校验/verify | `docs/iteration/31-kkz-adapter-design.md:16,22,28-37,53,57-60,65-69,73,81` |
| KKZ 文本表达式 | `docs/iteration/43-engine-recon-matrix.md:158` |
| XP3 静态 spike（二手） | `docs/iteration/42-kirikiri-static-archive-spike.md` |
| 外部资料汇编（二手） | `docs/iteration/40-vn-engine-text-survey.md` |
| exporter/ABI 实现参考 | `tools/kkz-proxy/kkz_proxy.cpp:17,382-435,401-405,862-876,891-899,931-1048` |
| 最小探针历史范式 | `src/experiments/kirkiri-tpm-probe/kkr_probe.cpp:102-116` |
| 原型源码/日志 | `experiments/krkrz-plugin-probe/`（`src/`、`host/`、`build/`、`evidence/`） |
| 本阶段 [实测] 清单 | `experiments/krkrz-plugin-probe/evidence/README.md` §1、§4、§5 |

## 附录 B · 本次未验证声明（防止误读）

1. 未把探针 DLL 放入任何游戏目录；未启动 KiriKiri Z 游戏进程做本阶段实验。
2. TJS 探测（`KRKRZ_PROBE_TJS=1`）从未在真实引擎执行，仅在合成宿主编译通过；真实引擎下可能崩溃。
3. 未做 x64 构建/验证；未研究 `plugin64`。
4. 本报告的中文译文缺口、TTS 发声、Steam 校验、杀软、签名强制等均为"未确认/历史结论"，不是本次实测。
5. 历史真机结论（docs/28 R24–R28）来自 2026-11 的 Steam 版实验，报告标注为 [文件]（历史实测记录），本次未复现、也未修改该游戏目录。
6. 本阶段未修改 `src/`、未 git commit/push、未写 `D:\Harness工作区\senren-banka-copy` 与 `D:\Steam`；新增文件仅位于 `docs/147-…md`、`experiments/krkrz-plugin-probe/`（后者被仓库 `.gitignore` 忽略，需 Lead 决定是否入库）。

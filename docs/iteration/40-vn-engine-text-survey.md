# 40 · VN 引擎「文本 / 控件 / 键盘」分层逆向路线（外部资料对齐）

状态：预研归档 + 本机探测；对应任务 task-62/63/64。
来源：2026-11-24 用户提供的外部资料汇编（Kirikiri/Ren'Py/CatSystem2/Artemis/Majiro/BGI/Ethornell/AliceSoft/YU-RIS/Softpal/Escu:de/NScripter + GARbro/VNTextPatch/Textractor/LunaHook/LunaTranslator）。
**该资料未经逐条核验，只作线索**；本文只把“我们本机验证过的事实”与“来自资料、待验证”的内容分开写。

## 1. 结论先行

1. **静态层先判断“驻留层”，再谈解密**：封包 → 脚本 → 字符串表 → 运行时；多数 VN 的“文本加密”其实是混淆/编码，不是密码学。
2. **静态走不通时，改走运行时 hook** 是正路：不要为了一个游戏硬啃它的私有加密算法（不可维护、易随更新失效）。
3. **Forge 的落点**不是做第二个 GARbro/Textractor，而是：
   - 静态可解时：把文本语料、脚本结构、标签/控件映射接进 `analyze` 与 `a11y-brief`（省 AI/人工逆向力气）；
   - 静态不可解时：输出“为什么不可解 + 运行期路线 + 需要的证据”，并优先复用成熟运行时方案（KKZ 用用户自己的 MIT 代理；Ren'Py 用 rpy 注入；Unity 已自有 Hook）。
4. 本机样本已经能说明两条路线都存在：
   - **SenrenBanka（KiriKiriZ）**：`.xp3` 头是标准 XP3 magic，但全文件找不到索引标签 `File`、尾部为高熵字节、每包带 Steam 风格 `.sig` → 当初判断“静态解包未通”；**round13 已推翻并细化**（见 §1.5 与 `42-kirikiri-static-archive-spike.md`）：容器是**自定义 `sen:`/`hnfn` 目录 + 两层 zlib**，可静态读出条目，但**文本资源是应用层加密**（单字节 XOR 最佳可打印比 0.637–0.891），不硬啃；改走运行期 KKZ 代理路线（见 `31-kkz-adapter-design.md`）。
   - **DDLC（Ren'Py）**：`.rpa` 为明文 `RPA-3.0` 头，静态文本层可解 → 可把脚本/台词变成简报语料（round13 已实测：35 个 rpyc / 10,821 Say，见 `41-renpy-static-text-spike.md`）。

## 2. 资料里值得采用的方法（按引擎族压缩）

### 2.1 Kirikiri / KAG / TJS2（本机样本：SenrenBanka）
- 文本常在 `.ks`/`.scn`/`.tjs`；封包 `.xp3`。
- 常见“加密”其实是：脚本 scramble（文件头 `FE FE 00 FF`，用 KirikiriDescrambler 还原）、或整包未加密回写（`version.dll` 让引擎跳过解密，配 `Xp3Pack` 生成未加密 `.xp3`）。
- 运行时：Textractor 的 Kirikiri hook 落在引擎文本显示函数前；KAG 脚本层输入处理在 TJS2/KAG 标签里。
- 对 Forge：优先复用用户自己的 `SenrenBanka-For-Accessibility`（MIT，a11y6.cpp V2Link 插件 + 轮询 + 朗读链）与 `kkz-proxy`（换 `plugin\*.dll`，不碰 `data.xp3`）——这正是“静态不通 → 运行时”的样板。

### 2.2 Ren'Py（本机样本：DDLC、mei、永恒与星辰与日常）
- `.rpa` 是归档层（`RPA-3.0` 头 + zlib/pickle 索引），正文在 `.rpy`/`.rpyc`；`.rpyc` 可用 unrpyc 反编译。
- 界面字符串未必进翻译模板，需要源码/字符串扫描补。
- 输入是 `renpy.input()` 返回值，逻辑层后处理，不需要驱动层。
- 对 Forge：静态文本可做“台词语料 + 标签表”；已有 Ren'Py 运行时适配（注入 rpy/speech 链），可把两者并为一份 brief。

### 2.3 BGI/Ethornell、Majiro、CatSystem2、Artemis、AliceSoft、YU-RIS、Softpal、Escu:de、NScripter
资料给出的核心判断（待核验）：
- BGI：`.bsd/.bpd` 字节码，靠反汇编提取字符串（`Bgi_asdis`），不是“找密文”。
- Majiro：`.arc` 封包 v2/v3（v3 有 1024 字节 XOR），`.mjo` 可用字符串编辑器。
- CatSystem2：`.cst` 可解包为文本+metadata、改后重打包；`.int` 可“无加密重打包”绕开。
- Artemis：`.pfs` 解包后 `.ast` 是 Lua 表文本；`.asb` 需反编译；可尝试删 `root.pfs` 走散文件。
- AliceSoft：`.ain` 里 MSG0/STR0 字符串表；注意 CP932/GBK 混用与“字符串用于逻辑判断”的坑。
- YU-RIS：新版 `.ybn` XOR，先猜 key 再读字符串表；注意 `update1.ypf` 覆盖顺序。
- Softpal：`.DAT` 首字节 `0x24` 触发原地解密；免解密路径可改首字节走明文。
- Escu:de：`scripts.bin` 压缩/编码；还要处理自绘字库映射。
- NScripter：`.nsa/.nsa2` 封包 + 明文/简单压缩脚本。

### 2.4 通用工具链（只作参照，不直接捆绑）
- **GARbro**：封包层入口/格式识别，数百格式；适合人工排查，不适合作为 Forge 运行时依赖。
- **VNTextPatch**：跨引擎文本提取/回注；当专用工具只能提取不能回注时是备选。
- **Textractor / LunaHook / LunaTranslator**：运行时文本流；也可作为“定位控件赋值/输入处理函数”的锚点。
- 许可与体积：先不捆绑第三方二进制；Forge 只做“识别 + 调用本机已有工具/代理”或自研最小实现。

## 3. Forge 现状对照（本机代码）

| 引擎族 | 检测 | 适配（分析/生成/部署/验证） | 本机样本 | 下一步 |
|---|---|---|---|---|
| Unity Mono | 已实现 | 全链（Hook/生成/BepInEx/verify） | 妹控计划等 | 继续提升 Hook 命中率 |
| Unity IL2CPP | 已实现检测 | 部分/实验 | manosaba 等 | 保持 |
| Ren'Py | 已实现 | 运行时注入（rpy 链） | DDLC/mei/永恒 | 静态文本层语料（P1） |
| RPG Maker MV/MZ | 已实现 | 全链（JS 插件） | 合成夹具 | 真机样本 |
| RPG Maker XP/VX/Ace | 检测 | 未实现 | To the Moon | 仅识别+文本层预研 |
| TyranoScript | 已实现 | L1（DOM 注入） | 合成夹具 | WebGAL 待样本 |
| GameCreator | 检测 | 未实现（canvas/加密 JS） | LoveNest | 限时 spike/仅识别 |
| KiriKiri / KKZ | 检测 | 未实现 | SenrenBanka | **P0 运行期代理 v0** |
| Nekonovel | 检测 | 未实现 | Lucy | 仅识别 |
| 其他资料族 | 未实现 | 未实现 | 无样本 | 仅识别签名（P3） |

## 4. 本机探测记录（2026-11-24）

### 4.1 SenrenBanka `.xp3`
- 头（scn.xp3，149,277,264 B）：
  `58 50 33 0D 0A 20 0A 1A 8B 67 01 | 17 00 00 00 00 00 00 00 | 01 00 00 00 80 00 00 00 00 00 00 00 | 5A B6 E5 08 00 00 00 00 | 89 50 4E 47 ...`
  - 开头有内嵌 PNG 警告图（"Warning: Extracting this archive may infringe on author's rights..."）。
- 全文件/末 2MB 搜不到索引标签 ASCII `File`；尾部高熵；每包有 `.sig`（`-- SIGNATURE - SHA256/PSS/RSA --`）。
- 判断：**不能按标准明文 XP3 直接解包**（加密索引/段，或 Steam 包装）；本轮不硬刚算法，转 KKZ 运行期路线（task-62 继续验证）。

### 4.2 DDLC `.rpa`
- `scripts.rpa/images.rpa/fonts.rpa/audio.rpa` 头均为 `RPA-3.0 00000000 <key>`（明文头）；静态解包可行（task-63 验证中）。

### 4.3 其他样本目录
- LoveNest（GameCreator）：NW.js `index.html` + `asset/` + `you/` + 加密 JS；根目录已有 `index.html.a11y-bak`（用户/前轮实验遗留），不改动。
- mei / 永恒与星辰与日常（Ren'Py）：目录已有 `a11y_speech.log`（此前运行时适配跑过），可作静态语料与运行日志对照。
- Lucy（Nekonovel）：`BGM.nkpack/Core.nkpack/FX.nkpack/Images.nkpack` + `Config.nkenv`；仅识别。
- To the Moon：RPG Maker 旧代（rm_xp_vx_ace），当前只识别。

## 5. 下一步（按优先级）

- **P0（0.2.90 主线）**：KiriKiriZ 运行期适配器 v0——复用 MIT a11y6.cpp + kkz-proxy；先做“代理载入→轮询→日志→朗读→安装/回滚→4 项 verify”，不碰 `data.xp3`。
- **P1**：Ren'Py 静态文本语料（RPA→rpyc 字符串）接入 `analyze`/`a11y-brief`，让 AI 知道“哪些台词/标签在哪个脚本”，减少盲猜。
- **P1**：`forge recon`（新命令）——对未知目录做“驻留层识别”：magic/扩展名 → 引擎族 → 封包/脚本/加密迹象 → 建议工具与下一步；不执行解密、不改游戏文件。
- **P2**：GameCreator/Nekonovel 的限时 spike；RPG Maker XP/VX/Ace 静态文本层预研。
- **P3**：资料中其余引擎只做签名识别（CatSystem2/Artemis/Majiro/BGI/AliceSoft/YU-RIS/Softpal/Escu:de/NScripter/NScripter），等样本再实现。

## 6. 不做的事（本轮红线）

- 不逆向/复刻商业加密算法，不内嵌第三方解密二进制；静态不通就说明并走运行期。
- 不把成规模商业文本搬进仓库（只留样例/统计）。
- 不改 `D:\steam` 原目录；所有样本副本放 `%TEMP%`。
- 不把“资料里说的”写成“我们验证过的”。

## 7. 待验证清单

1. SenrenBanka xp3 究竟是“索引加密”还是“Steam 包装”（task-62）。
2. DDLC rpyc 能提取到什么粒度（台词/标签），C# 迁移成本（task-63）。
3. 各引擎签名规则的准确率与误报（task-64）。
4. 本机 LoveNest/To the Moon/Lucy 的实际文件结构（task-64）。
5. KKZ 代理在 Steam 版 SenrenBanka 上的加载前提（`plugin/*.dll`、`.sig`、14 个插件 DLL 的代理目标是否需逐一探测）。

## 8. round13 落点（2026-11-24，进行中）

- **spike 报告已入仓**：`41-renpy-static-text-spike.md`（RPA/RPYC 可解、DDLC 10,821 Say）、`42-kirikiri-static-archive-spike.md`（容器 `sen:`/`hnfn` 可读、文本应用层加密不硬啃）、`43-engine-recon-matrix.md`（31 条签名草稿）；证据 `docs/iteration/evidence/engine-recon/engine-signatures-draft.json`。
- **检测补强已实现（未提交）**：`engine-fingerprints.json` 29→31 engines、32→36 rules：R33 NOA `.noa` magic、R34 Nitroplus NPK、R35 Tyrano 打包布局（`resources/app/...`）、R36 Electron unpacked；R20 补 nested `app.asar`。版本探针：Ren'Py 优先 `renpy/vc_version.py`，Tyrano 从 `data/system/Config.tjs` 的 `;version` 取 `measured`（`kag.js` 仅 hint）。三个 unknown（游郭惊梦 / I Walk Among Zombies / YOU and ME and HER）的入口缺口由这些规则覆盖。
- **Ren'Py 静态文本 C# MVP（task-65，已完成）**：`src/src/Forge.Core/Archives/RpaArchive.cs`（RPA-3.0/2.0 只读、key 异或、2/3 元组 chunk、路径穿越防护、`IsSafeEntryName`/`GetSafeRelativePath`）、`PickleReader.cs`（受限 pickle proto 0–5，不执行任意可调用对象）、`src/src/Forge.Core/Renpy/RenpyScriptText.cs`、`RenpyTextExtractor.cs`（RPC2 槽表 + legacy 无头 zlib、AST 遍历提 Say/菜单）；测试 65 条全绿，全量 Forge.Core.Tests 341 绿。**真实 DDLC `scripts.rpa` 只读验签 PASS**：42 条目 / 35 rpyc / Say 10,821 / 去重 8,360 / 字符 409,165 / 菜单项 48 / 菜单节点 14 / 协议 2×35，与 spike 基准逐文件 0 差异（修复 BININT 负数 bug 并加回归）。证据 `tmp/reverse/renpy-static/verify.txt`；未覆盖：slot2 翻译 AST、who 显示名映射、`{i}{b}` 标记剥离、多 chunk/前缀仅合成测试、Ren'Py 8.x proto 4/5 未实测。
- **检测补强已验证**：全量 **1324/1324 通过、0 失败**（Core 341、Detection 66、Gui 223、UnityMono 45、Generators 112、Verify 148、Ghidra 72、Cli 107、Il2Cpp 56、Renpy 44、Build 110）；`-warnaserror` 0/0。三个 unknown 用新 exe 复跑 detect **全部 0 unknown**：游郭惊梦→`tyranoscript` 0.92（R35，version 5.00 measured、kag plugin 500 仅 hint、electron_generic 被消歧抑制）、I Walk Among Zombies Vol.1→`noa_entisgls` 0.93（R33，magic `456e7469731a`）、YOU and ME and HER→`nitroplus_npk` 0.92（R34，magic `4e504b3301000000`）；证据 `docs/iteration/evidence/engine-recon/detect-unknown-fixed-round13.txt`，日志 `docs/iteration/evidence/final/full-test-suite-0.2.89-r13.log`、`build-warnaserror-0.2.89-r13.log`。
- **task-47 表述澄清**：`src/docs/34-发布说明-v0.2.4.md:36` 的《千恋＊万花》与 `tmp/engine-research/R3-others.md:10` 的 SenrenBanka 是同一作品（Yuzusoft《千恋＊万花》，Steam 目录名 `SenrenBanka`，appid 1144400），不是两套样本，无需二选一。
- **未验证边界**：Ren'Py 8.x 协议 4/5 未实测；Kirikiri 文本加密不破解（运行期路线）；NOA/NPK 只有识别、无适配器。

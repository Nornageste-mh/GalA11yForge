# Ren'Py 静态文本层可解性 spike — RPA-3.0 解包 + .rpyc 文本提取

- 日期：2026-11-24
- 样本：`D:\steam\steamapps\common\Doki Doki Literature Club`（Ren'Py 6.99.12.4.2187，只读）
- 工作区：`01-galgame-a11y/gal-a11y-forge/tmp/reverse/renpy-spike/`
- 目标：验证"不运行游戏、无 Ren'Py/Python 运行时"的静态文本层可解性，并估算迁移到 Forge（C#）的成本
- 约束：只读样本、未运行游戏、未修改 `D:\steam`、未改 `src/`、未把大量受版权对话入库（仅保留截断样例行）

## TL;DR（结论与置信度）

1. **RPA-3.0 归档完全可解**：34 字节头 + zlib(pickle) 索引，索引条目以 `key` 异或混淆，`key=0x42424242` 仅用于去混淆、**不是加密**。DDLC 四个归档（scripts/fonts/images/audio）全部解出，清单含 42+12+455+64 条。**置信度：高（已验证）**——依据：引擎源码 `renpy/loader.py:131-158` 交叉验证 + 自写解析器解包 + 24 项自测。
2. **`.rpyc` 可无 Ren'Py 运行时解析**：RPYC2 容器（10 字节头 + 12 字节槽记录 + 逐槽 zlib）内是 **pickle（DDLC 为协议 2）**，slot 1 为 `(data, stmts)` AST；用"占位类反序列化器"即可在纯标准库环境还原 `Say/Menu/Define` 等节点。**未发现需要 `marshal` 的环节**（Ren'Py 的 AST 走 pickle；marshal 是 CPython .pyc 机制，Ren'Py 不使用）。**置信度：高（已验证）**——35/35 文件解析成功，且 slot1（原始 AST）与 slot2（静态变换 AST）的台词数量、文本逐条一致。
3. **DDLC 文本规模**：35 个 `.rpyc` 中静态可枚举 **10,821 句台词 / 409,165 字符**，去重 8,360 句；平均 37.8 字符、中位 34、P90 75、最长 170；**0 句超 200 字符**、0 句为空。**置信度：高（已验证，证据 JSON 可复算）**。
4. **文本不是"纯文本"**：151 句含 Ren'Py 文本标签（`{i 196、cps 51、nw 48、space 10、…}`），349 句含 `[变量]` 插值（`[player] 314 次`、`[gtext] 17 次` 等），1 句含 2 个非 ASCII 字符（"déjà vu"）。朗读/字幕要用**运行时处理后的文本**；静态层适合做清单、统计与风险预检。**置信度：高（已验证）**。
5. **说话人可静态解析**：6 个 Character 变量 + 旁白；其中 5 个动态显示名（`y/n/m/s` → `*_name` 变量，默认 Yuri/Natsuki/Monika/Sayori，剧情中会变 `???`/`Girl N`/乱码），`mc` → `persistent.playername`（运行时个人信息），`ny` 为静态 `"Nat & Yuri"`。行数分布：`m 2354 / mc 2138 / 旁白 1890 / y 1881 / n 1520 / s 1032 / ny 6`。**置信度：高（已验证）**。
6. **C# 迁移可做、无需第三方依赖**：需要 RPA 容器 + RPYC2 容器 + pickle 子集虚拟机（DDLC 实测 29 个 opcode，另有 RPA 索引用到的 `LONG1`；再并入 Ren'Py 8.x 的协议 4/5 后约 35 个，另预留 ~8 个健壮性 opcode）。估算 **2,070–2,980 行 C#、10–15 人日（2–3 人周）** 到"可用的静态文本清单 + a11y-brief 集成"；只做 RPA 解包清单约 2–3 人日。**置信度：中（工作量估算为推测）**。最大未验证项：现代 Ren'Py 8.x 的 `.rpyc`（协议 4/5、AST 形态漂移）。
7. **静态层与现有 overlay 是互补而非替代**：Forge 现设计用 6 个 `game/a11y_platform/*.rpy` 钩子 + `config.say_menu_text_filter` 在运行时拿文本，且明确"不解析 .rpa"。静态层的新增价值是**无运行时依赖的文本清单/字数统计/标签与插值风险预检/菜单清单/朗读词表准备**；生成器默认行为不必改。**置信度：高（代码已读）**。

## 1. 样本事实

- `game/` 目录只有 4 个 `.rpa` + `cache/`、`python-packages/`、`saves/`、`firstrun`；**没有散落的 `.rpy`/`.rpyc`**（剧本全部封在 `scripts.rpa` 里）。因此"源码路径"不存在，spike 走 `.rpyc` 路径。
- 引擎源码随游戏分发（`<game>/renpy/*.py`，Python 2 源码），作为格式权威参考；**无法在 Python 3 下 import**，只作阅读。
- 归档头实测为 34 字节：`RPA-3.0 <16 位十六进制索引偏移> <8 位十六进制 key>\n`，如 `scripts.rpa` = `RPA-3.0 00000000002951e0 42424242\n`。四个归档 key 均为 `0x42424242`。
- 清单（`evidence/scripts-rpa-list.json` 等，由 `rpa_tool.py info/list` 产出）：

| 归档 | 条目数 | 内容 | 说明 |
|---|---|---|---|
| scripts.rpa | 42 | 35 个 `.rpyc`、4 个 `.chr`、3 个 `.txt` | 2,707,188 字节 payload；35 个 rpyc 合计 2,430,362 字节 |
| fonts.rpa | 12 | 1 otf + 11 ttf | 字体可作 a11y 字体替换备选 |
| images.rpa | 455 | 13 jpg + 442 png | 未深入（超出本 spike 范围） |
| audio.rpa | 64 | 64 ogg | 未深入 |

- `.rpyc` 文件名（35）：`cgs, console, credits, definitions, effects, glitchtext, gui, options, poems, poems_special, screens, script, splash, transforms`；`script-ch0/1/2/3/4/5/10/20/21/22/23/30/40`；`script-exclusives-{natsuki,sayori,yuri}`、`script-exclusives2-{natsuki,yuri}`；`script-poemgame`、`script-poemresponses`、`script-poemresponses2`。另有 3 个 `.txt`（`CAN YOU HEAR ME.txt`、`iiii....txt`、`poemwords.txt`）与 4 个 `.chr` 角色文件（`.chr` 是伪装的图片/资源，Spike 未处理）。

## 2. RPA 解包原型（已验证）

算法（与引擎源码一致）：

```text
header  = f.readline()                     # b"RPA-3.0 " + offset(hex16) + " " + key(hex8) + "\n"
index   = pickle.loads(zlib.decompress(raw[offset:]))
for name, entries in index.items():
    for (off_masked, len_masked[, start]) in entries:
        off, size = off_masked ^ key, len_masked ^ key
        payload = raw[off + start : off + start + size]
```

实现 `rpa_tool.py`（纯标准库 `struct/zlib/pickle`）：

- `info`：版本、key、条目数、payload 总字节、格式识别；
- `list [--grep] [--json]`：文件名 + 尺寸；
- `extract --out DIR [--filter GLOB] [--manifest JSON] [--dry-run]`：解出文件、校验大小与 sha256、记录清单；
- 安全：索引里的文件名不许路径穿越（`../evil.txt` 被跳过，单测覆盖）；坏头/坏索引抛 `RpaError`，退出码 2。
- 兼容：RPA-3.0 与 RPA-2.0（无 key）均实现；RPA-1.0 与 3 元组条目（`start` 前缀）按引擎源码留有分支/说明，DDLC 未命中。

验证：4 个归档 `info/list` 通过；35 个 rpyc + 3 txt 解出后尺寸与 sha256 重算一致（`evidence/scripts-rpyc-manifest.json`）；与引擎源码逐字段对照通过。**已知边界**：只处理"key 异或"型归档；自定义 `loader`/加密 RPA 不在覆盖范围（未验证，DDLC 未出现）。

## 3. `.rpyc` 结构与解析（已验证）

RPYC2 容器（`renpy/script.py:454-527`，master 版仍一致）：

```text
"RENPY RPC2" (10 bytes)
重复 12 字节 little-endian 记录: <uint32 slot> <uint32 start> <uint32 length>
  - slot == 0 结束槽表
  - slot 1 = zlib.compress(pickle.dumps((data, stmts), 2))   # 原始 AST
  - slot 2 = 静态变换后的 AST（可选）
文件尾可带 16 字节 md5（DDLC 的 rpyc 就有，即使没有同名 .rpy）
legacy .rpyc（很老的 Ren'Py）= 整个文件 zlib(pickle)，无头，按 slot 1 处理
```

实测（`rpyc_text.py probe`）：`script-ch0.rpyc` 75,832 字节；slot1 start=46/len=28,643（解压 85,597 字节），slot2 start=28,689/len=47,127（解压 140,084 字节），尾 16 字节 md5；pickle 协议 2；slot1 解出 `(data, stmts)`，`data` 键为 `['key','version']`。

**不需要 Ren'Py 运行时的解析关键**（这就是 C# 端要复刻的形状）：

- AST 是 `renpy.ast.*` 类实例，pickle 里的类用 `GLOBAL` 引用；C# 侧只需"按名字建占位类"，不需要这些类的真实实现；
- 节点的 `__slots__` 使 pickle 状态为 `(None, {slotname: value})` 二元组；`Say` 的 slots：`who, who_fast, what, with_, interact, attributes`；
- `.next` 指针形成**环**（图遍历必须按 id 去重，不能递归到底）；
- `PyCode` 的 `__getstate__` 返回 4 元组 `(1, 源码表达式, (filename, line, PyExpr, mtime), mode)`，源码字符串在 `PyExpr`（`unicode` 子类）的 `__getnewargs__` 参数里；
- `Menu.items` 为 `[(label, condition, block), ...]`；`Define.varname/.code`、`Default.varname/.code` 可用于还原 `Character()` 与显示名默认值。

自测（`evidence/selftest.txt`，24/24 PASS）覆盖：RPA-3.0 两种 key 往返、RPA-2.0、解包内容一致、路径穿越拦截、坏头报错、截断槽表报错、**legacy 无头 rpyc** 解析结果与 RPYC2 版一致（same say count / same texts）。

## 4. 文本语料统计（已验证，可复算）

证据：`evidence/rpyc-stats.json`（逐文件）、`evidence/speakers.json`、`evidence/samples.txt`（70 条截断样例）。

| 指标 | 值 |
|---|---|
| `.rpyc` 文件 | 35（全部协议 2；legacy 0；slot2 存在 35/35） |
| 台词（Say 节点） | **10,821** |
| 台词字符数 | **409,165** |
| 去重文本 | 8,360 |
| 行长 | avg 37.8 / median 34 / P90 75 / max 170 / min 1 |
| >200 字符 | 0 |
| <5 字符 | 409（多为 `...`、`!` 等短句，属正常） |
| 含文本标签 `{...}` | 151 句 |
| 含插值 `[...]` | 349 句 |
| 非 ASCII | 1 句 / 2 字符（`é`、`à`） |
| 空台词 | 0 |
| Menu 节点 / 选项 | 14 / 48 |

台词量最大的文件（`say_count / say_chars / menu 选项数`）：

| 文件 | 台词 | 字符 | 菜单选项 |
|---|---|---|---|
| script-poemresponses.rpyc | 2142 | 74258 | 5 |
| script-ch4.rpyc | 1265 | 46095 | 2 |
| script-ch30.rpyc | 1101 | 61024 | 1 |
| script-ch3.rpyc | 761 | 26311 | 11 |
| script-ch2.rpyc | 574 | 20131 | 3 |
| script-exclusives2-yuri.rpyc | 511 | 18132 | 0 |
| script-exclusives-natsuki.rpyc | 506 | 17534 | 0 |
| script-ch1.rpyc | 485 | 16642 | 4 |

13 个文件无台词（`definitions/screens/gui/options/transforms/...`），属配置/界面类脚本。

### 样例行（仅格式验证用途，已截断）

| 文件:行 | who | 原始文本 |
|---|---|---|
| script-ch0.rpyc:608 | s | `PLEASE MAKE IT STOP!` |
| script-ch1.rpyc:801 | `<narration>` | `If only I could get the chance to talk to her a little more...` |
| script-ch1.rpyc:331 | `<menu>` | `Help me, Sayori!!` |
| script-ch21.rpyc:446 | y | `But I really appreciate you understan{fast}[gtext] [gtext][gtext]{nw}` |
| script-ch22.rpyc:659 | m | `Stop it!"{space=5000}{w=1.0}{nw}` |
| script-exclusives2-yuri.rpyc:815 | y | `Will{space=60}[gtext]{nw}` |
| script-poemresponses2.rpyc:749 | m | `Don't say I didn't warn you, [player].` |
| splash.rpyc:231 | `<menu>` | `A previous save file has been found. ...` |

## 5. 说话人解析（已验证）

`rpyc_text.py speakers` 从 `Define/Default/Python` 节点还原：

| 变量 | 显示名来源 | 默认/观测值 | 行数 |
|---|---|---|---|
| s | `s_name`（动态） | Sayori；`???` | 1032 |
| y | `y_name`（动态） | Yuri；`???`、`Girl 1` | 1881 |
| n | `n_name`（动态） | Natsuki；`Girl 2` | 1520 |
| m | `m_name`（动态） | Monika；`???`、`Girl 3`、`glitchtext(12)` | 2354 |
| mc | `persistent.playername` | 运行时个人名（`player` 默认值是 `persistent.playername`） | 2138 |
| ny | 静态 `"Nat & Yuri"` | 固定 | 6 |
| narrator | 无名字 | — | 1890 |

结论：**静态层能给出"谁在说、显示名可能是什么"的骨架，但显示名是运行期变量，最终朗读名必须以运行时值为准**。`mc` 的 `persistent.playername` 还涉及玩家个人信息，a11y 清单里不要落盘具体值。

## 6. 编码与异常

- 全库 UTF-8 解码成功；唯一非 ASCII 是 `é`/`à`，说明 DDLC 英文原文几乎全 ASCII，**但解码路径按 UTF-8（surrogateescape 容错）实现**，为中文/俄文等本地化游戏留出空间。
- 反序列化只读、无副作用；没有遇到 `REDUCE/INST/PERSID/EXT/FRAME`（DDLC 是协议 2）。协议 4/5 会出现 `FRAME/MEMOIZE/SHORT_BINUNICODE/STACK_GLOBAL`（见 §7）。
- 缺失/异常：0 个解析失败、0 个 legacy、0 个空台词；`scripts.rpa` 里 4 个 `.chr` 与 3 个 `.txt` 不在文本层范围（`.chr` 实际是图片资源，Spike 未展开）。

## 7. a11y-brief 的"文本语料"形态建议

不建议把全量台词写进 `01-analyze/`（体积 + 版权）。建议在 `a11y-brief.json` 增加**摘要式** `textCorpus` 字段（结论 + 证据 + 置信度 + 边界），样例只放 5–10 条：

```json
"textCorpus": {
  "schemaVersion": 1,
  "confidence": "high | medium | low",
  "source": {
    "engine": "renpy", "engineVersion": "6.99.12.4.2187",
    "archives": [{"name": "scripts.rpa", "format": "RPA-3.0", "entries": 42, "bytes": 2707188}],
    "rpycFiles": 35, "rpycBytes": 2430362,
    "method": "static-only (no game run, no renpy runtime)"
  },
  "dialogue": {
    "lines": 10821, "chars": 409165, "distinctTexts": 8360,
    "lineLength": {"avg": 37.8, "median": 34, "p90": 75, "max": 170},
    "linesWithMarkup": 151, "linesWithInterpolation": 349, "emptyLines": 0
  },
  "menus": {"nodes": 14, "items": 48},
  "speakers": [
    {"key": "m", "display": "dynamic:m_name", "knownValues": ["Monika", "???", "Girl 3"], "lines": 2354},
    {"key": "narrator", "display": null, "lines": 1890}
  ],
  "normalization": {
    "markupTags": ["i", "cps", "nw", "space", "fast", "w", "color"],
    "interpolations": ["player", "gtext", "ch*_name", "ch*_winner"],
    "policy": "strip {tags}, keep visible text, flag [interp] lines"
  },
  "samples": [{"file": "script-ch0.rpyc", "line": 608, "who": "s", "text": "PLEASE MAKE IT STOP!"}],
  "boundaries": [
    "runtime-only effects not covered (glitchtext/glitch shaders)",
    "Ren'Py 8.x (pickle protocol 4/5) not verified on this sample",
    "custom RPA loaders / encrypted archives not covered"
  ]
}
```

可直接写进 a11y-brief 的"结论"模板：

- `文本层可静态枚举：10,821 句 / 409,165 字符，来自 35 个 .rpyc（RPA-3.0）；格式已与引擎源码交叉验证，slot1/slot2 双通道逐条一致。`
- `对话含 151 句 Ren'Py 文本标签与 349 句 [变量] 插值（[player] 314 次），另有 1 句非 ASCII；朗读与字幕应以运行时 say_menu_text_filter 处理后的文本为准，静态层用于清单/统计/风险预检。`
- `说话人 5 个为动态显示名（剧情中会变为 ??? / Girl N / 乱码），旁白无名字；mc 使用 persistent.playername（玩家个人信息，不应落盘）。`
- `a11y 风险预检（静态可发现）：{cps=…} 51 处（打字机节奏影响屏幕阅读器整句朗读）、{nw} 48 处（等待输入语义）、超长停顿 {space=…} 10 处、含 11 个选项的"乱码菜单"（ch23:410）。`

## 8. C# 迁移评估（Forge · 无 Python 运行时）

### 8.1 需要实现的三层

| 层 | 内容 | 预估 LOC | 人日 | 风险 |
|---|---|---|---|---|
| RPA 容器 | 头解析（3.0/2.0）、索引反混淆、条目读取、路径安全、清单 | 250–350 | 2 | 低 |
| Pickle VM 子集 | ~35 个 opcode、memo 表、`FRAME`、`GLOBAL/STACK_GLOBAL` 白名单、`NEWOBJ/BUILD/REDUCE`、占位类注册 + 三种 state 形状 | 700–900 | 4 | 中 |
| RPYC2 容器 | 头/槽表/trailing md5/legacy 回退 | 120–180 | 1 | 低 |
| AST 提取 | 图遍历防环、Say/Menu/Define/Character、PyCode 源码 | 250–350 | 2 | 中 |
| 文本规范化 | Ren'Py 标签剥离、`[interp]` 标记、转义、朗读准备 | 150–250 | 1.5 | 低 |
| 语料模型 + 集成 | `textCorpus` 模型、analysis/a11y-brief 输出、CLI、缓存 | 300–450 | 2 | 低 |
| 测试 | xUnit + 真实样本回归 + 模糊测试 | 300–500 | 2 | 中 |

**合计约 2,070–2,980 行 C#，模块人日合计 14.5，考虑并行与裁剪按 10–15 人日（2–3 人周）单人估算**；MVP（只做 RPA `list` + 索引统计）2–3 人日。以下为**推测**部分：实际取决于团队对 pickle VM 的测试强度与是否要支持 Ren'Py 8.x。

### 8.2 pickle opcode 清单（C# 必须覆盖）

DDLC 真实语料（协议 2）实测 29 类、972,025 个 opcode；把"占位图重新 pickle 到协议 2/4/5"实验（`evidence/proto-opcodes.json`）的并集为 **31 类**，再补 `LONG1`（RPA 索引实测用到）与若干健壮性 opcode：

- 基础：`PROTO STOP MARK NONE NEWTRUE NEWFALSE BININT BININT1 BININT2 LONG1 TUPLE TUPLE1 TUPLE2 TUPLE3 EMPTY_TUPLE EMPTY_LIST EMPTY_DICT`
- 容器/修改：`APPEND APPENDS SETITEM SETITEMS`
- memo：`BINPUT BINGET LONG_BINPUT LONG_BINGET MEMOIZE`
- 字符串/类：`BINUNICODE SHORT_BINUNICODE BINUNICODE8 SHORT_BINSTRING GLOBAL STACK_GLOBAL`
- 对象：`NEWOBJ BUILD`
- 协议 4/5 帧：`FRAME`
- 建议预留：`REDUCE NEWOBJ_EX BINBYTES SHORT_BINBYTES EMPTY_SET FROZENSET ADDITEMS LONG4`（Ren'Py 8.x / 未来对象可能出现）

**.NET 8 自带 `System.IO.Compression.ZLibStream`**，无需 NuGet；pickle VM 纯手写（不能用 BinaryFormatter，且 `System.Formats` 无 pickle）。

### 8.3 与现有 Forge 适配器的关系

现有 `Forge.Adapters.Renpy` 是 overlay-only（6 个 `game/a11y_platform/*.rpy` 钩子 + `say_menu_text_filter`），且 `RenpyAnalyzer.cs:8` / `RenpyInspector.cs:6` / `RenpyVerifier.cs:140` 明确"不解析 .rpa"。静态层建议作为**新增只读能力**：

```text
src/src/Forge.Adapters.Renpy/Internal/
  RenpyRpaReader.cs       # RPA-3.0/2.0 容器 + 索引（pickle 复用）
  RenpyPickleReader.cs    # pickle VM 子集 + 占位类 + state 形状
  RenpyRpycReader.cs      # RPYC2 容器 + legacy 回退
  RenpyTextExtractor.cs   # AST 图遍历 + Say/Menu/Define/Character
  RenpyTextNormalizer.cs  # 标签/插值/转义 → 朗读用文本
  RenpyTextCorpus.cs      # textCorpus 模型 + 统计
```

接入点：`RenpyAnalyzer` 生成 `analysis.json` 时追加 `textCorpus`（只读、可关闭），`RenpyGenerator` 默认行为不变；也可独立命令 `forge analyze-renpy-text`。

### 8.4 风险

| 风险 | 等级 | 说明 | 缓解 |
|---|---|---|---|
| Ren'Py 8.x 协议 4/5 未实测 | 中 | DDLC 是 6.99/协议 2；8.x 用 `HIGHEST_PROTOCOL`（master 源码已验证，具体小版本未验证） | 先支持协议 4/5 全 opcode + 用任意 Ren'Py 8.x 游戏冒烟 |
| AST 形态漂移 | 中 | 新版可能给 Say/Menu 加 slot 或改 PyCode 状态 | 占位类 + 未知 state 形状宽容处理；以"能否收集到字符串/节点"为验收 |
| 自定义 `REDUCE` / 非常规对象 | 低-中 | 目前样本没有；未来版本可能出现 | VM 预留 REDUCE/NEWOBJ_EX |
| 加密/自定义 RPA/loader | 低 | DDLC 未出现 | 明确不承诺，报"不支持" |
| 大游戏性能/内存 | 低 | 本文本量级下 Python 1.3s/35 文件；C# 预期同级或更快 | 流式读取、Dictionary 复用 |
| 版权/隐私 | 中 | 全量台词是受版权文本；`persistent.playername` 是个人信息 | 只落摘要 + 少量样例；不落全量；注明用途 |

## 9. 复现命令（PowerShell，工作目录 = 本 spike 目录）

```powershell
$py = 'D:\python\python.exe'
$game = 'D:\steam\steamapps\common\Doki Doki Literature Club\game'

# 1) RPA 清单（只读）
& $py rpa_tool.py info "$game\scripts.rpa"
& $py rpa_tool.py list "$game\scripts.rpa" --json evidence/scripts-rpa-list.json

# 2) 提取全部 rpyc（约 2.4MB，仅在需要重算统计时执行；本目录只保留 4 个样例）
& $py rpa_tool.py extract "$game\scripts.rpa" --out extracted/scripts --filter "*.rpyc" --manifest evidence/scripts-rpyc-manifest.json

# 3) 文本统计 + 样例（≤70 行）+ 说话人
& $py rpyc_text.py analyze extracted/scripts --json evidence/rpyc-stats.json --samples evidence/samples.txt
& $py rpyc_text.py speakers extracted/scripts --json evidence/speakers.json

# 4) C# 工作量证据：pickle opcode 直方图 + 协议 2/4/5 重打包实验
& $py rpyc_text.py opcodes extracted/scripts --json evidence/pickle-opcodes.json
& $py proto_opcodes.py --json evidence/proto-opcodes.json

# 5) 自测（合成 RPA + 恶意索引 + legacy rpyc）
& $py selftest.py
```

## 10. 已验证 / 推测 / 未验证

**已验证（本 spike 实测）**
- RPA-3.0 头/索引/key 去混淆、四归档清单；RPA-2.0 兼容路径；24 项自测全过。
- RPYC2 槽表、slot1/slot2、trailing md5、legacy 回退；35/35 DDLC 文件解析成功且 slot1↔slot2 逐条一致。
- DDLC 10,821 句/409,165 字符、标签 151、插值 349、非 ASCII 1、菜单 14/48、说话人映射与行数分布。
- pickle 协议 2、29 类 opcode 实测；协议 4/5 重打包实验的 opcode 并集 31 类；`ZLibStream` 可实现（.NET 8 API 存在，未写 C# 代码验证）。
- Forge 现有 Ren'Py 适配器为 overlay-only（源码已读：`RenpyAnalyzer.cs:8`、`RenpyInspector.cs:6`、`RenpyVerifier.cs:140`）。

**推测（有依据但未在本样本验证）**
- Ren'Py 8.x 的 `.rpyc` 为协议 4/5 且 AST 形态与 6.99 接近（依据 master `renpy/compat/pickle.py` 的 `PROTOCOL = pickle.HIGHEST_PROTOCOL`；没有 8.x 样本实测）。
- C# 工作量 7–12 人日、LOC 估算；实际随测试要求浮动。
- 现代版本可能出现的 `REDUCE/NEWOBJ_EX` 等对象路径。

**未验证**
- 其他引擎/游戏（Unity/KiriKiri 等）的文件格式差异（不在本 spike 范围）。
- RPA 加密/混淆变体、Ren'Py 的 `renpy/tools/archiver.py` 生成的"3 元组条目"实际路径。
- 游戏运行期文本（打字机、glitch 效果后处理）与静态文本的差异——按设计不运行游戏。
- 本地化（中/俄等）版本的编码与换行差异（预期 UTF-8，未实测）。

## 11. 产物清单

| 文件 | 说明 |
|---|---|
| `rpa_tool.py` | RPA-3.0/2.0 解析器：`info` / `list` / `extract`（纯标准库） |
| `rpyc_text.py` | RPYC2 解析 + 占位反序列化 + `analyze` / `probe` / `opcodes` / `speakers` |
| `proto_opcodes.py` | 协议 2/4/5 重打包 opcode 对比实验（C# 工作量证据） |
| `selftest.py` | 24 项自测（合成归档 + 恶意索引 + legacy rpyc） |
| `evidence/scripts-rpa-list.json` | 归档清单（scripts.rpa 42 条） |
| `evidence/scripts-rpyc-manifest.json` | 35 个 rpyc 的尺寸/sha256 清单 |
| `evidence/rpyc-stats.json` | 逐文件文本统计 + 总表 |
| `evidence/speakers.json` | 角色/显示名/行数 |
| `evidence/samples.txt` | 70 条截断样例（格式证据） |
| `evidence/pickle-opcodes.json` | DDLC 真实语料的 opcode 直方图 |
| `evidence/proto-opcodes.json` | 协议 2/4/5 重打包的 opcode 并集 |
| `evidence/selftest.txt` | 24/24 PASS 记录 |
| `extracted/scripts/*.rpyc` | 仅 4 个样例文件（script-ch0、script-ch10、script-ch23、glitchtext）；全量可复现但不入库 |

## 12. 边界声明

- 未运行游戏；未修改 `D:\steam` 下任何文件；未改 `src/`、未 git commit（项目目录本身不是 git 仓库）。
- 未搬运大量受版权对话：`evidence/samples.txt` 只保留 70 条截断行，`extracted/` 只留 4 个 `.rpyc` 样例；全量提取命令在 §9 可由使用者在自己合法拥有的副本上重放。
- 本报告把"格式已验证"（能稳定解析）与"内容语义已验证"分开；对 Ren'Py 8.x 与运行期行为没有宣称。

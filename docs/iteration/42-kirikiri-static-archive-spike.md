# SenrenBanka（KiriKiriZ / Steam 版）XP3 静态解包可行性 spike 报告

- 任务：`task-62`（kirikiri-spike）
- 日期：2026-11-24
- 样本：`D:\steam\steamapps\common\SenrenBanka`（Steam 版，KiriKiriZ / SenrenBanka.exe v1.2.0.3 x86），**全程只读**
- 工具：`tmp/reverse/kirikiri-spike/probe.ps1`（PowerShell 7.7.0，.NET `ZLibStream`）
- 证据日志（本报告所有 `[实测]` 都可在其中复现）：
  - `tmp/reverse/kirikiri-spike/logs/probe-20261124-153028.log` / `.json` — 5 个主档全量（含全文件 tag 扫描 + 样本抽取）
  - `tmp/reverse/kirikiri-spike/logs/probe-20261124-153511.log` / `.json` — 全部 14 个 .xp3 结构核对
- 报告不含游戏文本/资源；只记录文件名、长度、偏移、哈希、前 32 字节 hex 等结构信息。

---

## 0. 结论摘要（10 行）

1. **静态解包可行**：本机 14 个 `.xp3` 全部用纯静态方法解析出版本头、尾部索引、外层 `sen:` 索引与内层目录；条目名、原始/存储大小、段偏移全部可读。**不运行游戏、不需要任何密钥**。[实测]
2. **不是“加密索引”**：全文件（合计约 6.4 GB）明文 tag 扫描 `File/segm/adlr/sen:` 命中 0（data.xp3 的 1 次是压缩数据中的巧合）；索引是两层 zlib 流，解压后是标准 XP3 `File`/`adlr`/`segm`/`info` 结构。[实测]
3. **也不是“Steam 封装容器”**：文件头就是原生 XP3 magic；Steam 痕迹只出现在外层索引头的 UTF-16LE `Steam` 字段、同名 `.sig`（212 B）和 `SenrenBanka.exe` 的 Steam DRM 上，均不影响解析。[实测/推断]
4. 文件内容（段）按 `flag` 有两种存储：原样（`flag=0, arc==org`）或 zlib（`flag=1, arc<org`）。[实测]
5. 内容层另有**按文件不同的单字节 XOR 混淆**：已验证 `steam.tjs=0xE4`、`startup.tjs=0x01`、PNG`=0xA5`、PSB`=0xE1`；key 可用已知魔数反推，因此**二进制资源可还原**。[实测]
6. 但**文本类资源有更强的应用层加密**：`syslangtext_cn.ini`、`exchview.ini`、`AppConfig.tjs`、`custom.ks` 在 0..255 单字节 XOR 下都得不到可读文本（最佳可打印比 0.637–0.891，全部 <0.90）→ 这部分**静态解包不可行**（本 spike 不做破解）。[实测]
7. 剧本 `.ks.scn` **不是文本**，是 PSB（PackinOne）二进制容器（XOR 0xE1 后可见 magic `PSB\0`），运行库是 `plugin\PackinOne.dll`；PSB 内部结构未分析。[实测/未验证]
8. `.sig` = 212 B（32 B 文本头 + base64，解码 128 B），逐档不同；生成方/校验方与 Steam 的关系**未验证**；“运行时引擎不校验 .sig”有上游注入实测与官方 `patch.xp3` 生效两条旁证（非本 spike 独立验证）。[文件/未验证]
9. **现场状态（重要）**：`data.xp3` 与 `data.xp3.back` **逐字节相同**（整档 SHA256 一致），其 `startup.tjs` 为 **1,300 B**（上游注入版是 1,404 B）→ 当前 `data.xp3` 是**未注入的原版**。[实测]
10. 对 KKZ 适配器：**静态解包不是运行期路线的前置条件**（运行期走 V2Link + TJS 轮询）；静态解析只用于枚举文件名/大小、核对插件引用等辅助证据。运行期前提与 `data.xp3` 红线见 §7，需要 Lead 决策的点见 §9。

---

## 1. 方法与只读承诺

`probe.ps1` 分 10 段输出（A–J）：清单/头与 tail/索引可读性/全文件 tag 扫描/样本抽取/`0x78DA` 复现/熵/序言/`.sig`/目录现状，并把结果同时写 `logs\probe-<stamp>.log` 与 `.json`。

- 打开方式：`[System.IO.File]::Open(path, Open, Read, ReadWrite|Delete)` — **只读**，不写、不改、不删 `D:\steam` 下任何文件。[实测]
- 不运行游戏、不加载任何 DLL、不联网、不下载。
- 日志只落“文件名、长度、偏移、SHA256 前缀、前 32 B hex、可打印/零字节/UTF-16 比例、熵”。

复跑：

```powershell
cd 01-galgame-a11y\gal-a11y-forge\tmp\reverse\kirikiri-spike
pwsh -NoProfile -File .\probe.ps1                                     # 默认 5 主档 + 全文件扫描（约 92 s）
pwsh -NoProfile -File .\probe.ps1 -NoFullScan -SkipExtract            # 只解析结构（快，约 10 s/14 档）
pwsh -NoProfile -File .\probe.ps1 -Files 'adult.xp3,voice.xp3' -NoFullScan -SkipExtract
```

---

## 2. 已验证：14 个档结构完全同构 [实测]

| 文件 | 大小(B) | tail_off (hex) | tail 距文件尾(B) | File 记录/内层条目 |
|---|---:|---|---:|---|
| adult.xp3 | 855,155,801 | 855,116,639 (`0x32F80B5F`) | 39,162 | 861 / 861 |
| adult2.xp3 | 1,578,705,704 | 1,578,701,430 (`0x5E191276`) | 4,274 | 75 / 75 |
| bgimage.xp3 | 303,776,952 | 303,771,835 (`0x121B30BB`) | 5,117 | 98 / 98 |
| bgm.xp3 | 263,189,917 | 263,184,906 (`0x0FAFE20A`) | 5,011 | 104 / 104 |
| data.xp3 | 1,007,286,279 | 1,007,224,028 (`0x3C0904DC`) | 62,251 | **1,278 / 1,277** |
| evimage.xp3 | 789,239,689 | 789,217,299 (`0x2F0A8013`) | 22,390 | 447 / 447 |
| fgimage.xp3 | 352,931,287 | 352,844,958 (`0x1507FC9E`) | 86,329 | 1,804 / 1,804 |
| patch.xp3 | 291,227,767 | 291,222,440 (`0x115BB3A8`) | 5,327 | 94 / 94 |
| patch_extra.xp3 | 53,781,663 | 53,780,052 (`0x03349E54`) | 1,611 | 27 / 27 |
| scn.xp3 | 149,277,264 | 149,272,154 (`0x08E5B65A`) | 5,110 | 90 / 90 |
| steam.xp3 | 15,108 | 14,726 (`0x3986`) | 382 | 4 / 4 |
| video.xp3 | 1,819,550,428 | 1,819,549,387 (`0x6C741ECB`) | 1,041 | 15 / 15 |
| video2.xp3 | 1,760,103,913 | 1,760,102,860 (`0x68E909CC`) | 1,053 | 15 / 15 |
| voice.xp3 | 1,292,964,454 | 1,291,050,916 (`0x4CF3DFA4`) | 1,913,538 | **43,520 / 43,520** |

- 14/14 解析成功，无失败项；`data.xp3` 的 `File` 记录比内层条目多 1（原因未验证，见 §9）。
- 每个 `.xp3` 都有同名 `.sig`（212 B，见 §6）。

---

## 3. 已验证：XP3 容器与索引结构（hex 证据）

### 3.1 文件头 40 B（14 档逐字节相同）

```
0x00  58 50 33 0D 0A 20 0A 1A 8B 67 01                    XP3 magic（11 B）
0x0B  17 00 00 00 00 00 00 00 01 00 00 00 80 00 00 00
      00 00 00 00 00                                    21 B 跨档常量（含义未解码）
0x20  <QWORD LE: tail_off>                                尾部索引块偏移
0x28  89 50 4E 47 0A 1A 0A 00 00 00 0D 49 48 44 52 ...
      00 00 00 01 00 00 00 01 08 02 00 00 00 90 77 53 DE
      00 00 00 A5 74 45 58 74 57 61 72 6E 69 6E 67 00 ... 48 B 固定序言
```

- `0x0B..0x1F` 的 21 B 与 `0x28..0x57` 的 48 B 序言在 **14 个档中完全相同**。[实测]
- 序言是 1×1 PNG（IHDR 可从 0x33 辨认，随后 `tEXt` 块含 `Warning`），但 PNG 签名实测为
  `89 50 4E 47 0A 1A 0A 00`（标准为 `89 50 4E 47 0D 0A 1A 0A`，少一个 `0x0D`）。成因未验证，不影响解析。[实测/未验证]
- 每档**最小的段偏移都是 `0x58`（88）**，即正文数据从 0x28+48 开始；外层头里的 `data_start=40 (0x28)` 恰好指向序言起点（字段语义未验证）。

### 3.2 尾部索引（tail）

`tail = 1 B 版本(=1) + QWORD 压缩长度 + QWORD 解压长度 + zlib 流`。
steam.xp3 @0x3986 实测：

```
01 6D 01 00 00 00 00 00 00 | 10 03 00 00 00 00 00 00 | 78 DA 7D 92 BD 4A C3 50 18 ...
版本=1                     | zlib_size=365 (0x16D)    | raw_size=784 (0x310)    | zlib 流
```

### 3.3 外层索引（zlib 解压后，比如 data.xp3 解出 240,214 B）

```
73 65 6E 3A                                'sen:'                       （4 B）
28 00 00 00 00 00 00 00                    data_start = 40 (0x28)      （8 B）
<QWORD inner_off>                         内层目录在文件中的偏移        （8 B）
<u32 inner_size> <u32 inner_zsize>         内层目录解压/压缩长度        （8 B）
0A 00                                      marker_len = 10             （2 B）
43 53 4B 60 0A FF 07 4E B1 82              10 B 固定标记 'CSK…'         （10 B）
53 00 74 00 65 00 61 00 6D 00 00 00        UTF-16LE "Steam" + 00 00     （12 B）
然后：File 块 × N
```

`File` 块 = `'File' (4 B) + QWORD 块长`，内部子块：`adlr`（4 B 哈希）、`segm`（n×28 B 段表）、`info`。
段表项 28 B = `flag(u32) + off(u64) + org(u64) + arc(u64)`。

> 头 52 B 的字段布局与取值 14/14 一致 [实测]；各字段的中文语义（尤其 `'sen:'`、`CSK` 标记、`data_start`）是**推测**，未反编译验证。

### 3.4 内层目录（zlib 解压后）

目录项 = `magic(4, 固定 'hnfn' 0x686E666E) + u64 条目长度 + u32 adlr + u16 名长 + 名(UTF-16LE)`，按 `12+长度` 步进。
本解析器用“magic 重同步 + adlr 与 outer 记录交叉校验”成功解析出：
steam 4、scn 90、data 1,277、patch 94、patch_extra 27、voice 43,520 …（全 14 档、共 49,533 条目，与 §2 表一致）。[实测]

每档内层**第一条都是同一“反提取声明”条目**（明文、157 B、adlr=`0x689792E4`、sha256 前缀 `b91727af7ccf74f8`）：
名字 = `$$$ This is a protected archive. $$$ 著作者は…（重复 3 次）+ $$$ Warning! Extracting this archive may infringe on author's rights. …おそれがあります。.txt`。本报告不转写游戏内容，只记结构。

条目名示例（仅名字/大小）：`steam.xp3`: `achievement.ini`, `steam.tjs`, `steam_r18hack.tjs`；`scn.xp3`: 90 个 `NNN・标题verX.XX.ks.scn` + `scenelist.scn`；`data.xp3`: `AppConfig.tjs`, `font/*.tft`, `main/syslangtext_*.ini`, `startup.tjs`, `currev.ini` 等；`voice.xp3`: 43,520 个语音条目。

---

## 4. 已验证：索引可定位（判定“加密索引 / 加密段 / Steam 包装”）

全文件明文 tag 扫描（8 MB 流式、单遍 4 pattern，合计约 6.4 GB）：[实测]

| 档 | `File` | `segm` | `adlr` | `sen:` | 耗时 |
|---|---:|---:|---:|---:|---:|
| steam.xp3 | 0 | 0 | 0 | 0 | 0.0 s |
| scn.xp3 | 0 | 0 | 0 | 0 | 7.5 s |
| data.xp3 | **1** | **1** | 0 | 0 | 42.4 s |
| patch.xp3 | 0 | 0 | 0 | 0 | 12.2 s |
| patch_extra.xp3 | 0 | 0 | 0 | 0 | 2.2 s |

data.xp3 的命中在 `0x38340037`（1,007,286,279 B 文件的 37% 处），解压后该位置不是索引边界 → **压缩数据中的随机巧合**。[实测/推断]

**判定：**
- 索引**没有**以明文存在（否则会命中大量 `File`/`segm`）；
- 索引**没有**被加密（无需任何密钥即可两段 zlib 解压 + 完整结构与条目名）；
- 索引 = **两层 zlib 压缩流**（tail → outer；outer 头里 → inner），这是 SenrenBanka 自定义的 `'sen:'` outer 头，不是 Steam 容器（文件头仍是原生 XP3）。
- 段熵对照：数据区头 64K 熵 7.90–8.00、尾部原始 64K 7.39–7.95，而**解压后的 outer 只有 3.44–3.85** → 典型的“压缩而非加密（加密不会让结构熵降到 3.4）”。[实测]

---

## 5. 已验证：内容层加密分三档

### 5.1 段存储
- `flag=0` ⇒ `arc==org`，文件里原样存储；
- `flag=1` ⇒ `arc<org`，文件里是 zlib 流（先解压）。
  （样本 100% 符合；`flag` 只表示“是否压缩”，与内容是否混淆无关。）[实测]

### 5.2 单字节 XOR 混淆（可还原）

| 档 | 条目 | flag | 解压后头 7 B | 真实格式 | XOR key |
|---|---|---|---:|---:|---|
| steam.xp3 | `steam.tjs` | 1 | `B0 AE B7 D6 D5 D4 D4` | TJS2100 字节码 | **0xE4** |
| data.xp3 | `startup.tjs` | 1 | `55 4B 52 33 30 31 31` (UKR3011) | TJS2100 字节码 | **0x01** |
| fgimage.xp3 | `裸加工/ムラサメa_0_1948.png` | 0 | `2C F5 EB E2 A8 AF BF AF` | PNG | **0xA5** |
| scn.xp3 | `001・アーサー王ver1.07.ks.scn` | 0 | `B1 B2 A3 E1 E2 E1 E1 E1` | `PSB\0`（PackinOne） | **0xE1** |

key 的取得方式：**用已知魔数反推**——`key = 存档首字节 ^ 明文首字节`（`'T'=0x54`、`0x89`、`'P'=0x50`），再用后续字节验证。
因此对“已知格式”的二进制资源（TJS 字节码、PNG、Ogg、RIFF、PSB…）都能还原；**key 的生成规律未定位**（每档/每条目不同，见 §9）。[实测/未验证]

### 5.3 更强的应用层加密（静态不可解）

判据：对 0..255 每个单字节 key 计算前 512 B 的可打印 ASCII 比例，**≥0.90 才认定“可读文本”**。四个文本型样本全部不达标：[实测]

| 条目 | 长度 | flag | 头 32 B（截） | 最佳单字节 XOR 可打印比 |
|---|---:|---:|---|---:|
| `main/syslangtext_cn.ini` | 32,969 | 0 | `27 FF 00 FE FF 12 01 12 01 12 01 …` | 0.891（key 0x3C） |
| `main/exchview.ini` | 3,707 | 0 | `4B 4B B4 4A 4B A6 B5 AB …` | 0.818（key 0xDD） |
| `AppConfig.tjs` | 1,113 | 1 | `C8 C8 37 C9 C8 29 36 29 …` | 0.654（key 0x4B） |
| `main/custom.ks` | 21,357 | 1 | `9B 9B 64 9A 80 70 65 6B …` | 0.637（key 0x28） |

- `syslangtext_cn.ini`（界面文案表）在 `flag=0` 原样存储下就是乱码，与上游 R3 项目“解出来是乱码（UTF-16/UTF-8 都试过）”的独立结论一致 → 这是**游戏自己的资源加密**，不是 XP3 层的。[实测/文件]
- 结论：XP3 容器能解包 ≠ 内容能解密。这两件事必须分开说。

### 5.4 PSB / PackinOne
`.ks.scn`（剧本）XOR 0xE1 后头为 `PSB\0`，是 PSB 二进制容器（`plugin\PackinOne.dll` 是它的运行库），不是 UTF-16 文本。PSB 内部结构、是否还有二次压缩/加密**未分析**。[实测/未验证]

---

## 6. `.sig`、散文件与现场状态

### 6.1 `.sig`
- 每个 `.xp3` 和 `SenrenBanka.exe` 都有同名 `.sig`，**212 B**：
  `-- SIGNATURE - SHA256/PSS/RSA --` + CRLF（32 B）+ 5 行 base64 文本，解码 **128 B**（RSA-1024 签名长度级别）。[实测]
- 逐档不同（`.sig` 文件本身的 SHA256 各不同；解码后前 12 B 也各不同，例：steam `c47e8bce…`、data `6ef71e20…`、patch `811bc893…`）。[实测]
- 生成方/校验方、是否 Steam DRM 相关：**未验证**（只记录结构，不猜测）。
- “运行时引擎不校验 .sig”：上游 R3 项目注入过 `data.xp3` 仍能启动、官方 `patch.xp3`（不在原签名清单内）能生效 → [文件] `tmp/engine-research/R3-kkz/.../DESIGN.md:410`、`CHANGELOG.md:399`；本 spike 未运行游戏，**未独立验证**。

### 6.2 散文件
- 根目录：14 个 `.xp3` + 各自 `.sig`、`data.xp3.back`、`SenrenBanka.cf`（221 B 明文配置：`datapath="$(appdata)/YuzuSoft/SenrenBanka"`、`vomstyle="layer"`、`wheel="message"`）、`SenrenBanka.exe`、`steam_api.dll`。
- **根目录没有散装 `.tjs` / `.tpm` / `Plugins.link`**；`plugin\` 59 个文件：官方 DLL（各有 `.sig`）+ 前一晚已装入的 a11y 补丁（`a11y.dll` 219,136 B、`a11y_labels*.ini`、`a11y_speech.ini`，均无 `.sig`）+ `nvdaControllerClient.dll`。
- 结论：**不存在“引擎会直接读取的未加密脚本散文件”可用来做注入**；能读的散文件只有 `SenrenBanka.cf`（配置项，不能注入代码，能力未验证）。[实测/未验证]

### 6.3 data.xp3 现场状态（重要）
- `data.xp3` 与 `data.xp3.back` 大小同为 1,007,286,279 B，**整档 SHA256 完全相同**：
  `24faa7597e6c3fffa082b5723c6bb9821dfc9b59e642ebd7cf9d981d02a6765d`。[实测，25 s]
- 但 mtime 不同：`data.xp3` = 2026-11-15 03:55:47，`data.xp3.back` = 2026-09-04 09:01:30。
- 其 `startup.tjs` = **1,300 B**（上游注入版替换为 1,404 B TJS2100 字节码）→ 当前 `data.xp3` 是**未注入的原版**，“11-15 的操作把 data.xp3 恢复成原版（或注入被回滚）”是最合理解释。[实测/推断]
- 含义：`plugin\a11y.dll` 虽在，但本作引擎不自动加载 `plugin\*.dll`、需要脚本 `Plugins.link`（上游结论），因此**当前游戏内 a11y 是否生效未验证、很可能未生效**——这直接影响 Lead 对“现场状态”的判断。本 spike 不运行游戏，未验证。

---

## 7. 运行期路线（kkz-proxy / V2Link）前提、风险与红线

依据仓库已有证据（本 spike 未新增运行期实验）：

- [文件] `src/docs/iteration/31-kkz-adapter-design.md` §4：上游 MIT `a11y6.cpp`（3,407 行）在 `V2Link`（约 :3326）里取 5 个 TVP 函数（含 `TVPDoTryBlock`）、`SetTimer(200 ms)` 轮询 `global.kag.historyLayer.currentInfo.plaintext` 等。
- [文件] `src/tools/kkz-proxy/install.ps1`（186 行）8 项校验：主 exe 存在 / 目标 DLL 存在 / 在 `plugin\` 或被 `Plugins.link` 引用 / 无 `<stem>_orig.dll` / 进程未运行 / 备份后复核 SHA256 / 回滚前校验代理哈希 / 还原后校验原件哈希；manifest + 回滚。
- [文件] `src/docs/28-KiriKiri路线结论-v0.md`：R24 把 `plugin\getSample.dll` 换成 87 KB 代理，**启动后 2.4 s V2Link 被调用**，转发同一 exporter 给原件，功能无损；R25 经 exporter 拿到 6 个 TVP/TJS 函数并 6/6 通过；R26 用 message-only 窗口 + 400 ms 定时器读到 8 行真实台词（`.disp/.text` 为空，`.plaintext` 有值）；回滚后 59 个 plugin 文件 + 33 个根文件逐 SHA256 复原。

### 前提清单（缺一不可）
1. **至少一个引擎会在启动早期加载并调用其 V2Link 的 `plugin\*.dll`**（已知可用：`getSample.dll`、`menu.dll`）；未被任何脚本 `Plugins.link` 的 DLL 代理不会触发。
2. 代理必须是 **x86 PE32 DLL**（本作是 32 位进程），导出 `V2Link`/`V2Unlink`/`GetModuleThreadModel`，内部把 exporter 转发给改名后的 `*_orig.dll`。
3. 需要**游戏目录写权限**（替换一个 DLL + 改名原件），安装前备份、安装后双哈希、失败可回滚（kkz-proxy 已具备，但属“改游戏目录”，需用户/Lead 授权）。
4. **不碰** `data.xp3` / `.sig` / 存档 / `steam_api.dll` / 其他 DLL；一次只动一个 DLL。
5. 运行环境：Windows 10、32 位进程；TJS 侧不能 `new Object()`（会 0xC0000409），状态机/缓冲/落盘放原生侧。
6. Steam 更新/完整性校验会覆盖改动 → 需要“重装/回滚”SOP。

### data.xp3 红线（为什么不走上游注入）
- 上游唯一可靠的“脚本里执行到我们代码”的位置是 `data.xp3` 内 `startup.tjs` 槽位；其注入器要重新生成约 985 MB（本机 1.0 GB）归档，且内层索引**不能按 adlr 重建**（会静默丢 18 个 storage）。[文件]
- 版权：分发物不得包含归档/资源；用户明确 `data.xp3` 红线；本机 `data.xp3` 当前与 `.back` 逐字节相同（未注入），要“生效”必须重新注入 1 GB 文件 → 收益（只是加载插件）远小于风险。
- 结论：**静态解包与上游注入都不推荐**；运行期优先 `kkz-proxy` 代理一个已加载的 plugin DLL。

---

## 8. 静态解包可行性结论（明确回答）

| 问题 | 结论 | 依据 |
|---|---|---|
| XP3 容器能否静态解析？ | **能**（14/14） | §2、§3 |
| 索引能否定位、条目能否枚举？ | **能**，不需密钥 | §3.3/§3.4、§4 |
| 是“加密索引”吗？ | **不是**，是两层 zlib | §4 |
| 是“Steam 包装”导致不能解吗？ | **不是** | §3、§6.1 |
| 二进制资源（TJS/PNG/Ogg/PSB…）能否还原？ | **能**（单字节 XOR，key 用魔数反推） | §5.2 |
| 文本资源（ini/ks 等）能否还原？ | **不能**（更强加密，不做破解） | §5.3 |
| 剧本 `.ks.scn` 能当文本读吗？ | **不能**，是 PSB 容器，需另解析（未做） | §5.4 |

**最小验证路径（已在本机跑通）**：`probe.ps1` 的 `Parse-Xp3` → `Get-OuterRecords` → `Get-InnerEntries` → `Get-EntryContent`（zlib/raw + 魔数反推 key）→ `Describe-Content`。
若 Lead 需要“解包工具”，可在这些函数上做只读 lister/exporter（约 100–200 行）；但**只导出二进制资源，不导出文本内容**（版权），并在输出里保留“反提取声明条目”原样。

---

## 9. 未验证 / 待确认（诚实边界）

1. outer 头 52 B 的字段语义（`sen:`、`CSK…` 标记、`data_start=40`、`Steam` 字段）**未反编译验证**；只验证了位置/取值/14 档一致。
2. 48 B 序言 PNG 签名少 `0x0D` 的成因**未验证**（不影响解析）。
3. 单字节 XOR **key 的生成规律未定位**（每档/每条目不同）；只验证“已知魔数可反推 key”。
4. 文本资源的加密算法**未分析**（本 spike 不做破解；上游也只做运行期读取）。
5. PSB（`.ks.scn`）内部结构**未分析**。
6. `.sig` 的生成方/校验方、与 Steam 的确切关系**未验证**；“运行时不校验”来自上游文档与官方 `patch.xp3` 生效两条旁证，本 spike 未运行游戏独立验证。
7. `data.xp3` “当前未注入”是从 SHA256 相同 + `startup.tjs` 1,300 B 推出的**推断**；`plugin\a11y.dll` 当前是否生效**未验证**（未运行游戏）。
8. `data.xp3` 的 `File` 记录（1,278）比内层条目（1,277）多 1、且 inner adlr 有 14 组重复（多出 18 个条目）——与上游“重建索引会丢 18 个 storage”呼应，但多出的那 1 条 File 记录是什么**未验证**。
9. task-47 的实测作品在两处文档间不一致：`src/docs/34-发布说明-v0.2.4.md:36` 说《千恋＊萬花》副本，`tmp/engine-research/R3-others.md:10` 说本机 SenrenBanka——**需 Lead 澄清**，以免把《千恋》结论当成本作结论。

## 10. 需要 Lead 决策的点

- **D1 静态解包工具**：本 spike 证明容器/索引/二进制资源可静态解包。是否需要产品化的 `xp3-lister`（只读清单 + 二进制资源导出，导出不含文本内容）？约 0.5–1 天。
- **D2 运行期验收环境**：kkz-proxy 代理需要在“可写副本或真实安装”上端到端跑一次（现有 install.ps1 具备备份/回滚）。本 spike 未运行游戏、未替换任何 DLL；需 Lead 明确允许的操作范围。
- **D3 文本类资源**：若要界面文案/剧本，建议走运行期 TJS 读取（与上游一致、版权更干净），**不建议**做静态解密逆向。

## 11. 产物清单与复跑

```
tmp\reverse\kirikiri-spike\
  probe.ps1                                # 只读探测脚本（可复跑，约 876 行）
  report.md                                # 本报告
  logs\probe-20261124-153028.log / .json   # 5 主档全量（[D] 全扫描 + [E] 抽取 + [E2][F][G][H][I][J]）
  logs\probe-20261124-153511.log / .json   # 14 档结构核对
  logs\probe-20261124-1528xx/1529xx/1530xx/153401.*  # 开发期中间运行，保留作审计轨迹
```

复跑见 §1；脚本只读、不写游戏目录、不运行游戏。本 spike 未改 `src\`/`src`、未 git commit、未动 `D:\steam`。

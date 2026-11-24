# 社区成熟补丁聚合站参照报告：g.lamb.tw（羊大遊樂園）

> 取证时间：2026-11-24（Asia/Shanghai）
> 取证方式：`curl.exe` 8.13.0 直连（未用代理）；补丁包**只解包 + 静态读取**，**未运行任何下载来的 exe / dll / 脚本**。
> 约束：本次只写 `tmp/real-machine/` 下的报告与下载物；未改 `src/`、`releases/`、`docs/`，未 git 提交。
> 标注约定：**[实测]** = 本次抓取/解包/读文件直接看到；**[推断]** = 由证据推理、未在真机游戏内验证。

---

## 0. 结论速览

1. **[实测] 站点性质**：`g.lamb.tw` 是个人维护的**无障碍游戏/MOD 索引与评测站**（Hugo 静态站，作者「小羔羊」），收 299 个 MOD、224 个纯音频游戏、71 个原生无障碍游戏、23 个网页游戏；自己**不托管**文件，全部外链到 GitHub Releases / Google 雲端硬碟 / `alist.lamb.tw`（作者自建下载站，只可直连具体 zip，目录浏览 HTTP 500）。
2. **[实测] 它不是一个"补丁仓库"，而是一套"社区补丁的验收档案"**：每个 MOD 页固定有 `无障碍模组作者 / 版本 / 最后更新 / 支持语言 / 下载地址 / 安装方式 / 卸载方式 / 已知瑕疵`，并明确区分「哪部分是无障碍模组做的」与「游戏原生就有的」。这是最值得直接照抄的部分。
3. **[实测] 站点方法论文章 `/ideal_accessibility/`** 给出了 7 条无障碍验收标准，并明确"最稳定可靠的做法，還是讓遊戲啟動時，透過系統機制或遊戲框架配套的擴充模組，載入無障礙模組"（即 BepInEx / MelonLoader / Ren'Py 运行时钩子），OCR 与外挂被列为次选。
4. **[实测] 本机 6 个游戏里 4 个在站上有专门补丁**：DDLC（Ren'Py + Unity 两版）、妹控计划、钟塔、SenrenBanka；**NEEDY GIRL OVERDOSE 与 I Walk Among Zombies 全站无收录**（299 条 MOD 标题全量核对）。
5. **[实测] 两个样本拆解**：Ren'Py 侧是**单个 `.rpyc` 运行时钩子**（压缩包 3.9 KB / rpyc 4.4 KB，不改游戏任何文件，卸载=删文件）；Unity Mono 侧是**整包 MelonLoader + 代理 `version.dll` + 一个 63 KB 的 Mod dll**（20.7 MB 压缩包，无任何说明档）。
6. **[实测] 对我们最有价值的三个参照点**：①"不改原文件、卸载=删一个文件"的交付形态；②"上下文状态机 + 强制键盘焦点 + 资源名→中文标签映射"的定位文本方式；③站点强制填写的"安装/卸载/已知瑕疵"字段。最没价值的：安装说明、i18n、版本同步（社区普遍缺失）。

---

## 1. 站点是什么 [实测]

| 项 | 值 |
|---|---|
| 域名/标题 | `https://g.lamb.tw/`，「羊大遊樂園」 |
| 作者 | 小羔羊（另有 `lamb.tw`、`blog.lamb.tw`） |
| 技术栈 | Hugo 0.148.2 静态站，nginx/1.24.0（Ubuntu），HTTP 200，首页 50,404 B，`Last-Modified: 2026-11-19` |
| 规模 | `sitemap.xml` 共 741 URL：`/mod/` 300（299 篇 + 索引）、`/audio_game/` 225、`/tags/` 111、`/native/` 72、`/web/` 24、`/mobile/` 3、固定页 7 |
| 首页分区 | 純音頻遊戲 224 / MOD模組 299 / 原生無障礙遊戲 71 / 網頁遊戲 23 / 手機遊戲 2 / 開發中無障礙MOD勘版 / 我製作的MOD和遊戲 / 推薦 / 按標籤篩選 |
| 机器可读接口 | **无**。`index.json`、`index.xml` 均 404；MOD 列表是 15 页 HTML 分页（`/mod/page/N/`），只能爬 HTML |
| 是否托管文件 | **否**。三类外链：GitHub Releases、Google 雲端硬碟、`alist.lamb.tw` 直链 |
| 付费比例 | `/tags/付費模組/` 仅 13 篇（299 篇里 13 篇收费，其余免费） |

### 1.1 MOD 详情页模板 [实测]

每页固定顺序：标题 + 發布/最後編輯时间 + 阅读时长 → 结构化字段表 → 大段自然语言「遊戲簡介」→ 无障碍功能逐条 → 安装方式 → 卸载方式 → 已知瑕疵 → 前/后篇导航。

结构化字段表（字段名照抄）：`中文名稱`、`原始名稱`、`遊玩方式`、`steam 原價`、`steam 評價`、`開發者`、`遊戲主頁`、`下載頁`、`擴充包`（可选）、`無障礙模組來源`、`無障礙模組下載地址`、`無障礙模組作者`、`模組價格`、`模組版本`、`模組最後更新時間`、`模組支援語言`。

> **可借鉴**：这套字段几乎就是"补丁元数据 schema"，把"作者/版本/来源/价格/语言/更新日期"与"游戏本体"分开记，且**卸载方式单独成段**——我们工作区现有的安装说明模板（见 `Framework/docs/templates/安装说明.md` 一类文件）可直接按这套字段补齐。

### 1.2 站长的方法论文章 `/ideal_accessibility/` [实测]

2026-09-19 发布、2026-10-14 编辑（11 分钟读完）。是站点的"验收标准"，7 条：

1. **能讓玩家充分了解畫面上有哪些資訊**：画面上有的信息，玩家用纯键盘也要能拿到同样信息；反对让玩家猜、靠攻略才能操作。
2. **讓複雜的畫面變簡單**：角色属性/地点/NPC 分组；啰嗦的播报可做开关。
3. **操作一致性**：移动与浏览统一方向键；菜单单向导航；`wasd` 只管移动。
4. **我在哪裡**（最常被遗漏）：当前位置、接下来做什么、画面有什么、打开面板要通报。
5. **快速鍵負擔**：`h`=health、`v`=朗读说明，一键多用；"一开始就设计好"。
6. **用手把去思考鍵盤**：反对把手把键映射到 `[` `]` `;` `'` 这类反逻辑键；主张按游戏逻辑把同一功能映射到同一键盘键，技术允许时**抛弃原生手把逻辑**。
7. **有障礙的遊戲分类** + 展望：音乐/音效粗糙、3D 实时战斗地图最难；AI 降低了门槛，但"真做到无障碍的十不足一"。

文中关键技术判断（原文摘）：> "最稳定可靠的做法，還是讓遊戲啟動時，透過系統機制或遊戲框架配套的擴充模組，載入無障礙模組，由模組去讀取遊戲內的狀態和文字並朗讀出來。"

### 1.3 社区协作看板 `/mod_under_development/` [实测]

2026-10-10 发布、2026-11-14 编辑，目的是"降低撞車風險"：逐条列 `游戏 + 作者 + 状态 + 联系入口`（GitHub / audiogames 论坛 / 爭渡論壇 / QQ 群 / Patreon）。含我们自己的 5 篇（作者 handle `Nornageste-mh`），也含「最强王者」等国内作者。**这是"同一游戏多人重复造轮子"问题的公开解法**，可作为我们项目"目标游戏分配/避免撞车"的参照。

---

## 2. 补丁类型谱（按引擎/载入方式）

| 类型 | 载入方式 | 站点样本 | 典型体积 | 可逆性 |
|---|---|---|---|---|
| Ren'Py 运行时钩子 | 往 `game/` 放 `.rpyc`，`init python` 里改 `config.tts_function` | DDLC（`mod/030`，作者 xyzz2001） | 3.9 KB | **[实测] 删 rpyc 即恢复** |
| Unity Mono + MelonLoader | 代理 `version.dll` → MelonLoader → `Mods/*.dll`（Harmony） | 難道你是GAL高手（`mod/211`，最强王者）、長號冠軍（`mod/207`）、AokanaAccess（`mod/216`） | 20.7 MB / 11.7 MB（含整套 MelonLoader + 多个读屏后端 dll） | [推断] 删 `version.dll` 即失效 |
| Unity Mono + BepInEx | 代理 `winhttp.dll` → `BepInEx/plugins/*.dll` | 妹控计划（`mod/168`）、钟塔（`mod/161`） | 1.5 MB 级 | **[实测·站点原文]** 卸载=删 `winhttp.dll`，存档不受影响 |
| Unity（安装器式） | AccessMods 安装器自动找游戏、装 MelonLoader + Mod | DDLC Plus（`mod/043`） | 16.9 MB | [推断] 安装器可卸载 |
| KiriKiri 二进制注入 | 改名备份 `data.xp3` → 注入工具生成 `data.patched.xp3` → 覆盖回去 + 复制 `plugin/` | SenrenBanka（`mod/167`） | 608 KB（installer.7z） | **最差**：靠提前改名备份，站点明说"这是还原的唯一方法" |
| NOA / EntisGLS | — | **无样本**（I Walk Among Zombies 全站未收录） | — | — |

**下载物形态**（[实测]）：① 单文件（`.rpyc`）；② 整包（运行时 + mod + 读屏 dll，用户整包解压到游戏目录）；③ 安装器 exe + `installer.7z`；④ 需要用户自己动原游戏包的注入工具。

---

## 3. 与本机 6 个游戏的对照 [实测]

| 本机游戏 | 引擎 | 站点收录 | 补丁 / 作者 | 版本（站点 vs GitHub） | 下载源 | 朗读后端 |
|---|---|---|---|---|---|---|
| Doki Doki Literature Club | Ren'Py | ✅ `mod/030` | NVDA Reading Mod / xyzz2001 | 未标 vs 无仓库 | Google Drive `1aUt_eX2wqZlgrQLzV7vsc5nSoY9MRgGb` | NVDA → SAPI 回落 |
| DDLC Plus | Unity | ✅ `mod/043` | DDLCPlusAccess / AccessMods·LordLuceus | v2.0.0（2026-01-21） | GitHub `AccessMods/DDLCPlusAccess` | **UniversalSpeech**（NVDA/JAWS/Windows 语音/SAPI） |
| NEEDY GIRL OVERDOSE | Unity Mono | ❌ | — | — | — | — |
| 妹控计划 | Unity Mono | ✅ `mod/168` | MeiKongA11y / Nornageste-mh | v0.2.2.0 预发布（2026-11-12） | GitHub `Nornageste-mh/MeiKongForAccessibility` | NVDA / 争渡 / Windows 语音，可切换并持久化 |
| 钟塔 The Belfry | Unity Mono | ✅ `mod/161` | BelfryA11y / Nornageste-mh | 页面 0.1.0.3（2026-10-15） | GitHub `Nornageste-mh/BelfryForAccessibility` | Tolk / NVDA / SAPI |
| SenrenBanka | KiriKiri | ✅ `mod/167` | SenrenBanka-A11y / Nornageste-mh | **页面 0.1.0.4，GitHub 已 0.2.0.1（2026-11-13）→ 站点滞后** | GitHub `Nornageste-mh/SenrenBanka-For-Accessibility` | Tolk / NVDA / Windows 语音 |
| I Walk Among Zombies | NOA / EntisGLS | ❌ | — | — | — | — |

**可下载性** [实测，2026-11-24 查 GitHub API]：

| 仓库 | 最新 release | asset | 大小 |
|---|---|---|---|
| `AccessMods/DDLCPlusAccess` | v2.0.0 / 2026-01-21 | `DDLCPlusAccess-v2.0.0.zip` | 16,908,876 B |
| `Nornageste-mh/MeiKongForAccessibility` | v0.2.2.0 prerelease / 2026-11-12 | `MeiKongA11y-0.2.2.0.zip` | 1,575,642 B |
| `Nornageste-mh/BelfryForAccessibility` | v0.1.0.3 / 2026-10-15 | `BelfryA11y-0.1.0.3.zip` | 1,515,908 B |
| `Nornageste-mh/SenrenBanka-For-Accessibility` | v0.2.0.1 / 2026-11-13 | `SBA11y-0.2.0.1-installer.7z` | 608,236 B |
| `boz700908/Aokana-Series---Accessibility-Mod` | 仅 v1.0.0 / 2026-02-22 | `AokanaAccess-v1.0.0.zip` | 11,698,193 B |

**引擎覆盖结论**：Ren'Py ✅ 有直接可照抄的样本；Unity Mono ✅ 有两派（MelonLoader / BepInEx）成熟样本；KiriKiri ✅ 有（但是破坏性注入，只作反例）；**NOA/EntisGLS ❌ 全站零样本**——I Walk Among Zombies 这条线没有任何社区先例可参照，只能自研（[推断] 网页与论坛检索也未在本次范围内找到，需另行调研）。

---

## 4. "最强王者"是谁

[实测] 这不是评级，是**作者 handle**。`/tags/最强王者/` 只有 3 篇：

| MOD | 游戏 | 特征 |
|---|---|---|
| 難道你是GAL高手（`mod/211`） | Steam app 4513880，8 万字、四位女主全配音 | **无公开发布页**，压缩包只放 `alist.lamb.tw`；来源是 QQ 群「聽見遊戲無障礙 Mod 交流」878585301 |
| 蒼之彼方的四重奏 AokanaAccess（`mod/216`） | Steam app 1044620 / 1340130 | 唯一有 GitHub（`boz700908/Aokana-Series---Accessibility-Mod`），v1.0.0；按键全部文档化（F1–F12、Alt+1..9、Shift+1..9） |
| 長號冠軍 Trombone Champ（`mod/207`） | 盧毅 起作，最强王者 维护 | 无公开页；有"提前两拍用三角波先播音符"的读谱功能（少见的音频游戏无障碍设计） |

其**风格特征**（[实测]，跨 3 个 MOD 一致）：MelonLoader + Tolk + 附带 NVDA/争渡/保益悦听三套 dll；**压缩包内几乎不附说明档**（GAL高手那页原文："壓縮檔沒有附說明檔，以下功能是依模組程式裡的文字整理的"）；按键不文档化，靠"按下会朗读切换了哪个功能"自解释；分发靠 QQ 群/alist 而非 GitHub。

---

## 5. 样本 A 拆解：DDLC Ren'Py `nvda_tts.rpyc`

**来源**：`mod/030-doki-doki-literature-club` → Google Drive `https://drive.google.com/file/d/1aUt_eX2wqZlgrQLzV7vsc5nSoY9MRgGb/view` → `uc?export=download` 直下 3,947 B zip。
**落盘**：`tmp/real-machine/raw/ddlc_nvda_mod.zip`（SHA256 `077600A1…5C12B1621`），解包到 `tmp/real-machine/patches/ddlc-renpy-nvda/`。

### 5.1 文件树 [实测]

```
ddlc-renpy-nvda/
├─ nvda_tts.rpyc        4,380 B   RENPY RPC2 二进制（SHA256 E89A3287…7A313C）
├─ README-English.txt   1,063 B
└─ README-????.txt        858 B   ← ZIP 内文件名是 GBK 编码，解压后乱码；内容是 UTF-8 中文
```

**打包缺陷** [实测]：中文 README 的文件名未按 UTF-8 存储（Windows 自带压缩常见问题），非中文系统解压得到 `README-????.txt`。→ **对我们的启示**：发布物必须用 `UTF-8` 文件名打包（`7z`/`tar` 明确指定编码），否则中文用户看到的是一堆问号。

### 5.2 安装方式 [实测，README 原文意译]

1. 把 `nvda_tts.rpyc` 复制到游戏的 `game/` 目录；
2. 把**你自己准备的** `nvdaControllerClient32.dll` 复制到游戏根目录；
3. 运行游戏测试。

检测到 NVDA 就用 NVDA 朗读，否则退回 "less efficient SAPI"；中文环境还需另覆盖汉化包（汉化包要加群 598746938 拿）。**卸载=删掉那个 rpyc**（站点页面写明）。

### 5.3 关键代码摘录 [实测，rpyc 静态解出全部源码，17,364 字符]

（静态反编译工具：`tmp/real-machine/scripts/rpyc_dump.py`，RENPY RPC2 索引 = 10 字节 magic 后连续 `(slot, start, len)` 三元组直到 slot=0；两个 slot 各 2,159 B zlib → 8,551 B pickle，内嵌 PyCode 源文本。作者编译路径泄露：`D:\Program Files (x86)\Steam\steamapps\common\Doki Doki Literature Club/game/nvda_tts.rpy`。）

```python
# ① 只挂 Ren'Py 自带的朗读出口，不碰游戏脚本
if _config is not None:
    _config.tts_function = nvda_tts_function
    _config.tts_voice_channels = []

# ② 强制打开 self-voicing（DDLC 官方把它关了，按 V 无效）
def _ensure_self_voicing():
    if _nvda_self_voicing_initialized[0]:
        return
    _nvda_self_voicing_initialized[0] = True
    if _preferences is not None:
        _preferences.self_voicing = True

try:
    _config.start_interact_callbacks.append(_ensure_self_voicing)
except Exception:
    _config.interact_callbacks.append(_ensure_self_voicing)   # 老版本 Ren'Py 回退

# ③ DLL 搜索顺序：游戏根 → game/ → %ProgramFiles%\NVDA → 按名裸加载
base_dir = getattr(_config, 'basedir', None) or os.path.dirname(getattr(_config, 'gamedir', ''))
# 顺序：base_dir → game_dir → os.environ['ProgramFiles']/NVDA → ctypes.WinDLL('nvdaControllerClient64.dll')
arch_bits = 64 if ctypes.sizeof(ctypes.c_void_p) * 8 == 64 else 32
candidate_names = ['nvdaControllerClient64.dll', 'nvdaControllerClient.dll'] if arch_bits == 64 \
             else ['nvdaControllerClient32.dll', 'nvdaControllerClient.dll']
# 加载失败时识别位宽错误：if hasattr(e, 'winerror') and e.winerror == 193: ...

# ④ 三层回落：任何一环失败都不崩游戏，退回 Ren'Py 默认 TTS
def nvda_tts_function(s):
    if not s: return
    if platform.system().lower() != 'windows' or _nvda_speak is None:
        return _fallback(s)                       # renpy.display.tts.default_tts_function(s)
    if _nvda_test_running is not None and _nvda_test_running() != 0:
        return _fallback(s)                       # NVDA 没在跑
    try:
        if _nvda_cancel: _nvda_cancel()           # 先打断，避免堆积
        try: _nvda_speak(s)
        except TypeError: _nvda_speak(s.encode('utf-8'))
    except Exception as e:
        _nvda_log('Speak failed, fallback to default_tts_function. Error:', e)
        return _fallback(s)
```

**日志**：统一 `[NVDA]` 前缀写 `renpy.log.open("log").write("%s", msg)`，失败再 `print`——不是静默失败，也不刷屏。

### 5.4 机制解读

- **不改任何游戏文件**：整个补丁就是一个"在 `init python` 阶段注册的钩子"，靠 Ren'Py 的 `config.tts_function` / `_preferences.self_voicing` 官方扩展点接管朗读。零文件替换、零脚本改写。
- **它假定"游戏所有文字都走 TTS 通道"**：Ren'Py 的 say/菜单/nvl 都会喂给 `tts_function`，所以 3.9 KB 就能覆盖全游戏。反过来，**如果目标引擎没有这种统一出口，这个方案不成立**——这一点直接决定我们 Demo 的引擎策略（见 §8.1）。
- **健壮性做在"每一层都 try/except + 回落"**，而不是"保证一次成功"。作者的假设是"用户环境千奇百怪，能读多少算多少，绝不能让游戏起不来"。

### 5.5 局限

- 必须由用户自备 `nvdaControllerClient32.dll`（README 指定 32 位版，[推断] 因为该作 Ren'Py 运行时是 32 位进程），README 没给下载链——**首次安装门槛高**。
- 中文环境要另找汉化包（QQ 群），说明"朗读补丁"与"汉化补丁"是两个正交发布物，作者不做整合。
- `nvda_tts.rpyc` 是编译产物，游戏版本/汉化包一变可能失效；无版本号字段。

---

## 6. 样本 B 拆解：最强王者《難道你是GAL高手》无障碍补丁

**来源**：`mod/211-could-you-be-a-gal-master` → 直链 `https://alist.lamb.tw/d/share/遊戲/最强王者/難道你是GAL高手無障礙補丁.zip`（20,740,046 B zip）。
**落盘**：`tmp/real-machine/patches/galmaster-strongest.zip`（SHA256 `EA797855…0DB5E71B`），解包到 `tmp/real-machine/patches/galmaster-strongest/`，解压后 57,482,547 B。

### 6.1 文件树 [实测]

```
galmaster-strongest/
├─ version.dll                11,057,664 B   ← MelonLoader 的 DLL 代理（Mono 游戏入口）
├─ Tolk.dll                       54,272 B   ← 统一读屏输出层
├─ nvdaControllerClient64.dll    262,808 B   ← NVDA
├─ SAAPI64.dll                    85,984 B   ← 保益悦听
├─ ZDSRAPI_x64.dll               404,624 B   ← 争渡读屏
├─ ZDSRAPI.ini                       414 B
├─ byctrl-x64.dll                412,320 B   ← 第三方语音通道
├─ byctrl.conf                       922 B
├─ Mods/
│   └─ GalMasterAccess.dll        62,976 B   ← 唯一的功能实现（SHA256 7E79A91B…FCA9A）
├─ Plugins/                    （空）
├─ UserLibs/                   （空）
├─ UserData/
│   ├─ Loader.cfg                4,152 B     ← MelonLoader 官方模板
│   └─ MelonPreferences.cfg          0 B
└─ MelonLoader/
    ├─ net35/ net472/ net6/     ← 三套运行时；0Harmony.dll、MelonLoader.dll(1.95 MB)、AsmResolver…
    ├─ Dependencies/            ← Il2CppAssemblyGenerator、兼容层、若干测试 dll
    └─ Documentation/           ← MelonLoader 官方 README/LICENSE/CHANGELOG
```

MelonLoader 版本 **[推断] 0.7.3**：`MelonLoader/net35/MelonLoader.dll` 内 ASCII/UTF-16 字符串同时出现 `0.7.3` / `0.7.3.0`，`Documentation/CHANGELOG.md` 最高条目 `v0.7.3`。

**压缩包内没有任何 README / 安装说明 / 许可证** [实测]——与站点页"壓縮檔沒有附說明檔"一致；安装方式只能由站长按 MelonLoader 惯例推断（整包解压到游戏 exe 目录）。

### 6.2 配置文件摘录 [实测]

`UserData/Loader.cfg`（MelonLoader 官方模板，关键项）：

```
disable = false
debug_mode = false
capture_player_logs = true
harmony_log_level = "Debug"
hide_console = true
max_logs = 10
```

`byctrl.conf`（UTF-8，带中文注释，原文）：

```ini
# 是否使用独立通道朗读，0读屏通道，1独立通道
speak.useSlave = 0
# 朗读通道名称，仅当speak.useSlave = 1时有效
speak.slaveName = 我的三方通道
# 是否始终排队朗读，0始终打断朗读，1始终排队朗读，除非手动打断
speak.append = 1
# 朗读时是否允许被打断，0不允许打断，1允许打断
speak.allowBreak = 1
# 是否启用任意键打断，0按下设置的打断键以外都不打断朗读，1按下任何按键都打断朗读
anyKeyBreak = 1
logPath =
```

`ZDSRAPI.ini`（UTF-16LE）：`[settings]` 下 `type=`（通道模式 0 读屏/1 独立）、`channelName=`、`keyDownInterrupt=`、`alwaysInterrupt=` —— 全部留空即用程序默认。

> **可借鉴**：这种"**语音通道/打断策略外置成配置文件**"的做法很实用。我们把朗读做成 Demo 时，也应有 `speech.conf`（后端选择、打断策略、队列/排队、日志路径），而不是写死在代码里。

### 6.3 DLL 字符串证据（静态）[实测]

（工具：`tmp/real-machine/scripts/strings_dump.py`；ASCII 578 条 / UTF-16 244 条 / 关键词命中 253 条；过滤 ASCII 双字节伪 CJK 后由 `utf16_real_strings.py` 复核。字符串只能证明**存在哪些调用与文案**，不证明完整控制流。）

**框架与打补丁**
`Assembly-CSharp`、`MelonMod`、`MelonInfoAttribute`、`MelonGameAttribute`、`OnInitializeMelon`、`0Harmony`、`Harmony`（→ MelonLoader + Harmony IL patch，**Unity Mono 游戏**）

**文本目标**
`TMPro`、`Unity.TextMeshPro`、`TMP_Text`、`get_text`、`mainDiagueText`、`_lastDialogueText`、`mainDialogueName_Speak`、`DialogueHandle`、`DialogueHandler`、`MainMenuHandler`、`historyNameTxt`、`SaveLoadManager`
（→ 从 TMP 组件与游戏自己的对话管理器取文本，而不是 OCR）

**键盘与焦点**
`GetKeyDown`、`get_anyKeyDown`、`ProcessHotkeys`、`EnsureDialogueNavigation`、`HandleChoiceKeyboardNavigation`、`EnsureTextFocus`、`EnsureHistoryTextFocus`、`EnsureConfirmationTextFocus`、`MoveCursorToSelectable`、`SelectFirstInteractable`、`SetSelectedGameObject`、`Select`、`ResolveDialogueControlLabel`、`AnnounceSelectedControl`
（→ 主动把 Unity EventSystem 的选中项移到目标控件，并用它自己的标签解析朗读）

**上下文状态机**
`SetContext`、`get_CurrentContext`、`Context change {0} -> {1}, resetting {2}`
context 名：`dialogue-text`、`dialogue-voice`、`history-text`、`save-load`、`main-menu`、`optionButtons`、`galleryListButtons`、`save-confirmation`

**语音与失败提示（原文）**
`Tolk_Load`、`Tolk_IsLoaded`、`Tolk_DetectScreenReader`、`Tolk_Output`、`Tolk_Silence`、`Tolk_HasSpeech`；
`"No screenreader detected or Tolk not available"`；
`"Tolk.dll not found! Place BOTH Tolk.dll AND nvdaControllerClient64.dll (or 32-bit version) in the game folder."`；
`"Failed to initialize Tolk: "`、`"ScreenReader.Say failed: "`、`"Screenreader detected: "`、`"重播语音"`

**自描述的调试/自动化产物**
`Accessibility page {0}: {1} mouse-reachable controls`
（→ 作者有一套"把画面上所有**鼠标可达**的控件枚举成无障碍页面"的兜底机制；[推断] 这是给"图片按钮、无 TMP 文本的界面"准备的自动兜底）

**按游戏原生资源名映射标签**
`config_menu_*`（reset/bo1/bo1_confirm…）、`dialog_menu_bo_*`（auto/hide/history/load/ql/qs/save/skip/system…）、`sl_menu_*`、`general_menu1_*`、`general_menu2_bo_revoice_*`、`history_menu_bo_jump_*`
（→ 不是直接读按钮上的字，而是**按每个按钮的资源名查一张内嵌中文标签表**；这类 galgame 的按钮常常是纯图片）

### 6.4 机制解读（[推断]，基于上述字符串与文件结构）

1. **注入**：用 `version.dll` 做 DLL 代理（Mono 游戏无 BepInEx 时的通用入口），游戏启动即加载 MelonLoader。
2. **加载**：MelonLoader 扫 `Mods/*.dll`，`GalMasterAccess` 带 `MelonInfo/MelonGame` 特性，进 `OnInitializeMelon`。
3. **取文本**：Harmony 挂 TMP 文本更新路径与游戏原生对话管理器（`mainDiagueText` / `_lastDialogueText` / `DialogueHandler`），文本变化时朗读。
4. **上下文状态机**：`SetContext` 在 8 个上下文间切换；进入新上下文时朗读其名称并重置焦点（`Context change {0} -> {1}, resetting {2}`）。
5. **键盘可达**：`ProcessHotkeys` 处理按键，`Ensure*Focus` 系列在进入上下文时强制选中第一个可交互项；`HandleChoiceKeyboardNavigation` 专管选项。
6. **标签**：资源名 → 内嵌中文标签映射；`ResolveDialogueControlLabel/AnnounceSelectedControl` 负责"这个控件叫什么"。
7. **朗读**：Tolk 统一层 + 直连三种国内读屏 dll；探测失败给明确文案。
8. **兜底**：`Accessibility page` 按"鼠标可达控件"枚举，给无文本界面一个可遍历清单。

**无法验证的部分**：没有该游戏本体、且不运行任何下载物，因此"Harmony 具体挂哪些方法""朗读触发时机"只能到字符串层级；精确定位需要反编译 IL（`ILSpy`/`dnfile`），本次未做。

---

## 7. 可下载性总评 [实测]

- **GitHub Releases**：5 个仓库全部可直接 `curl -L` 下载（见 §3 表），asset 体积与 API 返回一致。
- **Google 雲端硬碟**：小文件（3.9 KB）`uc?export=download` 可直下；[推断] 大文件会走"确认无法扫描病毒"中间页，需要解析 `confirm` token。
- **`alist.lamb.tw`**：具体 zip 直链可下；**目录浏览返回 HTTP 500**（`/d/share/遊戲/`、`/d/share/遊戲/最强王者/` 均 500，响应 389 B 的 alist 错误页）→ 站内无法枚举，只能从 MOD 页点具体下载地址。
- **自己站内无下载页**，三类外链就是全部来源。

---

## 8. 对我们"自动生成无障碍 Demo + AI 最小微调"的可借鉴点

### 8.1 怎样定位文本（按性价比排序，社区已用过的路线）

| 优先级 | 路线 | 证据 | 适用 | 代价 |
|---|---|---|---|---|
| ★★★★★ | **引擎自带朗读出口/钩子** | DDLC：`config.tts_function` + `self_voicing` | Ren'Py | 3.9 KB，零侵入 |
| ★★★★☆ | **引擎 UI 组件统一读取** | GalMaster：`TMPro/TMP_Text.get_text` | Unity（TMP/UGUI） | 需识别游戏自有对话管理器 |
| ★★★☆☆ | **游戏资源名 → 标签映射** | GalMaster：`config_menu_*` 等全套按钮资源名 | UI 为图片按钮的 galgame | 需要一张（可 AI 生成 + 人审的）映射表 |
| ★★☆☆☆ | **"鼠标可达控件"枚举兜底** | GalMaster：`Accessibility page {0}: {1} mouse-reachable controls` | 无文本/自绘界面 | 可自动化，但播报会啰嗦 |
| ★☆☆☆☆ | **Hook 注入 + Harmony patch** | MelonLoader/BepInEx 全线 | Unity Mono | 依赖运行时，版本敏感 |
| ✗ | OCR / 屏幕抓字 | 站长明确列为次选 | 最后手段 | 慢、错率高、不能获取状态 |

**结论**：我们的 Demo 生成器应先做"**引擎探测 → 选最高性价比的出口**"，而不是一上来就做 OCR。Ren'Py 类游戏本质上是"注册 3 个变量"的事；Unity 类才是工程量所在。

### 8.2 怎样避免改坏游戏（社区的三条硬规矩）

1. **不碰原文件**：DDLC 只加一个 rpyc；MeiKong/Belfry/GalMaster 只加目录 + 代理 dll。**唯一破坏性的是 SenrenBanka 改 `data.xp3`**，站点不得不写"先把 985 MB 的 data.xp3 改名备份，这是还原的唯一方法"——这是反例。
2. **卸载 = 删一个文件**：站点把"卸载方式"单列一段（删 rpyc / 删 `winhttp.dll` / 删目录），且明确"存档不受影响"。
3. **失败必须静默回退**：DDLC 三层 fallback 到 `default_tts_function`，全程 `try/except`；GalMaster 探测不到读屏就只给文案提示，不阻断游戏。→ **我们的 Demo 也应有同样的"失败不伤本体"纪律**。

### 8.3 安装与备份（直接可抄的交付形态）

| 交付形态 | 样本 | 优点 | 我们该不该用 |
|---|---|---|---|
| 单文件放进既有扩展目录 | DDLC `.rpyc` → `game/` | 极小、易卸载 | ✅（Ren'Py 首选） |
| 整包覆盖到 exe 目录 | GalMaster、MeiKong、Belfry | 用户零配置（但会覆盖 dll） | ⚠️ 需明确"不要覆盖 `winhttp.dll`/BepInEx core"（MeiKong 页面已写） |
| 安装器 exe 自动找游戏 | DDLC Plus AccessMods | 体验最好 | ⚠️ 发布成本高 |
| 改原包 + 备份 | SenrenBanka 注入 `data.xp3` | 唯一能进 KiriKiri 的办法 | ❌ 除非必须，且要有备份/校验/回滚脚本 |

**备份纪律**：改前备份 + 记录原文件 SHA256 + 回滚脚本 + "卸载方式"写进 README。站点把这三件事写成固定字段，我们报告/生成物也应固定。

### 8.4 语音后端

- **两派**：Ren'Py 直连 `nvdaControllerClient*.dll`（简单，只 NVDA/SAPI）；Unity 用 **Tolk**（一次接 NVDA/JAWS/争渡/保益/Windows 语音），或 **UniversalSpeech**（DDLC Plus）。
- **国内现实**：GalMaster 一个包里塞了 NVDA + 争渡 + 保益 + 第三方通道四个后端 dll，并且把"通道/打断策略"外置成 ini/conf。
- **对我们**：Demo 至少要有"后端可切换 + 探测失败降级 + 可配置打断策略"；只绑 NVDA 会在国内读屏用户那里直接不可用。
- **架构建议** [推断]：抽象一个 `SpeechBackend` 接口（`say/stop/isAvailable`），实现 NVDA / Tolk / SAPI / 剪贴板兜底；配置文件选后端。这与站点/社区的共同做法一致。

### 8.5 验收清单（站长 7 条 → 可直接当我们 Demo 的 checklist）

- [ ] 画面上所有信息都能纯键盘拿到（含数值/状态/当前位置）
- [ ] 复杂画面做了分组/摘要，啰嗦可开关
- [ ] 操作一致（方向键移动与浏览统一、菜单单向、`wasd` 只管移动）
- [ ] 任何时刻能回答"我在哪 / 接下来做什么 / 画面有什么"；打开面板有播报
- [ ] 快捷键负担可控，一键多用，**开局前就设计好**
- [ ] 不要求用户按 `[` `]` `;` `'` 这类反逻辑键；按游戏逻辑映射
- [ ] 进入/退出每个界面都有上下文播报 + 焦点落点明确（GalMaster 的 `SetContext` + `Ensure*Focus` 是现成范式）

### 8.6 AI 最小微调该放在哪

- **程序骨架不交给 AI**：载入器、代理 dll、Harmony patch、状态机、焦点——这些有成熟模板，AI 生成只会引入不稳定。
- **AI 的最佳落点 = "语义补全"**：① 按钮资源名 → 中文标签表；② 状态文本模板（"存档槽 3，空"/"当前音量 60%"）；③ 界面分组与摘要文案；④ 已知瑕疵清单的初稿。这些正是社区作者手工最费时的部分（GalMaster 里那几百条资源名映射就是手工产物）。
- **流程**：静态扫描游戏资源 → 生成候选控件/文本清单 → AI 生成标签草案 → 人审 → 生成配置/映射表 → 同一套运行时加载。**产物是数据文件（可 diff、可回滚），不是改代码。**

### 8.7 别学的地方（社区补丁的共性缺陷）

- 无 README / 无安装说明（GalMaster 整包零文档）→ 用户只能靠站长代写。
- 按键不文档化（"按下会朗读切换了哪个功能"）。
- 站点/仓库版本不同步（SenrenBanka 站点 0.1.0.4 vs GitHub 0.2.0.1），用户不知道装哪个。
- 文案内嵌 DLL、无 i18n 资源分离（[推断]：未见独立语言文件，`重播语音` 等中文串直接编译进 DLL）。
- 依赖用户自备 dll（DDLC 要自己找 32 位 `nvdaControllerClient32.dll`）。
- 分发靠 QQ 群/alist，无许可证、无校验和 → 不可审计。

---

## 9. 访问限制与不确定性

**网络 [实测]**
- `curl.exe` 8.13.0 直连 `g.lamb.tw` / `alist.lamb.tw` / `api.github.com` / `drive.google.com` 全部可用，**未使用代理**（`127.0.0.1:10808` socks 未尝试，也不必要）。
- `alist.lamb.tw` 目录浏览 HTTP 500；无 sitemap 之外的索引接口；站点无 API。
- 本次抓取时间 2026-11-24；站点 `Last-Modified` 2026-11-19，但 GitHub 上已有比站点更新的 release（SenrenBanka）→ **站点数据会滞后，版本以 GitHub 为准**。

**取证边界**
- 全程未运行任何下载物（exe/dll/脚本），只做静态读取：字符串、配置、rpyc 反编译、文件树。
- DLL 字符串**只能证明存在哪些符号/调用/文案**，不能证明完整控制流与触发时机；GalMaster 的具体 Harmony 目标方法未反编译（需 ILSpy/dnfile，本次未做）。
- MelonLoader 版本 0.7.3 为字符串推断，非官方元数据。
- 未在真实游戏内验证任何补丁的效果（无游戏本体 / 不可运行）。
- DDLC 补丁的 Google Drive 大文件（>100 MB）下载方式未实测（本次样本只有 3.9 KB）。

**其他**
- 版权：所有补丁都要求正版游戏本体（站点页面普遍标注 Steam 价格与购买入口）；部分补丁无开源仓库/许可证，仅 QQ 群与网盘分发。
- 本次工作遵守只读约束：未修改 `src/`、`releases/`、`docs/`，未 git 提交。

---

## 10. 附录：证据与产物清单

| 路径（相对 `tmp/real-machine/`） | 内容 |
|---|---|
| `patches-reference.md` | 本报告 |
| `raw/ddlc_nvda_mod.zip` | 样本 A 原始下载（3,947 B，SHA256 `077600A1…5C12B1621`） |
| `patches/ddlc-renpy-nvda/` | 样本 A 解包（rpyc + 中英 README） |
| `patches/galmaster-strongest.zip` | 样本 B 原始下载（20,740,046 B，SHA256 `EA797855…0DB5E71B`） |
| `patches/galmaster-strongest/` | 样本 B 解包（MelonLoader + mod + 4 套读屏 dll） |
| `analysis/ddlc-rpyc/{slot1.raw.bin,strings.txt}` | rpyc 解出的 pickle 与完整源码文本 |
| `analysis/galmaster-strings/{*.ascii.txt,*.utf16.txt,*.hits.json}` | DLL 字符串与关键词命中 |
| `analysis/text/glambtw-index.txt`、`mod_*.txt`、`page_*.txt`、`tag_*.txt` | 站点页面纯文本存档（32 个文件） |
| `raw/*.html` | 原始 HTML（首页、sitemap、mod 列表 15 页、各 MOD 详情页） |
| `scripts/rpyc_dump.py` | RENPY RPC2 静态解析器 |
| `scripts/strings_dump.py`、`scripts/utf16_real_strings.py` | DLL 字符串提取与伪 CJK 过滤 |
| `scripts/html_text.py`、`scripts/us_heap_cjk.py` | HTML→文本、UTF-16 堆扫描辅助 |

**关键 URL**
- 站点：`https://g.lamb.tw/`、`/mod/`、`/ideal_accessibility/`、`/mod_under_development/`、`/sitemap.xml`
- 本机相关：`/mod/030-doki-doki-literature-club/`、`/mod/043-doki-doki-literature-club-plus/`、`/mod/168-meikong-project/`、`/mod/161-the-belfry/`、`/mod/167-senren-banka/`、`/mod/211-could-you-be-a-gal-master/`、`/mod/216-aokana-four-rhythms-across-the-blue/`、`/mod/207-trombone-champ/`
- 样本 A：`https://drive.google.com/file/d/1aUt_eX2wqZlgrQLzV7vsc5nSoY9MRgGb/view`
- 样本 B：`https://alist.lamb.tw/d/share/遊戲/最强王者/難道你是GAL高手無障礙補丁.zip`
- 论坛帖：`https://forum.audiogames.net/topic/57093/`（DDLC Ren'Py 补丁作者帖）

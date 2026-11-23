# 0.2.88 引擎扩展方案（调研先行版 v2）

- 日期：2026-11-23（v2 并入 R2/R3 调研）
- 来源需求：用户 2026-11-23 消息（m03341）：「可以想办法添加一些其它引擎了，例如 RPGMaker、GC 和其它各种以 HTML 为主的变体引擎、Noa 等，注意，这些我们可不要自己发明轮子，先去 Github 上找找有没有好东西再做打算。另外，考虑到网络可能不好，那么就可以尝试通过本地的 Socks 代理尝试但它也有可能翻车。」
- 本文只做调研与方案，**尚未改产品代码**。证据与原始材料在 `01-galgame-a11y/gal-a11y-forge/tmp/engine-research/`（R1/R2/R3 报告、下载的源码/许可证、本机扫描 CSV）。
- 网络实测：环境无 HTTP(S)_PROXY；`127.0.0.1:10808` 存在但 `curl --socks5-hostname` 访问 GitHub 失败（000）；`api.github.com`、`raw.githubusercontent.com`、`codeload.github.com` 直连可用（curl/Invoke-RestMethod），`Invoke-WebRequest` 直连超时。下载统一用 `curl.exe`。

## 1. 结论（先看这里）

1. **RPG Maker MV/MZ 最值得先接**（用户点名 RPGMaker，且轮子最成熟）：`aefren/fear-and-hunger-accessibility`（MIT）已在 MV 真机跑通「隐藏 aria-live + 读屏」，不需要 Tolk/SAPI/TTS、不随包 DLL；MV/MZ 可共用一份 shim。
2. **「HTML 为主」的引擎按同一套「DOM 注入 + aria-live」处理**：TyranoScript（本机《游郭惊梦》样本）、WebGAL（React DOM，MPL-2.0）、**GameCreator（很可能就是你说的「GC」；本机《LoveNest~V0.098~》= GameCreator/NW.js 样本，且已有 a11y 改动痕迹）**。三者都是 NW.js/Electron + DOM，只需注入一个 JS + 安装器，不必 hook 引擎。
3. **Noa 已确认（2026-11-23 用户答复）**：指《I Walk Among Zombies Vol. 1》使用的 Silky's/WillPlus 系 **NOA 归档引擎**（本机样本目录含 `*.noa` ×17、`zombie.xml`；R3 归为 EntisGLS 4.07/Sakura2VM）。GitHub 无同名 HTML 引擎命中；该系无现成 a11y 轮子，需单独调研（见 §2.4），0.2.88 先只识别 + 记录特征，不承诺朗读。
4. **RPG Maker XP/VX/Ace（RGSS）0.2.88 只做识别 + 人工待办**：无现成 a11y 轮子；RGSS 文本不走 Win32/UIA；改 `Scripts.rxdata`/解包 `.rgssad` 有版权与破坏完整性风险；自研 RGSS 代理 DLL 只留限时 spike，不承诺。
5. **KKZ 值得做且可大幅复用**：你本人 MIT 的 `SenrenBanka-For-Accessibility` 架构（TJS 轮询/朗读链/标签/层枚举）+ 我们已有的 `kkz-proxy`（替换 `plugin\*.dll`、不碰 `data.xp3`）可拼出实验性适配器；本机 SenrenBanka 是主样本。
6. **别再自己造的东西**：Ren'Py 官方 self-voicing（8.6+ Prism）可版本门控复用；Textractor（GPL-3.0）只能作为「用户自装外部工具」不能捆绑；UnityA11y（NOASSERTION）只作可选插件并需授权。

## 2. 逐个引擎的调研结果

### 2.1 RPG Maker MV / MZ（P0）

- 许可证：F&H 仓库 MIT（aefren 2026）；核心三插件改编自 Craig Brett 的 MV Access（MIT）。保留双重版权声明即可商用/改写/再分发。
- 机制：MV/MZ 跑在 NW.js/Chromium，有真实 DOM；插件注入 1px 裁剪的 `#sr-announce`（polite）/`#sr-announce-assertive`（assertive）/`#sr-log`，统一 `window.ScreenReaderAccess.announce(text, interrupt)`；不迁移 DOM 焦点（读屏需浏览/焦点模式）。
- 已实测：F&H 的 MV 版本覆盖标题、选人、菜单、对话、选项、战斗文字；地图导航用立体声声呐与可交互元素菜单。
- MV vs MZ：MZ **没有** `rmmz.*` 命名空间，类仍是 prototype；差异集中在名字框（`Window_NameBox.setName`）、存档 API、插件头 `@target MZ`、部署路径（`www/js/` vs `js/`）。一份 shim + 运行时特性检测即可。
- 最小 hook 集：`Window_Message.startMessage`、`Window_Selectable.select`、`Window_MapName.open`、`Window_SavefileList.select`、`Window_BattleLog.addText`+`display*`、`Window_ScrollText.startMessage`；MZ 另加 `Window_NameBox.setName`。
- CJK 坑：F&H 的 namebox 清洗正则 `/[^\w.,?!*_ -]+/g` 会删光中日文；live region 无 `lang`。复用前必须改 Unicode 属性类并设 `lang=zh-CN/ja-JP`。
- 本机样本：`D:\Steam\steamapps\common` 32 目录按 `plugins.js`/`rmmz_core.js`/`rpg_core.js`/`System.json` 深 6 层扫描 **0 命中**（只有 To the Moon=XP 可做「不误判」对照）。
- 需要准备：官方 MV/MZ 试用版 SampleGame 或自建最小工程（1 地图、1 段对话、2 选项、1 场战斗、1 存档）作回归夹具。

### 2.2 TyranoScript（P1）

- 许可证：自定义许可（GitHub 判 NOASSERTION）：免费、商用无限制、为自己的作品可自由改造；**禁止再分发引擎自身**。=> 只注入我们的插件与安装器，不打包引擎文件。
- 引擎：NW.js（`package.json` `main: app://./index.html`）；本机样本《游郭惊梦》（`D:\Steam\steamapps\common\游郭惊梦`，`Kaede.exe`、`resources\app\tyrano\`、`data\scenario\*.ks`）。
- 注入点优先级：① `index.html` 追加 `<script src="./data/system/你的脚本.js">`（与官方 `data/system/KeyConfig.js` 同款）；② `[plugin name storage=init.ks]` → `data/others/plugin/<name>/init.ks`；③ 注册自定义 tag `TYRANO.kag.ftag.master_tag.<name> = {vital, pm, start}`（未逐行核对）。
- 文本 DOM：`#tyrano_base` → `#root_layer_system` → `div.message0_fore > div.message_outer > div.message_inner` → `p > span.current_span`（逐字 span，无重复）；名字 `.chara_name_area`；选项 `div.glink_button`；**backlog 是现成整句源**（`b.backlog_chara_name` + `span.backlog_text`），适合重读/兜底。
- 打字机逐字 append → MutationObserver `childList+subtree+characterData`，按 `<p>` 块 120–200ms 防抖聚合。
- 中文/日文：读屏语言标注 `lang`，不要用 `\w` 清洗；官方 `[speak_on]` 只念正文（[推断]）。
- 检测指纹：`data/scenario/first.ks` / `tyrano/plugins/kag/kag.js` / `data/system/Config.tjs` / index.html 含 `tyrano_base`。
- 本机已有并行项目 `01-galgame-a11y/youguo-jingmeng-a11y` 可交叉参考，但不要互相写对方目录。

### 2.3 WebGAL（P1/P2）

- 许可证：MPL-2.0（GitHub API 确认）。MPL 只要求「修改过的 WebGAL 源文件」公开；以独立文件注入、不改其源码即可。
- 引擎：TypeScript + React + DOM；官方 Demo/自建工程可作样本（本机无）。
- 锚点：`div#textBoxMain`；其余 class 走 CSS Modules 哈希不可靠；每字 `<span class=zhanwei>字<span class=outer>…<span class=inner>…`，**必须只取 `.zhanwei` 第一个文本子节点**，否则重复 2–3 倍；名字两个 `TextBox_showName` div（第一个 opacity:0 是描边）；打字机逐字 span+animationDelay → 按行稳定 150ms 聚合或监听 `WebGAL.events.textSettle`；选项 class 锚点未确认。
- 数据目录：`game/config.txt`、`game/scene/*.txt`、`game/flowchart.json`、`public/webgal-engine.json`；网页版=index.html+assets+game，Electron 桌面版 `resources/app/public/index.html`（asar:false，[推断]）。
- 检测指纹：`game/config.txt` + `game/scene/*.txt` / `webgal-serviceworker.js` / `public/webgal-engine.json`；与 Tyrano（.ks）不会互误判。

### 2.4 「GC」与「Noa」（已确认）

- **GC = GameCreator（已确认，2026-11-23）**（中文 AVG 工具，gamecreator.com.cn / Steam 1570130）；本机《LoveNest~V0.098~》= GameCreator/NW.js（`package.json`、`index.html`、`index.html.a11y-bak`），可用作 HTML 系注入样本。Canvas 还是 DOM 待用样本实测。
- **Noa = Silky's/WillPlus 系 NOA 归档引擎（已确认，2026-11-23）**：《I Walk Among Zombies Vol. 1》样本（`*.noa` ×17、`zombie.xml`、`totono_Steam.exe` 式启动器；R3 推断 EntisGLS 4.07/Sakura2VM）。GitHub 无现成 a11y 轮子；archive 可借 GARbro 等只读工具，文本链需引擎级 hook（待 R4 调研）。0.2.88 只做识别 + 特征记录 + 人工待办，不承诺朗读。

### 2.5 RPG Maker XP / VX / Ace（P2，不承诺）

- 本机 3 套样本：`To the Moon\To the Moon\` 是 **mkxp**（`mkxp-console.exe`、`To the Moon.rgssad` 36.6MB、RGSS1）；`Minisode_1/2` 用 **RGSS104E.dll** + `.rgssad`（11.3/13.0MB）。
- 文件形态：`Game.exe` 动态加载 `Game.ini` 指定的 `RGSS104E.dll`；`Data\*.rxdata`（Ruby Marshal）；`.rgssad` 加密归档。
- 四条路线评估：改 `Scripts.rxdata`（只自有工程合法）、解包 `.rgssad`（版权/完整性风险）、**RGSS DLL 代理 + `RGSSEval`**（[推断] 可行、需限时 spike）、窗口捕获（UIA 无控件树/GDI 无静态导入/OCR 慢，不做）。
- 0.2.88 只识别 + 人工待办：识别 `Game.ini`/`RGSS*.dll`/`.rgssad|.rgss2a|.rgss3a`/`Data\*.rxdata`/`mkxp.conf`，输出「本作需人工处理」清单，不注入、不改文件。
- 法律：不提供解密/解包能力，不分发改过的游戏文件；R4 spike 需另行批准（2 人日、只在副本上跑）。

### 2.6 KKZ（KiriKiri Z）：高复用，走 kkz-proxy

- 上游 `Nornageste-mh/SenrenBanka-For-Accessibility` 0.2.0.1 **MIT**，`src/a11y6.cpp`（3,407 行）、`data/a11y_labels*.ini`、`a11y_speech.ini`、`docs/DESIGN.md`（556 行）。
- 上游安装靠改 `data.xp3` 的 `startup.tjs` 槽位——**我们已有 kkz-proxy**（替换 `plugin\*.dll`，不碰 `data.xp3`），task-47 实测拿到 8 行真实台词。
- 可复制：导出器获取 + `TVPDoTryBlock`、TJS 轮询表达式/字段路径、层枚举/遮挡/直接 `onMouseDown`、朗读链 + `a11y_speech.ini`、标签 ini 三层 + `g_alias`（数据分离）。
- 产物：`plugin\<target>.dll`（x86 proxy+runtime）、`a11y-backup\<target>.dll`、标签/语音 ini、`install.ps1`/`uninstall.ps1`/`a11y-manifest.json`、`docs\安装说明.md`。
- 风险：代理目标逐作不同需先探测；5Hz 轮询可能漏短选项；32 位；TJS 版本差异；安装仍需替换游戏 DLL（可逆、SHA-256、需授权）。

### 2.7 其它可复用轮子（只记录）

- **Textractor**（GPL-3.0）：覆盖 KKZ/NEKONOVEL/Ren'Py 等，**无 RGSS/Unity**；不能并入/捆绑，只能「用户自装外部工具」。
- **Ren'Py 官方 self-voicing**：8.6 起 `Shift+V` Prism 屏幕阅读器模式，直连 NVDA/JAWS/VoiceOver/Orca；本机 8.6.0 未见 Prism（只有 say.vbs→SAPI），需版本门控，不能省我们的 NVDA 直连/标签层。
- **UnityA11y**（NOASSERTION，uGUI→UIA 桥，支持 BepInEx5/6；需作者授权或只作可选插件）；**AccessMods/UnityAccessibilityLib**（MIT，可替换 Tolk 封装）。0.2.89 再评估。
- **自有 Lucy（MIT）**：`d3dx9_40.dll` 代理 + `ID3DXFont::DrawTextW` 取字，可抽成通用「D3DX9 字体 hook」适配器（服务 nkNovel 及同类）。

### 2.8 本机引擎清单（只读扫描，30 个游戏目录）

Unity Mono 14（+SerenityForge 版）、IL2CPP 5、Ren'Py 3、RGSS/mkxp 3 套、KKZ 1（SenrenBanka）、Tyrano 1（游郭惊梦）、GameCreator 1（LoveNest）、nkNovel 1（Lucy）、EntisGLS 1（I Walk Among Zombies）、未识别 2（YOU and ME and HER 疑 Nitroplus npk/Mware 等）。完整表见 `tmp/engine-research/R3-others.md` §4。

## 3. 推荐 0.2.88 范围（等你拍板）

### P0：RPG Maker MV/MZ 适配器（2–3 天，含最小工程夹具）
1. Detection 识别 MV（`www/js/plugins.js` + `rpg_*.js`）与 MZ（`js/plugins.js` + `rmmz_*.js`），未知版本不猜。
2. 生成 `GalA11y_RPGMaker.js`（基于 F&H MIT 改写，保留 aefren + Craig Brett 版权；修 CJK 正则与 `lang`）+ `plugins.js` 注册 + `install.ps1`/`uninstall.ps1` + `install-manifest.json` + `NOTICE`。
3. 安装/验证：复制到 `plugins`、注册末尾、写清单；插件同时写 `GalA11ySpeech.log`，`forge verify --speech-log` 复用现有检查；卸载按清单哈希还原。
4. 证据：自建最小 MV/MZ 工程跑「安装→日志/读屏→卸载」；无真人耳时如实标注。

### P1：HTML 系注入器（TyranoScript 先行，GameCreator/WebGAL 同框架；2–3 天）
1. Detection：Tyrano（`data/scenario/first.ks` 等）、GameCreator（`package.json`+`index.html`）、WebGAL（`game/config.txt`）。
2. 通用注入运行时：1 个 JS + 隐藏 aria-live（polite/assertive）+ 引擎专属适配层（Tyrano 的 message_inner/backlog；GameCreator 待样本 DOM；WebGAL 的 `#textBoxMain`/`.zhanwei`）+ `index.html` 备份 `.gala11y.bak` + manifest。
3. 只加 Ctrl+Alt 组合键，不抢推进键；选项补 role/tabindex；默认只 aria-live（避免与 speechSynthesis 双读）。
4. 先在本机《游郭惊梦》《LoveNest》副本做只读分析与安装/卸载可逆；覆盖以实测为准，不承诺全引擎。

### P1：KKZ 实验性适配器 v0（2–3 天，不进主 CLI）
- 复用 MIT a11y6.cpp + kkz-proxy；产物/风险见 §2.6；先在 SenrenBanka 副本上做「proxy 载入→TJS 轮询→日志」证据，不进主流水线。

### P2：RGSS / Unity UIA / nkNovel / EntisGLS / 未识别
- RGSS：只识别 + 人工待办；R4 spike 另批。
- Unity UIA（UnityA11y）0.2.89 评估；nkNovel（Lucy）可抽 D3DX9 通用 hook；EntisGLS/Nitroplus npk 只识别记特征。
- Ren'Py：版本门控接官方 Prism（另开小任务，1 天）。

## 4. 风险与合规

| 风险 | 对策 |
|---|---|
| 许可证混用（MIT/MPL/GPL/自定义/NOASSERTION） | 只写独立注入文件；MIT 保留版权；MPL 不改源文件；GPL（Textractor/mkxp）不随包；TyranoScript 不再分发引擎；NOASSERTION（UnityA11y）先授权或只作外部可选 |
| 插件冲突（Yanfly/VisuStella 重写 Window_Message） | 强制最后加载；wrapper 先存原函数；私有字段存在性判断 |
| 加密/混淆 `plugins.js`、汉化重生成 | 解析失败即中止；备份 + 清单；提示先装汉化再装插件 |
| Canvas 无 DOM（某些 HTML 游戏） | 只承诺「能推送朗读的文本」，不承诺选中/OCR；diagnose 如实标注 |
| 本机无 MV/MZ 样本 | 官方 SampleGame 或自建最小工程；不猜商业游戏 |
| 人耳证据仍缺 | 沿用 0.2.87 口径：日志级证据 + 盲人无协助 6 步自测；不宣称真人验收 |

## 5. 已确认的决定（2026-11-23 用户答复）

| 问题 | 用户答复 | 对计划的影响 |
|---|---|---|
| 「GC」 | **是 GameCreator** | 纳入 HTML 系注入（P1），本机《LoveNest》样本 |
| 「Noa」 | **《I Walk Among Zombies Vol. 1》用的 Silky's/WillPlus 系 NOA 归档引擎** | 纳入「识别 + 特征记录 + 人工待办」（P2），R4 另做调研 |
| 0.2.88 优先级 | **按建议**：RPG Maker MV/MZ → HTML 系（Tyrano 先行，GC/WebGAL 同框架）→ KKZ 实验版 | 按 §3 排期执行 |
| MIT 代码复用 | **允许，保留版权** | MV/MZ 适配器直接复用 F&H / MV Access，保留 aefren + Craig Brett 版权与完整 NOTICE |
| MV/MZ 测试样本 | 「去月球可参考、GC 看爱之巢」——没有 MV/MZ 样本 | MV/MZ 先做「适配器 + 合成夹具单测 + 日志级 E2E」；真实 MV/MZ 真机验证等用户提供样本或官方试用版，文档明确标注未验证 |

补充：用户提到的「去月球」是 RPG Maker **XP/mkxp** 样本，可用于 RGSS **识别**验证（不是 MV/MZ 样本）；「爱之巢」即本机《LoveNest~V0.098~》，是 GameCreator 样本。

## 6. 证据与原始材料

- R1：`tmp/engine-research/R1-rpgmaker.md`（187 行，F&H 精读、MV/MZ 差异、hook 清单、CJK 坑、安装器、本机扫描）
- R2：`tmp/engine-research/R2-html-engines.md`（203 行，Tyrano/WebGAL DOM 细节、注入点、许可证、方案、GC/Noa 判断）
- R3：`tmp/engine-research/R3-others.md`（173 行，KKZ 架构与复用表、RGSS 四路线、Textractor/Ren'Py/Unity 轮子、本机 30 目录清单、优先级与最小验证办法）
- 下载物：`R1-fh/`、`R1-mv-corescript/`、`R1-rmmz-corescript/`、`R2-tyrano/`、`R2-webgal/`、`R3-kkz/`、`licenses/`；本机扫描 `steam-scan.csv`

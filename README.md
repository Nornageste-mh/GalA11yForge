# Gal 无障碍辅助 Demo 快速生成工具（GalA11y Demo）

> ⚠️ **Vibe Coding 产物：代码不保证稳定可用。** 仅供学习、研究与试验，请勿用于生产环境或作为可靠工具依赖；问题以工作区日志和 `docs/` 为准。

目标：把 Galgame 安装目录变成"能读屏玩"的 Demo。流程为：识别引擎 → 分析文本管线 → 规划补丁点 → 生成补丁工程 Demo → 构建 → 安装 → 自检 → 回滚。机器无法处理的部分明确输出"人工待办"，不假装成功。

## 当前版本

- **0.2.89.0（2026-11-23，本机交付）**：引擎扩展第二批 —— TyranoScript 适配器（识别/6 钩子/6 件套 JS 注入/`build` 跳过/安装改写 `index.html`+.gala11y 账本/verify 4 项/幂等回滚，合成夹具 E2E 107/107）；工具管理 MVP（`forge tools list/install/prune`，默认离线、`install --yes` 才联网、`prune --apply` 才删、哈希去重；Ghidra 固定版本，BepInEx5/6/Framework 随包校验，dotnet/JDK 只发现；`doctor` 增加工具段）；修 RPG Maker E2E 的二次回滚幂等与坏 `plugins.js` 指引、Tyrano E2E 的 F-1/F-3/F-4/F-5；收口 0.2.87 round7。详见 `docs/141-发布说明-v0.2.89.md`。未真机：RPG Maker、TyranoScript 均只有合成夹具，未在 NW.js/浏览器 + NVDA 实测 `aria-live`；TyranoScript 未真机、无人耳。
- **0.2.88.0（2026-11-23，本机交付）**：引擎扩展 —— RPG Maker MV/MZ 适配器（识别/分析/规划/生成 6 件套 JS 插件/build 跳过/安装回滚/verify 4 项），复用 MIT 方案（F&H/F&H 核心插件、Craig Brett MV Access），并收口 0.2.87 批评 round7 的 P2/P3。详见 `docs/140-发布说明-v0.2.88.md`。
- **0.2.87.0（2026-11-22，本机交付）**：AI 微调闭环——`build`/`install --reuse` 保留生成工程改动、`games/<slug>/tuning.json` 微调、`forge diagnose` 修复简报、GUI「复用构建 (Alt+U)」「诊断/修复简报 (Alt+K)」、`doctor` 语音后端检查、Ren'Py 一键跳过构建、改为 生成→安装→自检；发布改为整包 zip（含 `Framework/`）。详见 `docs/139-发布说明-v0.2.87.md`。
- **0.2.86.0（2026-11-19）**：改名 GalA11y Demo，统一"生成工程 Demo"文案，README 增加 Vibe Coding 警告；行为不变，测试基线见下方说明。
- 近期版本：0.2.85 校验钩子挂载对账；0.2.84 verify 新增 s-06；0.2.83 同名重载钩子修复；0.2.82 `--speech-log` 相对路径修复；0.2.80 发布包全文件校验清单。
- 历史版本与发布包见 `releases/`（只保留最新一版）。版本统一按 `0.2.x` 叠加，不设 1.0。
- 测试数说明：本机完整工作区 `dotnet test` 为 **1435/1435 通过、0 失败 0 跳过**（含 `Framework/`；0 警告 0 错误）。没有 `Framework/` 的干净 clone 里已知 2 个依赖它的 UnityMono 用例失败（原因见 `docs/141` 第 3 节），所以这里不声称「全部通过」。

## 能力现状（如实）

| 引擎 | 识别 | 分析/生成 | 真机朗读 |
|---|---|---|---|
| Unity Mono | 已覆盖 | 有（BepInEx5，自动接线朗读；选项+数字键） | **已验证**（《五天一夜》23 句、选项、回滚干净） |
| Ren'Py | 已覆盖 | 有（覆盖层）；install/rollback 已接 CLI | 可启动、同步朗读已修；DDLC 副本安装/回滚通过；未做人耳验收 |
| Unity IL2CPP | 已覆盖 | 有（interop/dump.cs，BepInEx6） | **已验证到 19 行**（《硅心》副本）；未逐条比对 |
| KiriKiri Z | 已覆盖 | 研究完成；本版不提供自动安装 | 未验证，只识别+人工待办 |
| RPG Maker MV/MZ（0.2.88 起） | 已覆盖（MV/MZ 指纹，双命中不猜） | 有（6 件套 JS 插件；build 跳过 js-plugin-no-build） | 未验证（合成夹具；无真机样本、未在浏览器/NVDA 实测 aria-live） |
| TyranoScript（0.2.89 起） | 已覆盖（.ks + kag.js 等证据；版本不编造） | 有（6 件套 JS 注入；备份并改写 index.html；build 跳过） | 未验证（合成夹具 E2E 107/107；未真机、未在 NW.js+NVDA 实测 aria-live） |
| GameCreator / WebGAL / 其他引擎 | 调研+计划（见 docs/iteration/21、30） | 未做 | 未做 |
| 工具管理（`forge tools`） | 清单 6 项：BepInEx5/6、Framework、Ghidra、dotnet、JDK | `list` / `install [--yes|--from]` / `prune [--apply]`（默认离线、默认只报告） | 本机 6/6 就绪；联网安装未在干净机端到端验证 |
| 其他未知引擎 | 兼容模式 / Ghidra 兜底 | 无补丁 | 未验证 |

加载器兼容性预检会拦住"运行库被裁剪、BepInEx 必崩"的游戏，build/install 提前拒绝。

## 仓库地图

| 位置 | 内容 |
|---|---|
| `docs/` | 方案、决策、架构、合规、使用指南、发布说明、阶段证据 |
| `src/` | Core、CLI、Detection、Build、Verify、Generators、GUI、Ghidra、Renpy/UnityMono/Il2Cpp 适配器、ExternalReader |
| `tests/` | 11 个测试项目（`Forge.Cli.Tests` 已入 sln）；本机 `dotnet test` 为 **1435/1435 通过**（含 `Framework/`）；干净 clone 有 2 条依赖 `Framework/` 的已知失败，见 `docs/141` 第 3 节；E2E 夹具在 `tests/fixtures/` |
| `research/` | 引擎、语音、OCR、RE、Ghidra、加壳、合规、加载器、真机 E2E 等研究 |
| `releases/` | 本机发布包与校验和（0.2.87 起为整包 zip，含 `app/`、`gui/`、`Framework/`；只保留最新一版） |
| `Framework/`、作品目录 | 前期验证框架与作品，只读参考；0.2.87 起 `Framework/` 随发布 zip 分发（生成工程要复制其中的语音平台代码） |
| `tools/mail/mail163.py` | 用户联络邮箱脚本；授权码从环境变量或本地文件读取，不入库 |

## 安装（0.2.87 起）

本版是**整包 zip**：`GalA11yForge-v0.2.89-win-x64.zip`（由 `tools/release.ps1` 装配，只在本机交付，未上传 GitHub）。

1. 解压到一个空目录。解压后 `app/`、`gui/`、`Framework/` 三个目录应当**同级**。
2. 运行 `app\forge.exe version`，或双击 `gui\Forge.Gui.exe`。
3. 不要只拷单个 exe：缺 `Framework/` 时生成阶段会报 `E_DEPENDENCY_MISSING`。本版未签名，SmartScreen/杀软提示请先用 `SHA256SUMS.all.txt` 核对再放行。

## 快速开始

详见 `docs/18-使用指南-v0.md` 或发布包内 README。最短路径：

```powershell
$forge = '.\app\forge.exe'   # 解压目录下
$game  = 'D:\Steam\steamapps\common\<游戏目录>'
$ws    = "$env:LOCALAPPDATA\GalA11yForge"

& $forge detect  --game $game
& $forge analyze --game $game --workspace $ws
& $forge plan    --game $game --workspace $ws
& $forge generate --game $game --workspace $ws
& $forge build   --game $game --workspace $ws
& $forge install --game $game --workspace $ws
# 启动游戏、听声音后：
& $forge verify  --game $game --workspace $ws
# verify 只对已安装的补丁有意义：没安装/刚回滚会报 E_NOT_INSTALLED（退出码 3），先 install

# 哪里不对：先看诊断简报；能改配置就改 $ws\games\<slug>\tuning.json
& $forge diagnose --game $game --workspace $ws
# 改完 tuning.json 后正常重新生成（**不要加 --reuse**，计划指纹变了必然 E_GENERATE_STALE）
& $forge plan    --game $game --workspace $ws
& $forge build   --game $game --workspace $ws
& $forge install --game $game --workspace $ws

# --reuse 只用于「只改了 03-generate 里的代码、计划没变」的情况
& $forge build   --game $game --workspace $ws --reuse
& $forge install --game $game --workspace $ws --reuse

# 回滚：
& $forge verify  --game $game --workspace $ws --rollback --force

# 生成工程被手改、又一定要重新生成时：
#   不加 --force：默认拒绝覆盖（E_GENERATE_EDITS，退出码 5）
#   加 --force：先把被改文件备份到 $ws\backup\generate-edits\<时间戳>\（生成工程外），
#              并移走原文件，再重新生成；备份失败会中止
& $forge generate --game $game --workspace $ws --force

# 工具管理（0.2.89 起；默认离线）
& $forge tools list                                    # 6 项状态：BepInEx5/6、Framework、Ghidra、dotnet、JDK
& $forge tools install ghidra --from .\ghidra_12.2.zip  # 从离线包安装；联网需加 --yes
& $forge tools prune                                   # 只报告；加 --apply 才真正删除旧缓存
```

RPG Maker MV/MZ 与 TyranoScript 是 JS 插件/注入：`build` 会成功跳过（`skipped: js-plugin-no-build`），直接 `install` → `verify`；它们没有 C# 补丁点，所以 `tuning.json` 的钩子级微调不适用（见 `docs/18` 第 4.2 节说明）。

## 安全与合规

- 只对自己拥有的单机游戏使用；不碰在线/反作弊、不绕 DRM、不下载盗版。
- 安装前备份、写清单、可一键回滚；发布包不含游戏资源或台词。
- 详见 `docs/10-合规与保护边界-v0.md`、`docs/34-发布说明-v0.2.4.md`。

## 开发

```powershell
D:\dotnet\dotnet.exe test src\GalA11yForge.sln -c Release   # 本机 1435/1435 通过（含 Framework/）
D:\dotnet\dotnet.exe build src\Forge.Cli\Forge.Cli.csproj -c Release
```

协作约定见 `AGENTS.md`；研究结论须带证据：`[实测]` / `[文件]` / `[推断]`。


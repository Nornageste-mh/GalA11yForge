# 0.2.90 KKZ（吉里吉里Z）适配器设计契约（预备）

> 状态：预研（v0 实验性，不进主 CLI 默认路径）。依据：`tmp/engine-research/R3-others.md`、上游 MIT `SenrenBanka-For-Accessibility`（本地副本 `tmp/engine-research/R3-kkz/…`）、`src/tools/kkz-proxy/README.md`、`21-engine-expansion-plan.md:62-65`（task-47 实测 8 行台词）。

## 0. 一句话

上游 MIT `a11y6.cpp`（3,407 行，已成熟：V2Link 插件 + TJS 轮询 + 朗读链 + 标签）+ 我们已有的 `kkz-proxy`（换 `plugin\*.dll`、不碰 `data.xp3`）= 可落地的实验性适配器；本机 SenrenBanka 是主样本。

## 1. 目标 / 非目标

- 目标：代理载入 → TJS 轮询 → 朗读 → 标签 → 日志 + 自检闭环；安装/回滚可逆、失败可还原。
- 非目标：不改 `data.xp3`（红线）；不把 a11y DLL 放进游戏自更新目录；不承诺全 KKZ 作品；不随包分发无授权二进制。

## 2. 许可证与署名（硬性）

- 上游 `SenrenBanka-For-Accessibility`：**MIT © 2026 Nornageste-mh**；复制 `a11y6.cpp` 必须保留 `LICENSE` 全文 + `NOTICE.md` 署名，新增文件另标版权。
- `third_party/tjs2/LICENSE-kirikiri-ja.txt`：若链接 tjs2 需随附该许可。
- Tolk / NVDA Client / ZDSR / SAPI：按各自许可，只在用户本机存在时加载，不重分发。

## 3. 检测指纹（Forge.Detection）

现有 `kirikiri_z`（`engine-fingerprints.json:225`，family KiriKiri、difficulty B、sample_verified=true）已含 `*.xp3`/`*.xp3.sig`/`*.cf`/`plugin/*.dll`、XP3 magic、`V2Link/V2Unlink/GetModuleThreadModel` PE 串、`.sig` 文本；规则 score 90。

0.2.90 补强（建议）：① `plugin/startup.tjs.bin`（本作 1,404 B，TJS2100）；② `*.tpm`；③ `data.xp3` 与 `data.xp3.sig` 成对；④ PE 32 位（本作 Machine=0x14C）。版本静态不可靠 → `null`；可记 `data.xp3` 大小与 exe 位数作证据。

## 4. 捕获（复用 a11y6.cpp，按行引用）

| 复用点 | a11y6.cpp | 说明 |
|---|---|---|
| V2Link 导出 | :3326 | `extern "C" __declspec(dllexport) HRESULT V2Link(void*)` |
| 取 5 个 TVP 函数 | :3353-3356 | `QueryFunctionsByNarrowString(names, funcs, 5)` |
| 防崩包裹 | :3353 | `::TVPDoTryBlock(...)` 包每次调用 |
| 文本轮询 | :619-651, :1025-1064 | `kag.historyLayer.currentInfo.{text,plaintext,voice}`、`renderMsgwinPlugin.getRender(void,1).currentText`、`kag.selectShowing` |
| 层枚举/点击 | :1503-1537, :2545-2559 | `getPrimaryLayerAt(960,540)`、`SystemAction._click()` |
| 朗读链 | :183-257, :311-344, :412-490 | Tolk→NVDA→ZDSR→SAPI(`SPF_ASYNC`)；Alt+Shift+F9 循环 |
| 标签 | :742, :1903-1958 | `plugin\a11y_labels.ini` + `_<lang>.ini` + 内建 |
| 定时器 | :121, :3321 | `POLL_MS=200`、`SetTimer`（5 Hz） |

**不采用**：`data.xp3` 注入/还原、`startup.tjs.bin` 替换、`inject_boot`。**必须参数化**：SenrenBanka 专用标签、960×540 判定坐标。

## 5. 生成物与部署（kkz-proxy 路线）

- `plugin\<target>.dll`（代理 + 运行时合一，转发原 DLL 全部导出）；
- `a11y-backup\<target>.dll`（游戏目录外备份）；
- `plugin\a11y_labels.ini` + `_cn/_en/_jp/_tw`、`plugin\a11y_speech.ini`；
- `a11y-manifest.json`（游戏指纹/代理目标/双哈希/回滚）；
- `docs\安装说明.md`；可选 `tools\probe.ps1`（探测引擎实际加载哪个 plugin DLL）。

安装器复用 `src/tools/kkz-proxy/install.ps1|uninstall.ps1`（沙箱 T1–T10 通过 `[文件]` `kkz-proxy/README.md:6`）。

## 6. 安装 / 回滚与安全

沿用 kkz-proxy 8 项校验（`kkz-proxy/README.md:46-55`）：主 exe / 目标存在 / 位于 `plugin\` 或被 `Plugins.link` / 无同名 `_orig.dll` / 进程未运行 / 备份复核 SHA256 / 回滚前校验代理哈希 / 还原后校验原件哈希。Steam 更新会覆盖 `plugin\*.dll` → 先回滚再装；杀软可能拦未签名 DLL；一次只动一个 DLL；仅自用。

## 7. verify 4 项

- kkz-01 代理 DLL 在位且 SHA-256 与账本一致（P0）；
- kkz-02 原件备份存在且哈希一致（P0）；
- kkz-03 运行期 `a11y_speech.log` 有 `[A11ySpeech]` 台词行（P0，未跑游戏→Skip）；
- kkz-04 回滚后原件还原一致（P0）。Skip≠Pass。

## 8. 接口草案

- Detection：现有指纹即可（JSON 补强）。
- `KkzAnalyzer : IEngineAnalyzer`：读 `plugin/*.dll` 导出表（V2Link）、`data.xp3` 头、`startup.tjs.bin` → `AnalysisReport` + RiskItem（代理目标需探测）。
- `KkzPlanner : IPlanner`：`PatchPlan.Route=SemiAutomatic`，`PatchPoint{Kind=Injection, Target="plugin\\<dll>"}` + ManualTodo（确认代理目标/备份）。
- Builder：无 dotnet build，返回 `BuildResult{Metadata:{"skipped":"native-plugin"}}`。
- `KkzProxyDeployer : IDeployer`：代理 + 备份 + 账本（`DeployManifest`），Rollback 幂等 `AlreadyClean`。
- `KkzSpeechChecks`：4 项；CLI 走 `--advanced` + 二次确认，默认不安装。

## 9. 风险

5 Hz 漏短选项/快速切屏；代理目标逐作探测（游戏不加载任何第三方插件则无解）；32 位样本、无 x64；TJS2 vs TJS2100；设置仅 7 项、滑条 ±10%；QuickMenu 纯键盘唤不出；画廊/回想未逐项；ZDSR 未实机；改游戏目录需授权 + 双哈希。

## 10. 未验证边界

x64 KKZ、其他 KKZ 作品、TJS2 老引擎、真实机器朗读链、SenrenBanka 之外标签、Steam 更新后的恢复流程。

## 11. 0.2.90 优先级

**建议 P0（实验性 v0，2–3 人日）**：代理载入 → 轮询 → 日志 → 朗读 → 安装/回滚 → 4 项 verify；不通过则退回「仅识别 + 人工待办」。详见 `tmp/engine-research/R4-gamecreator-kkz.md` §5。

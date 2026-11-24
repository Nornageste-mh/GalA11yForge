# 真实游戏 1 小时一镜到底演示（2026-11-24）

> 目的：验证本项目唯一核心承诺——「分析游戏 → 自动输出 Demo 与报告 → 第一遍最好能成；不成就让 AI 用最少轮次微调后成」，全程不超过 1 小时。
> 原则：全部在游戏副本上操作（`%TEMP%\ga-targets\`），不写 `D:\steam` 原目录；同一时间最多一个游戏进程。

## 结果总表

| 靶子 | 引擎 | 自动链 | 第一遍结果 | 运行期 |
|---|---|---|---|---|
| DDLC（知名） | Ren'Py 6.99.12.4（32 位） | detect→analyze→plan→generate→install→verify，**约 6.4 秒** | 安装 exit0；verify exit0（7 通过/0 失败/5 跳过，pass_with_skips） | 本自动化会话里启动即退出（Steam 原始副本同样；旧版 Ren'Py 32 位与本会话显示环境限制），需用户在桌面双击验证 |
| 妹控计划（冷门 GalGame） | Unity Mono 2022.3.43f1 | detect→analyze→plan→generate→build→install→verify，**约 58 秒** | build exit0（54,784B DLL）、install exit0（23 个文件操作、6 Hook）；首次 verify 失败 1 项（b-06 未找到插件加载行，因游戏尚未启动） | **真实启动：插件加载、6 个 Hook 全部挂载；默认后端自动识别失败→改一行配置 `后端 = nvda`→游戏台词真实朗读 15 行；verify 23 项 0 失败 1 跳过（pass_with_skips）** |
| NEEDY GIRL OVERDOSE | Unity Mono（mscorlib 被裁剪） | 静态链可跑；build/install 被设计闸门拒绝 `E_ENGINE_UNSUPPORTED`（exit4） | 按设计不可自动注入（边界，不硬闯） | — |

## 妹控计划逐项计时（实测，单位秒）

- detect 1.57（引擎内 0.36）→ analyze 8.85（50 个文本候选、高 37）→ plan 3.31（6 Hook、confidence 0.90、route=automatic_with_confirmation）
- generate 3.16 → build 20.89（MSBuild 17.22；产物 `Meikong.A11y.dll` 54,784B）
- install 18.62（23 个文件操作，6 Hook + 文本兜底轮询）
- 第一次 verify 1.27：**失败 b-06**「日志存在但未找到插件加载行」——因为安装后还没启动过游戏；不是产品缺陷，是验证口径。
- 真实启动 `MeiKongProject.exe`（副本）约 20 秒内：BepInEx 5.4.23.5 启动，加载 `[meikong 无障碍补丁 0.2.89.0]`；日志出现 6 条 `[Hook] 已挂载 Hook_hook_001..006 → Ending2DialogueManager / DialogueSceneManager / PhoneDialogueManager`（真实游戏类，静态计划 6/6 全部解析命中）。
- 第二次 verify 1.27 → exit0，b-06 通过。
- **AI 最少微调（约 30 秒）**：默认 `后端 = auto` 未检测到 NVDA（实际在运行），语音走 SAPI 且日志无 [Speech] 行 → 改 `BepInEx/config/6c0a4142-7458-3150-9fe9-8ecf9d65ac43.cfg`：`后端 = auto`→`后端 = nvda`、`详细日志 = false`→`true`；重启游戏后日志出现：
  - `[Speech:watch] 兜底读到：哈啊……吃饱喝足就犯困了……哥哥要是困了，就趴在桌子上眯一会儿吧？`
  - `[Speech] 哈啊……吃饱喝足就犯困了……哥哥要是困了，就趴在桌子上眯一会儿吧？`（同类 15 行）
- 最终 verify：23 项，0 失败，1 跳过，pass_with_skips；`s-02 日志里有有效朗读输出 = 通过（15 行有效、去重 15、占位噪声 0）`；`s-04 朗读来自正文钩子 = 跳过（钩子命中 0 行、兜底轮询 15 行）`。下一轮最该微调：把正文 Hook 命中率从 0 提上去，减少逐字/逐段重复朗读；`auto`→NVDA 检测也要修。
- 回滚：`verify --rollback` exit0（4.56s，删除插件 DLL）；重新 install exit0（15.41s，23 文件），可反复。

> 注：把 `后端 = auto` 改成 `后端 = nvda` 只是第一轮诊断；真正的根因与代码级修复见下一节“第二轮：AI 微调后通”，修复后 auto 即可用。

## DDLC（Ren'Py）细节

- 静态链全 exit0；安装 9 个文件（6 个 rpy + a11y_say.vbs + 清单）；无 build 步骤（Ren'Py 覆盖层部署）。
- verify：12 项，7 通过 0 失败 5 跳过；明确写「未启动游戏：朗读/焦点/存档等运行期行为未验证」「未找到运行日志」。
- 运行期：`DDLC.exe` 在本自动化会话中 0.2 秒内退出；`D:\steam` 原始副本同样退不出（原始 log.txt 0 字节），判断为环境限制，**不能算补丁失败，也不能算跑通**。需用户在正常桌面双击 `%TEMP%\ga-targets\ddlc\DDLC.exe`，推进几句后把 `a11y_speech.log` 交给 `forge verify --speech-log`。

## 第二轮：AI 微调后通（闭环实测，约 1 分钟）

第一轮暴露的真实缺陷不是“朗读文本抓不到”，而是**生成的 Unity Mono 补丁在 NVDA 已运行时误判为“NVDA 未运行”**：日志 `没有可用的语音后端。NVDA：NVDA 未运行 (错误码 1)`。用同一份 `nvdaControllerClient.dll` 直接测试：`testIfRunning()` 返回 1，但 `speakText()` 返回 0——说明 NVDA 实际可达，旧 API 的“运行中”探测不可靠。直接把“改配置”当修法不够，真正的 AI 微调只有一处：

- 文件：`Framework/platform/Nvda.cs`（生成工程 `Platform/Nvda.cs` 的来源；本机副本 `tmp/real-machine/Framework/platform/Nvda.cs`）
- 改动：`TestRunning()` 在 `testIfRunning()` 非 0 时，用 `nvdaController_cancelSpeech()` 做无副作用探活；返回 0 即视为已连接，并写诊断日志 `NVDA 探活：testIfRunning=1，cancelSpeech=0，按已连接处理。`
- 重跑：`forge generate`（exit0）→ `forge build`（exit0，新 DLL）→ `forge install --force`（exit0，23 文件）→ 启动游戏 → `语音后端：NVDA`（auto 自动识别成功），不再需要手改配置。
- 实测日志：`[Speech:watch] 兜底读到：诗萌 / 和诗萌聊聊 / 晨安梦好 / 午休时间就不要玩其他大型游戏…`；`[Speech]` 行与 `[Speech:watch]` 行一一对应，共 17 行有效；最终 verify **23 项 0 失败 1 跳过**，`s-02` 通过（17 行有效/去重 17/噪声 0）。证据 `meikong-log-after-nvda-fix.txt`、`meikong-verify-final-after-nvda-fix.md`。
- 说明：`后端 = nvda` 的手改配置是第一轮的临时诊断手段，不是最终交付形态；修复后 `后端 = auto` 即可用。此修复属于 Framework 平台层（用户自己的 NVIDIA 无障碍框架仓库），本机先在 `tmp/real-machine/Framework` 生效，应回移到 Framework 上游；GalA11yForge 侧无需改生成器代码。
- 剩余未闭环（下一轮）：正文 Hook 命中仍为 0（`s-04` 跳过），朗读来自 watcher 兜底且会逐字重复——需要用真实正文入口（`ShiMeng.DialogueV2` 或 `DialogueSceneManager::StartTyping`）补 mainHook；这是真正的“下一层微调”。

## 边界与未验证

- 未验证：真人听感（语速/重复）、焦点顺序、选项/存档、DDLC 运行期、Unity IL2CPP 真机、其他引擎真机。
- 已知缺口（下一步优先级）：①妹控计划 Hook 命中 0（watcher 兜底成功但会逐字重复朗读，需补真实正文入口）；②`后端 = auto` 在 NVDA 运行时仍判 SAPI；③DAX/存档面板等非正文 UI。
- 未改任何原游戏目录；所有写入都在 `%TEMP%\ga-targets\` 副本。

## 证据

- `01-galgame-a11y/gal-a11y-forge/tmp/real-machine/demo-1h/`：
  - `DEMO-REPORT.md`、`meikong-log-a11y-lines.txt`（6 Hook + 15 [Speech] 行）
  - `meikong-verify-final.md`、`meikong-verify-archived-verify-20261124-*.md`（含失败那次）
  - `meikong-plan.json`、`ddlc-plan.json`、`ddlc-verify-final.md`
  - `meikong-screen.png`（真实游戏对白截图）
- 发布包冒烟：`docs/iteration/evidence/final/package-smoke-0.2.89-r12.txt`

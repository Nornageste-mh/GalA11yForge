# GUI 可听性修复（0.2.87 fix4 / task-28）证据简报

日期：2026-11-22　范围：`src/Forge.Gui/**`、`src/Forge.Gui.Core/**`、`tests/Forge.Gui.Tests/**`
对应批评：`tmp/critic/round1b/REPORT.md` P1-5「GUI 状态不播报、AutomationId 空、disabled 原因只写在 AccessibleDescription」

## 0. 结论

- 三件事都修了：**状态区变成 Assertive live region**（开始/完成/失败/被禁用原因都会自动念）、
  **被禁用按钮按 Alt+字母 会播报原因**（不再静默，修掉「按了没反应以为卡死」）、
  **31 个可交互控件补了稳定 AutomationId**（= `Control.Name`，显示名/Alt 键位/控件数量都没变）。
- 播报逻辑抽成了可测接口 `INarrationSink` + 纯函数 `NarrationMessages`；**Gui.Tests 210 通过 / 0 失败**
  （原 197 + 新增 13 个 Fact），主窗口的 LiveSetting、AutomationId、禁用播报都有单元测试锁住。
- 仍未做人耳验收（本轮不要求）：没有真人 NVDA/争渡逐句听；旧读屏若不支持 UIA live region，
  退化为按 `Ctrl+Shift+R` 重读。

## 1. 根因（为什么之前「跑完没反应」）

| 现象 | 根因 | 修法 |
|---|---|---|
| Alt+O 跑完没有主动反馈 | 状态行只是普通 `Label`，文本变了读屏不知道；唯一主动播报走 `RaiseAutomationNotification`，通道要 NVDA 2019+/讲述人支持 | 状态行改 **live region**（UIA 的标准机制，文本变化自动发 `LiveRegionChanged`） |
| 没选目录按 Alt+O 完全静音 | 禁用控件不响应 WinForms 助记符，`ProcessCmdKey` 也没有兜底 → 键被吃掉 | Alt+字母 兜底：按钮禁用时改播「X 现在不能执行：原因」 |
| AutomationId 全空 | WinForms 的 `AutomationId` 取 `Control.Name`，而项目从没设过 `Name` | 统一 `AssignAutomationIds()` 设 ASCII 名字 |

## 2. 改了什么

### 2.1 状态区自动播报（LiveRegion）

- `src/Forge.Gui/MainForm.cs:504`：`_statusLabel.LiveSetting = AutomationLiveSetting.Assertive;`
  —— .NET 8 WinForms 的 `Label.OnTextChanged` 在 `LiveSetting≠Off` 时会自己调用
  `AccessibleObject.RaiseLiveRegionChanged()` 与 `RaiseAutomationPropertyChangedEvent`
  （本机 8.0.11 反射 + IL 实测，见 `StatusNarrationSink.cs:9-12` 注释），所以**只改文本就会念**，
  不需要 P/Invoke `NotifyWinEvent`，也**不能再手动发一次通知**（否则同一句念两遍）。
- `src/Forge.Gui/StatusNarrationSink.cs:19-56`：生产环境的状态播报实现。
  `Announce()` 写 `_statusLabel.Text`；如果新文本与当前文本完全相同（连按两次同一命令），
  手动补一次 `RaiseLiveRegionChanged()`（`StatusNarrationSink.cs:49-56`，失败吞掉，不抛异常）。
- `src/Forge.Gui/MainForm.cs:47,57`：`MainForm` 构造函数新增可选参数 `INarrationSink? narrationSink`
  —— 生产用 `StatusNarrationSink`，测试注入 `RecordingNarrationSink`（不需要真窗口、真读屏）。

### 2.2 播报接口与文案（可测）

- 新增 `src/Forge.Gui.Core/Narration/INarrationSink.cs:13`：`void Announce(string? text)`。
- 新增 `src/Forge.Gui.Core/Narration/RecordingNarrationSink.cs:7`：记录播报（`Messages`/`Last`/`Count`/`Contains`/`Clear`）。
- 新增 `src/Forge.Gui.Core/Narration/NarrationMessages.cs`：全部中文口语文案——
  `Ready`(:13 界面就绪+命令工具找到没+先按 Alt+1)、`CommandStarted`(:40 单步/多步)、
  `CommandBlocked`(:46 标题+原因)、`BusyRejected`(:50)、`Canceled`(:53)、`StopRequested`(:56)、
  `StopIdle`(:59)、`Cleared`(:62)、`HistoryRecalled`(:65)、`NoHistorySelected`(:68)、
  `InterfaceError`(:71)、`Condense`(:74 去换行/压空格/截断)。
- `src/Forge.Gui/Announcer.cs` 改为实现 `INarrationSink`（保留原来的 UIA 通知通道，只给
  `Ctrl+Shift+R` 重读长句用）。

### 2.3 播报点（MainForm.Commands.cs）

- 界面就绪：`:23`（`NarrationMessages.Ready(...)`）。
- 开始/完成：`:303`（每步开始「开始第 N 步（共 M 步）：标题。」）、`:467`
  （结果 `DiagnoseFlow.Announcement(...)`，即成功/失败/部分成功的整句，含错误码与「按 Alt+K」建议）。
- 失败与停止：`:368` 界面异常、`:553` 没有在跑时按停止、`:573` 正在停止。
- 被拦：`:233,:259` busy、`:247,:298` 确认框取消、`:609` `ShowBlocked`（原因进状态行）。
- 其它：`:396` 一键汇总、`:497,:506` 执行记录、`:585` 清空。

### 2.4 禁用按钮的 Alt 兜底

- `src/Forge.Gui/MainForm.Commands.cs:665-704`：`internal bool HandleMnemonicWhenUnavailable(char letter)`
  —— `O`（一键）、`X`（停止）、以及 `ForgeShortcuts.Buttons` 里的全部命令字母；
  按钮可用时返回 `false` 交回正常助记符，禁用时 `ShowBlocked(kind, 原因)` 播报并返回 `true`。
- `src/Forge.Gui/MainForm.Commands.cs:739-742`：`ProcessCmdKey` 末尾接住
  `Alt+A..Z` → 上面的兜底，再 `return base.ProcessCmdKey(...)`（不吞其它按键）。
- `src/Forge.Gui/MainForm.cs:61`：构造时先算一次 `RefreshAvailability()`，否则窗口 Load 前按钮默认可用，
  Alt+O 会被当成正常助记符、仍然静默。

### 2.5 AutomationId

- `src/Forge.Gui/MainForm.cs:75-110`：`AssignAutomationIds()` 给 31 个可交互控件设 `Name`：
  6 个路径输入框（`GamePathBox`…`GhidraExeBox`）、结果区 `ResultBox`、3 个复选框
  （`DryRunCheck`/`AdvancedCheck`/`ForceCheck`）、11 个命令按钮 `Button<Kind>`
  （含 `ButtonBuildReuse`/`ButtonDiagnose`）、`ButtonOneClick`/`ButtonStop`/`ButtonClear`、
  6 个浏览按钮、`HistoryList`、以及非交互的 `StatusLabel`/`HintLabel`/`ProgressBar`。
  **只设 `Name`**：`Text`、`AccessibleName`、Alt 助记符、控件数量（43 个 UIA 节点）全部不变。

## 3. 验证（可复现）

```powershell
# workdir = 01-galgame-a11y/gal-a11y-forge/src
D:\dotnet\dotnet.exe build src\Forge.Gui\Forge.Gui.csproj -c Release
D:\dotnet\dotnet.exe test  tests\Forge.Gui.Tests\Forge.Gui.Tests.csproj -c Release -v m
```

结果：build **0 警告 0 错误**；test **210 通过 / 0 失败 / 0 跳过**（3 秒）。

新增测试文件：

| 文件 | Fact 数 | 锁住什么 |
|---|---|---|
| `tests/Forge.Gui.Tests/NarrationSinkTests.cs` | 7 | 记录播报的保序/清空；`StatusNarrationSink` 把 Label 变 Assertive live region 且同句重播不抛；各类文案含关键词；`Condense` 截断长度 |
| `tests/Forge.Gui.Tests/MainFormA11yTests.cs` | 6 | 真实 `MainForm` 上：状态 Label `Name=StatusLabel` 且 `LiveSetting=Assertive`；31 个可交互控件 `Name` 非空且唯一；按被禁用的 `O`/`B` 会播报原因；空闲按 `X` 播报「没有正在执行」；未知字母 `Q` 不被吞 |

## 4. 覆盖声明与残余风险

- **未做**：真人 NVDA / 争渡 / 讲述人的人耳验收（本轮不要求，也无本机证据）。
- **依赖**：UIA live region 需要读屏支持（NVDA 2019+、争渡新版本、讲述人均支持；更旧的读屏
  可能不念）。不支持时退化为 `Ctrl+Shift+R` 手动重读——这条路径仍在。
- **未验证**：只在测试线程 STA 里构造了 `MainForm`（不 Show、不跑消息循环）；真实窗口的
  live region 事件顺序、与读屏的抢占（连续快速命令）没有实测。
- **未改**：CLI/Core/Verify/Generators/发布包；`docs/32`（41 控件/21 停点的说法）需要 docs 任务同步
  —— 本轮 GUI 控件数量没变，但「AutomationId 全空」这句已过时。
- 播报文案是「写死的中文口语句」，没有 i18n；界面本来就只做中文。

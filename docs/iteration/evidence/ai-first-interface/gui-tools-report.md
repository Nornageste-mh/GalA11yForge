# task-68 证据报告：GUI「工具与 AI 接口」页

日期：2026-11-24　执行者：gui-tools　状态：实现 + 测试 + 构建完成，未提交（等 Lead 集成）。

## 1. 结论摘要

1. 主窗口改成两个功能页：`主流程`（原有输入/操作/结果，行为不变）和 `工具与 AI 接口`（工具管理 + MCP 服务）；底部状态区（hint/status/progress）留在页签外，读屏播报始终可见。
2. 工具页数据来自 `forge tools list --json`，表格列出名称/id/类型/状态/版本/路径/缓存占用，支持刷新、安装/下载（确认框，`install <id> --yes`）、清理缓存（先只读预览、再确认 `prune --apply`）、自检（`tools selfcheck <id> --json`）。
3. AI 接口区显示 `http://127.0.0.1:30705/mcp`：启动 = 后台 `forge serve --port 30705 --workspace <当前工作区>`；停止 = Kill 整个进程树；每 3 秒（或点「检查」）GET `/health`；「复制配置」把 MCP 客户端 JSON 写剪贴板。
4. 旧版 forge.exe（0.2.89，无 selfcheck/serve）会优雅降级：显示「需要 0.2.90 及以上的组件」提示，而不是报错或崩溃。
5. 测试：GUI 测试总数 223 → 258，全绿（新增 35 条）；`Forge.Gui` Release 构建 0 警告 0 错误；GUI 进程启动冒烟通过（存活 5 秒无 crash log）。
6. 所有 forge 调用都走 `ForgeProcessRunner` 异步执行，未新增 NuGet 包，未新增进程抽象。

## 2. 改动文件

新增：

| 文件 | 作用 |
|---|---|
| `src/Forge.Gui/MainForm.Tools.cs`（约 690 行） | 工具页 UI + 刷新/安装/清理/自检流程 |
| `src/Forge.Gui/MainForm.Mcp.cs`（约 630 行） | AI 接口区 UI + serve 进程宿主 + 健康检查 + 配置复制 |
| `src/Forge.Gui.Core/Tools/ToolInventory.cs`（约 574 行） | `tools list` JSON → `ToolEntry`/`ToolInventory` 纯逻辑解析、状态词汇、大小格式化 |
| `src/Forge.Gui.Core/Tools/ToolCommandPlanner.cs` | 工具命令参数拼装（list/install/prune/prune --apply/selfcheck） |
| `src/Forge.Gui.Core/Tools/ToolFeedback.cs` | 命令结果 → 人话摘要、降级提示、确认框文案、自检摘要 |
| `src/Forge.Gui.Core/Mcp/McpEndpoint.cs` | 端点 URL、端口解析、serve 参数、MCP 配置 JSON |
| `src/Forge.Gui.Core/Mcp/McpHealth.cs` | 健康探测结果/状态枚举与判定规则（纯函数） |
| `tests/Forge.Gui.Tests/ToolInventoryTests.cs`（7 条） | 解析（真实形状/信封/空/异常/版本不符/大小） |
| `tests/Forge.Gui.Tests/ToolCommandPlannerTests.cs`（5 条） | 按钮命令拼装 |
| `tests/Forge.Gui.Tests/ToolFeedbackTests.cs`（9 条） | 摘要/降级/确认框/自检摘要 |
| `tests/Forge.Gui.Tests/McpTests.cs`（13 条） | 端点/参数/配置 JSON/健康判定/端口占用/命令缺失 |

修改：

| 文件 | 改动 |
|---|---|
| `src/Forge.Gui/MainForm.cs` | `BuildUi()` root 4 行 → 2 行（页签 + 66px 状态区）；新增 `BuildMainTabs()`/`BuildMainTabPage()`；窗口 1080×900（最小 1000×840）；`AssignAutomationIds()` 追加工具/MCP 名称；`OnFormClosing` 释放 MCP 资源 |
| `src/Forge.Gui/MainForm.Commands.cs` | `OnFormShown` 追加静默工具刷新 + 首次健康检查；新增 `RefreshToolsOnShownAsync()` 异常兜底 |
| `tests/Forge.Gui.Tests/MainFormA11yTests.cs` | `InteractiveControlCount` 31 → 42；新增 `ToolsAndMcpTab_IsPresentAndNamesTheEndpoint`；AutomationId 抽查补新控件 |

写盘边界检查：只落在 `src/Forge.Gui/**`、`src/Forge.Gui.Core/**`、`tests/Forge.Gui.Tests/**`、`tmp/gui-tools/**`；未改 Forge.Cli/Forge.Core（工作区里 Forge.Cli 的 `Mcp/`、`ToolSelfCheck.cs` 等是 task-66/67 队友的改动，与本报告无关）。

## 3. UI 控件树（读屏/键盘）

```
MainForm（1080×900，KeyPreview）
├─ root TableLayoutPanel（1 列 × 2 行：Percent / 66px）
│  ├─ TabControl MainTabs（AccessibleName=「功能页」，提示 Ctrl+Tab 切换）
│  │  ├─ TabPage ToolsTab「工具与 AI 接口」
│  │  │  └─ TableLayoutPanel（Percent / 112px / 212px）
│  │  │     ├─ GroupBox「工具管理（forge tools list / install / prune / selfcheck）」
│  │  │     │  ├─ FlowLayoutPanel（4 按钮，TabIndex 0）
│  │  │     │  │  ├─ ButtonToolsRefresh「刷新清单(&F)」
│  │  │     │  │  ├─ ButtonToolsInstall「安装/下载选中项(&N)」
│  │  │     │  │  ├─ ButtonToolsPrune「清理缓存(&C)」
│  │  │     │  │  └─ ButtonToolsSelfcheck「自检选中项(&S)」
│  │  │     │  ├─ ListView ToolList（7 列：名称/id/类型/状态/版本/路径/缓存占用；回车朗读详情；非就绪行 DarkRed）
│  │  │     │  ├─ Label ToolsStatusLabel（汇总/最近结论）
│  │  │     │  └─ TextBox ToolsOutputBox（只读：命令行、退出码、耗时、摘要、stderr/stdout 节选）
│  │  │     ├─ GroupBox「选中工具详情（只读）」→ TextBox ToolDetailBox
│  │  │     └─ GroupBox「AI 接口（MCP 服务，本机 127.0.0.1:30705）」
│  │  │        ├─ Label McpEndpointLabel（http://127.0.0.1:30705/mcp）
│  │  │        ├─ Label McpStatusLabel（Bold，LiveRegion 由 Announcer 播报）
│  │  │        ├─ FlowLayoutPanel
│  │  │        │  ├─ ButtonMcpStart「启动 AI 服务(&E)」
│  │  │        │  ├─ ButtonMcpStop「停止(&Q)」
│  │  │        │  ├─ ButtonMcpCheck「检查(&H)」
│  │  │        │  └─ ButtonMcpCopyConfig「复制配置(&W)」
│  │  │        ├─ TextBox McpConfigBox（只读，MCP 客户端 JSON）
│  │  │        └─ Label McpHintLabel（当前能做什么/缺什么）
│  │  └─ TabPage MainTab「主流程」（原有输入/操作/结果三区，未改布局）
│  └─ 状态区 HintLabel / StatusLabel（Assertive live region）/ ProgressBar（66px，始终可见）
```

- 新按钮助记符 `F/N/C/S/E/Q/H/W` 与既有命令字母（D/A/G/B/U/P/I/Y/K/V/R/O/X/L/T）不冲突；工具页不可见时不影响主流程 Alt 兜底。
- 新控件 AutomationId 由 `Control.Name` 提供（沿用现有约定）：ToolList、ButtonToolsRefresh/Install/Prune/Selfcheck、ToolsStatusLabel、ToolsOutputBox、ToolDetailBox、McpEndpointLabel、McpStatusLabel、McpHintLabel、McpConfigBox、ButtonMcpStart/Stop/Check/CopyConfig。
- 所有结果除了写状态行/输出框，还经 `Announcer`（AutomationNotification）播报；`实测` 结构测试断言页签名、端点文字与配置 JSON 出现在界面上。

## 4. `forge tools list --json` 实际字段（0.2.89 实测）

[实测] 命令：`<repo>\src\Forge.Cli\bin\Release\net8.0\forge.exe tools list --json`（单行 JSON，中文为 `\uXXXX` 转义）。

顶层字段：

| 字段 | 说明 |
|---|---|
| `ok` / `command` / `subcommand` | `true` / `"tools"` / `"list"` |
| `manifest` | 工具清单路径（`<repo>\tools\tools-manifest.json`） |
| `cacheRoot` | 工具缓存目录（`%LOCALAPPDATA%\GalA11yForge\cache\tools`） |
| `workspace` | 默认工作区（`%LOCALAPPDATA%\GalA11yForge`） |
| `total` / `found` | 清单总数 / 发现数 |
| `tools[]` | 工具数组（GUI 用这个） |

每个 tool 的字段：`id`、`displayName`、`kind`（`bundled`｜`auto-download`｜`discover-only`）、`status`（`ready`｜`needs-download`｜`missing`）、`statusText`（中文 已就绪/需下载/缺失）、`version`、`path`、`source`、`sizeBytes`、`sizeLabel`、`license`、`purpose`、`installCommand`、`detail`、`probes[]`。

[实测] 本机当前 6 个工具：`bepinex5`（bundled/ready/5.4.23.5/624.1 KB）、`bepinex6`（bundled/ready/6.0.0-be.788/32.7 MB）、`framework`（bundled/ready/0.2.7.3/1.2 MB）、`ghidra`（auto-download/ready/12.1.4/543.3 MB，路径 `D:\ghidra_12.1.4_PUBLIC`）、`dotnet`（discover-only/ready/8.0.404）、`jdk`（discover-only/ready/21.0.12.1）。

解析器兼容性：`ToolInventoryParser` 同时接受顶层 `tools`（当前 CLI 形状）、`data.tools`（未来信封形状）、以及 `data` 直接为数组；跳过无 `id` 的行；`status` 未知但 `detail` 里写「版本不符」时显示「版本不符」（CLI 目前不输出 version-mismatch）。

## 5. 命令拼装与异步

| 按钮 | 实际命令（`ToolCommandPlanner`） |
|---|---|
| 刷新清单 | `forge tools list --json` |
| 安装/下载 | `forge tools install <id> --yes`（仅 bundled / auto-download；discover-only 按钮置灰并说明原因） |
| 清理缓存 | 先 `forge tools prune --json` 只读预览 → 确认框 → `forge tools prune --json --apply` |
| 自检 | `forge tools selfcheck <id> --json` |
| 启动 AI 服务 | `forge serve --port 30705 [--workspace <当前工作区>]` |
| 停止 | 取消 serve 的 CTS（`ForgeProcessRunner` 取消时 `Kill(entireProcessTree:true)`） |
| 检查 | `GET http://127.0.0.1:30705/health`（`SocketsHttpHandler.UseProxy=false`，连接超时 2s，整体 4s） |
| 复制配置 | `{"mcpServers":{"gala11y-forge":{"url":"http://127.0.0.1:30705/mcp"}}}` → 剪贴板 |

- 工具命令用 `ForgeProcessRunner.RunAsync`（异步、双管道并发读、超时可取消），按钮在命令期间禁用，界面不阻塞。
- serve 是长驻进程：同一 runner 任务在后台等待退出，`CancellationTokenSource` 取消即杀整棵进程树；关闭窗口时 `ShutdownMcp()` 停止计时器、取消 serve、释放 HttpClient/CTS。
- 健康检查在 UI 线程上用 async 定时器每 3 秒触发，探测本身在后台；同一时刻只允许一个探测（防重入）。

## 6. 降级与错误处理（实测文案）

| 场景 | GUI 行为 |
|---|---|
| 旧 CLI 无 `selfcheck`（`E_ARG_INVALID` /「未知的 tools 子命令」） | 状态行 + 播报：「自检需要 0.2.90 及以上的组件（forge tools selfcheck）…先更新组件后再试」 |
| 旧 CLI 无 `serve`（`未知命令：serve`） | MCP 状态「组件不含 AI 服务」+ 提示更新组件；不显示为启动失败 |
| 30705 被其它程序占用（serve 启动报「端口可能被占用」或探测到 HTTP 非健康响应） | 状态「端口被占用」+ 换端口/关闭占用程序的建议 |
| 本窗口启动的进程在跑但 `/health` 不通 | 「启动中」（刚启动）→「不可达」（超时/连接失败） |
| 端口上有其它进程的 MCP 服务且健康 | 「已连接」，并注明「服务由其它进程启动，本窗口只负责显示和检查」 |
| 未启动 | 「未启动」，详情提示点「启动 AI 服务」 |
| forge.exe 路径为空/不存在 | 工具页提示回主流程页选择 `src\Forge.Cli\bin\Release\net8.0\forge.exe`；安装失败给 `E_TOOL_DISCOVER_ONLY` 专用文案 |
| 安装/清理确认框 | 说明工具类型（随包不联网/可下载会联网）、大小、预计释放空间；默认按钮为「否」 |

注意：`selfcheck` 的完整 JSON（`data.errors/warnings/total`）已在 `ToolFeedback.BuildSelfcheckSummary` 里解析成「自检发现 N 个错误、M 条警告」；当前工作区源码含 task-67 的 selfcheck、task-66 的 serve，但 `forge.exe` 二进制仍是 0.2.89，重建 CLI 后这两条路径会直接生效。

## 7. 测试与构建（实测）

```
D:\dotnet\dotnet.exe build src\Forge.Gui\Forge.Gui.csproj -c Release -warnaserror
→ 已成功生成，0 个警告，0 个错误

D:\dotnet\dotnet.exe test tests\Forge.Gui.Tests\Forge.Gui.Tests.csproj -c Release
→ 已通过! 失败: 0，通过: 258，已跳过: 0，总计: 258（约 1 秒）
```

新增测试 35 条（原 223 → 258）：工具 JSON 解析 7、命令拼装 5、反馈/降级/确认框/自检摘要 9、MCP 端点/参数/配置/健康判定 13、MainForm 页签与端点结构 1。测试均只测 `Forge.Gui.Core` 纯逻辑或 STA 构造窗体，不发网络请求、不启动 forge 进程。

构建/测试过程中修的两个真实缺陷（都有回归测试）：
1. `prune` 预览的 `tempDirectories` 是数组，原按数字读成 0 → 改为数组取长度。
2. 旧 CLI 只在 `detail` 里写「版本不符」，原状态解析仍显示「缺失」→ 增加 `HasVersionMismatchHint` 推断。
3. 补强：`serve` 启动即报端口占用时映射为「端口被占用」；selfcheck 成功时解析 `data.errors/warnings` 生成摘要。

## 8. 手工验证步骤

1. 重建 CLI（Lead 集成后）：`D:\dotnet\dotnet.exe build src\Forge.Cli\Forge.Cli.csproj -c Release`。
2. 启动 GUI：`src\Forge.Gui\bin\Release\net8.0-windows\Forge.Gui.exe --forge src\Forge.Cli\bin\Release\net8.0\forge.exe`。
3. 按 `Ctrl+Tab` 到「工具与 AI 接口」页（或鼠标点页签）：
   - 应自动列出 6 个工具；状态行「共 6 个工具：6 个就绪…」；Tab 到表格用上下键选择，回车应朗读详情。
   - 选 `bepinex5` →「安装/下载选中项」→ 确认框说明「随包工具，只做本地校验」→ 确认后状态行出现「已校验：BepInEx 5…版本 5.4.23.5」。
   - 「清理缓存」：先弹预览（可清理数量/字节），确认后执行 `prune --apply` 并刷新清单。
   - 「自检选中项」：新 CLI 下状态行「「bepinex5」自检通过（共 N 项检查）」；换回旧 exe 验证降级文案。
4. AI 接口区：
   - 点「启动 AI 服务」→ 状态「启动中」→ 数秒内变「已连接」；同一行显示 `http://127.0.0.1:30705/mcp` 与健康检查耗时。
   - 另开 `curl http://127.0.0.1:30705/health` 应返回 `{"ok":true,...}`。
   - 点「停止」→ 状态回「未启动」；`curl` 应失败。
   - 再点「复制配置」，粘贴到文本编辑器应为 `{"mcpServers":{"gala11y-forge":{"url":"http://127.0.0.1:30705/mcp"}}}`。
   - 用旧 exe 启动应显示「组件不含 AI 服务」的 0.2.90 提示（实测已验证判定逻辑，见第 7 节测试）。

## 9. 未做 / 交给 Lead

- 未 commit / push；未跑解决方案全量测试（按分工由 Lead 做）。
- 未重建 `forge.exe`（避免与 task-66/67 并行构建冲突）；本报告 GUI 端验证基于现有 0.2.89 二进制 + 新 CLI 源码的 JSON 契约比对。
- GUI 交互冒烟只验证了进程启动 5 秒不崩溃（无桌面自动化环境）；界面结构与读屏属性由 258 条测试覆盖。
- 建议 Lead 集成后：重建 CLI → 跑全量测试 → 按第 8 节手工过一遍 selfcheck/serve 正向路径。

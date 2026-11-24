# 44 · AI 原生接口：30705 MCP、直接干预生成、工具自检与 GUI 落实（0.2.90 P0）

> 用户方向（2026-11-24）：让 AI 直接用工具并**干预 Demo 生成过程**；工具要更多、能下载、落实到 GUI；工具不符合预期时能自检并由模型介入。

## 1. 目标拆解

| 诉求 | 落地 |
|---|---|
| AI 直接使用工具 | `forge serve` 在 `127.0.0.1:30705` 暴露 MCP（Streamable HTTP JSON-RPC），工具表覆盖 detect/analyze/plan/generate/build/install/verify/rollback/diagnose/tools/doctor/recon |
| 干预本次生成 | MCP 工具 `forge_candidates` 列出正文候选与补丁点（id/target/confidence/isPrimary）；`forge_override` 写 `games/<slug>/tuning.json`（mainHook.pointId/target、addHooks、dropPoints、disabledPoints），再 `forge_run` 重跑 plan→generate→build→install；写前备份、原子替换、返回 diff |
| 对模型完全自由 | 既有 tuning 契约全量暴露；额外允许直接写任意 JSON 字段（原样校验后落盘）；读取 analyze/plan/brief 产物；不限制必须“最高置信度” |
| 工具更多、能下载 | `tools/tools-manifest.json` 增加 `il2cppdumper`（MIT，auto-download 或 discover-only + installHint）、`melonloader`（Apache-2.0）；保留 Ghidra/JDK/.NET/BepInEx/Framework；离线拿不到官方 sha256 的工具不伪造哈希，明确“下载后需 --sha256 校验”或只发现 |
| 工具不符合预期自动自检 | 新增 `ToolSelfCheck`：found/path/version/hash/可写/非 ASCII 路径/进程能否启动/.NET 运行时/`DOTNET_ROLL_FORWARD`；`forge tools selfcheck [id] --json`；`tools install` 失败、`forge doctor`、`Il2CppAutoDumper` 四种失败时自动跑一次并把摘要写进 `error.details.selfCheck`，模型可从 MCP 读到并修正 |
| 落实到 GUI | MainForm 新增“工具与 AI 接口”面板：工具表格（状态/路径/占用）、刷新/下载/清理/自检按钮；MCP 地址与启动/停止/健康检查/复制配置 |

## 2. MCP 协议与端点

- 传输：HTTP `POST /mcp`，请求/响应均为 `application/json`（JSON-RPC 2.0 单请求）；`GET /health` 返回 `{ok, version, workspace, game, protocol}`。
- 生命周期：`initialize`（回显 `protocolVersion`：优先 `2025-06-18`，兼容 `2025-03-26`）→ 客户端发 `notifications/initialized` → `tools/list` → `tools/call`；`ping` 返回空 result。
- 绑定：只监听 `127.0.0.1`；可选 `--token` 要求 `Authorization: Bearer <token>`；默认无 token 时只给本机用并在登录日志提醒。
- 启动：`forge serve --port 30705 [--workspace <ws>] [--game <dir>] [--token <t>]`。
- 工具调用内部直接调 `CliApplication.RunAsync`（进程内），解析 stdout 最后一行 JSON envelope；每次调用返回 `{ok, command, code, message, data, stdout, stderr}`。超时默认 300s，`forge_run` 可 1800s；超时/取消返回 `status=cancelled`，不悬挂 HTTP 请求。

## 3. 工具表（AI 可自由组合）

| 工具 | 作用 | 关键参数 |
|---|---|---|
| forge_detect / analyze / plan | 单步 | game/workspace/dryRun/advanced |
| forge_generate / build / install / verify / rollback | 单步（install 支持 force/reuse） | game/workspace/reuse/force/allowRedeploy |
| forge_diagnose | 诊断 + repair brief | game/workspace |
| forge_run | 链式执行 | steps[]、stopOnError、timeoutSeconds |
| forge_candidates | 正文候选 + 补丁点 + 置信度/是否主钩子 | minConfidence、kind、includePatchPoints |
| forge_brief | 读 a11y-brief.md/json | game/workspace |
| forge_tuning_get / forge_override | 读/写 tuning.json（任意候选、任意补丁点） | mainHook{pointId,target}、addHooks、dropPoints、disabledPoints、allowMissingHook、rawJson |
| forge_tools_list / forge_tools_selfcheck | 工具状态与自检 | id、cacheRoot |
| forge_doctor / forge_recon | 环境体检 / 引擎侦察 | game/workspace |

**典型干预**：`forge_candidates` → 发现第 2 个候选 `pp-002` 更对 → `forge_override {mainHook:{pointId:"pp-002"}}` → `forge_run {steps:["plan","generate","build","install","verify"]}` → 产物里 `tuning.json` + `plan.json.manualTodo` 记录模型选择，可追溯。

## 4. 工具扩充与自检语义

- manifest 只放“可复核”条目：有官方 release 的填 source/downloadUrl；sha256 离线无法核验时 **不伪造**，在 notes/installHint 写明限制（`forge tools install <id> --sha256 <hash>` 或独立下载）。
- ToolSelfCheck 报告：`{toolId, found, path, version, ok, items:[{key, status(ok|warn|error), message, suggestion}]}`；自动自检把该对象放进失败错误的 details，MCP `forge_doctor` 可直接读。
- 判定优先“产物而不是退出码”（沿用 Il2CppAutoDumper 的教训）。

## 5. 验收

1. `forge serve` 启动后 `GET /health` 200；MCP `initialize/tools/list` 成功；`forge_candidates` 返回真实候选；`forge_override` 写 tuning 后 `forge_run` 能产出与新主钩子一致的生成工程。
2. `forge tools selfcheck il2cppdumper --json` 给出结构化自检；伪造 dumper 失败时 error details 有 selfCheck。
3. GUI 能列出工具状态、下载/清理/自检、启动/停止 MCP 并显示健康状态。
4. 全量 build `-warnaserror` 0/0、全量测试全绿；真实游戏用 MCP 干预一次生成并留证据。

## 6. 已知边界

- MCP 只做本机 loopback，不做公网/多用户鉴权（可加 token，但不做 TLS）。
- GUI 的下载按钮只调 `tools install --yes`，离线/哈希未知时会失败并给提示，不内置镜像。
- 运行期 Hook 命中率、真人听感仍不在本轮验收内（需要真实游戏与用户桌面）。

## 5. 本轮实现状态（round14，源码 0.2.90 候选）

实现已落地并通过 Lead 集成冒烟（源码级；发布包尚未重打）：

| 项 | 结果 | 证据 |
|---|---|---|
| MCP 服务 | `forge serve` 默认 `127.0.0.1:30705`，`GET /health` 返回 `ok:true`、`tools:18`、protocol `2025-06-18` | `evidence/ai-first-interface/health.json` |
| 协议 | JSON-RPC 2.0 initialize / notifications/initialized / tools/list / tools/call / ping；未知方法 -32601、非法 JSON 400 | `initialize.json`、`tools-list.json`、`mcp-report.md` |
| 候选与干预 | 真实游戏妹控计划：`forge_plan` 6 个补丁点；`forge_override` 选第二候选 hook-002（dryRun 先看 diff）→ 写 `games/meikong/tuning.json`（备份 `tuning.json.bak-时间戳`）→ 重跑 `forge_plan` 后 `plan.json` 的 `isPrimary` 已变成 hook-002（candidateId tc-002），`forge_candidates.defaults.planPrimaryPointId` 同步为 hook-002 | `plan-step1.json`、`override-dryrun.json`、`override.json`、`plan-step5.json`、`candidates-step6.json` |
| 链式执行 | `forge_run [forge_plan, forge_generate]` → `全部步骤执行成功`，生成 26 个补丁文件 + generation.json | `run-plan-generate.json` |
| 工具扩充 | manifest 6→8：`il2cppdumper` 6.7.46（真实下载实测 sha256）、`melonloader` 0.7.3（哈希来源 release digest，未独立下载核验） | `tools-selfcheck-report.md` |
| 工具自检 | `tools selfcheck il2cppdumper --json`：14 passed / 2 warnings / 0 errors；真实复现本机旧版 3.2.1 且启动报 “You must install or update .NET” | `selfcheck.json`、`selfcheck-cli.txt` |
| 自动自检 | `tools install` 失败、`forge doctor`、`Il2CppAutoDumper` 四类失败均带 `selfCheck/selfCheckStatus/...` 与可执行命令 | `tools-selfcheck-report.md` |
| GUI | 页签「工具与 AI 接口」：工具表/安装/清理/自检 + MCP 启动停止/健康/复制配置；Gui.Tests 258/258 | `gui-tools-report.md` |
| 回归 | 全解决方案 `-warnaserror` 0 警告 0 错误；全量 **1435/1435** 通过 | `evidence/final/full-test-suite-0.2.89-r14.log` |

### 5.1 如何接 AI（客户端配置）

```json
{"mcpServers":{"gala11y-forge":{"url":"http://127.0.0.1:30705/mcp"}}}
```

启动：`forge serve`（可选 `--port`、`--workspace <绝对路径>`、`--game <绝对路径>`、`--token <共享 Bearer>`）。

### 5.2 边界（未冒充已验证）

- 仅回环明文 HTTP，无 TLS/OAuth；`--token` 是共享 Bearer，不是多租户鉴权。
- 工具同步串行执行，`forge_run` 默认超时 1800s、上限 3600s；无 SSE/服务端推送。
- `disabledPoints` 会合并进 `dropPoints` 并给 warning；`allowMissingHook` 写入 tuning 但 Core 当前不消费（需 `forge_plan/generate/build/install` 显式传参）。
- `forge_candidates` 的 `patchPoints=0` 时表示当前工作区尚未 plan 或 plan 与候选未对齐；先 `forge_plan`。
- 发布包仍是 0.2.89（不含 MCP/自检/GUI 新页签），GUI 对旧 exe 会降级提示“需要 0.2.90 组件”。

# GalA11yForge MCP 服务器交付报告（task-66）

- 状态：**已完成**。`forge serve` 可用；18 个 MCP 工具可用；HTTP 冒烟通过；MCP 相关测试全绿。
- 实现位置：`src/Forge.Cli/Mcp/`（相对仓库根；相对工作区是 `src/src/Forge.Cli/Mcp/`）。
- 仓库根：`C:\Users\user\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src`，基线 commit `29765cc`，按约束**未 commit / 未 push**。
- 依赖：**只用 BCL**（`HttpListener` + `System.Text.Json`），未加任何 NuGet 依赖，未使用 ASP.NET。

---

## 1. 启动方式

```powershell
# 默认：127.0.0.1:30705，工作区 %LOCALAPPDATA%\GalA11yForge
forge serve

# 指定工作区（工作区与 game 必须是绝对路径；只监听回环，不对外网开放）
forge serve --port 30705 --workspace D:\GalA11yForge

# 同时指定默认游戏 + Bearer 鉴权（可选）
forge serve --workspace D:\GalA11yForge --game D:\Games\MyGame --token my-secret

# 机器可读启动信息（单行 JSON envelope；服务器继续运行）
forge serve --port 30705 --workspace D:\GalA11yForge --json
```

可执行文件：`src/Forge.Cli/bin/Release/net8.0/forge.exe`（或 `dotnet run --project src/Forge.Cli -- serve ...`）。

启动后终端会打印可复制 URL、健康检查地址、工作区/游戏、鉴权状态、协议版本、18 个工具名单、客户端配置片段、curl 自检命令与 Ctrl+C 提示。

MCP 客户端配置（Claude Desktop 等 `mcpServers`）：

```json
{"mcpServers":{"gala11y-forge":{"url":"http://127.0.0.1:30705/mcp"}}}
```

GUI（Forge.Gui）会 `spawn forge serve` 并轮询 `GET /health` 判断就绪；`/health` 始终返回 `{"ok":true,...}` 表示服务健康。端口被占用、无 URL ACL 权限等错误会以中文错误 + 建议返回（含 `netsh http add urlacl` 提示）。

---

## 2. HTTP 接口

| 方法/路径 | 说明 |
| --- | --- |
| `GET /health`（也允许 HEAD） | 健康/身份探测，无需鉴权。返回 `ok/product/version/server/title/transport/endpoint/health/workspace/game/protocol/protocols/tools/authRequired/initialized/activeCalls/uptimeSeconds`。 |
| `POST /mcp` | JSON-RPC 2.0，`Content-Type: application/json`；支持 `initialize`、`notifications/initialized`、`notifications/cancelled`、`ping`、`tools/list`、`tools/call`。notification 返回 `202 Accepted`（无 body）。 |
| 其它路径 | `404` JSON `{"ok":false,"error":"not_found",...}` |
| `GET /mcp` 等错误方法 | `405` + `Allow: POST` |
| 鉴权（`--token` 启用时） | `Authorization: Bearer <token>`；缺失/错误 → `401` + `WWW-Authenticate: Bearer`。`/health` 不鉴权。 |
| 请求体错误 | 非法 JSON → HTTP `400` + JSON-RPC `-32700`；batch/非对象 → `400` + `-32600`；非 JSON Content-Type → `415`；body 超 1MB → `413`。 |

协议版本：支持 `2025-03-26` 与 `2025-06-18`，按客户端 `initialize.params.protocolVersion` 回显（不支持的版本回退到 `2025-06-18`）。协商为 `2025-06-18` 时 `tools/call` 结果额外返回 `structuredContent`（与 `content[0].text` 内容相同）。

工具调用结果统一为：

```json
{
  "content": [ { "type": "text", "text": "{\n  \"ok\": true,\n  ...\n}" } ],
  "isError": false,
  "structuredContent": { "ok": true, "...": "..." }
}
```

`text` 是缩进 JSON；工具内部失败（参数校验、路径逃逸、CLI 失败）返回 `isError:true`，payload 内为 `{ok:false, tool, code, message, suggestion?, status?}`，便于模型自行纠错重试。

---

## 3. 工具清单（18 个）

所有工具共用参数（`inputSchema.additionalProperties=false`）：

- `workspace`：工作区绝对路径。省略时用 serve 的 `--workspace`，再省略用 `%LOCALAPPDATA%\GalA11yForge`。
- `game`：游戏安装目录绝对路径（只读；install 写游戏目录前逐文件备份）。省略时用 serve 的 `--game`。
- `timeoutSeconds`：1–3600，默认 300；`forge_run` 默认 1800。
- `extraArgs`：字符串数组，原样透传给 CLI（禁止 `--game/--workspace/--out/--json/--port/--token` 等核心参数）。

| 工具 | 作用 | 专有参数 | 需要 game |
| --- | --- | --- | --- |
| `forge_detect` | 只读识别引擎与版本（不写文件） | `advanced` | 是 |
| `forge_analyze` | 分析文本管线 → `games/<slug>/01-analyze/`（analysis.json + a11y-brief.md/json） | `advanced` | 是 |
| `forge_plan` | 生成补丁方案 → `02-decide/plan.json`（应用 tuning.json 的 mainHook/addHooks/dropPoints） | `allowMissingHook` | 是 |
| `forge_generate` | 生成补丁工程 → `03-generate/` | `allowMissingHook`、`force` | 是 |
| `forge_build` | 构建补丁工程 | `allowMissingHook`、`reuse`、`force`、`bepInEx` | 是 |
| `forge_install` | 安装补丁进游戏目录（逐文件备份，可回滚） | `allowMissingHook`、`reuse`、`force`、`bepInEx`、`speechRuntime` | 是 |
| `forge_verify` | 安装后校验；可选择回滚 | `rollback`、`force`、`speechLog`、`speechRuntime` | 是 |
| `forge_rollback` | 等价 `forge verify --rollback` | `force`、`speechLog` | 是 |
| `forge_diagnose` | 诊断并写 `reports/<slug>/repair-brief.json` + `REPAIR.md` | — | 是 |
| `forge_doctor` | 环境自检（可独立运行） | `speechRuntime` | 否 |
| `forge_run` | 链式执行多个工具，`stopOnError` 默认 true | `steps[]`、`stopOnError` | 否 |
| `forge_brief` | 读 `01-analyze/a11y-brief.md/json`，可截断 | `slug`、`format`(both/markdown/json)、`maxChars` | 否 |
| `forge_candidates` | 列正文候选 + 补丁点（id/target/signature/confidence/isPrimary），按置信度降序 | `slug`、`minConfidence`、`kind`、`limit` | 否 |
| `forge_tuning_get` | 读 `games/<slug>/tuning.json` 原文 + 校验 + 当前 mainHook + 可选 pointId | `slug` | 否 |
| `forge_override` | **改写 tuning.json（干预生成）** | `slug`、`mainHook`、`addHooks`、`dropPoints`、`disabledPoints`、`allowMissingHook`、`mode`、`strict`、`dryRun`、`extra` | 否 |
| `forge_tools_list` | `forge tools list`（随包/可下载工具清单） | `includeProbes` | 否 |
| `forge_tools_selfcheck` | `forge tools selfcheck [id]`（旧 CLI 无此子命令时回退 `tools list` 并标记 fallback） | `id` | 否 |
| `forge_recon` | 一次汇总：引擎识别（有 game 时）+ doctor + tools list + 工作区各阶段产物与 tuning 现状 | `slug` | 否 |

`forge_run.steps[]` 的元素：`{ "tool": "<上面的工具名，不能是 forge_run>", "arguments": {...}, "timeoutSeconds": 1..3600 }`（1–32 步；步骤未给 `workspace/game` 时继承 run 的顶层参数）。

---

## 4. 原始 JSON 示例

### 4.1 initialize

请求（HTTP body，单行）：

```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}
```

响应（HTTP body，单行）：

```json
{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":"2025-06-18","capabilities":{"tools":{"listChanged":false}},"serverInfo":{"name":"gala11y-forge","title":"GalA11yForge 本地无障碍补丁工具","version":"0.2.89.0"},"instructions":"GalA11yForge 本地游戏无障碍补丁工具。默认生成会把正文朗读接在置信度最高的补丁点；要改成别的点（例如置信度第二），先用 forge_candidates 看候选，再用 forge_override 改写 games/<slug>/tuning.json（mainHook/addHooks/dropPoints 都能改，完全自由），然后 forge_plan 重新出方案。所有工具同步执行，长流程可用 forge_run 链式执行；workspace/game 必须传绝对路径，工作区默认 %LOCALAPPDATA%\\GalA11yForge。"}}
```

提示：`notifications/initialized` 只需 POST `{"jsonrpc":"2.0","method":"notifications/initialized"}`，返回 `202`（无 body）。

### 4.2 tools/list

请求：`{"jsonrpc":"2.0","id":2,"method":"tools/list"}`

响应结构（18 条，每条 `name/title/description/inputSchema`）：

```json
{"jsonrpc":"2.0","id":2,"result":{"tools":[{"name":"forge_detect","title":"识别游戏引擎","description":"只读扫描游戏目录，识别引擎与版本……","inputSchema":{"type":"object","properties":{"workspace":{"type":"string","description":"工作区根目录（绝对路径）……"},"game":{"type":"string","description":"游戏安装目录（绝对路径……）"},"timeoutSeconds":{"type":"integer","minimum":1,"maximum":3600},"advanced":{"type":"boolean"},"extraArgs":{"type":"array","items":{"type":"string"},"maxItems":32}},"additionalProperties":false}},{"name":"forge_analyze","title":"分析文本管线","description":"……","inputSchema":{"type":"object","properties":{...},"additionalProperties":false}}]}}
```

### 4.3 forge_candidates（tools/call）

请求（省略长工作区路径为 `<workspace>`）：

```json
{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"forge_candidates","arguments":{"workspace":"<workspace>","slug":"demo-game"}}}
```

响应 payload（`result.content[0].text` / `result.structuredContent`，节选）：

```json
{
  "ok": true,
  "tool": "forge_candidates",
  "workspace": "<workspace>",
  "game": null,
  "slug": "demo-game",
  "counts": { "textCandidates": 3, "patchPoints": 3, "returned": 6 },
  "defaults": {
    "planPrimaryPointId": "hook-001",
    "highestConfidenceCandidateId": "cand-001",
    "currentMainHook": null,
    "note": "默认生成会接 plan.json 里 isPrimary=true 的主补丁点；想改成第二候选就取它的 planPointId（或 patch_point 的 id）传给 forge_override 的 mainHook。"
  },
  "items": [
    { "id": "cand-001", "kind": "text_candidate", "textKind": "dialogue", "target": "Game.Main:Show",
      "signature": "System.Void Game.Main:Show(System.String)", "score": 92, "confidence": 0.92,
      "confidenceLabel": "0.92", "tier": "high", "callers": 7, "planPointId": "hook-001", "isPrimary": true },
    { "id": "hook-001", "kind": "patch_point", "patchKind": "hook", "target": "Game.Main:Show",
      "signature": "System.Void Game.Main:Show(System.String)", "confidence": 0.92, "isPrimary": true,
      "candidateId": "cand-001", "description": "正文主出口。完整签名（Cecil）：System.Void Game.Main:Show(System.String)" },
    { "id": "cand-002", "kind": "text_candidate", "textKind": "dialogue", "target": "Game.Sub:Show",
      "signature": "System.Void Game.Sub:Show(System.String)", "score": 81, "confidence": 0.81,
      "confidenceLabel": "0.81", "tier": "high", "callers": 3, "planPointId": "hook-002", "isPrimary": false },
    { "id": "hook-002", "kind": "patch_point", "patchKind": "hook", "target": "Game.Sub:Show",
      "signature": "System.Void Game.Sub:Show(System.String)", "confidence": 0.81, "isPrimary": false,
      "candidateId": "cand-002", "description": "第二候选出口。完整签名（Cecil）：System.Void Game.Sub:Show(System.String)" }
  ],
  "nextSteps": [
    "要改主朗读出口：forge_override {mainHook: {\"pointId\": \"<选择的 id>\"}}（可先 dryRun 看 diff）。",
    "改完 tuning.json 后运行 forge_plan 重新出方案（或 forge_run 链式 plan→generate→build→install）。"
  ]
}
```

（完整响应含 6 条 items，见 `tmp/mcp/pretty-candidates.json`。）

### 4.4 forge_override（tools/call，写盘）

请求：

```json
{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"forge_override","arguments":{"workspace":"<workspace>","slug":"demo-game","mode":"merge","mainHook":{"pointId":"hook-002"},"addHooks":[{"target":"Game.Notification:Show","signature":"System.Void Game.Notification:Show(System.String)","description":"通知文本出口"}],"dropPoints":["hook-003"],"allowMissingHook":true}}}
```

响应 payload（节选，完整见 `tmp/mcp/pretty-override.json`）：

```json
{
  "ok": true,
  "tool": "forge_override",
  "workspace": "<workspace>",
  "slug": "demo-game",
  "path": "<workspace>\\games\\demo-game\\tuning.json",
  "dryRun": false,
  "mode": "merge",
  "strict": false,
  "changed": true,
  "created": true,
  "applied": true,
  "validation": { "ok": true, "message": "Core 形状校验通过（TuningStore.Load）。" },
  "warnings": {
    "count": 2,
    "items": [
      { "code": "W_ALLOW_MISSING_HOOK_NOT_CONSUMED",
        "message": "allowMissingHook 已写入 tuning.json；当前 Core 还不消费该字段，真正生效要在 plan/generate/build/install 传 allowMissingHook=true。" },
      { "code": "W_ADDHOOK_TARGET_UNKNOWN",
        "message": "addHooks.target=Game.Notification:Show 不在 plan.json 的补丁点里（可能需要 allowMissingHook=true）。" }
    ]
  },
  "diff": {
    "changed": true,
    "fields": { "added": ["schemaVersion","mainHook","addHooks","dropPoints","allowMissingHook"], "removed": [], "changedFields": [] },
    "mainHook": { "changed": true, "after": { "pointId": "hook-002" } },
    "addHooks": { "before": [], "after": ["Game.Notification:Show"], "added": ["Game.Notification:Show"], "removed": [] },
    "dropPoints": { "before": [], "after": ["hook-003"], "added": ["hook-003"], "removed": [] }
  },
  "after": {
    "schemaVersion": 1,
    "mainHook": { "pointId": "hook-002" },
    "addHooks": [ { "target": "Game.Notification:Show", "signature": "System.Void Game.Notification:Show(System.String)", "description": "通知文本出口" } ],
    "dropPoints": ["hook-003"],
    "allowMissingHook": true
  },
  "nextSteps": [
    "运行 forge_plan 让新 tuning.json 生效（或 forge_run 链式 plan→generate→build→install）。",
    "如果 plan 报 mainHook 找不到目标，用 forge_candidates / forge_tuning_get 核对 pointId。"
  ]
}
```

实际落盘的 `games/demo-game/tuning.json`：

```json
{
  "schemaVersion": 1,
  "mainHook": { "pointId": "hook-002" },
  "addHooks": [
    { "target": "Game.Notification:Show", "signature": "System.Void Game.Notification:Show(System.String)", "description": "通知文本出口" }
  ],
  "dropPoints": ["hook-003"],
  "allowMissingHook": true
}
```

备份规则：**已存在 tuning.json 且内容有变化**时先备份为 `tuning.json.bak-yyyyMMdd-HHmmss-fff`（同秒冲突加序号）；首次创建（`created:true`）没有旧文件可备份。写入流程：先写同目录临时文件 `.tuning.json.tmp-<guid>` → `TuningStore.Load` 校验形状 → `File.Move(..., overwrite:true)` 原子替换。`dryRun:true` 只算 diff 不写盘。

### 4.5 错误示例

```text
请求: {"jsonrpc":"2.0","id":7,"method":"no/such"}
响应: {"jsonrpc":"2.0","id":7,"error":{"code":-32601,"message":"未知方法：no/such。支持 initialize、notifications/initialized、notifications/cancelled、ping、tools/list、tools/call。"}}
```

`tools/call` 不存在的工具 → `-32602` + `data.availableTools`（18 个可用工具名）；参数类型/未知参数 → `isError:true` + payload `{ok:false,code:"E_ARG_INVALID",message:"参数 X ..."}`。

### 4.6 /health

```json
{"ok":true,"product":"GalA11y Demo","version":"0.2.89.0","server":"gala11y-forge","title":"GalA11yForge 本地无障碍补丁工具","transport":"http","endpoint":"http://127.0.0.1:30719/mcp","health":"http://127.0.0.1:30719/health","workspace":"<workspace>","game":null,"protocol":"2025-06-18","protocols":["2025-03-26","2025-06-18"],"tools":18,"authRequired":false,"initialized":false,"activeCalls":0,"uptimeSeconds":0}
```

（示例来自冒烟端口 30719；默认端口是 30705。）

---

## 5. 用户诉求：让模型直接干预生成

需求：“默认把正文接置信度最高的点，但实际应是第二时，模型可以直接选择第二；addHooks/dropPoints 等也能改，完全自由。”

对应工作流（已用真实 HTTP 冒烟验证）：

1. **看默认与候选**：`forge_candidates` 返回 `defaults.planPrimaryPointId`（plan.json 的 `isPrimary` 点，本例 `hook-001`，confidence 0.92）与按置信度降序的候选/补丁点（`cand-002`/`hook-002` 为第二，0.81），条目同时带 `signature` 与 `planPointId`，模型无需自己解析 analysis.json。
2. **先看 diff**：`forge_override {"mainHook":{"pointId":"hook-002"},"dryRun":true}`。
3. **落盘**：去掉 `dryRun` 再调一次；默认 `mode:"merge"`（合并到现有 tuning.json），需要整体重写传 `mode:"replace"`。
4. **其它干预手段**：
   - `addHooks: [{target, signature, description?}]`：追加自定义钩子（merge 时同 target 大小写不敏感替换；replace 整体替换）；
   - `dropPoints: ["hook-003"]`、`disabledPoints: [...]`（合并进 dropPoints 并给 `W_DISABLED_POINTS_MERGED` 警告，Core v1 不单独消费）；
   - `mainHook` 也可传字符串：含 `:` 或 `(` 视为 `target`，否则视为 `pointId`；
   - `allowMissingHook`：允许 addHooks 指向分析没发现的方法；
   - `extra: {...}`：任意自定义顶层字段，最后覆盖所有字段（完全自由）；`null` 值删除该字段；
   - `strict:true`：语义告警（未知 pointId/target、未知 dropPoints 等）直接报 `E_PROFILE_INVALID` 而不是 warning。
5. **重新生成**：`forge_plan`（或 `forge_run` 链式 `plan→generate→build→install→verify`）。

安全边界：`workspace`/`game` 必须是绝对路径且拒绝 `..` 逃逸；tuning.json 只能写 `workspace/games/<slug>/` 下；slug 必须匹配 `^[a-z0-9][a-z0-9._-]{0,63}$`（可显式传，或由 game 目录推断、或工作区唯一 games 子目录推断）。写前先 `TuningStore.Load` 校验形状，非法 JSON 的现有 tuning.json 会被拒绝覆盖（`E_PROFILE_INVALID`）且文件原样保留。

完全自由补充：所有 pipeline 工具都支持 `extraArgs` 透传任意 CLI 开关（如 `--verbose`、`--advanced`、`--from ...`），`forge_run` 可把上述工具任意组合成一次调用。

---

## 6. 测试

测试文件：`tests/Forge.Cli.Tests/Mcp/`（xunit）。

```powershell
# 构建（0 警告 0 错误）
D:\dotnet\dotnet.exe build src\Forge.Cli\Forge.Cli.csproj -c Release -warnaserror

# MCP 测试（过滤）
D:\dotnet\dotnet.exe test tests\Forge.Cli.Tests\Forge.Cli.Tests.csproj -c Release --filter "FullyQualifiedName~Mcp"
```

结果：

- `build -warnaserror` → **0 个警告，0 个错误**。
- MCP 过滤测试 → **失败 0 / 通过 59 / 总计 59，约 1s**。

覆盖点：

- `McpProtocolTests`（13）：initialize 两版本回显与未知版本回退、notifications/initialized→202、ping、tools/list 18、未知方法 -32601、非法 JSON -32700、batch -32600、jsonrpc 非 2.0 -32600、tools/call 未知工具/缺 name/arguments 非对象 -32602、成功调用 content 与 structuredContent。
- `McpToolCatalogTests`（6）：恰好 18 个工具且顺序固定、Find 大小写不敏感、每个 inputSchema 合法（object/属性非空/additionalProperties=false/required⊆properties/属性含 type 或 anyOf）、pipeline 工具暴露绝对路径说明与 timeout、override 暴露 mainHook(anyOf)/addHooks/dropPoints/disabledPoints/allowMissingHook/extra、run 的 steps schema（1–32、tool enum=17 不含 forge_run）。
- `McpToolExecutorTests`（23）：override 写盘/备份/二次修改产生 .bak/dryRun 不写/非法 JSON 拒绝/非法 mode 拒绝/`..` 与相对 workspace 逃逸拒绝/未知参数拒绝/strict 未知 pointId 报错/disabledPoints 合并与 extra 覆盖/addHooks merge 与 replace/无临时文件残留；candidates 排序+minConfidence+kind 过滤+planPointId/isPrimary；brief markdown+json；tuning_get；run 链式成功、stopOnError 停止、stopOnError=false 继续、嵌套 forge_run 拒绝、未知工具；未知工具 InvokeAsync isError。
- `McpHttpTests`（6）：真实 `HttpListener` 随机端口端到端 —— GET /health、POST initialize/tools/list、token 模式 401/正确 200、未知路径 404、GET /mcp 405、BuildHealthJson 字段（GUI 探针契约）。
- `McpServeCommandTests`（8）：`serve` 解析默认值、`--port/--token/--workspace/--game/--json`、非法端口、非 serve 传 `--port/--token` 报错、`serve --workspace` 相对路径拒绝、`--help` 含 serve。
- `McpTestSupport`：临时工作区 + 合成 analysis/brief/plan 种子数据、随机空闲端口等辅助。

HTTP 冒烟（真实进程 + curl/Invoke-WebRequest）：脚本 `tmp/mcp/smoke.ps1`，临时工作区 `tmp/mcp/smoke-workspace`，原始响应保存在 `tmp/mcp/smoke-*.json`，解析后的 payload 在 `tmp/mcp/pretty-*.json`。冒烟验证了：`/health ok`、18 工具、initialize、tools/list、forge_candidates（6 条，降序）、forge_override 写盘（tuning.json 内容如上）、forge_tuning_get、未知方法 -32601、非法 JSON 400。

---

## 7. 文件清单（本任务改动）

新增（相对仓库根）：

```text
src/Forge.Cli/Mcp/McpServerCommand.cs    220 行  serve 命令：启动/说明/--json/Ctrl+C
src/Forge.Cli/Mcp/McpServer.cs           345 行  HttpListener、路由 /health /mcp、鉴权/限流/错误
src/Forge.Cli/Mcp/McpJsonRpcHandler.cs   285 行  JSON-RPC 2.0 校验、initialize/tools/list/tools/call
src/Forge.Cli/Mcp/McpToolCatalog.cs      342 行  18 工具定义与严谨 inputSchema
src/Forge.Cli/Mcp/McpToolExecutor.cs    2033 行  工具执行：进程内 CliApplication.RunAsync、超时/取消、override 写盘
src/Forge.Cli/Mcp/McpToolArguments.cs    283 行  参数类型校验/未知参数拒绝/extraArgs
src/Forge.Cli/Mcp/McpSchema.cs           161 行  JSON Schema 构造助手
src/Forge.Cli/Mcp/McpPathGuard.cs        100 行  绝对路径/.. 逃逸防护、games/<slug> 写盘闸门
src/Forge.Cli/Mcp/McpProtocol.cs         111 行  协议常量/部分异常/http 响应/工具结果
src/Forge.Cli/Mcp/McpServerOptions.cs     61 行  端口/超时/上限/工作区默认值
src/Forge.Cli/Mcp/McpJson.cs              98 行  序列化选项（Web defaults、宽松转义）
tests/Forge.Cli.Tests/Mcp/McpTestSupport.cs
tests/Forge.Cli.Tests/Mcp/McpProtocolTests.cs
tests/Forge.Cli.Tests/Mcp/McpToolCatalogTests.cs
tests/Forge.Cli.Tests/Mcp/McpToolExecutorTests.cs
tests/Forge.Cli.Tests/Mcp/McpHttpTests.cs
tests/Forge.Cli.Tests/Mcp/McpServeCommandTests.cs
```

修改（最小 hunk，只加 serve 接线）：

- `src/Forge.Cli/CliOptions.cs`：`CliCommand.Serve`、`CliOptions.ServePort/ServeToken`。
- `src/Forge.Cli/CommandLineParser.cs`：`serve` 命令、`--port/--token` 解析与校验、未知参数/可用命令提示。
- `src/Forge.Cli/CliApplication.cs`：`using GalA11yForge.Cli.Mcp`、serve 分发、`--port/--token` 仅限 serve 校验、`--help` 文案。

未改动：`Forge.Core`、`PipelineCommands.cs`、GUI、其它 CLI 命令文件（按约束由其它队友负责）。

---

## 8. 已知限制

1. **同步执行**：所有工具串行执行（内部 `SemaphoreSlim(1,1)`，避免多个工具同时写同一工作区）；默认超时 300s，`forge_run` 1800s，上限 3600s。超时返回 `status:"cancelled"` 并取消等待（返回给模型，不会写坏工作区）。
2. **传输子集**：只实现 MCP Streamable HTTP 的 POST 直接响应（`application/json`），未实现 SSE / 服务端推送流；`GET /mcp` 返回 405。需要服务端主动通知的客户端不适用（本工具集为纯请求/响应，无需通知）。
3. **仅本机明文 HTTP**：只绑定 `127.0.0.1`，无 TLS/OAuth；`--token` 是共享 Bearer 密钥（防其它本机进程误用），不是多用户鉴权。
4. **`HttpListener` URL ACL**：当前用户通常可直接监听回环；若报拒绝执行，需管理员执行 `netsh http add urlacl url=http://127.0.0.1:30705/ user=%USERNAME%`（错误信息里已给出提示）。
5. **Core v1 字段消费范围**：`disabledPoints` 会合并进 `dropPoints`（并给警告），`allowMissingHook` 会写入 tuning.json 但 Core 的 `TuningDocument` 目前不消费（真正生效需在 `forge_plan/generate/build/install` 传 `allowMissingHook=true`）；两处都会在 warnings/nextSteps 里明确说明。
6. **tools selfcheck 依赖 CLI**：`forge_tools_selfcheck` 调用 `forge tools selfcheck`（CLI 侧子命令由并行队友实现）；旧版 CLI 无该子命令时自动回退 `tools list` 并标记 `fallback:true`。
7. **confidence 归一化**：候选置信度来自 analysis/brief 的字符串或 score，MCP 侧归一为 0–1（high=0.85 / medium=0.6 / low=0.35，否则 score/100），不是精确概率；原始 tier/label 仍在条目中。
8. **首次创建无备份**：tuning.json 不存在时首次 override 直接创建（`created:true`），没有 `.bak`；之后每次内容变化都会备份。
9. **未提交**：按任务约束，所有改动留在工作区，由 Lead 最终集成、全量测试与提交（全量测试由 Lead 跑）。

# clarify 冒烟证据（2026-11-25）

## 1. CLI 冒烟（Tyrano 合成夹具，只读游戏）

工作区 `%TEMP%\ga-clarify-mcp`，游戏 `../tmp/tyrano-e2e/fixtures/tyrano-synthetic`。

```powershell
forge clarify --game <fixture> --workspace <ws> --json
forge clarify --game <fixture> --workspace <ws> --json `
  --answer "full-keyboard=是（完全键盘可玩）" `
  --answer "occupied-keys-list=F5,回车" `
  --answer "qte=有快速反应环节"
forge analyze --game <fixture> --workspace <ws> --json
forge plan --game <fixture> --workspace <ws> --json
```

结果：

- `clarify --json` exit0，`total=10`、`answered=0`、`unanswered=10`。
- 写入 `full-keyboard`、`occupied-keys-list=F5,回车`、`qte` 后：
  - `games/tyrano-synthetic/01-analyze/analysis.json`：`keyboard.keyboardOnlyEvidence=true`，`occupiedKeys` 含 `Enter`、`F5`，对应绑定 `source=user-clarify`、`confidence=1.0`；
  - `games/tyrano-synthetic/02-decide/plan.json.manualTodo`：含 `clarify-qte`（已答、如实说明不能自动降难度）；`clarify-occupied-keys` 不再出现（已被键名列表覆盖）；未答的 `clarify-voice-over` 等仍列出。
- `clarify.json` 落盘：`full-keyboard` 的 `value/ source=user / confirmed=true`。

## 2. MCP HTTP 冒烟

```powershell
forge serve --port 30799 --workspace <ws>
# GET /health → ok=true, tools=20, protocol=2025-06-18
# POST /mcp → initialize → tools/list（20 个）→
#   tools/call forge_clarify {game: <fixture>}      → exitCode 0, durationMs 4206
#   tools/call forge_clarify_answer {game, id: "full-keyboard", value: "是（完全键盘可玩）"} → ok=true
```

结果：`forge_clarify_answer` 写入的 `clarify.json` 中 `full-keyboard` = `是（完全键盘可玩）`、`source=user`、`confirmed=true`。

## 3. 自动化

- 全量 `dotnet test src\GalA11yForge.sln -c Release --no-build`：**1552/1552 通过、0 失败 0 跳过**；日志见 `docs/iteration/evidence/final/full-test-suite-0.2.89-r17.log`。
- 新增测试：Core `ClarificationTests` 4 条；CLI `TyranoCommandTests` 的 `Clarify_Json_ListsQuestionsWithDefaults`、`Clarify_Answers_AreMergedIntoAnalysisAndPlan`。

## 4. 说明

- 本功能尚未重打包；发布包仍是 round16 的 `D713635D…85FE`（130,165,649B）。
- `clarify.json` 里的答案可以手工编辑；analyze/plan 每次都会重新读取并合并，未确认的默认值不会被当成用户确认。

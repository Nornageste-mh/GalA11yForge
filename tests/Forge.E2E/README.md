# Forge.E2E —— GalA11y Forge 端到端测试

## 这是什么

- 黑盒集成测试：用 `Process` 调用 `forge` CLI，不引用 `src/**` 程序集。
- 覆盖 6 条链路：detect（假游戏 / 空目录）、analyze、plan、generate、install→rollback。
- 夹具是**合成样本**（`tests/fixtures/fake-game-unity-mono`），不是真实游戏；禁止运行、注入或分发。
- 本工程已加入 `src/GalA11yForge.sln`；不设置 `FORGE_E2E=1` 时仅构建，用例在发现阶段标为跳过。

## 默认全部跳过

所有测试使用自定义 `[E2EFact]`；未设置 `FORGE_E2E=1` 时显示 SKIP，不影响日常测试。
启用方式（PowerShell）：

```powershell
# 1. 构建 CLI（测试也会自动尝试构建一次）
dotnet build src\Forge.Cli -c Debug

# 2. 重建假游戏夹具（首次必须；可重复运行）
pwsh -File tests\fixtures\make-fixture.ps1

# 3. 启用 E2E
$env:FORGE_E2E = '1'
dotnet test tests\Forge.E2E\Forge.E2E.csproj
```

只想跑一个测试：`--filter FullyQualifiedName~DetectTests`。

## 运行条件

- 不依赖真实游戏。检查识别、分析、方案和生成可用 `--filter "FullyQualifiedName~DetectTests|FullyQualifiedName~AnalyzeTests|FullyQualifiedName~PlanTests|FullyQualifiedName~GenerateTests"`。
- 生成测试使用隔离的最小语音桥源码，只验证输出结构与内容。构建和安装测试需要真实 Framework 和离线依赖，详见仓库 README。缺失时不得将这些链路计为通过。
- 运行后用 `Remove-Item Env:FORGE_E2E` 恢复默认跳过行为。

## 环境变量

| 变量 | 默认 | 说明 |
|---|---|---|
| `FORGE_E2E` | 未设置 | 必须为 `1` 才执行测试 |
| `FORGE_DOTNET` | `dotnet` | 默认查找 PATH，也可指定完整路径 |
| `FORGE_CLI_DLL` | 自动构建 | 指定已有 `forge.dll`，跳过构建 |
| `FORGE_EXE` | — | 指定 `forge.exe`（与 DLL 二选一） |
| `FORGE_SKIP_BUILD` | 未设置 | 为 `1` 且 DLL 已存在时不再 build |
| `FORGE_REPO_ROOT` | 自动向上查找 `src/GalA11yForge.sln` | 仓库根 |
| `FORGE_FIXTURE_DIR` | `tests/fixtures/fake-game-unity-mono` | 夹具目录 |
| `FORGE_E2E_TIMEOUT_SEC` | `600` | 单次 CLI 超时（30–3600 秒） |

## 失败怎么定位

1. 失败消息里有 `提示：sandbox：<路径>`；打开该目录看 `workspace/`、`out/` 与 CLI stdout JSON。
2. 命令、退出码、stdout/stderr 尾部会直接打印在 xunit 失败消息里。
3. 沙箱位于 `%TEMP%\forge-e2e\`，**不会自动删除**；确认后可整体删除。
4. 夹具坏了就重跑 `pwsh -File tests\fixtures\make-fixture.ps1`（幂等）。

## 回滚检查

- 安装后通过 `forge verify --rollback` 还原，逐文件比对安装前后的哈希，不执行自动找到的卸载脚本。
- 安装测试**只对假游戏的临时副本**执行，绝不写 Steam 库或真实游戏目录。

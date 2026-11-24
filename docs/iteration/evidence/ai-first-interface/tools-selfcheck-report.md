# task-67 工具自检（`forge tools selfcheck`）实现证据

生成时间：2026-11-24 · 分支：工作区（未提交）· 环境：Windows 10.0.19045、.NET SDK 8.0.404、仓库 `gal-a11y-forge`

## 0. 结论摘要

用户反馈“调用 il2cppdumper 时没生成东西（可能是用户环境变量或误操作）”。本次交付解决三件事：

1. 新增 `forge tools selfcheck [id] [--json]`：对工具做 16 项静态自检（发现/路径/版本/哈希/写权限/可执行启动/.NET 运行时/roll-forward/IL2CPP 专项/游戏输入/metadata 头/输出目录/dump 产物），每条带 `ok`、`severity`、`message`、`suggestion`，可机读、可照做。
2. 自动自检一次：`forge tools install` 失败、`forge doctor` 汇总、`Il2CppAutoDumper` 四类失败（**未找到 dumper / 启动失败 / 产物缺失 / 产物过小**）时自动跑一次自检，把摘要与建议写入错误 `Details["selfCheck"]` 等字段，并给出可复制命令；模型/人看到后可直接干预（换 dumper 路径、装 .NET、检查游戏输入）。
3. 在真实机器上复现了用户现场：自检在本机发现旧版 `Il2CppDumper-3.2.1-win-x64`，且直接运行报 `You must install or update .NET to run this application.`——这正是“跑完没生成”的典型根因之一（dumper 依赖的 .NET 运行时缺失，进程没真正跑起来）。`forge` 启动 dumper 时会临时设置 `DOTNET_ROLL_FORWARD=LatestMajor`，自检也把这一点显式列出。

构建与测试（[实测] 2026-11-24）：

| 项目 | 命令 | 结果 |
| --- | --- | --- |
| Forge.Core | `dotnet build src\Forge.Core\Forge.Core.csproj -c Release -warnaserror` | 0 警告 0 错误 |
| Forge.Adapters.Il2Cpp | 同上（Adapters.Il2Cpp） | 0 警告 0 错误 |
| Forge.Cli | 同上（Forge.Cli） | 0 警告 0 错误 |
| Core 自检测试 | `dotnet test tests\Forge.Core.Tests\Forge.Core.Tests.csproj -c Release --filter "FullyQualifiedName~ToolSelfCheckTests"` | 9/9 通过 |
| Adapter 测试 | `dotnet test tests\Forge.Adapters.Il2Cpp.Tests\... --filter "FullyQualifiedName~AdapterAndBridgeTests"` | 15/15 通过（新增 3） |
| CLI 测试 | `dotnet test tests\Forge.Cli.Tests\... --filter "FullyQualifiedName~ToolsCommandTests"` | 14/14 通过（新增 5） |

新增测试合计 **17 条**（9 + 3 + 5）。全量测试由 Lead 统一执行。

## 1. 清单（`tools/tools-manifest.json`）变化

最终 **8 个工具**（原有 6 个未改动，顺序不变，末尾追加 2 个；`updated` 改为 `2026-11-24`）：

| id | kind | version | sizeBytes | marker | 说明 |
| --- | --- | --- | --- | --- | --- |
| bepinex5 | bundled | 5.4.23.5 | 639118 | — | 原有 |
| bepinex6 | bundled | 6.0.0-be.788 | 34336405 | — | 原有 |
| framework | bundled | 0.2.7.3 | 1213156 | `platform/Speech.cs`（tree hash） | 原有 |
| ghidra | auto-download | 12.2 | 569712708 | `support/analyzeHeadless.bat` | 原有 |
| dotnet | discover-only | 8.0 | — | — | 原有 |
| jdk | discover-only | 21 | — | — | 原有 |
| **il2cppdumper** | **auto-download** | **6.7.46** | **788161** | `Il2CppDumper.exe` | **新增** |
| **melonloader** | **auto-download** | **0.7.3** | **20155622** | `MelonLoader/net6/MelonLoader.dll` | **新增** |

### 1.1 il2cppdumper（哈希为真实下载实测）

- `purpose`：从 IL2CPP 游戏的 `GameAssembly.dll` + `global-metadata.dat` 自动生成 `dump.cs`（`analyze` 自动 dump 的后备路径）。
- `license`：MIT；`source`：https://github.com/Perfare/Il2CppDumper/releases/tag/v6.7.46
- `downloadUrl`：https://github.com/Perfare/Il2CppDumper/releases/download/v6.7.46/Il2CppDumper-net6-win-v6.7.46.zip
- `sizeBytes`：788161；`archive`：zip；`stripSingleRoot`：`false`（该 zip 为扁平结构，无根目录，压缩包含 `Il2CppDumper.exe`、`Il2CppDumper-x86.exe`、`config.json`、ghidra/ida 脚本）。
- **sha256 来源 [实测]**：2026-11-24 用 `Invoke-WebRequest` 从上述 `downloadUrl` 真实下载 788161 字节，本地 `Get-FileHash -Algorithm SHA256` 计算得到
  `d1117d66b9f8a130fd4933ae99f8eb9a0ecbbdb79d1fc494eb738ad910ff765a`。该值已写入清单（`hashKind=file`），`forge tools install il2cppdumper --yes` 会按此校验。
- `probeDirectories`：`%ProgramFiles%\Il2CppDumper*`、`%USERPROFILE%\Il2CppDumper*`、`D:\Il2CppDumper*`；工作区 `tools/re/il2cppdumper` 与 exe 旁的 `tools/re/il2cppdumper` 由运行时 `ExtraCandidates` 覆盖（见 §3）。
- `executables`：`["Il2CppDumper.exe"]`；`installHint`：`forge tools install il2cppdumper --yes`（或手动解压到 `<工作区>\tools\re\il2cppdumper`）。
- `notes`：zip 扁平、sha256 为 2026-11-24 实测、6.7.46 是 .NET 6 单文件（仍需 .NET 6/8 运行时）、forge 启动时自动设 `DOTNET_ROLL_FORWARD=LatestMajor`、附自检命令。

### 1.2 melonloader（哈希来自 GitHub release asset digest，**未独立下载核验**）

- `purpose`：Unity mod 加载器（IL2CPP interop / a11y 插件挂载的备选路径）。
- `license`：Apache-2.0；`source`：https://github.com/LavaGang/MelonLoader/releases/tag/v0.7.3
- `downloadUrl`：https://github.com/LavaGang/MelonLoader/releases/download/v0.7.3/MelonLoader.x64.zip
- `sizeBytes`：20155622；`archive`：zip；`stripSingleRoot`：`false`（zip 根为 `MelonLoader/`，含 `net6/`、`net35/`）。
- `marker`：`MelonLoader/net6/MelonLoader.dll`；`executables`：`[]`（库包，无直接可执行文件）。
- **sha256 来源 [外部资料，未独立核验]**：GitHub Releases API 的 asset `digest` 字段
  `sha256:5b2b2f3d1cd42b59ec886c5bdc2663edae87a0097a4f4a8f58c0965a99dda416`。为避免下载 20 MB 大文件，未重复下载本地计算；清单直接采用该值（`hashKind=file`）。**报告使用者请注意：这一项不能算“本地实测”**。
- `probeDirectories`：`%ProgramFiles%\MelonLoader*`、`%USERPROFILE%\MelonLoader*`、`D:\MelonLoader*`。
- `notes`：目录含 net6/net35、需要 .NET 6 运行时、当前 `forge tools install` 只做下载校验与缓存，不会自动解压进游戏目录。

### 1.3 哈希纪律

- 两个新工具都**没有伪造** sha256：能实测的（il2cppdumper）写实测值，不能实测的（melonloader）写清来源并标注“未独立核验”。
- 若以后处于完全离线环境无法确认哈希：不要把猜测值写进清单；可临时删掉 `sha256`（安装会降级为“仅警告不校验”），自检的 `hash` 检查项会给出 `warning` 说明清单未 pin 哈希。

## 2. `ToolSelfCheck`（`src/src/Forge.Core/Tools/ToolSelfCheck.cs`）

### 2.1 公开 API

- `public sealed record ToolSelfCheckItem`：`Id`、`Title`、`Ok`、`Severity`（`Info/Warning/Error`）、`Message`、`Suggestion?`、`Details?`、`StatusText`；工厂 `Pass/Warn/Fail`。
- `public sealed record ToolSelfCheckReport`：`ToolId`、`DisplayName`、`Kind`、`Path?`、`Version?`、`Found`、`Items`、`PassedCount/WarningCount/ErrorCount`、`Ok`（无 Error 即 true）、`Summary`（“自检：N 项通过、N 项警告、N 项错误。”）、`FirstProblem`、`FirstSuggestion`、`ToDetails()`（给 `ForgeError.Details` 用）。
- `public sealed record ToolSelfCheckOptions`：`WorkspaceRoot?`、`GamePath?`、`OutputDirectory?`、`CacheRoot?`、`Environment?`、`PathDirectories?`、`ExplicitPaths?`、`ExtraCandidates?`、`ProbeHash`、`ProbeExecutable`、`ProbeGameInputs`、`ExecutableTimeoutMilliseconds=3000`。
- `public static class ToolSelfCheck`：`Check(entry, location)`、`CheckAll(manifest, context)`、`CheckTool(id, manifest, context)`（未知 id 抛 `ToolManifestException`）、`TryCheckStandalone(id)`（自动找清单；清单不可用返回 `null` 不抛）。`Il2CppDumperId="il2cppdumper"` 为 public 常量，供 Adapters 复用。

### 2.2 检查项（按输出顺序）

| id | 检查内容 | 通过 | 不通过 |
| --- | --- | --- | --- |
| `found` | 工具是否被发现/就绪 | 发现 | bundled/auto-download → `error`；discover-only → `warning`；附安装命令/提示 |
| `path` | 路径存在性、类型 | 存在 | `warning`（记录找不到） |
| `path-characters` | 含非 ASCII / 空格 | ASCII 且无空格 | `warning`（部分工具对中文/空格路径敏感） |
| `path-length` | 路径过长 | ≤240 字符 | >240 `warning`，>259 `error`（接近 Windows MAX_PATH） |
| `version` | 实际版本 vs 清单期望 | 一致或未知 | 不一致 `warning`（列出实际/期望） |
| `hash` | 按清单 `sha256`+`hashKind` 校验 | 一致或清单未 pin | 不一致 `error`；目录无法按 file 校验/未 pin → `warning` |
| `writable` | 目录/文件可写（临时探针，不落持久文件） | 可写 | `warning`（只读位置对运行无碍，仅影响安装/更新） |
| `executable` | 用 `--version`/`--help` 短超时探测启动 | 能启动 | 找不到/超时/启动异常 → `warning`；退出码非 0 **不算失败**但会把输出首行列出来 |
| `dotnet-runtime` | 仅 .NET 工具：`dotnet --list-runtimes` 找 `Microsoft.NETCore.App` | ≥6 存在 | 无 dotnet → `error`；有 dotnet 但无 ≥6 → `warning` |
| `dotnet-roll-forward` | `DOTNET_ROLL_FORWARD` 现状 | 未设置/`LatestMajor`/`Major` | 其它值 → `warning`（常见“能启动但没生成”的坑） |
| `il2cpp-format` | PE 头 + 单文件 bundle/框架依赖判定 | 可判定 | PE 非法/需要 runtimeconfig 却缺失 → `warning` |
| `il2cpp-rename` | 文件名/ProductName 是否像 Il2CppDumper | 正常 | 改名或拿错文件 → `warning` |
| `il2cpp-game-inputs` | `GameAssembly.dll`、`global-metadata.dat` 是否存在（只读） | 均有 | 缺一个 `warning`、全缺 `error`（给了 `--game` 时） |
| `il2cpp-metadata` | `global-metadata.dat` 前 8 字节 | magic=`0xFAB11BAF` + 版本可读 | magic 不符 → `error` |
| `il2cpp-output-writable` | dump 输出目录可写 | 可写/父目录可写 | 父路径是文件/不可写 → `error` |
| `il2cpp-dump-artifact` | 输出目录下是否已有 `dump.cs` | 无产物=提示；≥100KB=通过 | 存在但 <100KB → `warning` |

`found=false` 时，il2cppdumper 的 .NET/游戏输入/输出目录/产物检查仍会执行并提示“缺少工具时如何补齐”，避免一条 `error` 掩盖其它环境问题。

### 2.3 报告 JSON 形状（`report.ToDetails()` 用的键）

`toolId, displayName, kind, found, path, version, passed, warnings, errors, ok`；`ToDetails()` 产生 `selfCheck`（摘要）、`selfCheckStatus`（`ok`/`warning`/`error`）、`selfCheckFirstProblem`、`selfCheckSuggestion`，CLI 再加 `selfCheckCommand`。

## 3. CLI：`forge tools selfcheck [id] [--json]`

- 不带 id 对全部 8 个工具自检；带 id 只查一个（未知 id → `E_TOOL_MANIFEST`，exit 2）。
- 选项沿用现有：`--manifest`、`--cache-root`、`--workspace`、`--game`（探测游戏输入）、`--out`（探测 dump 输出目录）、`--option`（`tool.<id>.path`、`re.il2cppdumper.path`、`il2cpp.dumperPath` 均可指定显式路径）。
- 退出码：无 error → 0（有 warning 也是 0）；有 error → 3；清单不可用/未知 id → 2；自检本身异常 → 1。
- 人读输出：逐工具一行汇总，失败项打印 `[错误]/[警告] 标题：消息` + `建议：…`。
- JSON 输出是统一 envelope：`data.checks` 为扁平检查项数组，`data.reports` 为逐工具汇总，便于模型或脚本消费。

### 3.1 真实运行示例（本机，已脱敏；节选）

命令：

```powershell
forge tools selfcheck il2cppdumper --json
```

输出（节选，`…` 表示省略；实际为合法 JSON）：

```json
{
  "ok": true,
  "command": "tools",
  "subcommand": "selfcheck",
  "data": {
    "manifest": "<仓库>\\tools\\tools-manifest.json",
    "cacheRoot": "<用户目录>\\AppData\\Local\\GalA11yForge\\tools",
    "workspace": "<仓库>\\tmp\\…\\ws",
    "toolId": "il2cppdumper",
    "total": 1,
    "passed": 14,
    "warnings": 2,
    "errors": 0,
    "checks": [
      {
        "toolId": "il2cppdumper",
        "id": "found",
        "title": "工具发现",
        "ok": true,
        "severity": "info",
        "message": "已发现 Il2CppDumper：<用户目录>\\Il2CppDumper-3.2.1-win-x64（来源：常见目录 <用户目录>\\Il2CppDumper*）。"
      },
      {
        "toolId": "il2cppdumper",
        "id": "version",
        "title": "版本",
        "ok": false,
        "severity": "warning",
        "message": "版本 3.2.1.0 与清单期望 6.7.46 不一致。",
        "suggestion": "换用清单期望的版本（forge tools install il2cppdumper --yes），或更新清单里的 version。"
      },
      {
        "toolId": "il2cppdumper",
        "id": "hash",
        "title": "哈希校验",
        "ok": false,
        "severity": "warning",
        "message": "清单声明 hashKind=file，但发现的是目录，无法按文件校验。",
        "suggestion": "把文件形式的官方产物放到固定路径，或把清单的 hashKind 改为 tree 并重新 pin 目录哈希。"
      },
      {
        "toolId": "il2cppdumper",
        "id": "executable",
        "title": "可执行启动",
        "ok": true,
        "severity": "info",
        "message": "Il2CppDumper.exe 能启动，--version 退出码 -2147450730（许多工具的 --version 本就不返回 0；不作为失败）：You must install or update .NET to run this application.",
        "suggestion": "这条消息若提到缺少 .NET，先安装 .NET 6/8 运行时；forge 启动 Il2CppDumper 时会临时设置 DOTNET_ROLL_FORWARD=LatestMajor，手动运行则需要自己设。"
      },
      {
        "toolId": "il2cppdumper",
        "id": "dotnet-runtime",
        "title": ".NET 运行时",
        "ok": true,
        "severity": "info",
        "message": "dotnet 运行时正常（<dotnet>\\dotnet.exe；Microsoft.NETCore.App 主版本：8）。"
      },
      {
        "toolId": "il2cppdumper",
        "id": "dotnet-roll-forward",
        "title": "DOTNET_ROLL_FORWARD",
        "ok": true,
        "severity": "info",
        "message": "未设置 DOTNET_ROLL_FORWARD；forge 启动 Il2CppDumper 时会临时设为 LatestMajor（只影响子进程），手动运行则需要自己设。"
      },
      {
        "toolId": "il2cppdumper",
        "id": "il2cpp-format",
        "title": "IL2CPP dumper 形态",
        "ok": true,
        "severity": "info",
        "message": "已判定：单文件打包（single-file bundle）：依赖已内置，仍需要 .NET 运行时（6.7.46 目标 .NET 6）。"
      },
      {
        "toolId": "il2cppdumper",
        "id": "il2cpp-game-inputs",
        "title": "游戏输入",
        "ok": true,
        "severity": "info",
        "message": "没有提供可用的游戏目录（--game），跳过 GameAssembly.dll / global-metadata.dat 探测。",
        "suggestion": "给 forge tools selfcheck il2cppdumper --game <游戏目录> 可检查输入文件。"
      }
    ],
    "reports": [
      {
        "toolId": "il2cppdumper",
        "displayName": "Il2CppDumper",
        "kind": "auto-download",
        "found": true,
        "path": "<用户目录>\\Il2CppDumper-3.2.1-win-x64",
        "version": "3.2.1.0",
        "passed": 14,
        "warnings": 2,
        "errors": 0,
        "ok": true
      }
    ]
  }
}
```

说明：`version` 字段取**实际发现**的版本（3.2.1.0），清单期望 6.7.46 由 `version` 检查项以 warning 方式报告，避免“报告头写 6.7.46、实际是旧版”的误导。

## 4. 自动自检触发点

| 触发位置 | 触发条件 | 行为 |
| --- | --- | --- |
| `forge tools install <id>` | 安装失败抛 `ToolInstallException` | 自动对目标工具跑一次自检（跳过哈希/游戏输入探测，避免二次网络/慢操作）；JSON/人读输出中带 `details.selfCheck`、`details.selfCheckStatus`、`details.selfCheckFirstProblem`、`details.selfCheckSuggestion`、`details.selfCheckCommand`；`suggestion` 追加“运行 forge tools selfcheck <id> --json 查看自检详情。” |
| `forge doctor` | 每次 doctor | 增加 `工具自检` 段（`optional=true`）：快速模式（`ProbeHash=false`、`ProbeExecutable=false`、`ProbeGameInputs=false`），只汇总 count 与首个问题；有 error 才 `passed=false`，因此不会把“MelonLoader 未安装”升级为 doctor 失败 |
| `Il2CppAutoDumper.Produce`（`analyze` 自动 dump） | ① 未找到 Il2CppDumper.exe ② 启动失败 ③ 运行完没有 dump.cs ④ dump.cs <100KB | 调 `ToolSelfCheck.TryCheckStandalone("il2cppdumper")`；把 `ToDetails()` 合并进原 `ForgeError.Details`，suggestion 追加“运行 forge tools selfcheck il2cppdumper 查看自检详情。”（`NoInputError` 也会透传） |
| 任何自检本身失败 | 清单不可用/异常 | 自动自检退化为 `details["selfCheck"]="未能执行自检（工具清单不可用或读取失败）。"`，不掩盖原错误 |

人工/模型干预路径：自检给出的每条 `suggestion` 都是可执行动作；也可用 `--option tool.il2cppdumper.path=<exe或目录>`、`--option re.il2cppdumper.path=…`、`--option il2cpp.dumperPath=…` 直接改工具路径，避免环境变量/误操作。

## 5. Doctor 集成实测（脱敏）

```powershell
forge doctor --json
```

`data.checks` 中与工具相关的两项（exit 0）：

- `工具`：`optional=true`，显示 8 个工具的状态（本机 7 个就绪、MelonLoader 需下载，并给出 `forge tools install melonloader --yes`）。
- `工具自检`：`optional=true`，`passed=false`，`detail="发现 1 个错误（MelonLoader）；运行 forge tools selfcheck --json 查看详情。"`（本机旧版 dumper 只是 warning，不阻断）。

## 6. 自动自检的 Adapter 细节（`src/src/Forge.Adapters.Il2Cpp/Internal/Il2CppAutoDumper.cs`）

- 新增常量 `SelfCheckHint`、`SelfCheckCommand`；新增 `WithSelfCheck(context, outputDirectory, dumperPath, error)`：把自检摘要合并进错误的 `Details`，并把 hint 追加到 `Suggestion`。
- 四类失败均已接入：未找到 dumper（`dumperPath=null`，自检会报“工具缺失 + 安装/放置建议”）、启动失败（`dumperPath=<exe>`）、产物缺失、产物过小。
- `NoInputError`（既没有静态输入、自动 dump 也没成功）会合并 `Il2CppDumpAttempt.Error.Details`，因此 `selfCheck` 一路透传到 `analyze` 的错误详情，CLI 的 JSON 错误里也能看到。
- 自检失败（例如清单不在）不影响原错误返回，只降级为文本 `selfCheck`。

## 7. 测试与构建

新增/更新文件：

- `tests/Forge.Core.Tests/Tools/ToolSelfCheckTests.cs`（新增 9 条）：ready 全通过、missing（auto-download→error / discover-only→warning）、中文+空格路径→`path-characters` warning、无 dotnet（注入空 `Environment`/`PathDirectories`）→`dotnet-runtime` error、坏/好 `global-metadata.dat` magic、输出目录父路径是文件→error、`ToDetails()`/JSON 形状（camelCase 字段）。
- `tests/Forge.Adapters.Il2Cpp.Tests/AdapterAndBridgeTests.cs`（新增 3 条）：假文本 `Il2CppDumper.exe` → 启动失败且 `Details["selfCheck"]` 含摘要+suggestion 含自检命令；复制系统 `where.exe` 冒充 dumper → 无产物且 `Details["selfCheck"]` 存在；`NoInputError` 透传 `selfCheck`。
- `tests/Forge.Cli.Tests/ToolsCommandTests.cs`（新增 5 条）：`tools selfcheck --json` 结构化（`data.total=1`、`reports[0].found`、每条 check 字段合法）、未知 id→exit 2 + `E_TOOL_MANIFEST`、缺失 auto-download 工具→exit 3 且存在 `severity=error`、install 失败 `details.selfCheck`/`selfCheckCommand`、doctor 含 `工具自检`。
- `tests/Forge.Core.Tests/ToolsManifestTests.cs`：工具数断言 6→8，并补两个新工具的 kind/version/marker/stripSingleRoot/哈希断言。

命令与结果（[实测]）：

```powershell
D:\dotnet\dotnet.exe build src\Forge.Core\Forge.Core.csproj -c Release -warnaserror            # 0 警告 0 错误
D:\dotnet\dotnet.exe build src\Forge.Adapters.Il2Cpp\Forge.Adapters.Il2Cpp.csproj -c Release -warnaserror   # 0 警告 0 错误
D:\dotnet\dotnet.exe build src\Forge.Cli\Forge.Cli.csproj -c Release -warnaserror              # 0 警告 0 错误
D:\dotnet\dotnet.exe test tests\Forge.Core.Tests\Forge.Core.Tests.csproj -c Release --filter "FullyQualifiedName~ToolSelfCheckTests"        # 9/9
D:\dotnet\dotnet.exe test tests\Forge.Adapters.Il2Cpp.Tests\Forge.Adapters.Il2Cpp.Tests.csproj -c Release --filter "FullyQualifiedName~AdapterAndBridgeTests"   # 15/15
D:\dotnet\dotnet.exe test tests\Forge.Cli.Tests\Forge.Cli.Tests.csproj -c Release --filter "FullyQualifiedName~ToolsCommandTests"             # 14/14
```

## 8. 已知限制

1. **melonloader 的 sha256 未独立核验**：取自 GitHub release asset digest；il2cppdumper 的 sha256 为真实下载实测（788161 字节，2026-11-24）。
2. **`forge doctor` 走快速自检**：跳过哈希、可执行启动、游戏输入探测，因此 doctor 的 `工具自检` 段看不到这些细节；要看完整结果需运行 `forge tools selfcheck`。
3. **哈希只校验清单 pin 过的工具**：未 pin `sha256` 时 `hash` 项只给 warning；目录形式的工具若清单是 `hashKind=file` 无法校验（同上 warning）。
4. **可执行启动探测不把非 0 退出码当失败**：很多工具的 `--version` 返回非 0；自检会把首行输出与建议展示出来（本机案例正好暴露 .NET 运行时缺失）。
5. **版本识别尽力而为**：用 `FileVersionInfo` + 清单 `versionFile/versionDirectory`；便携版/改名版可能读不到，只给 info。
6. **`global-metadata.dat` 只校验 magic 与版本号**：不校验它与游戏/Unity 版本是否匹配，也不解析完整结构。
7. **自检不联网、不写游戏目录**：只读探测；不会自动下载或修复，修复动作仍由 `forge tools install`/人工完成。
8. **melonloader 安装当前只下载校验缓存**：不会自动解压进游戏目录（解压安装流程留待后续 install 增强）。
9. **探测目录依赖本机布局**：清单里 `%VAR%` 无法展开时保留原样；工作区/forge 旁 `tools/re/<id>` 由运行时 `ExtraCandidates` 补充，不依赖清单相对路径。

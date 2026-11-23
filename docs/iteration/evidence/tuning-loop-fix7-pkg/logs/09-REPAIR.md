# 修复简报（REPAIR.md）

- 游戏标识：fivedays
- 引擎：unity_mono
- 卡住阶段：generate
- 生成时间（UTC）：2026-11-23T01:32:26Z
- 摘要：发现 5 个问题（P0 1、P1 4、P2 0），最可能卡在「generate」阶段：生成工程文件损坏，构建会失败：games/fivedays/03-generate/Fivedays.A11y.csproj

> 命令写法：PowerShell。命令前缀 `& "路径"` 表示直接调用该 forge.exe，整行可直接复制执行；
> cmd 用户请把 `& "路径"` 换成该 exe 的路径（不含 `& `），或先 cd 到发布包根目录、用 `.\app\forge.exe` 替换前缀。

## 问题（5 个）

### 1. [P1] 管线还没跑完：缺少 2 个阶段产物（最早缺的是 05-deploy/deploy.json）

- 问题 id：pipeline-incomplete
- 修复类型：manual

证据：
- 缺少 05-deploy/deploy.json
- 缺少 06-verify/verify.json

可能原因：
- 这些阶段还没执行（按下一步命令补齐即可）。
- 工作区换过或被清理（--workspace 与之前不一致）。

重跑命令：

```
& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" install --game "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\out\iteration-e2e\games\fivedays" --workspace "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws"
& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" verify --game "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\out\iteration-e2e\games\fivedays" --workspace "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws"
```

验收命令：

```
& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" verify --game "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\out\iteration-e2e\games\fivedays" --workspace "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws" --speech-log "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws\logs\speech.log"
```

### 2. [P1] 构建阶段没有产物（04-build/build.json 不存在：还没跑 build，或 build 失败时 CLI 不写 build.json）

- 问题 id：build-missing
- 修复类型：code

证据：
- 缺少 04-build/build.json
- 03-generate/generation.json 已存在（复用生成工程构建，避免重新生成覆盖手改）

可能原因：
- 还没执行 forge build。
- build 失败（编译错误/缺 SDK/目标框架不对）后直接退出，失败时不会写 build.json。

重跑命令：

```
& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" build --reuse --game "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\out\iteration-e2e\games\fivedays" --workspace "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws"
& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" verify --game "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\out\iteration-e2e\games\fivedays" --workspace "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws" --speech-log "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws\logs\speech.log"
```

验收命令：

```
& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" install --game "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\out\iteration-e2e\games\fivedays" --workspace "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws"
& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" verify --game "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\out\iteration-e2e\games\fivedays" --workspace "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws" --speech-log "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws\logs\speech.log"
```

### 3. [P1] 生成工程被手工改过（1 个文件与生成账本不一致）

- 问题 id：generated-edits
- 修复类型：code
- 目标文件：Fivedays.A11y.csproj
- 定位：03-generate 生成工程（forge.manifest.json 账本）

证据：
- 被改：Fivedays.A11y.csproj
- 默认 build 会先检查生成账本：发现手改会以 E_GENERATE_EDITS 拒绝并保留现场，不会自动覆盖这些改动。
- 要继续用这些手改：build/install 加 --reuse；要回到生成器产物：加 --force（先把被改文件备份到 `<工作区>/backup/generate-edits/<时间戳>/`，再重新生成）。

可能原因：
- 改了 03-generate 生成工程里的源码，但之后还没有明确选择 --reuse 或 --force。
- 想保留手改内容时，应使用 build/install --reuse；想回到生成器产物时用 --force（先备份）。

重跑命令：

```
& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" build --reuse --game "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\out\iteration-e2e\games\fivedays" --workspace "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws"
& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" verify --game "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\out\iteration-e2e\games\fivedays" --workspace "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws" --speech-log "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws\logs\speech.log"
```

验收命令：

```
& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" install --game "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\out\iteration-e2e\games\fivedays" --workspace "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws"
& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" verify --game "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\out\iteration-e2e\games\fivedays" --workspace "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws" --speech-log "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws\logs\speech.log"
```

### 4. [P0] 生成工程文件损坏，构建会失败：games/fivedays/03-generate/Fivedays.A11y.csproj

- 问题 id：generated-project-invalid
- 修复类型：code
- 目标文件：games/fivedays/03-generate/Fivedays.A11y.csproj
- 定位：第 67 行第 11 列

证据：
- 文件：games/fivedays/03-generate/Fivedays.A11y.csproj
- XML 解析错误：The 'FooBar' start tag on line 67 position 2 does not match the end tag of 'Project'. Line 67, position 11.
- 建议：手改修复该 csproj；或 `& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" build --force` 重新生成（会先把被改文件备份到 `<工作区>/backup/generate-edits/<时间戳>/`，不会直接丢改动）。

可能原因：
- 手工编辑 csproj 时改坏了 XML（例如漏写 '>'、标签不配对）。
- 生成文件被其它工具误写，或写入不完整。

重跑命令：

```
& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" build --game "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\out\iteration-e2e\games\fivedays" --workspace "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws" --force
```

验收命令：

```
& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" install --game "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\out\iteration-e2e\games\fivedays" --workspace "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws"
& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" verify --game "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\out\iteration-e2e\games\fivedays" --workspace "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws" --speech-log "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws\logs\speech.log"
```

### 5. [P1] 找不到 --speech-log 指定的语音日志文件

- 问题 id：speech-log-missing
- 修复类型：manual

证据：
- 指定的语音日志文件不存在。

可能原因：
- 路径写错，或日志还没生成（先启动游戏读几句再退出）。

重跑命令：

```
& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" verify --game "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\out\iteration-e2e\games\fivedays" --workspace "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws" --speech-log "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws\logs\speech.log"
```

验收命令：

```
& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" verify --game "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\out\iteration-e2e\games\fivedays" --workspace "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws" --speech-log "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws\logs\speech.log"
```

## 最小修改面

只改下面这些文件/配置就够，生成工程的其它文件不要动：

- `generated-edits`（P1）：目标文件 `Fivedays.A11y.csproj`
- `generated-project-invalid`（P0）：目标文件 `games/fivedays/03-generate/Fivedays.A11y.csproj`
  - 修法：改回合法 XML；或重新 generate（`& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" build --force` 会先把被改文件备份到 `<工作区>/backup/generate-edits/<时间戳>/`）。


下一步命令：

```
& "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\releases\v0.2.87\app\forge.exe" build --game "$env:USERPROFILE\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\out\iteration-e2e\games\fivedays" --workspace "$env:USERPROFILE\AppData\Local\Temp\ga-fix7-pkg-ws" --force
```

本工具无法自动判断的：
- 人耳听感：是否真的出声、语速/打断是否合适，只能真人试听。
- 游戏版本一致性：无法确认游戏是否官方版本、是否被其它补丁改动。

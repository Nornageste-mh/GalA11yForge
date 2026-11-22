# 修复简报（REPAIR.md）

- 游戏标识：fivedays
- 引擎：unity_mono
- 卡住阶段：generate
- 生成时间（UTC）：2026-11-22T10:13:54Z
- 摘要：发现 2 个问题（P0 1、P1 1、P2 0），最可能卡在「generate」阶段：生成工程文件损坏，构建会失败：games/fivedays/03-generate/Fivedays.A11y.csproj

## 问题（2 个）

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
forge install --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays" --workspace "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\ws-fix5"
forge verify --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays" --workspace "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\ws-fix5"
```

验收命令：

```
forge verify --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays" --workspace "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\ws-fix5"
```

### 2. [P0] 生成工程文件损坏，构建会失败：games/fivedays/03-generate/Fivedays.A11y.csproj

- 问题 id：generated-project-invalid
- 修复类型：code
- 目标文件：games/fivedays/03-generate/Fivedays.A11y.csproj
- 定位：第 1 行第 58 列

证据：
- 文件：games/fivedays/03-generate/Fivedays.A11y.csproj
- XML 解析错误：The 'TargetFramework' start tag on line 1 position 26 does not match the end tag of 'Broken'. Line 1, position 58.
- 建议：手改修复该 csproj；或 `forge build --force` 重新生成（会先把被改文件备份到 `<工作区>/backup/generate-edits/<时间戳>/`，不会直接丢改动）。

可能原因：
- 手工编辑 csproj 时改坏了 XML（例如漏写 '>'、标签不配对）。
- 生成文件被其它工具误写，或写入不完整。

重跑命令：

```
forge build --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays" --workspace "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\ws-fix5" --force
forge build --reuse --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays" --workspace "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\ws-fix5"
```

验收命令：

```
forge build --reuse --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays" --workspace "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\ws-fix5"
forge verify --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays" --workspace "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\ws-fix5"
```

## 最小修改面

只改下面这些文件/配置就够，生成工程的其它文件不要动：

- `generated-project-invalid`（P0）：目标文件 `games/fivedays/03-generate/Fivedays.A11y.csproj`
  - 修法：改回合法 XML；或重新 generate（`forge build --force` 会先把被改文件备份到 `<工作区>/backup/generate-edits/<时间戳>/`）。


下一步命令：

```
forge build --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays" --workspace "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\ws-fix5" --force
forge build --reuse --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays" --workspace "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\ws-fix5"
```

本工具无法自动判断的：
- 没有提供语音日志（--speech-log），无法判断钩子是否挂上、有没有朗读。
- 人耳听感：是否真的出声、语速/打断是否合适，只能真人试听。
- 游戏版本一致性：无法确认游戏是否官方版本、是否被其它补丁改动。

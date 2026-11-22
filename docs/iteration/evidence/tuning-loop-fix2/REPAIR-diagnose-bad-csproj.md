# 修复简报（REPAIR.md）

- 游戏标识：fivedays
- 引擎：unity_mono
- 卡住阶段：generate
- 生成时间（UTC）：2026-11-22T07:09:48Z
- 摘要：发现 3 个问题（P0 2、P1 1、P2 0），最可能卡在「generate」阶段：生成工程被手工改过（1 个文件与生成账本不一致）

## 问题（3 个）

### 1. [P1] 生成工程被手工改过（1 个文件与生成账本不一致）

- 问题 id：generated-edits
- 修复类型：code
- 目标文件：Fivedays.A11y.csproj
- 定位：03-generate 生成工程（forge.manifest.json 账本）

证据：
- 被改：Fivedays.A11y.csproj
- 默认 build 会重新生成并覆盖这些改动；--force 会先备份再覆盖，不会保留改动本身。

可能原因：
- 改了 03-generate 生成工程里的源码后，又跑了 forge build（默认重新生成）。
- 想保留手改内容时，应使用 build/install --reuse。

重跑命令：

```
forge build --reuse --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays"
forge verify --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays" --speech-log "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\docs\iteration\evidence\tuning-loop-fix2\speech-logs\sample-missing-hook.log"
```

验收命令：

```
forge install --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays"
forge verify --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays" --speech-log "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\docs\iteration\evidence\tuning-loop-fix2\speech-logs\sample-missing-hook.log"
```

### 2. [P0] 生成工程文件损坏，构建会失败：games/fivedays/03-generate/Fivedays.A11y.csproj

- 问题 id：generated-project-invalid
- 修复类型：code
- 目标文件：games/fivedays/03-generate/Fivedays.A11y.csproj
- 定位：第 3 行第 3 列

证据：
- 文件：games/fivedays/03-generate/Fivedays.A11y.csproj
- XML 解析错误：Name cannot begin with the '<' character, hexadecimal value 0x3C. Line 3, position 3.
- 建议：手改修复该 csproj；或 `forge build --force` 重新生成（会先把被改文件备份到 `03-generate/_edits_backup/`，不会直接丢改动）。

可能原因：
- 手工编辑 csproj 时改坏了 XML（例如漏写 '>'、标签不配对）。
- 生成文件被其它工具误写，或写入不完整。

重跑命令：

```
forge build --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays" --force
forge build --reuse --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays"
```

验收命令：

```
forge build --reuse --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays"
forge verify --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays" --speech-log "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\docs\iteration\evidence\tuning-loop-fix2\speech-logs\sample-missing-hook.log"
```

### 3. [P0] 计划 6 个钩子，日志只挂载 5 个（缺少 1 个）：UIText::DisplayMessageBox

- 问题 id：hooks-partially-mounted
- 修复类型：tuning

证据：
- 计划钩子：6 个（02-decide/plan.json）
- 日志挂载：5 行
- 缺少钩子：UIText::DisplayMessageBox
- 钩子解析失败行：1
- 日志：sample-missing-hook.log（扫描 14 行）

可能原因：
- 游戏版本与计划不一致（部分目标不存在或改了名）。
- 部分钩子目标方法在运行时没被调用/被裁剪。
- 日志不是本次安装后产生的（只记录了部分挂载）。

tuning 片段（可直接粘贴进 `games/<slug>/tuning.json`，只含 target 与完整签名）：

```json
{
  "addHooks": [
    {
      "target": "Assembly-CSharp.dll!/UIText:PushButton",
      "signature": "[Assembly-CSharp.dll] System.Void UIText::PushButton(System.Boolean isSpace)"
    },
    {
      "target": "Assembly-CSharp.dll!/UIText:UnDisplayMessageBox",
      "signature": "[Assembly-CSharp.dll] System.Void UIText::UnDisplayMessageBox()"
    },
    {
      "target": "Assembly-CSharp.dll!/UIText:UnDisplayTalkBox",
      "signature": "[Assembly-CSharp.dll] System.Void UIText::UnDisplayTalkBox()"
    }
  ]
}
```

重跑命令：

```
forge verify --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays" --speech-log "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\docs\iteration\evidence\tuning-loop-fix2\speech-logs\sample-missing-hook.log"
```

验收命令：

```
forge verify --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays" --speech-log "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\docs\iteration\evidence\tuning-loop-fix2\speech-logs\sample-missing-hook.log"
```

## 最小修改面

只改下面这些文件/配置就够，生成工程的其它文件不要动：

- `generated-edits`（P1）：目标文件 `Fivedays.A11y.csproj`
- `generated-project-invalid`（P0）：目标文件 `games/fivedays/03-generate/Fivedays.A11y.csproj`
- `hooks-partially-mounted`（P0）：tuning 片段（写入 `games/<slug>/tuning.json`）

```json
{
  "addHooks": [
    {
      "target": "Assembly-CSharp.dll!/UIText:PushButton",
      "signature": "[Assembly-CSharp.dll] System.Void UIText::PushButton(System.Boolean isSpace)"
    },
    {
      "target": "Assembly-CSharp.dll!/UIText:UnDisplayMessageBox",
      "signature": "[Assembly-CSharp.dll] System.Void UIText::UnDisplayMessageBox()"
    },
    {
      "target": "Assembly-CSharp.dll!/UIText:UnDisplayTalkBox",
      "signature": "[Assembly-CSharp.dll] System.Void UIText::UnDisplayTalkBox()"
    }
  ]
}
```


下一步命令：

```
forge build --reuse --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays"
forge verify --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays" --speech-log "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\src\docs\iteration\evidence\tuning-loop-fix2\speech-logs\sample-missing-hook.log"
forge build --game "%USERPROFILE%\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\out\iteration-e2e\games\fivedays" --force
```

本工具无法自动判断的：
- verify 有 2 项未验证（详见 06-verify/verify.json）。
- 人耳听感：是否真的出声、语速/打断是否合适，只能真人试听。
- 游戏版本一致性：无法确认游戏是否官方版本、是否被其它补丁改动。

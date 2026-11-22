namespace GalA11yForge.Generators.Templates;

/// <summary>安装说明：优先推荐 app\forge.exe 一键安装（自动备份、可回滚），手动步骤只作兜底。</summary>
internal static class InstallGuideTemplate
{
    internal const string Text = """
# 安装说明 — {{DISPLAY}}

适用：Unity Mono 游戏 + BepInEx 5.4.x（x64）。本工程不附带游戏本体，也不修改游戏本体文件。

## 推荐：一条命令安装（逐文件备份，可回滚）

发布包里的 `app\forge.exe` 会完成「生成 → 构建 → 写入游戏目录」。在发布包根目录打开 PowerShell：

```powershell
.\app\forge.exe install --game "D:\Games\你的游戏"
```

- 写游戏目录之前会逐文件备份；安装清单与备份在默认工作区 `$env:LOCALAPPDATA\GalA11yForge` 下（可用 `--workspace` 指定别处）。
- BepInEx 5：工具会自动使用发布包或工作区里的 BepInEx 5.4.x x64 离线包；找不到时会提示把 `BepInEx_win_x64_5.4.23.5.zip` 放到工作区缓存或 `app\` 旁的 `bepinex\` 目录（本工程不随附 BepInEx 本体，许可见 `NOTICE.md`）。
- 安装后自检：`.\app\forge.exe verify --game "D:\Games\你的游戏"`。
- 想撤销：`.\app\forge.exe verify --rollback --game "D:\Games\你的游戏"`。

## 0. 先备份

1. 确认游戏能正常启动、能正常玩。
2. 如果游戏目录里已经有 `BepInEx` 文件夹，先把整个 `BepInEx\plugins` 复制一份到别处。
3. 记下游戏版本（Steam 库右键 → 属性 → 已安装文件），出问题时方便回退。

## 1. 手动安装（可选，不推荐）

只有在不想用 `app\forge.exe` 时才这么做。需要 .NET SDK 8，并自行安装 BepInEx 5.4.x x64 到游戏根目录：

1. 从 BepInEx 官方发布页下载 **5.4.x x64** 版本（不要用 BepInEx 6），解压到游戏根目录，使 `BepInEx\core\BepInEx.dll` 与 `winhttp.dll` 等文件就位。
2. 启动一次游戏再退出，让 BepInEx 生成 `BepInEx\config` 与 `BepInEx\plugins`。
3. 在补丁工程目录执行构建：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -GameDir "D:\Games\你的游戏"
```

   成功后会得到：`bin\Release\{{ASSEMBLY}}.dll`。
4. 在游戏目录下新建 `BepInEx\plugins\{{ASSEMBLY}}\`，把上面的 dll 复制进去。目录结构应类似：

```
游戏目录\
  BepInEx\
    core\BepInEx.dll
    plugins\{{ASSEMBLY}}\{{ASSEMBLY}}.dll
```

> 本补丁不下载、不捆绑 BepInEx；请自行从官方渠道获取并遵守其 LGPL-2.1 许可（本工程只引用其 DLL 编译，不随附也不修改 BepInEx 本体）。

## 2. 首次启动与检查

1. 启动游戏。BepInEx 控制台（或 `BepInEx\LogOutput.log`）里应出现：
   - `语音后端：...`
   - `[Hook] 已挂载 ...`（每个已解析成功的钩子一行）
2. 出现 `目标不在当前游戏程序集里，已跳过` 是**警告**：说明游戏版本与分析版本不一致，
   插件不会崩，但对应朗读不会生效。
3. 按 `=` 键应重读上一段文本。
4. 也可以用 `.\app\forge.exe verify --game "D:\Games\你的游戏"` 做一次安装后初检。

## 3. 配置

配置文件：`BepInEx\config\{{GUID}}.cfg`。常用项：

| 配置 | 默认 | 说明 |
|---|---|---|
| 语音 → 后端 | auto | auto / nvda / sapi / zdsr；缺少 NVDA/Tolk 时自动退回系统语音 |
| 朗读 → 只读可见文本 | true | 只念当前可见文本 |
| 朗读 → 按位置排序 | false | 同屏多段文本按屏幕位置排序 |
| 朗读 → 排除节点名 | 空 | 逗号分隔，命中就不念 |
| 快捷键 → 重读 | = | 重读键 |
| 诊断 → 详细日志 | false | 排查问题时设为 true |

## 4. 排错

- **游戏起不来**：先删掉 `BepInEx\plugins\{{ASSEMBLY}}` 整个目录，确认游戏恢复；再把日志发给作者。
- **没有任何 Hook 日志**：先用 `.\app\forge.exe verify --game "游戏目录"` 检查安装；再确认 BepInEx 是 5.x、dll 放在 `plugins` 下、游戏是 Mono 后端。
- **没有声音**：确认屏幕阅读器/系统语音可用；日志里「语音后端」应显示实际后端名。
- **杀毒软件报警**：BepInEx 的注入方式容易被误报；本补丁本身不含可执行文件。

## 5. 边界说明

- 本插件只新增 BepInEx 插件文件；不改 `data.xp3`/`Assembly-CSharp.dll` 等游戏文件。
- 换游戏版本后需要重新分析并重新生成，不要复用旧 dll。
- 不要把本插件和游戏本体一起分发。
""";
}

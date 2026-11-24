# 安装后验证报告

- 游戏：`C:\Users\user\AppData\Local\Temp\ga-targets\meikong`
- 游戏 slug：`meikong`
- 账本：`C:\Users\user\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\tmp\real-machine\ws-meikong\games\meikong\05-deploy\install-manifest.json`
- 部署 ID：`dep-20261124-052342-b70f29479`
- 验证模式：安装后检查
- 生成时间：2026-11-24T13:24:53.0990461+08:00
- 工具版本：0.2.89.0
- 结论：**未完全验证（有跳过项，见未验证项；跳过不等于通过）**
- 检查统计：通过 22 / 失败 0 / 跳过 1

## 检查结果

| ID | 检查项 | 优先级 | 状态 | 说明 |
|---|---|---|---|---|
| m-01 | 安装账本可读 | P0 | 通过 | 已读取安装账本：C:\Users\user\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\tmp\real-machine\ws-meikong\games\meikong\05-deploy\install-manifest.json |
| m-02 | 账本结构有效 | P0 | 通过 | 账本结构完整。 |
| m-03 | 账本路径安全与唯一性 | P0 | 通过 | 23 条记录路径均安全且无重复。 |
| m-04 | 安装态文件在位 | P0 | 通过 | 23 个安装文件在位，删除项均不存在。 |
| m-05 | 安装态哈希一致 | P0 | 通过 | 23 个文件的 SHA-256 与账本一致。 |
| m-06 | 安装文件非空 | P0 | 通过 | 23 个安装文件大小均大于 0。 |
| m-07 | 账本外原文件未变 | P0 | 通过 | 2 个账本外原文件与基线一致。 |
| k-01 | 备份文件存在 | P0 | 通过 | 22 个原有文件的备份均存在。 |
| k-02 | 备份哈希一致 | P0 | 通过 | 22 个备份文件的 SHA-256 与 sha256Before 一致。 |
| k-03 | 备份位置合规 | P0 | 通过 | 22 条备份路径均位于账本 backupRoot 与工作区 backup/ 下。 |
| b-01 | BepInEx 安装布局 | P1 | 通过 | BepInEx/ 目录存在：C:\Users\user\AppData\Local\Temp\ga-targets\meikong\BepInEx |
| b-02 | BepInEx 核心 DLL | P1 | 通过 | BepInEx 核心 DLL 就位：C:\Users\user\AppData\Local\Temp\ga-targets\meikong\BepInEx\core\BepInEx.dll |
| b-03 | BepInEx 插件 DLL | P0 | 通过 | 1 个账本声明的插件 DLL 均存在。 |
| b-04 | BepInEx 加载器 | P1 | 通过 | 发现加载器文件：winhttp.dll、doorstop_config.ini、.doorstop_version |
| b-05 | BepInEx 日志存在 | P1 | 通过 | 日志存在：C:\Users\user\AppData\Local\Temp\ga-targets\meikong\BepInEx\LogOutput.log |
| b-06 | BepInEx 日志关键行 | P0 | 通过 | 日志含 BepInEx 头，并找到带「无障碍补丁」显示名的插件加载行（日志显示名与 DLL 名不同，按约定后缀匹配）。 |
| e-01 | 语音后端可用性 | P1 | 通过 | 发现 3 个可用语音后端。Tolk：不可用（未找到 Tolk.dll；Tolk 后端不可用。）；NVDA：可用（NVDA 进程运行中，且找到控制器 DLL。）；争渡：可用（争渡进程运行中，且找到 ZDSRAPI DLL。）；SAPI5：可用（注册表中共找到 5 个 SAPI voice token（未校验语言与音质）。） |
| s-01 | 语音日志可读 | P2 | 通过 | BepInEx\LogOutput.log（7,388 B，79 行，完整读取） |
| s-02 | 日志里有有效朗读输出 | P1 | 通过 | 有效朗读 17 行，去重后 17 行，占位噪声 0 行。 |
| s-04 | 朗读来自正文钩子 | P2 | 跳过 | 有效朗读 17 行，但钩子命中 0 行、兜底轮询读到 17 行：可能全部来自兜底轮询。 |
| s-05 | 日志里没有错误行 | P1 | 通过 | 没有发现 [A11y错误] 或 Exception 行。 |
| s-06 | 钩子没有解析失败 | P1 | 通过 | 钩子已挂载 6 个（计划 6 个），没有解析失败行。 |
| s-03 | 朗读文本没有明显重复 | P2 | 通过 | 有效朗读 17 行，去重后 17 行（同一句最多重复 1 次）。 |

## 覆盖声明

本次验证为离线静态检查，覆盖：安装账本与磁盘一致性、BepInEx 插件就位、BepInEx 日志关键行、备份完整性、账本之外原文件的基线比对、语音后端组件是否存在。不覆盖：游戏内实际朗读、焦点顺序、选项/回听/存档等运行期行为；也不验证语音是否真的出声。
未执行卸载回滚；补丁可还原性需要在卸载后以回滚模式再次运行验证。

## 未验证项

- 未启动游戏：游戏内朗读、焦点顺序、选项/回听/存档等运行期行为未验证。
- 未执行卸载回滚：补丁可还原性与原版文件恢复未验证。
- 安装账本没有文件大小字段：m-06 只能确认安装文件非空，无法核对精确字节数。
- 基线核对只覆盖基线中记录过的文件；基线之外新增的运行期文件（日志、缓存等）不作为篡改判定。
- 日志只能证明最近一次运行加载过插件；本次安装后是否成功进入游戏仍需人工实测。
- 环境探测只确认语音后端组件存在，不验证游戏内是否真的出声；朗读效果需要人工实测。
- 朗读通道：全部来自兜底轮询（钩子 0 命中）——可能只读到 UI/菜单文字，剧情正文未验证。

## 清理与还原

- 验证模式：安装后检查
- 清理/回滚：安装已完成，回滚检查不适用（安装态验证不执行卸载/回滚；可还原性未验证）。
- 说明：安装态验证不执行卸载/回滚；可还原性未验证。
- 明细：
  - 本次为安装后检查，没有卸载/还原动作。

## 环境事实

| 后端 | 可用 | 事实 |
|---|---|---|
| Tolk | 不可用 | 未找到 Tolk.dll；Tolk 后端不可用。 |
| NVDA | 可用 | NVDA 进程运行中，且找到控制器 DLL。 |
| 争渡 | 可用 | 争渡进程运行中，且找到 ZDSRAPI DLL。 |
| SAPI5 | 可用 | 注册表中共找到 5 个 SAPI voice token（未校验语言与音质）。 |

- 本探测只读：检查进程、DLL 与注册表，不加载 Tolk、不调用任何朗读 API。
- 可用只代表组件存在，不代表游戏内实际出声；出声需要人工实测。
- Tolk 是否被补丁实际加载、争渡 Speak 状态机是否正常，不在本探测范围内。

## 指标

- checksFail: 0
- checksPass: 22
- checksSkip: 1
- manifestFiles: 23
- p0Fail: 0
- speechEchoLines: 17
- speechErrorLines: 0
- speechHookHitLines: 0
- speechHookMountedLines: 6
- speechHookResolveErrorLines: 0
- speechLines: 34
- speechLogBytes: 7388
- speechPlaceholderLines: 0
- speechPlannedHooks: 6
- speechRenpyLines: 0
- speechUniqueLines: 17
- speechValidLines: 17
- speechWatchLines: 17

## 证据

- 基线：C:\Users\user\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\tmp\real-machine\ws-meikong\games\meikong\05-deploy\baseline.json

> 说明：skip 表示该项本次未验证，不是通过。overall=pass 仅表示本报告列出的离线检查全部通过，不代表游戏可正常朗读。

# 安装后验证报告

- 游戏：`C:\Users\user\AppData\Local\Temp\ga-targets\ddlc`
- 游戏 slug：`ddlc`
- 账本：`C:\Users\user\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\tmp\real-machine\ws-ddlc\games\ddlc\05-deploy\install-manifest.json`
- 部署 ID：`renpy-20261124-125434-a61d4289`
- 验证模式：安装后检查
- 生成时间：2026-11-24T12:54:35.9521240+08:00
- 工具版本：0.2.89.0
- 结论：**未完全验证（有跳过项，见未验证项；跳过不等于通过）**
- 检查统计：通过 7 / 失败 0 / 跳过 5

## 检查结果

| ID | 检查项 | 优先级 | 状态 | 说明 |
|---|---|---|---|---|
| m-01 | 安装账本可读 | P0 | 通过 | 已读取安装账本：C:\Users\user\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\tmp\real-machine\ws-ddlc\games\ddlc\05-deploy\install-manifest.json |
| m-02 | 账本结构有效 | P0 | 通过 | 账本结构完整。 |
| m-03 | 账本路径安全与唯一性 | P0 | 通过 | 9 条记录路径均安全且无重复。 |
| m-04 | 安装态文件在位 | P0 | 通过 | 9 个安装文件在位，删除项均不存在。 |
| m-05 | 安装态哈希一致 | P0 | 通过 | 9 个文件的 SHA-256 与账本一致。 |
| m-06 | 安装文件非空 | P0 | 通过 | 9 个安装文件大小均大于 0。 |
| m-07 | 账本外原文件未变 | P0 | 跳过 | 基线中的文件全部已被账本记账，没有需要额外核对的账本外原文件。 |
| k-01 | 备份文件存在 | P0 | 跳过 | 账本没有需要备份的修改/删除条目（全部为新增文件）。 |
| k-02 | 备份哈希一致 | P0 | 跳过 | 账本没有记录任何修改前哈希，无法核对备份内容。 |
| k-03 | 备份位置合规 | P0 | 跳过 | 账本没有记录备份路径，无法核对备份位置。 |
| b-01 | BepInEx 安装布局 | P1 | 跳过 | 未检测到 BepInEx 安装（账本无 BepInEx/ 条目且游戏目录无 BepInEx/），跳过 BepInEx 专项检查。 |
| e-01 | 语音后端可用性 | P1 | 通过 | 发现 2 个可用语音后端。Tolk：不可用（未找到 Tolk.dll；Tolk 后端不可用。）；NVDA：不可用（NVDA 进程运行中，但未找到 nvdaControllerClient*.dll。）；争渡：可用（争渡进程运行中，且找到 ZDSRAPI DLL。）；SAPI5：可用（注册表中共找到 5 个 SAPI voice token（未校验语言与音质）。） |

## 覆盖声明

本次验证为离线静态检查，覆盖：安装账本与磁盘一致性、BepInEx 插件就位、BepInEx 日志关键行、备份完整性、账本之外原文件的基线比对、语音后端组件是否存在。不覆盖：游戏内实际朗读、焦点顺序、选项/回听/存档等运行期行为；也不验证语音是否真的出声。
未执行卸载回滚；补丁可还原性需要在卸载后以回滚模式再次运行验证。

## 未验证项

- 未启动游戏：游戏内朗读、焦点顺序、选项/回听/存档等运行期行为未验证。
- 未执行卸载回滚：补丁可还原性与原版文件恢复未验证。
- 安装账本没有文件大小字段：m-06 只能确认安装文件非空，无法核对精确字节数。
- 未检测到 BepInEx 安装布局，BepInEx 加载与插件日志检查未执行。
- 环境探测只确认语音后端组件存在，不验证游戏内是否真的出声；朗读效果需要人工实测。
- 未找到运行日志（BepInEx/LogOutput.log 或 a11y_speech.log）：补丁是否真的发声未验证；启动游戏并推进几句对白后再运行 verify，或显式传 --speech-log <日志路径>。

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
| NVDA | 不可用 | NVDA 进程运行中，但未找到 nvdaControllerClient*.dll。 |
| 争渡 | 可用 | 争渡进程运行中，且找到 ZDSRAPI DLL。 |
| SAPI5 | 可用 | 注册表中共找到 5 个 SAPI voice token（未校验语言与音质）。 |

- 本探测只读：检查进程、DLL 与注册表，不加载 Tolk、不调用任何朗读 API。
- 可用只代表组件存在，不代表游戏内实际出声；出声需要人工实测。
- Tolk 是否被补丁实际加载、争渡 Speak 状态机是否正常，不在本探测范围内。

## 指标

- checksFail: 0
- checksPass: 7
- checksSkip: 5
- manifestFiles: 9
- p0Fail: 0

## 证据

- 基线：C:\Users\user\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\tmp\real-machine\ws-ddlc\games\ddlc\05-deploy\baseline.json

> 说明：skip 表示该项本次未验证，不是通过。overall=pass 仅表示本报告列出的离线检查全部通过，不代表游戏可正常朗读。

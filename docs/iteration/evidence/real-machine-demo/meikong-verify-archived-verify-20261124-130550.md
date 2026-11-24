# 安装后验证报告

- 游戏：`C:\Users\user\AppData\Local\Temp\ga-targets\meikong`
- 游戏 slug：`meikong`
- 账本：`C:\Users\user\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\tmp\real-machine\ws-meikong\games\meikong\05-deploy\install-manifest.json`
- 部署 ID：`dep-20261124-050009-76df083f0`
- 验证模式：回滚后检查
- 生成时间：2026-11-24T13:05:50.1813268+08:00
- 工具版本：0.2.89.0
- 结论：**通过（离线检查全部通过）**
- 检查统计：通过 10 / 失败 0 / 跳过 0

## 检查结果

| ID | 检查项 | 优先级 | 状态 | 说明 |
|---|---|---|---|---|
| m-01 | 安装账本可读 | P0 | 通过 | 已读取安装账本：C:\Users\user\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\tmp\real-machine\ws-meikong\games\meikong\05-deploy\install-manifest.json |
| m-02 | 账本结构有效 | P0 | 通过 | 账本结构完整。 |
| m-03 | 账本路径安全与唯一性 | P0 | 通过 | 23 条记录路径均安全且无重复。 |
| m-07 | 账本外原文件未变 | P0 | 通过 | 25 个基线文件与安装前状态一致。 |
| k-01 | 备份文件存在 | P0 | 通过 | 22 个原有文件的备份均存在。 |
| k-02 | 备份哈希一致 | P0 | 通过 | 22 个备份文件的 SHA-256 与 sha256Before 一致。 |
| k-03 | 备份位置合规 | P0 | 通过 | 22 条备份路径均位于账本 backupRoot 与工作区 backup/ 下。 |
| r-01 | 原有文件已还原 | P0 | 通过 | 22 个原文件已还原；哈希比对 22 项，0 项无可用安装前哈希。 |
| r-02 | 新增文件已删除 | P0 | 通过 | 1 个新增文件均已删除。 |
| r-03 | 清理结论自洽 | P0 | 通过 | 回滚后检查通过：还原 22 项，删除 1 项，哈希比对 22 项。 |

## 覆盖声明

本次验证为离线静态检查，覆盖：安装账本与磁盘一致性、BepInEx 插件就位、BepInEx 日志关键行、备份完整性、账本之外原文件的基线比对、语音后端组件是否存在。不覆盖：游戏内实际朗读、焦点顺序、选项/回听/存档等运行期行为；也不验证语音是否真的出声。
回滚后原版能否启动、Steam 完整性校验是否通过，未覆盖。

## 未验证项

- 未启动游戏：回滚后原版能否启动、Steam 完整性校验是否通过未验证。
- 基线核对只覆盖基线中记录过的文件；基线之外新增的运行期文件（日志、缓存等）不作为篡改判定。

## 清理与还原

- 验证模式：回滚后检查
- 回滚结果：还原 22 项 / 删除 1 项 / 清理目录 0 个 / 哈希不一致 0 项
- 是否已卸载/还原：是
- 哈希一致性：通过（已比对哈希全部一致）
- 说明：回滚后检查通过：还原 22 项，删除 1 项，哈希比对 22 项。
- 明细：
  - .doorstop_version 已还原
  - BepInEx/core/0Harmony.dll 已还原
  - BepInEx/core/0Harmony.xml 已还原
  - BepInEx/core/0Harmony20.dll 已还原
  - BepInEx/core/BepInEx.dll 已还原
  - BepInEx/core/BepInEx.Harmony.dll 已还原
  - BepInEx/core/BepInEx.Harmony.xml 已还原
  - BepInEx/core/BepInEx.Preloader.dll 已还原
  - BepInEx/core/BepInEx.Preloader.xml 已还原
  - BepInEx/core/BepInEx.xml 已还原
  - BepInEx/core/HarmonyXInterop.dll 已还原
  - BepInEx/core/Mono.Cecil.dll 已还原
  - BepInEx/core/Mono.Cecil.Mdb.dll 已还原
  - BepInEx/core/Mono.Cecil.Pdb.dll 已还原
  - BepInEx/core/Mono.Cecil.Rocks.dll 已还原
  - BepInEx/core/MonoMod.RuntimeDetour.dll 已还原
  - BepInEx/core/MonoMod.RuntimeDetour.xml 已还原
  - BepInEx/core/MonoMod.Utils.dll 已还原
  - BepInEx/core/MonoMod.Utils.xml 已还原
  - changelog.txt 已还原
  - doorstop_config.ini 已还原
  - winhttp.dll 已还原
  - BepInEx/plugins/Meikong.A11y.dll 已删除
  - r-01「原有文件已还原」：22 个原文件已还原；哈希比对 22 项，0 项无可用安装前哈希。
  - r-02「新增文件已删除」：1 个新增文件均已删除。
  - r-03「清理结论自洽」：回滚后检查通过：还原 22 项，删除 1 项，哈希比对 22 项。

## 环境事实

（本次未探测语音后端；这不代表语音后端不可用。）

## 指标

- checksFail: 0
- checksPass: 10
- checksSkip: 0
- manifestFiles: 23
- p0Fail: 0

## 证据

- 基线：C:\Users\user\Documents\deepseek-harness\default-workspace\01-galgame-a11y\gal-a11y-forge\tmp\real-machine\ws-meikong\games\meikong\05-deploy\baseline.json

> 说明：skip 表示该项本次未验证，不是通过。overall=pass 仅表示本报告列出的离线检查全部通过，不代表游戏可正常朗读。

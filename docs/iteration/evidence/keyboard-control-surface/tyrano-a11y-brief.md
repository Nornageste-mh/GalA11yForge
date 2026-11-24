# AI / 人工协作简报（a11y-brief）

> 目的：让 AI 和人工用最少轮次完成微调。下面所有“可能”都带置信度与证据；
> 这是静态推断，不是“已经能朗读/能导航”的验收证据。
> 引擎：tyranoscript 5.00（64 位，检测置信度 92%）。

## 0. 一眼结论

- 正文候选：6 个（高 6 / 中 0 / 低 0）。
- 控件面：178 个控件、149 条绑定；导航建议 include 100 / review 0。
- 键盘占用：4 条绑定 / 4 个键；静态不可读 0 处（需要运行期探测）。
- 首选正文入口：ts-msg-start tyrano_hook:TYRANO.kag.ftag.master_tag.message + Window_Message（80 分）。
- 先做：先用高置信正文入口跑一轮 plan/verify，再按 include 控件补导航。
- 顺序：先试 ts-msg-start 作为 mainHook（tyrano_hook:TYRANO.kag.ftag.master_tag.message + Window_Message），失败再换下一个高置信候选。
- 顺序：导航优先补 ctl-001（resources/app/data/scenario/BChoice_07.ks.[glink]，置信度 0.85）。
- 顺序：导航优先补 ctl-002（resources/app/data/scenario/BChoice_07.ks.[glink]，置信度 0.85）。
- 顺序：导航优先补 ctl-003（resources/app/data/scenario/BChoice_0701.ks.[glink]，置信度 0.85）。

## 1. 正文候选：可能被误判、可替代的入口

| Id | 类别 | 分数 | 证据置信度 | 调用者 | 签名 | 可能问题 |
|---|---|---|---|---|---|---|
| ts-backlog | menu | 80 | unknown/unknown | ? | `tyrano_hook:b.backlog_chara_name + span.backlog_text` | 规则证据较完整 |
| ts-choice | choice | 80 | unknown/unknown | ? | `tyrano_hook:div.glink_button` | 更像选项回显，不一定是正文 |
| ts-msg-start | dialogue | 80 | unknown/unknown | ? | `tyrano_hook:TYRANO.kag.ftag.master_tag.message + Window_Message` | 规则证据较完整 |
| ts-msg-text | dialogue | 80 | unknown/unknown | ? | `tyrano_hook:#root_layer_system .message_inner p` | 规则证据较完整 |
| ts-namebox | menu | 80 | unknown/unknown | ? | `tyrano_hook:.chara_name_area` | 规则证据较完整 |
| ts-scroll | menu | 80 | unknown/unknown | ? | `tyrano_hook:#root_layer_system` | 规则证据较完整 |

### 1.1 首选入口的完整签名（可直接用于 tuning.addHooks.signature）

- ts-msg-start：`tyrano_hook:TYRANO.kag.ftag.master_tag.message + Window_Message`
- ts-msg-text：`tyrano_hook:#root_layer_system .message_inner p`
- ts-namebox：`tyrano_hook:.chara_name_area`
- ts-choice：`tyrano_hook:div.glink_button`
- ts-backlog：`tyrano_hook:b.backlog_chara_name + span.backlog_text`

### 1.2 为什么这些候选可能不是真正文

- 分数高只代表“像正文”，不代表运行期一定被调用；看“调用者”列和 unverified 清单。
- 调用者为 0 的候选可能是死代码、教程残留或 UI 文案，优先人工确认。
- 多个候选共享同一类型/字段时，通常只有一个是真的每句入口，其余是刷新/收尾方法；优先选带 string 参数且写入动态文本的那个。

## 2. 控件面：按钮、开关、滑条与绑定关系

| Id | 控件 | 类别 | 标签字段 | 事件处理器 | 置信度 | 建议 |
|---|---|---|---|---|---|---|
| ctl-001 | resources/app/data/scenario/BChoice_07.ks.[glink] | link | 南夏的房间 | （未发现） | 0.85 | include |
| ctl-002 | resources/app/data/scenario/BChoice_07.ks.[glink] | link | 白的房间 | （未发现） | 0.85 | include |
| ctl-003 | resources/app/data/scenario/BChoice_0701.ks.[glink] | link | 关于喜欢的人 | （未发现） | 0.85 | include |
| ctl-004 | resources/app/data/scenario/BChoice_0701.ks.[glink] | link | 关于白的过去 | （未发现） | 0.85 | include |
| ctl-005 | resources/app/data/scenario/BChoice_0701.ks.[glink] | link | 关于未来 | （未发现） | 0.85 | include |
| ctl-006 | resources/app/data/scenario/BChoice_0702.ks.[glink] | link | 不接受提议 | （未发现） | 0.85 | include |
| ctl-007 | resources/app/data/scenario/BChoice_0702.ks.[glink] | link | 接受提议 | （未发现） | 0.85 | include |
| ctl-008 | resources/app/data/scenario/BChoice_0703.ks.[glink] | link | 去见白 | （未发现） | 0.85 | include |
| ctl-009 | resources/app/data/scenario/BE_B08.ks.[glink] | link | 拆开信件 | （未发现） | 0.85 | include |
| ctl-010 | resources/app/data/scenario/BE_N03.ks.[glink] | link | 看书 | （未发现） | 0.85 | include |
| ctl-011 | resources/app/data/scenario/BE_N03.ks.[glink] | link | 听下人们聊天 | （未发现） | 0.85 | include |
| ctl-012 | resources/app/data/scenario/BE_N03.ks.[glink] | link | 什么也不做 | （未发现） | 0.85 | include |
| ctl-013 | resources/app/data/scenario/Choice_06.ks.[glink] | link | 拜托白 | （未发现） | 0.85 | include |
| ctl-014 | resources/app/data/scenario/Choice_06.ks.[glink] | link | 拜托南夏 | （未发现） | 0.85 | include |
| ctl-015 | resources/app/data/scenario/Choice_06.ks.[glink] | link | 回家 | （未发现） | 0.85 | include |
| ctl-016 | resources/app/data/scenario/HE_B07.ks.[glink] | link | 砸开门 | （未发现） | 0.85 | include |
| ctl-017 | resources/app/data/scenario/HE_B07.ks.[glink] | link | 砸开门 | （未发现） | 0.85 | include |
| ctl-018 | resources/app/data/scenario/HE_B07.ks.[glink] | link | 砸开门 | （未发现） | 0.85 | include |
| ctl-019 | resources/app/data/scenario/Map_02.ks.[glink] | link | 叫住南夏 | （未发现） | 0.85 | include |
| ctl-020 | resources/app/data/scenario/Map_02.ks.[glink] | link | 什么也不做 | （未发现） | 0.85 | include |

### 2.1 绑定关系（控件 ↔ 标签/处理器/同组控件）

| 从 | 到 | 关系 | 置信度 | 说明 |
|---|---|---|---|---|
| ctl-001 | BChoice_0701.ks#*Bchoice_0701_1 | jump | 0.85 | [glink] → 跳转目标 BChoice_0701.ks#*Bchoice_0701_1（静态解析 .ks 标签参数） |
| ctl-002 | BChoice_0701.ks#*Bchoice_0701_2 | jump | 0.85 | [glink] → 跳转目标 BChoice_0701.ks#*Bchoice_0701_2（静态解析 .ks 标签参数） |
| ctl-003 | BChoice_0701.ks#*Bchoice_07HE | jump | 0.85 | [glink] → 跳转目标 BChoice_0701.ks#*Bchoice_07HE（静态解析 .ks 标签参数） |
| ctl-004 | BChoice_0701.ks#*Bchoice_07BE2 | jump | 0.85 | [glink] → 跳转目标 BChoice_0701.ks#*Bchoice_07BE2（静态解析 .ks 标签参数） |
| ctl-005 | BChoice_0701.ks#*Bchoice_07BE3 | jump | 0.85 | [glink] → 跳转目标 BChoice_0701.ks#*Bchoice_07BE3（静态解析 .ks 标签参数） |
| ctl-006 | BChoice_0703.ks#*BChoice_0703 | jump | 0.85 | [glink] → 跳转目标 BChoice_0703.ks#*BChoice_0703（静态解析 .ks 标签参数） |
| ctl-007 | BE_B06.ks#*BE_B06 | jump | 0.85 | [glink] → 跳转目标 BE_B06.ks#*BE_B06（静态解析 .ks 标签参数） |
| ctl-008 | BChoice_0703.ks#*Continue_01 | jump | 0.85 | [glink] → 跳转目标 BChoice_0703.ks#*Continue_01（静态解析 .ks 标签参数） |
| ctl-009 | BE_B08.ks#*Continue_03 | jump | 0.85 | [glink] → 跳转目标 BE_B08.ks#*Continue_03（静态解析 .ks 标签参数） |
| ctl-010 | BE_N03.ks#*BE_N03_C01 | jump | 0.85 | [glink] → 跳转目标 BE_N03.ks#*BE_N03_C01（静态解析 .ks 标签参数） |
| ctl-011 | BE_N03.ks#*BE_N03_C02 | jump | 0.85 | [glink] → 跳转目标 BE_N03.ks#*BE_N03_C02（静态解析 .ks 标签参数） |
| ctl-012 | BE_N03.ks#*BE_N03_C03 | jump | 0.85 | [glink] → 跳转目标 BE_N03.ks#*BE_N03_C03（静态解析 .ks 标签参数） |
| ctl-013 | BChoice_07.ks#*Bchoice_07 | jump | 0.85 | [glink] → 跳转目标 BChoice_07.ks#*Bchoice_07（静态解析 .ks 标签参数） |
| ctl-014 | NChoice_07.ks#*NChoice_07 | jump | 0.85 | [glink] → 跳转目标 NChoice_07.ks#*NChoice_07（静态解析 .ks 标签参数） |
| ctl-015 | NE_G05.ks#*NE_G05_ | jump | 0.85 | [glink] → 跳转目标 NE_G05.ks#*NE_G05_（静态解析 .ks 标签参数） |
| ctl-016 | HE_B07.ks#*continue_02 | jump | 0.85 | [glink] → 跳转目标 HE_B07.ks#*continue_02（静态解析 .ks 标签参数） |
| ctl-017 | HE_B07.ks#*continue_02 | jump | 0.85 | [glink] → 跳转目标 HE_B07.ks#*continue_02（静态解析 .ks 标签参数） |
| ctl-018 | HE_B07.ks#*continue_02 | jump | 0.85 | [glink] → 跳转目标 HE_B07.ks#*continue_02（静态解析 .ks 标签参数） |
| ctl-019 | Map_02.ks#*choice_02_1 | jump | 0.85 | [glink] → 跳转目标 Map_02.ks#*choice_02_1（静态解析 .ks 标签参数） |
| ctl-020 | Map_02.ks#*choice_02_2 | jump | 0.85 | [glink] → 跳转目标 Map_02.ks#*choice_02_2（静态解析 .ks 标签参数） |
| ctl-021 | Map_03.ks#*choice_03_1 | jump | 0.85 | [glink] → 跳转目标 Map_03.ks#*choice_03_1（静态解析 .ks 标签参数） |
| ctl-022 | Map_03.ks#*choice_03_2 | jump | 0.85 | [glink] → 跳转目标 Map_03.ks#*choice_03_2（静态解析 .ks 标签参数） |
| ctl-023 | Map_03.ks#*choice_04_1 | jump | 0.85 | [glink] → 跳转目标 Map_03.ks#*choice_04_1（静态解析 .ks 标签参数） |
| ctl-024 | Map_03.ks#*choice_04_2 | jump | 0.85 | [glink] → 跳转目标 Map_03.ks#*choice_04_2（静态解析 .ks 标签参数） |
| ctl-025 | Map_03.ks#*choice_04_3 | jump | 0.85 | [glink] → 跳转目标 Map_03.ks#*choice_04_3（静态解析 .ks 标签参数） |
| ctl-026 | Map_04.ks#*choice_05_1 | jump | 0.85 | [glink] → 跳转目标 Map_04.ks#*choice_05_1（静态解析 .ks 标签参数） |
| ctl-027 | Map_04.ks#*choice_05_2 | jump | 0.85 | [glink] → 跳转目标 Map_04.ks#*choice_05_2（静态解析 .ks 标签参数） |
| ctl-028 | Map_04.ks#*choice_05_3 | jump | 0.85 | [glink] → 跳转目标 Map_04.ks#*choice_05_3（静态解析 .ks 标签参数） |
| ctl-029 | Map_05.ks#*map_05_1 | jump | 0.85 | [glink] → 跳转目标 Map_05.ks#*map_05_1（静态解析 .ks 标签参数） |
| ctl-030 | Map_05.ks#*map_05_2 | jump | 0.85 | [glink] → 跳转目标 Map_05.ks#*map_05_2（静态解析 .ks 标签参数） |
| ctl-031 | Map_05.ks#*map_05_3 | jump | 0.85 | [glink] → 跳转目标 Map_05.ks#*map_05_3（静态解析 .ks 标签参数） |
| ctl-032 | BE_G01.ks#*BE_G01 | jump | 0.85 | [glink] → 跳转目标 BE_G01.ks#*BE_G01（静态解析 .ks 标签参数） |
| ctl-033 | Choice_06.ks#*choice_06_continue | jump | 0.85 | [glink] → 跳转目标 Choice_06.ks#*choice_06_continue（静态解析 .ks 标签参数） |
| ctl-034 | BE_N02.ks#*BE_N02 | jump | 0.85 | [glink] → 跳转目标 BE_N02.ks#*BE_N02（静态解析 .ks 标签参数） |
| ctl-035 | BE_N03.ks#*BE_N03 | jump | 0.85 | [glink] → 跳转目标 BE_N03.ks#*BE_N03（静态解析 .ks 标签参数） |
| ctl-036 | NChoice_0702.ks#*NChoice_07_01 | jump | 0.85 | [glink] → 跳转目标 NChoice_0702.ks#*NChoice_07_01（静态解析 .ks 标签参数） |
| ctl-037 | NChoice_0702.ks#*NChoice_07_02 | jump | 0.85 | [glink] → 跳转目标 NChoice_0702.ks#*NChoice_07_02（静态解析 .ks 标签参数） |
| ctl-038 | HE_N04.ks#*HE_N04 | jump | 0.85 | [glink] → 跳转目标 HE_N04.ks#*HE_N04（静态解析 .ks 标签参数） |
| ctl-039 | NChioce_0703.ks#*BE_NChoice01 | jump | 0.85 | [glink] → 跳转目标 NChioce_0703.ks#*BE_NChoice01（静态解析 .ks 标签参数） |
| ctl-040 | home_scene.ks#*home1 | jump | 0.85 | [glink] → 跳转目标 home_scene.ks#*home1（静态解析 .ks 标签参数） |

边界：
- 导航候选截断为前 100 条（按置信度排序）。
- 静态启发式：只扫 .ks 标签与参数；动态文字（变量、[if] 分支、[eval] 生成链接）不展开，标签可能来自运行时变量，需人工复核。
- 控件 Kind=choice 目前把 [cm] 按任务定义归为选项，但真实样本里 [cm] 常是“点击等待/翻页”标记（不是选项），因此 [cm] 仅给 review 建议，不直接纳入导航。
- 本报告只给候选与置信度，不修改游戏；导航是否真的可读需生成补丁后真机验证。

## 2.5 键盘占用：游戏已经绑定了哪些键

| 键 | 动作 | 来源 | 证据 | 置信度 | 说明 |
|---|---|---|---|---|---|
| Enter | next | keyconfig | resources/app/data/system/KeyConfig.js | 0.80 | KeyConfig 键位映射：keyCode 13 → 'next'（Tyrano 语义动作） |
| Ctrl | skip | keyconfig | resources/app/data/system/KeyConfig.js | 0.80 | KeyConfig 键位映射：keyCode 17 → 'skip'（Tyrano 语义动作） |
| Space | hidemessage | keyconfig | resources/app/data/system/KeyConfig.js | 0.80 | KeyConfig 键位映射：keyCode 32 → 'hidemessage'（Tyrano 语义动作） |
| Meta | skip | keyconfig | resources/app/data/system/KeyConfig.js | 0.80 | KeyConfig 键位映射：keyCode 91 → 'skip'（Tyrano 语义动作） |

占用键：Ctrl、Enter、Meta、Space

引擎默认键（可被游戏覆盖，选热键时也建议避开）：方向键 ↑↓←→（选项/菜单导航；TyranoScript 默认）、Enter（继续/确认；TyranoScript 默认）、Space（隐藏消息框/继续；TyranoScript 默认）、Ctrl（按住跳过；TyranoScript 默认）、Esc（取消/打开菜单；TyranoScript 默认）、PageUp / PageDown（历史/翻页；TyranoScript 默认）

边界：
- resources/app/data/system/KeyConfig.js 还定义了鼠标映射（right→hidemessage、center→menu、wheel_up→backlog、wheel_down→next）；本报告只统计键盘占用。
- EngineDefaults 是 TyranoScript 引擎默认键位（可被 KeyConfig.tjs / KeyConfig.js 覆盖）；具体以 Bindings 的 keyconfig 条目为准。
- 扫描了 68 个 .ks，没有发现 [key] 标签（多数 Tyrano 游戏不写该标签，键位来自 KeyConfig）。
- 静态只读 Tyrano 脚本：加密/打包资源、运行时改键、鼠标/手势映射、手柄与输入法层不在键盘统计内，需真机确认。
- KeyConfig.js 的 mouse/gesture 段是鼠标/触屏映射，不是键盘占用；仅当存在时记入 Notes 供参考。
- KeyboardOnlyEvidence=false：没有找到“仅键盘可完成全部操作”的明确证据，不宣称键盘可玩。

## 3. 导航建议：先补哪个控件

| 控件 | 建议 | 置信度 | 理由 |
|---|---|---|---|
| ctl-001（resources/app/data/scenario/BChoice_07.ks.[glink]） | include | 0.85 | link 控件：南夏的房间（静态解析 .ks 标签） |
| ctl-002（resources/app/data/scenario/BChoice_07.ks.[glink]） | include | 0.85 | link 控件：白的房间（静态解析 .ks 标签） |
| ctl-003（resources/app/data/scenario/BChoice_0701.ks.[glink]） | include | 0.85 | link 控件：关于喜欢的人（静态解析 .ks 标签） |
| ctl-004（resources/app/data/scenario/BChoice_0701.ks.[glink]） | include | 0.85 | link 控件：关于白的过去（静态解析 .ks 标签） |
| ctl-005（resources/app/data/scenario/BChoice_0701.ks.[glink]） | include | 0.85 | link 控件：关于未来（静态解析 .ks 标签） |
| ctl-006（resources/app/data/scenario/BChoice_0702.ks.[glink]） | include | 0.85 | link 控件：不接受提议（静态解析 .ks 标签） |
| ctl-007（resources/app/data/scenario/BChoice_0702.ks.[glink]） | include | 0.85 | link 控件：接受提议（静态解析 .ks 标签） |
| ctl-008（resources/app/data/scenario/BChoice_0703.ks.[glink]） | include | 0.85 | link 控件：去见白（静态解析 .ks 标签） |
| ctl-009（resources/app/data/scenario/BE_B08.ks.[glink]） | include | 0.85 | link 控件：拆开信件（静态解析 .ks 标签） |
| ctl-010（resources/app/data/scenario/BE_N03.ks.[glink]） | include | 0.85 | link 控件：看书（静态解析 .ks 标签） |
| ctl-011（resources/app/data/scenario/BE_N03.ks.[glink]） | include | 0.85 | link 控件：听下人们聊天（静态解析 .ks 标签） |
| ctl-012（resources/app/data/scenario/BE_N03.ks.[glink]） | include | 0.85 | link 控件：什么也不做（静态解析 .ks 标签） |
| ctl-013（resources/app/data/scenario/Choice_06.ks.[glink]） | include | 0.85 | link 控件：拜托白（静态解析 .ks 标签） |
| ctl-014（resources/app/data/scenario/Choice_06.ks.[glink]） | include | 0.85 | link 控件：拜托南夏（静态解析 .ks 标签） |
| ctl-015（resources/app/data/scenario/Choice_06.ks.[glink]） | include | 0.85 | link 控件：回家（静态解析 .ks 标签） |
| ctl-016（resources/app/data/scenario/HE_B07.ks.[glink]） | include | 0.85 | link 控件：砸开门（静态解析 .ks 标签） |
| ctl-017（resources/app/data/scenario/HE_B07.ks.[glink]） | include | 0.85 | link 控件：砸开门（静态解析 .ks 标签） |
| ctl-018（resources/app/data/scenario/HE_B07.ks.[glink]） | include | 0.85 | link 控件：砸开门（静态解析 .ks 标签） |
| ctl-019（resources/app/data/scenario/Map_02.ks.[glink]） | include | 0.85 | link 控件：叫住南夏（静态解析 .ks 标签） |
| ctl-020（resources/app/data/scenario/Map_02.ks.[glink]） | include | 0.85 | link 控件：什么也不做（静态解析 .ks 标签） |

include=建议纳入导航；review=需要人工/真机确认；record=仅记录，暂不建议投入。

## 4. 给 AI 的可粘贴动作

### 4.1 指定主钩子（games/<slug>/tuning.json）

如果默认主钩子读不到正文，可以优先试 ts-msg-start。先 `forge plan` 确认 plan.json 的 patchPoints 里存在该 target，再粘：

```json
{
  "schemaVersion": 1,
  "mainHook": { "target": "tyrano_hook:TYRANO.kag.ftag.master_tag.message + Window_Message" }
}
```

### 4.2 工作流

改 tuning.json 后按 `forge plan` → `forge generate` → `forge build` → `forge install --force` → 启动游戏 → `forge verify` 的顺序重跑；
不要对旧生成工程直接 `--reuse`（tuning 变了会报 `E_GENERATE_STALE`，这是预期的安全检查）。

## 5. 边界与未验证

- 未启动游戏：钩子是否挂上、屏幕阅读器是否读出 aria-live 内容未验证（需真机 + gala11y-speech.log）。
- TyranoScript 没有静态版本文件：engine.version=null（不编造）。
- 缺少 index.html：注入方案需人工确认后才可能安装。
- 本简报的控件、绑定、导航均为静态启发式结果；运行期是否可聚焦、是否真的朗读，仍需 manual 模式与真机 verify。

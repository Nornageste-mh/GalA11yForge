# AI / 人工协作简报（a11y-brief）

> 目的：让 AI 和人工用最少轮次完成微调。下面所有“可能”都带置信度与证据；
> 这是静态推断，不是“已经能朗读/能导航”的验收证据。
> 引擎：renpy 6.99.12.4.2187（32 位，检测置信度 95%）。

## 0. 一眼结论

- 正文候选：4 个（高 3 / 中 1 / 低 0）。
- 控件面：26 个控件、44 条绑定；导航建议 include 26 / review 0。
- 键盘占用：0 条绑定 / 0 个键；静态不可读 1 处（需要运行期探测）。
- 首选正文入口：tc-001 engine:hook:renpy.config.say_menu_text_filter（92 分）。
- 先做：先用高置信正文入口跑一轮 plan/verify，再按 include 控件补导航。
- 顺序：先试 tc-001 作为 mainHook（engine:hook:renpy.config.say_menu_text_filter），失败再换下一个高置信候选。
- 顺序：导航优先补 ctl-001（menu.A previous save file has been found. Would you like to delete your save data an…，置信度 0.75）。
- 顺序：导航优先补 ctl-002（menu.But of course, I'm going to go with--，置信度 0.75）。
- 顺序：导航优先补 ctl-003（menu.By playing Doki Doki Literature Club, you agree that you are at least 13 years …，置信度 0.75）。

## 1. 正文候选：可能被误判、可替代的入口

| Id | 类别 | 分数 | 证据置信度 | 调用者 | 签名 | 可能问题 |
|---|---|---|---|---|---|---|
| tc-001 | dialogue | 92 | unknown/unknown | ? | `engine:hook:renpy.config.say_menu_text_filter` | 规则证据较完整 |
| tc-002 | choice | 88 | unknown/unknown | ? | `engine:hook:renpy.config.say_menu_text_filter#menu-choices` | 更像选项回显，不一定是正文 |
| tc-003 | menu | 70 | unknown/unknown | ? | `engine:hook:renpy.display.focus.focus_list` | 规则证据较完整 |
| tc-004 | dialogue | 64 | unknown/unknown | ? | `engine:hook:renpy.config.tts_function` | 规则证据较完整 |

### 1.1 首选入口的完整签名（可直接用于 tuning.addHooks.signature）

- tc-001：`engine:hook:renpy.config.say_menu_text_filter`
- tc-002：`engine:hook:renpy.config.say_menu_text_filter#menu-choices`
- tc-003：`engine:hook:renpy.display.focus.focus_list`
- tc-004：`engine:hook:renpy.config.tts_function`

### 1.2 为什么这些候选可能不是真正文

- 分数高只代表“像正文”，不代表运行期一定被调用；看“调用者”列和 unverified 清单。
- 调用者为 0 的候选可能是死代码、教程残留或 UI 文案，优先人工确认。
- 多个候选共享同一类型/字段时，通常只有一个是真的每句入口，其余是刷新/收尾方法；优先选带 string 参数且写入动态文本的那个。

## 2. 控件面：按钮、开关、滑条与绑定关系

| Id | 控件 | 类别 | 标签字段 | 事件处理器 | 置信度 | 建议 |
|---|---|---|---|---|---|---|
| ctl-001 | menu.A previous save file has been found. Would you like to delete your save data an… | choice | text | （未发现） | 0.75 | include |
| ctl-002 | menu.But of course, I'm going to go with-- | choice | text | （未发现） | 0.75 | include |
| ctl-003 | menu.By playing Doki Doki Literature Club, you agree that you are at least 13 years … | choice | text | （未发现） | 0.75 | include |
| ctl-004 | menu.Help me, Sayori!! | choice | text | （未发现） | 0.75 | include |
| ctl-005 | menu.I agree. | choice | text | （未发现） | 0.75 | include |
| ctl-006 | menu.I love you. | choice | text | （未发现） | 0.75 | include |
| ctl-007 | menu.I would still walk home with Sayori. | choice | text | （未发现） | 0.75 | include |
| ctl-008 | menu.Just Monika. | choice | text | （未发现） | 0.75 | include |
| ctl-009 | menu.Monika | choice | text | （未发现） | 0.75 | include |
| ctl-010 | menu.Monika. | choice | text | （未发现） | 0.75 | include |
| ctl-011 | menu.Natsuki | choice | text | （未发现） | 0.75 | include |
| ctl-012 | menu.Natsuki. | choice | text | （未发现） | 0.75 | include |
| ctl-013 | menu.No, continue where I left off. | choice | text | （未发现） | 0.75 | include |
| ctl-014 | menu.No. | choice | text | （未发现） | 0.75 | include |
| ctl-015 | menu.Sayori | choice | text | （未发现） | 0.75 | include |
| ctl-016 | menu.Sayori... | choice | text | （未发现） | 0.75 | include |
| ctl-017 | menu.So, of course that's going to be...! | choice | text | （未发现） | 0.75 | include |
| ctl-018 | menu.Well... | choice | text | （未发现） | 0.75 | include |
| ctl-019 | menu.Yes, delete my existing data. | choice | text | （未发现） | 0.75 | include |
| ctl-020 | menu.Yes. | choice | text | （未发现） | 0.75 | include |

### 2.1 绑定关系（控件 ↔ 标签/处理器/同组控件）

| 从 | 到 | 关系 | 置信度 | 说明 |
|---|---|---|---|---|
| ctl-001 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-002 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-003 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-004 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-005 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-006 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-007 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-008 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-009 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-010 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-011 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-012 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-013 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-014 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-015 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-016 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-017 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-018 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-019 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-020 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-021 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-022 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-023 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-024 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-025 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-026 | menu:bytecode | label | 0.90 | 来自 .rpyc 字节码的 Menu 文本；所属界面/label 未展开。 |
| ctl-017 | ctl-012 | menu-group | 0.40 | 同一 menu 的相邻选项，导航/朗读顺序需真机确认。 |
| ctl-012 | ctl-023 | menu-group | 0.40 | 同一 menu 的相邻选项，导航/朗读顺序需真机确认。 |
| ctl-023 | ctl-004 | menu-group | 0.40 | 同一 menu 的相邻选项，导航/朗读顺序需真机确认。 |
| ctl-018 | ctl-024 | menu-group | 0.40 | 同一 menu 的相邻选项，导航/朗读顺序需真机确认。 |
| ctl-024 | ctl-007 | menu-group | 0.40 | 同一 menu 的相邻选项，导航/朗读顺序需真机确认。 |
| ctl-025 | ctl-009 | menu-group | 0.40 | 同一 menu 的相邻选项，导航/朗读顺序需真机确认。 |
| ctl-009 | ctl-020 | menu-group | 0.40 | 同一 menu 的相邻选项，导航/朗读顺序需真机确认。 |
| ctl-020 | ctl-014 | menu-group | 0.40 | 同一 menu 的相邻选项，导航/朗读顺序需真机确认。 |
| ctl-002 | ctl-010 | menu-group | 0.40 | 同一 menu 的相邻选项，导航/朗读顺序需真机确认。 |
| ctl-010 | ctl-016 | menu-group | 0.40 | 同一 menu 的相邻选项，导航/朗读顺序需真机确认。 |
| ctl-006 | ctl-021 | menu-group | 0.40 | 同一 menu 的相邻选项，导航/朗读顺序需真机确认。 |
| ctl-026 | ctl-015 | menu-group | 0.40 | 同一 menu 的相邻选项，导航/朗读顺序需真机确认。 |
| ctl-015 | ctl-011 | menu-group | 0.40 | 同一 menu 的相邻选项，导航/朗读顺序需真机确认。 |
| ctl-011 | ctl-022 | menu-group | 0.40 | 同一 menu 的相邻选项，导航/朗读顺序需真机确认。 |

边界：
- 静态扫描到 26 个控件；include 表示静态看有可读文本，review 表示控件存在但文本/绑定需人工确认，record 表示仅记录存在。
- 静态扫 screen 文本与 menu 选项：循环/条件/变量文本生成的控件、imagemap 与样式未展开；控件文本可能被 screen 参数或翻译覆盖，构建补丁后仍需 verify 与真机确认。
- 有 10 个 .rpyc/RPA 脚本只能提取菜单文本（共 48 条），screen 内部的按钮/焦点结构未展开。
- game/scripts.rpa 内 35 个 .rpyc 以字节码打包：只提取菜单文本，screen 定义不可静态读。

## 2.5 键盘占用：游戏已经绑定了哪些键

没有从静态来源读到键盘绑定。可能是引擎默认键位、输入层在原生 exe/加密脚本里，或游戏只用鼠标/手柄；
这不能证明游戏没有键盘操作，只说明本规则没找到；热键选择请按 EngineDefaults 避让，并在真机确认。

引擎默认键（可被游戏覆盖，选热键时也建议避开）：UpArrow、DownArrow、LeftArrow、RightArrow、Enter、Space、Escape、Tab、Ctrl、PageUp

### 2.5.1 静态不可读（需运行期探测或人工确认）

- game/scripts.rpa：归档内 35 个 .rpyc 编译字节码（已解析 35 个，提取菜单 48 条）；键位与 screen 定义在字节码里，静态不可读。；建议：runtime-probe

边界：
- 键位来自 game/ 下可读 .rpy 的静态文本扫描（key 语句与 config.keymap 赋值），没有运行游戏；条件分支/循环里未执行的赋值无法判断，建议真机复核。
- EngineDefaults 是 Ren'Py 引擎默认键位（可被游戏覆盖），只作对照，未计入 Bindings。
- 未在可读 .rpy 中发现 key 语句或 config.keymap 赋值；键位可能定义在 .rpyc/RPA 里或完全使用引擎默认。

## 3. 导航建议：先补哪个控件

| 控件 | 建议 | 置信度 | 理由 |
|---|---|---|---|
| ctl-001（menu.A previous save file has been found. Would you like to delete your save data an…） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-002（menu.But of course, I'm going to go with--） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-003（menu.By playing Doki Doki Literature Club, you agree that you are at least 13 years …） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-004（menu.Help me, Sayori!!） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-005（menu.I agree.） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-006（menu.I love you.） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-007（menu.I would still walk home with Sayori.） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-008（menu.Just Monika.） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-009（menu.Monika） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-010（menu.Monika.） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-011（menu.Natsuki） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-012（menu.Natsuki.） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-013（menu.No, continue where I left off.） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-014（menu.No.） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-015（menu.Sayori） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-016（menu.Sayori...） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-017（menu.So, of course that's going to be...!） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-018（menu.Well...） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-019（menu.Yes, delete my existing data.） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |
| ctl-020（menu.Yes.） | include | 0.75 | 从 .rpyc 提取的 menu 文本，建议纳入朗读，但界面结构需真机确认。 |

include=建议纳入导航；review=需要人工/真机确认；record=仅记录，暂不建议投入。

## 4. 给 AI 的可粘贴动作

### 4.1 指定主钩子（games/<slug>/tuning.json）

如果默认主钩子读不到正文，可以优先试 tc-001。先 `forge plan` 确认 plan.json 的 patchPoints 里存在该 target，再粘：

```json
{
  "schemaVersion": 1,
  "mainHook": { "target": "engine:hook:renpy.config.say_menu_text_filter" }
}
```

### 4.2 工作流

改 tuning.json 后按 `forge plan` → `forge generate` → `forge build` → `forge install --force` → 启动游戏 → `forge verify` 的顺序重跑；
不要对旧生成工程直接 `--reuse`（tuning 变了会报 `E_GENERATE_STALE`，这是预期的安全检查）。

## 5. 边界与未验证

- 未启动游戏：所有朗读、焦点、按键、菜单行为均未经真机验证。
- 未验证 NVDA Controller Client 与游戏 Python 位数是否匹配。
- 未验证 SAPI 路径在中文、长文本与多屏场景下的断句和延迟。
- 未验证游戏自定义 say_menu_text_filter / tts_function 被链式保留后的实际效果。
- 未解析 .rpa 内容：归档内文本不会被改写，本分析只覆盖松散脚本与引擎级钩子。
- 未验证 6.99 与 8.x 各版本的真机差异（_tts_all 签名、get_screen、键位顺序）。
- 本简报的控件、绑定、导航均为静态启发式结果；运行期是否可聚焦、是否真的朗读，仍需 manual 模式与真机 verify。

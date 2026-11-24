# 39 · AI / 人工协作简报（a11y-brief）与控件面

状态：已实现（本机 0.2.89 开发版，测试 1251/1251）。
触发方向：用户 m06754——「接下来的方向应该是怎么节省 AI 和人类工作者的力气……需要在报告注明其它可能是正文的内容、按钮和其它控件、控件与控件之间的绑定关系、哪些控件可能需要被列入导航给出置信度等。」

## 1. 为什么加这个

原来的 `analyze` 只给的是“结论”：50 个候选里挑 8 个展示、`plan` 只暴露 6 个 Hook 和 manualTodo。
AI 和人工拿到结论后仍要重新逆向：还有哪些候选被排除、按钮在哪、控件绑定了什么、哪个控件值得先补导航。
结果是“工具跑完了，但下一轮微调仍要从头猜”。

`a11y-brief` 把逆向过程摊开：结论 + 其它可能 + 证据 + 置信度 + 可直接粘贴的 tuning 片段。
它不替代 `analysis.json`/`plan.json`，而是同一份分析的“给人/AI 读的视图”。

## 2. 产物与位置

`forge analyze` 非 dry-run 时在 `games/<slug>/01-analyze/` 下同时写：

- `analysis.json`——结构化的完整分析（新增 `controlSurface` 字段）。
- `a11y-brief.md`——人读：一眼结论、正文候选表、控件/绑定表、导航建议、可粘贴动作、边界。
- `a11y-brief.json`——AI 读：同一内容的结构化版本，供后续脚本/AI 直接消费。

`analyze` 的 stdout 与 `--json` data 也增加简报路径与控件面计数：

```
  控件面：40 个控件 / 108 条绑定（导航建议 include 40、review 0）
  简报：…\01-analyze\a11y-brief.md（其它候选/控件/绑定/导航建议，给 AI 与人工用）
```

## 3. 正文候选：不只给首选

- 列出按分数排序的前 20 个候选（Id/类别/分数/tier+confidence/调用者/签名/可能问题）。
- 给出前 5 个的完整签名，可原样用于 `tuning.json` 的 `addHooks.signature`。
- 明确写“为什么这些可能不是真正文”：调用者为 0 可能是死代码；共享同类型的候选通常只有一个是每句入口；低分证据弱。
- 修复了 tier 解析：`tier=S9` 里的数字之前会被正则漏掉（现已支持字母+数字）。

## 4. 控件面：按钮、开关、滑条与绑定

数据来源（Unity Mono 适配器）：

1. 扫描程序集字段，按类型名识别 `Button/Toggle/Slider/Scrollbar/Dropdown/TMP_Dropdown/InputField/TMP_InputField/Selectable`。
2. 对每个控件字段，在同类型文本字段里按类别 token 找标签（`startButton ↔ startLabel` 会优先同词干匹配，而不是“该类型第一个文本字段”）。
3. 扫方法 IL：控件字段 `ldfld` 之后出现的 `ldftn`/`ldvirtftn` 记为事件处理器（启发式，可能误吸收同方法内其它委托）。
4. 生成绑定：标签（置信度 0.9/0.6）、事件处理器（0.7）、同面板相邻控件 menu-group（0.4）。
5. 置信度 = 0.30 基础 + 标签权重 + 有处理器 0.20 + 控件类别 0.10/0.05 + 类型名含 menu/panel/choice 等 0.10，clamp 0.95。
6. 导航建议：`include`（≥0.65 且可交互类别）/`review`（≥0.40）/`record`（其余），按置信度排序。

上限：40 个控件、120 条绑定；只扫描程序集 IL 与字段类型，不读 Unity 序列化资源。

## 5. 真实游戏上的效果（妹控计划，2026-11-24）

- 正文候选 50 个（高 37 / 中 13 / 低 0）；首选 `Ending2DialogueManager::DisplayNextDialogue`（100 分）。
- 控件面 40 个控件、108 条绑定；导航建议 include 40 / review 0。
- 典型条目：
  - `ShiMeng.DialogueV2.DialogueChoiceItemView.button`（button，标签 `label`，处理器 `<Bind>b__0`，0.95）
  - `ShiMeng.DialogueV2.MainStoryController.triggerButton`（button，标签 `debugStatusText`，处理器 `OnTriggerButtonClicked`，0.95）
  - `ShiMeng.MemeMaker.MemeMakerPanelController.projectNameInput`（input，标签 `projectTitleLabel`，处理器 `OnProjectNameEndEdit`/`OnPlaybackProgressChanged`，0.95）
- 证据：`docs/iteration/evidence/real-machine-demo/a11y-brief-meikong/`（真实 `a11y-brief.md`/`.json` 副本）。

## 6. 给 AI 的可粘贴动作

简报第 4 节直接给出：

- `mainHook.target`（`Assembly-CSharp.dll!/Type:Method`，来自本次证据）；
- 一个 `addHooks` 示例（target 去程序集、signature 去 `[程序集]` 前缀并把 `::` 改为 `:`）；
- 工作流：改 tuning 后 `plan → generate → build → install --force → 启动 → verify`，不要对旧生成工程直接 `--reuse`。

这些示例仍遵守既有规则：只能取自本次分析证据，不能编造 target/signature。

## 7. 边界（没有变的东西）

- 静态推断不是“已经能朗读/能导航”的证据；运行期仍要 `manual`/`verify`。
- 未推断 Unity `Selectable.navigation` 链——它是运行期序列化数据，静态程序集里通常不可见。
- IL 处理器判定是启发式，可能把同方法内其它委托算到控件上。
- 控件上限 40：大型项目可能需要按类型过滤后二次分析（后续专题）。
- 不读加密/IL2CPP 裁剪后的程序集，不读 TextAsset/ScriptableObject 里的文本。

## 8. 代码位置

- `src/Forge.Core/Models/ControlSurface.cs`（`ControlSurfaceReport/ControlFact/ControlBinding/NavigationCandidate`）
- `src/Forge.Core/Models/AnalysisReport.cs`（新增 `ControlSurface`）
- `src/Forge.Adapters.UnityMono/Internal/UnityMonoScanModels.cs`、`UnityMonoScanner.cs`（控件字段 + 处理器 IL 扫描）
- `src/Forge.Adapters.UnityMono/Internal/UnityMonoAnalyzer.cs`（`BuildControlSurface`、`FindLabel`、`Stem`）
- `src/Forge.Cli/A11yBriefWriter.cs`（markdown/json 生成）
- `src/Forge.Cli/PipelineCommands.cs`（analyze 接线、stdout、data）
- 测试：`tests/Forge.Adapters.UnityMono.Tests/DiscoveryAndAnalyzeTests.cs`（控件面断言）、`tests/Forge.Cli.Tests/A11yBriefWriterTests.cs`（3 条）。

## 9. 下一步

1. 把 brief 的统计带进 `diagnose`/`repair-brief`，让“下一轮改什么”跨阶段一致。
2. 用真实运行日志反哺：正文 Hook 命中 0 时，把 brief 里的候选按“运行期未命中”重排。
3. 控件面按面板/场景分组，减少 include 过多的问题；增加“每个面板先补 1–2 个控件”的排序。
4. 需要真机/人耳验收的条目继续留 `unverified`，不因简报详尽而升级为“已通过”。

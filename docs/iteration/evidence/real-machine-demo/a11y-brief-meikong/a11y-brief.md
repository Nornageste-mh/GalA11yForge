# AI / 人工协作简报（a11y-brief）

> 目的：让 AI 和人工用最少轮次完成微调。下面所有“可能”都带置信度与证据；
> 这是静态推断，不是“已经能朗读/能导航”的验收证据。
> 引擎：unity_mono 2022.3.43f1（64 位，检测置信度 95%）。

## 0. 一眼结论

- 正文候选：50 个（高 37 / 中 13 / 低 0）。
- 控件面：40 个控件、108 条绑定；导航建议 include 40 / review 0。
- 首选正文入口：tc-001 System.Void Ending2DialogueManager::DisplayNextDialogue()（100 分）。
- 先做：先用高置信正文入口跑一轮 plan/verify，再按 include 控件补导航。
- 顺序：先试 tc-001 作为 mainHook（Assembly-CSharp.dll!/Ending2DialogueManager:DisplayNextDialogue），失败再换下一个高置信候选。
- 顺序：导航优先补 ctl-001（ShiMeng.DialogueV2.DialogueChoiceItemView.button，置信度 0.95）。
- 顺序：导航优先补 ctl-002（ShiMeng.DialogueV2.MainStoryController.triggerButton，置信度 0.95）。
- 顺序：导航优先补 ctl-003（ShiMeng.DialogueV2.MainStoryDebugController.playNextButton，置信度 0.95）。

## 1. 正文候选：可能被误判、可替代的入口

| Id | 类别 | 分数 | 证据置信度 | 调用者 | 签名 | 可能问题 |
|---|---|---|---|---|---|---|
| tc-001 | dialogue | 100 | A/high | 17 | `System.Void Ending2DialogueManager::DisplayNextDialogue()` | 规则证据较完整 |
| tc-002 | dialogue | 100 | A/high | 1 | `System.Void DialogueSceneManager::UpdateDialogueInfo()` | 规则证据较完整 |
| tc-003 | dialogue | 100 | A/high | 1 | `System.Void Ending2DialogueManager::UpdateDialogueInfo()` | 规则证据较完整 |
| tc-004 | choice | 100 | A/high | 1 | `System.Void PhoneDialogueManager::HandleChoiceMessages()` | 更像选项回显，不一定是正文 |
| tc-005 | dialogue | 95 | A/high | 2 | `System.Void DialogueSceneManager::DialogueButtonClicked()` | 规则证据较完整 |
| tc-006 | dialogue | 95 | A/high | 2 | `System.Void Ending2DialogueManager::DialogueButtonClicked()` | 规则证据较完整 |
| tc-007 | dialogue | 80 | A/medium | 1 | `System.Void DialogueSceneManager::GenerateReplyButton(DialogueScene scene)` | 规则证据较完整 |
| tc-008 | choice | 80 | A/high | 1 | `System.Void DialogueSceneManager::GenerateSelectionButton(DialogueScene scene, System.Int32 index)` | 更像选项回显，不一定是正文 |
| tc-009 | dialogue | 80 | A/medium | 1 | `System.Void Ending2DialogueManager::GenerateReplyButton(DialogueScene scene)` | 规则证据较完整 |
| tc-010 | choice | 80 | A/high | 1 | `System.Void Ending2DialogueManager::GenerateSelectionButton(DialogueScene scene, System.Int32 index)` | 更像选项回显，不一定是正文 |
| tc-011 | dialogue | 80 | A/high | 2 | `System.Void PhoneDialogueManager::AddMessage(System.String messageText, System.Boolean isLeft, PhoneDialogue …` | 规则证据较完整 |
| tc-012 | dialogue | 75 | A/medium | 2 | `System.Void DialogueSceneManager::StartFastForward()` | 规则证据较完整 |
| tc-013 | dialogue | 75 | A/medium | 2 | `System.Void ShiMeng.DialogueV2.DialogueBoxView::ClearText()` | 规则证据较完整 |
| tc-014 | choice | 75 | A/medium | 1 | `System.Void ShiMeng.DialogueV2.DialogueChoiceItemView::Bind(System.String text, System.Action onChosen)` | 更像选项回显，不一定是正文 |
| tc-015 | dialogue | 75 | A/medium | 2 | `System.Boolean PhoneDialogueManager::ShouldNotStartLine(System.Char c)` | 规则证据较完整 |
| tc-016 | dialogue | 75 | A/medium | 8 | `System.Void DialogueSceneManager::JumpToLine(System.Int32 lineIndex)` | 规则证据较完整 |
| tc-017 | dialogue | 75 | A/medium | 2 | `System.Void DialogueSceneManager::JumpToTargetText(System.String text)` | 规则证据较完整 |
| tc-018 | dialogue | 75 | A/medium | 3 | `System.Void DialogueSceneManager::SetDialogueSceneData(System.Int32 newIndex)` | 规则证据较完整 |
| tc-019 | dialogue | 75 | A/medium | 5 | `System.Void Ending2DialogueManager::JumpToLine(System.Int32 lineIndex)` | 规则证据较完整 |
| tc-020 | dialogue | 70 | A/medium | 2 | `System.Void DialogueSceneManager::StartTyping(System.String text)` | 规则证据较完整 |

### 1.1 首选入口的完整签名（可直接用于 tuning.addHooks.signature）

- tc-001：`System.Void Ending2DialogueManager::DisplayNextDialogue()`
- tc-002：`System.Void DialogueSceneManager::UpdateDialogueInfo()`
- tc-003：`System.Void Ending2DialogueManager::UpdateDialogueInfo()`
- tc-004：`System.Void PhoneDialogueManager::HandleChoiceMessages()`
- tc-005：`System.Void DialogueSceneManager::DialogueButtonClicked()`

### 1.2 为什么这些候选可能不是真正文

- 分数高只代表“像正文”，不代表运行期一定被调用；看“调用者”列和 unverified 清单。
- 调用者为 0 的候选可能是死代码、教程残留或 UI 文案，优先人工确认。
- 多个候选共享同一类型/字段时，通常只有一个是真的每句入口，其余是刷新/收尾方法；优先选带 string 参数且写入动态文本的那个。

## 2. 控件面：按钮、开关、滑条与绑定关系

| Id | 控件 | 类别 | 标签字段 | 事件处理器 | 置信度 | 建议 |
|---|---|---|---|---|---|---|
| ctl-001 | ShiMeng.DialogueV2.DialogueChoiceItemView.button | button | label | <Bind>b__0 | 0.95 | include |
| ctl-002 | ShiMeng.DialogueV2.MainStoryController.triggerButton | button | debugStatusText | OnTriggerButtonClicked | 0.95 | include |
| ctl-003 | ShiMeng.DialogueV2.MainStoryDebugController.playNextButton | button | statusText | PlayNextMainStory | 0.95 | include |
| ctl-004 | ShiMeng.MemeMaker.MemeMakerPanelController.projectNameInput | input | projectTitleLabel | OnProjectNameEndEdit<br>OnPlaybackProgressChanged | 0.95 | include |
| ctl-005 | ShiMeng.MemeMaker.MemeMakerPanelController._windowCloseButton | button | projectTitleLabel | OnWindowCloseClicked | 0.88 | include |
| ctl-006 | ShiMeng.MemeMaker.MemeMakerPanelController.clearButton | button | projectTitleLabel | OnClearClicked | 0.88 | include |
| ctl-007 | ShiMeng.MemeMaker.MemeMakerPanelController.exportButton | button | projectTitleLabel | OnExportClicked | 0.88 | include |
| ctl-008 | ShiMeng.MemeMaker.MemeMakerPanelController.newButton | button | projectTitleLabel | OnNewClicked | 0.88 | include |
| ctl-009 | ShiMeng.MemeMaker.MemeMakerPanelController.playButton | button | projectTitleLabel | OnPlayClicked | 0.88 | include |
| ctl-010 | ShiMeng.MemeMaker.MemeMakerPanelController.projectListButton | button | projectTitleLabel | OnProjectListToggleClicked | 0.88 | include |
| ctl-011 | ShiMeng.MemeMaker.MemeMakerPanelController.saveButton | button | projectTitleLabel | OnSaveClicked | 0.88 | include |
| ctl-012 | ShiMeng.MemeMaker.MemeMakerPanelController.searchInput | input | projectTitleLabel | OnSearchChanged | 0.88 | include |
| ctl-013 | ShiMeng.MemeMaker.MemeMakerPanelController.stopButton | button | projectTitleLabel | OnStopClicked | 0.88 | include |
| ctl-014 | AmbientSfxLayerItem.enableToggle | toggle | displayNameText | OnEnableToggleChanged | 0.85 | include |
| ctl-015 | ChatRecordButton.button | button | titleTMP | OnClick | 0.85 | include |
| ctl-016 | FavoritesFestivalSlotView.button | button | label | OnButtonClicked | 0.85 | include |
| ctl-017 | MusicListItemView.deleteButton | button | titleText | UiDelete | 0.85 | include |
| ctl-018 | MusicListItemView.includeInPlaylistToggle | toggle | titleText | OnPlaylistToggleChanged | 0.85 | include |
| ctl-019 | MusicListItemView.mainActionButton | button | titleText | OnMainButtonClicked | 0.85 | include |
| ctl-020 | NameInputManagerTMP.nameField1 | input | resultText | <Start>b__13_1<br><Start>b__13_3 | 0.85 | include |

### 2.1 绑定关系（控件 ↔ 标签/处理器/同组控件）

| 从 | 到 | 关系 | 置信度 | 说明 |
|---|---|---|---|---|
| ctl-001 | label:ShiMeng.DialogueV2.DialogueChoiceItemView.label | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-001 | handler:ShiMeng.DialogueV2.DialogueChoiceItemView.<Bind>b__0 | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-002 | label:ShiMeng.DialogueV2.MainStoryController.debugStatusText | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-002 | handler:ShiMeng.DialogueV2.MainStoryController.OnTriggerButtonClicked | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-003 | label:ShiMeng.DialogueV2.MainStoryDebugController.statusText | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-003 | handler:ShiMeng.DialogueV2.MainStoryDebugController.PlayNextMainStory | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-004 | label:ShiMeng.MemeMaker.MemeMakerPanelController.projectTitleLabel | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-004 | handler:ShiMeng.MemeMaker.MemeMakerPanelController.OnProjectNameEndEdit | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-004 | handler:ShiMeng.MemeMaker.MemeMakerPanelController.OnPlaybackProgressChanged | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-005 | label:ShiMeng.MemeMaker.MemeMakerPanelController.projectTitleLabel | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-005 | handler:ShiMeng.MemeMaker.MemeMakerPanelController.OnWindowCloseClicked | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-006 | label:ShiMeng.MemeMaker.MemeMakerPanelController.projectTitleLabel | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-006 | handler:ShiMeng.MemeMaker.MemeMakerPanelController.OnClearClicked | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-007 | label:ShiMeng.MemeMaker.MemeMakerPanelController.projectTitleLabel | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-007 | handler:ShiMeng.MemeMaker.MemeMakerPanelController.OnExportClicked | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-008 | label:ShiMeng.MemeMaker.MemeMakerPanelController.projectTitleLabel | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-008 | handler:ShiMeng.MemeMaker.MemeMakerPanelController.OnNewClicked | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-009 | label:ShiMeng.MemeMaker.MemeMakerPanelController.projectTitleLabel | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-009 | handler:ShiMeng.MemeMaker.MemeMakerPanelController.OnPlayClicked | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-010 | label:ShiMeng.MemeMaker.MemeMakerPanelController.projectTitleLabel | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-010 | handler:ShiMeng.MemeMaker.MemeMakerPanelController.OnProjectListToggleClicked | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-011 | label:ShiMeng.MemeMaker.MemeMakerPanelController.projectTitleLabel | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-011 | handler:ShiMeng.MemeMaker.MemeMakerPanelController.OnSaveClicked | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-012 | label:ShiMeng.MemeMaker.MemeMakerPanelController.projectTitleLabel | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-012 | handler:ShiMeng.MemeMaker.MemeMakerPanelController.OnSearchChanged | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-013 | label:ShiMeng.MemeMaker.MemeMakerPanelController.projectTitleLabel | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-013 | handler:ShiMeng.MemeMaker.MemeMakerPanelController.OnStopClicked | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-014 | label:AmbientSfxLayerItem.displayNameText | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-014 | handler:AmbientSfxLayerItem.OnEnableToggleChanged | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-015 | label:ChatRecordButton.titleTMP | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-015 | handler:ChatRecordButton.OnClick | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-016 | label:FavoritesFestivalSlotView.label | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-016 | handler:FavoritesFestivalSlotView.OnButtonClicked | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-017 | label:MusicListItemView.titleText | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-017 | handler:MusicListItemView.UiDelete | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-018 | label:MusicListItemView.titleText | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-018 | handler:MusicListItemView.OnPlaylistToggleChanged | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-019 | label:MusicListItemView.titleText | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-019 | handler:MusicListItemView.OnMainButtonClicked | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-020 | label:NameInputManagerTMP.resultText | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |

边界：
- 共识别 40 个控件字段（上限 40）；kind=selectable 只是可聚焦基类，证据最弱。
- 事件处理器来自 IL 启发式（控件字段之后最近的 ldftn/ldvirtftn），可能误吸收同方法内其它委托；运行期用 manual 模式复核。
- 未推断 Unity Navigation（Selectable.navigation）链：它是运行期序列化数据，静态程序集里通常不可见。
- 导航建议只表示“值得先暴露给读屏”的候选，不代表已经能朗读或能导航；生成补丁后仍需 verify/真机确认。

## 3. 导航建议：先补哪个控件

| 控件 | 建议 | 置信度 | 理由 |
|---|---|---|---|
| ctl-001（ShiMeng.DialogueV2.DialogueChoiceItemView.button） | include | 0.95 | button；找到标签字段 label；有事件处理器 <Bind>b__0；静态推断，运行期需复核。 |
| ctl-002（ShiMeng.DialogueV2.MainStoryController.triggerButton） | include | 0.95 | button；找到标签字段 debugStatusText；有事件处理器 OnTriggerButtonClicked；静态推断，运行期需复核。 |
| ctl-003（ShiMeng.DialogueV2.MainStoryDebugController.playNextButton） | include | 0.95 | button；找到标签字段 statusText；有事件处理器 PlayNextMainStory；静态推断，运行期需复核。 |
| ctl-004（ShiMeng.MemeMaker.MemeMakerPanelController.projectNameInput） | include | 0.95 | input；找到标签字段 projectTitleLabel；有事件处理器 OnProjectNameEndEdit、OnPlaybackProgressChanged；静态推断，运行期需复核。 |
| ctl-005（ShiMeng.MemeMaker.MemeMakerPanelController._windowCloseButton） | include | 0.88 | button；找到标签字段 projectTitleLabel；有事件处理器 OnWindowCloseClicked；静态推断，运行期需复核。 |
| ctl-006（ShiMeng.MemeMaker.MemeMakerPanelController.clearButton） | include | 0.88 | button；找到标签字段 projectTitleLabel；有事件处理器 OnClearClicked；静态推断，运行期需复核。 |
| ctl-007（ShiMeng.MemeMaker.MemeMakerPanelController.exportButton） | include | 0.88 | button；找到标签字段 projectTitleLabel；有事件处理器 OnExportClicked；静态推断，运行期需复核。 |
| ctl-008（ShiMeng.MemeMaker.MemeMakerPanelController.newButton） | include | 0.88 | button；找到标签字段 projectTitleLabel；有事件处理器 OnNewClicked；静态推断，运行期需复核。 |
| ctl-009（ShiMeng.MemeMaker.MemeMakerPanelController.playButton） | include | 0.88 | button；找到标签字段 projectTitleLabel；有事件处理器 OnPlayClicked；静态推断，运行期需复核。 |
| ctl-010（ShiMeng.MemeMaker.MemeMakerPanelController.projectListButton） | include | 0.88 | button；找到标签字段 projectTitleLabel；有事件处理器 OnProjectListToggleClicked；静态推断，运行期需复核。 |
| ctl-011（ShiMeng.MemeMaker.MemeMakerPanelController.saveButton） | include | 0.88 | button；找到标签字段 projectTitleLabel；有事件处理器 OnSaveClicked；静态推断，运行期需复核。 |
| ctl-012（ShiMeng.MemeMaker.MemeMakerPanelController.searchInput） | include | 0.88 | input；找到标签字段 projectTitleLabel；有事件处理器 OnSearchChanged；静态推断，运行期需复核。 |
| ctl-013（ShiMeng.MemeMaker.MemeMakerPanelController.stopButton） | include | 0.88 | button；找到标签字段 projectTitleLabel；有事件处理器 OnStopClicked；静态推断，运行期需复核。 |
| ctl-014（AmbientSfxLayerItem.enableToggle） | include | 0.85 | toggle；找到标签字段 displayNameText；有事件处理器 OnEnableToggleChanged；静态推断，运行期需复核。 |
| ctl-015（ChatRecordButton.button） | include | 0.85 | button；找到标签字段 titleTMP；有事件处理器 OnClick；静态推断，运行期需复核。 |
| ctl-016（FavoritesFestivalSlotView.button） | include | 0.85 | button；找到标签字段 label；有事件处理器 OnButtonClicked；静态推断，运行期需复核。 |
| ctl-017（MusicListItemView.deleteButton） | include | 0.85 | button；找到标签字段 titleText；有事件处理器 UiDelete；静态推断，运行期需复核。 |
| ctl-018（MusicListItemView.includeInPlaylistToggle） | include | 0.85 | toggle；找到标签字段 titleText；有事件处理器 OnPlaylistToggleChanged；静态推断，运行期需复核。 |
| ctl-019（MusicListItemView.mainActionButton） | include | 0.85 | button；找到标签字段 titleText；有事件处理器 OnMainButtonClicked；静态推断，运行期需复核。 |
| ctl-020（NameInputManagerTMP.nameField1） | include | 0.85 | input；找到标签字段 resultText；有事件处理器 <Start>b__13_1、<Start>b__13_3；静态推断，运行期需复核。 |

include=建议纳入导航；review=需要人工/真机确认；record=仅记录，暂不建议投入。

## 4. 给 AI 的可粘贴动作

### 4.1 指定主钩子（games/<slug>/tuning.json）

如果默认主钩子读不到正文，可以优先试 tc-001。先 `forge plan` 确认 plan.json 的 patchPoints 里存在该 target，再粘：

```json
{
  "schemaVersion": 1,
  "mainHook": { "target": "Assembly-CSharp.dll!/Ending2DialogueManager:DisplayNextDialogue" }
}
```

### 4.2 追加一个钩子（addHooks，可选）

```json
{
  "schemaVersion": 1,
  "addHooks": [
    {
      "target": "/PhoneDialogueManager:AddMessage",
      "signature": "System.Void PhoneDialogueManager:AddMessage(System.String messageText, System.Boolean isLeft, PhoneDialogue dialogue)",
      "description": "来自 a11y-brief 的候选 tc-011"
    }
  ]
}
```

### 4.2 工作流

改 tuning.json 后按 `forge plan` → `forge generate` → `forge build` → `forge install --force` → 启动游戏 → `forge verify` 的顺序重跑；
不要对旧生成工程直接 `--reuse`（tuning 变了会报 `E_GENERATE_STALE`，这是预期的安全检查）。

## 5. 边界与未验证

- 运行期未实测（本适配器只在只读静态分析阶段；manual/auto 模式由后续运行期步骤验证）。
- 选项 Choice 的文本来源与回显时机未由 IL 证明。
- 文本入口的 string 参数是否与显示层一致（多语言/双层文本时），未做跨层配对。
- Harmony Postfix 的参数名/类型/顺序需与实际运行程序集一致；生成器会按证据为含字符串参数的钩子接线朗读，但仍以运行期日志 [Speech] 为准。
- profile 未显式配置 language，按 docs/14 默认 sc 分析；如需 tc/ja/en 请显式配置。
- 附加程序集只做同一套规则扫描；未确认它们是否随游戏实际加载。
- 本简报的控件、绑定、导航均为静态启发式结果；运行期是否可聚焦、是否真的朗读，仍需 manual 模式与真机 verify。

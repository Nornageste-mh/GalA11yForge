# AI / 人工协作简报（a11y-brief）

> 目的：让 AI 和人工用最少轮次完成微调。下面所有“可能”都带置信度与证据；
> 这是静态推断，不是“已经能朗读/能导航”的验收证据。
> 引擎：unity_mono 6000.0.49f1（64 位，检测置信度 95%）。

## 0. 一眼结论

- 正文候选：50 个（高 3 / 中 47 / 低 0）。
- 控件面：24 个控件、84 条绑定；导航建议 include 15 / review 8。
- 键盘占用：1 条绑定 / 1 个键；静态不可读 1 处（需要运行期探测）。
- 首选正文入口：tc-001 System.Void UIText::AnimateText(TMPro.TextMeshProUGUI targetText, System.String text, System.Single duration, UIText/CharaStatus charaStatus, System.Int32 Num)（95 分）。
- 先做：先用高置信正文入口跑一轮 plan/verify，再按 include 控件补导航。
- 顺序：先试 tc-001 作为 mainHook（Assembly-CSharp.dll!/UIText:AnimateText），失败再换下一个高置信候选。
- 顺序：导航优先补 ctl-001（OptionManager.CreditPageButtons，置信度 0.88）。
- 顺序：导航优先补 ctl-002（OptionManager.GoTitleButtons，置信度 0.88）。
- 顺序：导航优先补 ctl-003（OptionManager.Language_Buttons，置信度 0.88）。

## 1. 正文候选：可能被误判、可替代的入口

| Id | 类别 | 分数 | 证据置信度 | 调用者 | 签名 | 可能问题 |
|---|---|---|---|---|---|---|
| tc-001 | dialogue | 95 | A/high | 3 | `System.Void UIText::AnimateText(TMPro.TextMeshProUGUI targetText, System.String text, System.Single duration,…` | 规则证据较完整 |
| tc-002 | dialogue | 95 | A/high | 64 | `System.Void UIText::DOText(UIText/CharaStatus charaStatus)` | 规则证据较完整 |
| tc-003 | choice | 70 | A/high | 27 | `System.Void UIText::Choice(ChoiceAsset cs, System.Int32 hideMask)` | 更像选项回显，不一定是正文 |
| tc-006 | dialogue | 65 | B/medium | 2 | `System.Void UIText::PushButton(System.Boolean isSpace)` | 规则证据较完整 |
| tc-007 | choice | 65 | B/medium | 3 | `ChoiceAsset/QuadLang UIText::<Choice>g__Q|228_1(System.Int32 idx, UIText/<>c__DisplayClass228_0&)` | 更像选项回显，不一定是正文 |
| tc-008 | choice | 65 | B/medium | 1 | `System.Collections.IEnumerator UIText::ChoiceCo()` | 更像选项回显，不一定是正文 |
| tc-009 | choice | 65 | B/medium | 5 | `System.Collections.IEnumerator UIText::SetSelectionNextFrame(UnityEngine.GameObject go)` | 更像选项回显，不一定是正文 |
| tc-010 | choice | 65 | B/medium | 3 | `System.String UIText::<Choice>g__Loc|228_0(ChoiceAsset/QuadLang q, UIText/<>c__DisplayClass228_0&)` | 更像选项回显，不一定是正文 |
| tc-011 | dialogue | 65 | B/medium | 17 | `System.Void UIText::DisplayMessageBox()` | 规则证据较完整 |
| tc-012 | dialogue | 65 | B/medium | 4 | `System.Void UIText::UnDisplayMessageBox()` | 规则证据较完整 |
| tc-013 | dialogue | 65 | B/medium | 23 | `System.Void UIText::UnDisplayTalkBox()` | 规则证据较完整 |
| tc-014 | dialogue | 60 | B/medium | ? | `System.Boolean UIText::<TalkEnd101>b__321_0()` | 规则证据较完整 |
| tc-015 | dialogue | 60 | B/medium | ? | `System.Boolean UIText::<TalkEnd11>b__288_0()` | 规则证据较完整 |
| tc-016 | dialogue | 60 | B/medium | ? | `System.Boolean UIText::<TalkEnd12>b__289_0()` | 规则证据较完整 |
| tc-017 | dialogue | 60 | B/medium | ? | `System.Boolean UIText::<TalkEnd13>b__290_0()` | 规则证据较完整 |
| tc-018 | dialogue | 60 | B/medium | ? | `System.Boolean UIText::<TalkEnd1>b__287_0()` | 规则证据较完整 |
| tc-019 | dialogue | 60 | B/medium | ? | `System.Boolean UIText::<TalkEnd21>b__292_0()` | 规则证据较完整 |
| tc-020 | dialogue | 60 | B/medium | ? | `System.Boolean UIText::<TalkEnd22>b__293_0()` | 规则证据较完整 |
| tc-021 | dialogue | 60 | B/medium | ? | `System.Boolean UIText::<TalkEnd2>b__291_0()` | 规则证据较完整 |
| tc-022 | dialogue | 60 | B/medium | ? | `System.Boolean UIText::<TalkEnd31>b__295_0()` | 规则证据较完整 |

### 1.1 首选入口的完整签名（可直接用于 tuning.addHooks.signature）

- tc-001：`System.Void UIText::AnimateText(TMPro.TextMeshProUGUI targetText, System.String text, System.Single duration, UIText/CharaStatus charaStatus, System.Int32 Num)`
- tc-002：`System.Void UIText::DOText(UIText/CharaStatus charaStatus)`
- tc-003：`System.Void UIText::Choice(ChoiceAsset cs, System.Int32 hideMask)`
- tc-006：`System.Void UIText::PushButton(System.Boolean isSpace)`
- tc-007：`ChoiceAsset/QuadLang UIText::<Choice>g__Q|228_1(System.Int32 idx, UIText/<>c__DisplayClass228_0&)`

### 1.2 为什么这些候选可能不是真正文

- 分数高只代表“像正文”，不代表运行期一定被调用；看“调用者”列和 unverified 清单。
- 调用者为 0 的候选可能是死代码、教程残留或 UI 文案，优先人工确认。
- 多个候选共享同一类型/字段时，通常只有一个是真的每句入口，其余是刷新/收尾方法；优先选带 string 参数且写入动态文本的那个。

## 2. 控件面：按钮、开关、滑条与绑定关系

| Id | 控件 | 类别 | 标签字段 | 事件处理器 | 置信度 | 建议 |
|---|---|---|---|---|---|---|
| ctl-001 | OptionManager.CreditPageButtons | button | Tab_Texts | GoToBackPage<br>GoToNextPage | 0.88 | include |
| ctl-002 | OptionManager.GoTitleButtons | button | Tab_Texts | DoGoToTitle<br>DoNotGoToTitle | 0.88 | include |
| ctl-003 | OptionManager.Language_Buttons | button | Tab_Texts | <SetFunction>b__94_0<br><SetFunction>b__94_1<br><SetFunction>b__94_2<br><SetFunction>b__94_3 | 0.88 | include |
| ctl-004 | OptionManager.QuitButtons | button | Tab_Texts | DoQuit<br>DoNotQuit | 0.88 | include |
| ctl-005 | OptionManager.Resolution_Buttons | button | Tab_Texts | <SetFunction>b__94_4<br><SetFunction>b__94_5<br><SetFunction>b__94_6<br><SetFunction>b__94_7 | 0.88 | include |
| ctl-006 | OptionManager.TextSpeeds_Buttons | button | Tab_Texts | TextSpeedSlow<br>TextSpeedNormal<br>TextSpeedFast<br>TextSpeedVeryFast | 0.88 | include |
| ctl-007 | OptionManager.UnderBarButton | button | Tab_Texts | Close<br>OpenConfirmGoToTitle | 0.88 | include |
| ctl-008 | OptionManager.Vib_Buttons | button | Tab_Texts | VibOn<br>VibOff | 0.88 | include |
| ctl-009 | OptionManager.WindowSize_Buttons | button | Tab_Texts | PushFullScreen | 0.88 | include |
| ctl-010 | OptionManager.tab_Buttons | button | Tab_Texts | ChangeOptionA<br>ChangeOptionB<br>ChangeOptionC<br>ChangeOptionD | 0.88 | include |
| ctl-011 | ButtonHighlightMover.buttons | button | labels | <OnEnable>b__21_0<br><OnEnable>b__21_1<br><OnEnable>b__21_2<br><OnEnable>b__21_3 | 0.85 | include |
| ctl-012 | OptionManager.BGMVolumeSlider | slider | Tab_Texts | BGMSlide | 0.83 | review |
| ctl-013 | OptionManager.MasterVolumeSlider | slider | Tab_Texts | MasterSlide | 0.83 | review |
| ctl-014 | OptionManager.SEVolumeSlider | slider | Tab_Texts | SESlide | 0.83 | review |
| ctl-015 | OptionManager.VOICEVolumeSlider | slider | Tab_Texts | VOICESlide | 0.83 | review |
| ctl-016 | GalleryManager.BGMButtons | button | BGM_Texts | <Awake>b__40_8<br><Awake>b__40_9<br><Awake>b__40_10<br><Awake>b__40_11 | 0.78 | include |
| ctl-017 | GalleryManager.CGButtons | button | BGM_Texts | <Awake>b__40_0<br><Awake>b__40_1<br><Awake>b__40_2<br><Awake>b__40_3 | 0.78 | include |
| ctl-018 | GalleryManager.CGDisplayButton | button | BGM_Texts | <SetAndStartDisplayCGs>b__0 | 0.78 | include |
| ctl-019 | GalleryManager.CloseButton | button | BGM_Texts | Close | 0.78 | include |
| ctl-020 | HomeController.TitleButtons | button | （未找到） | PushStart<br>PushOption<br>PushGallery<br>PushQuitPanel | 0.60 | review |

### 2.1 绑定关系（控件 ↔ 标签/处理器/同组控件）

| 从 | 到 | 关系 | 置信度 | 说明 |
|---|---|---|---|---|
| ctl-001 | label:OptionManager.Tab_Texts | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-001 | handler:OptionManager.GoToBackPage | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-001 | handler:OptionManager.GoToNextPage | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-002 | label:OptionManager.Tab_Texts | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-002 | handler:OptionManager.DoGoToTitle | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-002 | handler:OptionManager.DoNotGoToTitle | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-003 | label:OptionManager.Tab_Texts | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-003 | handler:OptionManager.<SetFunction>b__94_0 | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-003 | handler:OptionManager.<SetFunction>b__94_1 | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-003 | handler:OptionManager.<SetFunction>b__94_2 | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-003 | handler:OptionManager.<SetFunction>b__94_3 | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-004 | label:OptionManager.Tab_Texts | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-004 | handler:OptionManager.DoQuit | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-004 | handler:OptionManager.DoNotQuit | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-005 | label:OptionManager.Tab_Texts | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-005 | handler:OptionManager.<SetFunction>b__94_4 | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-005 | handler:OptionManager.<SetFunction>b__94_5 | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-005 | handler:OptionManager.<SetFunction>b__94_6 | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-005 | handler:OptionManager.<SetFunction>b__94_7 | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-006 | label:OptionManager.Tab_Texts | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-006 | handler:OptionManager.TextSpeedSlow | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-006 | handler:OptionManager.TextSpeedNormal | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-006 | handler:OptionManager.TextSpeedFast | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-006 | handler:OptionManager.TextSpeedVeryFast | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-007 | label:OptionManager.Tab_Texts | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-007 | handler:OptionManager.Close | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-007 | handler:OptionManager.OpenConfirmGoToTitle | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-008 | label:OptionManager.Tab_Texts | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-008 | handler:OptionManager.VibOn | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-008 | handler:OptionManager.VibOff | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-009 | label:OptionManager.Tab_Texts | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-009 | handler:OptionManager.PushFullScreen | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-010 | label:OptionManager.Tab_Texts | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-010 | handler:OptionManager.ChangeOptionA | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-010 | handler:OptionManager.ChangeOptionB | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-010 | handler:OptionManager.ChangeOptionC | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-010 | handler:OptionManager.ChangeOptionD | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-011 | label:ButtonHighlightMover.labels | label | 0.90 | 控件可读文本很可能来自同类型文本字段。 |
| ctl-011 | handler:ButtonHighlightMover.<OnEnable>b__21_0 | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |
| ctl-011 | handler:ButtonHighlightMover.<OnEnable>b__21_1 | handler | 0.70 | IL 静态推断的事件处理方法；运行期复核。 |

边界：
- 共识别 24 个控件字段（上限 40）；kind=selectable 只是可聚焦基类，证据最弱。
- 事件处理器来自 IL 启发式（控件字段之后最近的 ldftn/ldvirtftn），可能误吸收同方法内其它委托；运行期用 manual 模式复核。
- 未推断 Unity Navigation（Selectable.navigation）链：它是运行期序列化数据，静态程序集里通常不可见。
- 导航建议只表示“值得先暴露给读屏”的候选，不代表已经能朗读或能导航；生成补丁后仍需 verify/真机确认。

## 2.5 键盘占用：游戏已经绑定了哪些键

| 键 | 动作 | 来源 | 证据 | 置信度 | 说明 |
|---|---|---|---|---|---|
| Escape | unknown | il-keycode | 5omeday_Data/Managed/Assembly-CSharp.dll | 0.45 | IL 常量推断：System.Void InitMovieController::Update() 调用 UnityEngine.Input.GetKeyDown(KeyCode 27)；只证明代码里写死了这个键，不保证该分支运行期可达。 |

占用键：Escape

### 2.5.1 静态不可读（需运行期探测或人工确认）

- Input System（Unity.InputSystem.dll 存在，工程 *.inputactions 不可读）：发布版游戏通常只保留编译后的 Input System 配置；本次未找到可读的 *.inputactions，静态无法恢复 action→按键映射。；建议：runtime-probe

边界：
- 程序集 IL 里发现 1 处 Input.GetKey*(KeyCode 常量) 调用点（低置信度，仅证明代码引用该键）。
- 键盘面为静态推断：只读扫描 InputManager.asset、*.inputactions 与程序集 IL 常量；不证明运行期按键真的生效。
- Unity 没有引擎级默认键盘绑定，EngineDefaults 留空；键位来自工程 InputManager、Input System 或第三方输入系统。
- Input.GetKey 的字符串重载（如 GetKey("space")）不按字符串恢复，静态扫描可能漏报；此边界需运行期探测补齐。
- KeyboardOnlyEvidence 保持 false：静态证据不足以证明“仅键盘可完成”。
- 未找到可读的 ProjectSettings/InputManager.asset：发布版游戏通常只带编译后的输入配置；键位可能来自 Input System、Rewired 或自定义输入，需运行期探测。

## 3. 导航建议：先补哪个控件

| 控件 | 建议 | 置信度 | 理由 |
|---|---|---|---|
| ctl-001（OptionManager.CreditPageButtons） | include | 0.88 | button；找到标签字段 Tab_Texts；有事件处理器 GoToBackPage、GoToNextPage；静态推断，运行期需复核。 |
| ctl-002（OptionManager.GoTitleButtons） | include | 0.88 | button；找到标签字段 Tab_Texts；有事件处理器 DoGoToTitle、DoNotGoToTitle；静态推断，运行期需复核。 |
| ctl-003（OptionManager.Language_Buttons） | include | 0.88 | button；找到标签字段 Tab_Texts；有事件处理器 <SetFunction>b__94_0、<SetFunction>b__94_1、<SetFunction>b__94_2、<SetFunction>b__94_3；静态推断，运行期需复核。 |
| ctl-004（OptionManager.QuitButtons） | include | 0.88 | button；找到标签字段 Tab_Texts；有事件处理器 DoQuit、DoNotQuit；静态推断，运行期需复核。 |
| ctl-005（OptionManager.Resolution_Buttons） | include | 0.88 | button；找到标签字段 Tab_Texts；有事件处理器 <SetFunction>b__94_4、<SetFunction>b__94_5、<SetFunction>b__94_6、<SetFunction>b__94_7；静态推断，运行期需复核。 |
| ctl-006（OptionManager.TextSpeeds_Buttons） | include | 0.88 | button；找到标签字段 Tab_Texts；有事件处理器 TextSpeedSlow、TextSpeedNormal、TextSpeedFast、TextSpeedVeryFast；静态推断，运行期需复核。 |
| ctl-007（OptionManager.UnderBarButton） | include | 0.88 | button；找到标签字段 Tab_Texts；有事件处理器 Close、OpenConfirmGoToTitle；静态推断，运行期需复核。 |
| ctl-008（OptionManager.Vib_Buttons） | include | 0.88 | button；找到标签字段 Tab_Texts；有事件处理器 VibOn、VibOff；静态推断，运行期需复核。 |
| ctl-009（OptionManager.WindowSize_Buttons） | include | 0.88 | button；找到标签字段 Tab_Texts；有事件处理器 PushFullScreen；静态推断，运行期需复核。 |
| ctl-010（OptionManager.tab_Buttons） | include | 0.88 | button；找到标签字段 Tab_Texts；有事件处理器 ChangeOptionA、ChangeOptionB、ChangeOptionC、ChangeOptionD；静态推断，运行期需复核。 |
| ctl-011（ButtonHighlightMover.buttons） | include | 0.85 | button；找到标签字段 labels；有事件处理器 <OnEnable>b__21_0、<OnEnable>b__21_1、<OnEnable>b__21_2、<OnEnable>b__21_3；静态推断，运行期需复核。 |
| ctl-012（OptionManager.BGMVolumeSlider） | review | 0.83 | 找到标签字段 Tab_Texts；有事件处理器 BGMSlide；静态推断，运行期需复核。 |
| ctl-013（OptionManager.MasterVolumeSlider） | review | 0.83 | 找到标签字段 Tab_Texts；有事件处理器 MasterSlide；静态推断，运行期需复核。 |
| ctl-014（OptionManager.SEVolumeSlider） | review | 0.83 | 找到标签字段 Tab_Texts；有事件处理器 SESlide；静态推断，运行期需复核。 |
| ctl-015（OptionManager.VOICEVolumeSlider） | review | 0.83 | 找到标签字段 Tab_Texts；有事件处理器 VOICESlide；静态推断，运行期需复核。 |
| ctl-016（GalleryManager.BGMButtons） | include | 0.78 | button；找到标签字段 BGM_Texts；有事件处理器 <Awake>b__40_8、<Awake>b__40_9、<Awake>b__40_10、<Awake>b__40_11；静态推断，运行期需复核。 |
| ctl-017（GalleryManager.CGButtons） | include | 0.78 | button；找到标签字段 BGM_Texts；有事件处理器 <Awake>b__40_0、<Awake>b__40_1、<Awake>b__40_2、<Awake>b__40_3；静态推断，运行期需复核。 |
| ctl-018（GalleryManager.CGDisplayButton） | include | 0.78 | button；找到标签字段 BGM_Texts；有事件处理器 <SetAndStartDisplayCGs>b__0；静态推断，运行期需复核。 |
| ctl-019（GalleryManager.CloseButton） | include | 0.78 | button；找到标签字段 BGM_Texts；有事件处理器 Close；静态推断，运行期需复核。 |
| ctl-020（HomeController.TitleButtons） | review | 0.60 | button；有事件处理器 PushStart、PushOption、PushGallery、PushQuitPanel；静态推断，运行期需复核。 |

include=建议纳入导航；review=需要人工/真机确认；record=仅记录，暂不建议投入。

## 4. 给 AI 的可粘贴动作

### 4.1 指定主钩子（games/<slug>/tuning.json）

如果默认主钩子读不到正文，可以优先试 tc-001。先 `forge plan` 确认 plan.json 的 patchPoints 里存在该 target，再粘：

```json
{
  "schemaVersion": 1,
  "mainHook": { "target": "Assembly-CSharp.dll!/UIText:AnimateText" }
}
```

### 4.2 追加一个钩子（addHooks，可选）

```json
{
  "schemaVersion": 1,
  "addHooks": [
    {
      "target": "/UIText:AnimateText",
      "signature": "System.Void UIText:AnimateText(TMPro.TextMeshProUGUI targetText, System.String text, System.Single duration, UIText/CharaStatus charaStatus, System.Int32 Num)",
      "description": "来自 a11y-brief 的候选 tc-001"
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

// 本文件由 Gal 无障碍辅助 Demo 快速生成工具（GalA11y Demo）生成，生成器版本 0.2.92.0。
// 作用：通用控件导航 + 悬停揭示选项捕获 + 非标准指针/世界空间按钮交互 + 整屏朗读。
// 平台纪律：所有播报统一经 Repeat.Say，不直接调 Speech.Speak；不引用 Assembly-CSharp。
using System;
using System.Collections.Generic;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace GalA11y.ForgeGolden
{
    internal static class UniversalNav
    {
        private enum EntryKind
        {
            Selectable = 0,
            PointerUi = 1,
            WorldTrigger = 2,
        }

        private sealed class NavEntry
        {
            internal GameObject Target;
            internal Selectable Selectable;
            internal EntryKind Kind;
            internal bool HasMouseEnter;
            internal bool HasMouseDown;
            internal int CanvasOrder;
            internal float ScreenY;
            internal float ScreenX;
            internal string Role;
        }

        private static bool _enabled = true;
        private static bool _passiveFocusEnabled = true;
        private static bool _hoverRevealEnabled = true;
        private static Hotkey.Spec _navToggleKey;
        private static bool _navToggleReady;
        private static Hotkey.Spec _hoverReadKey;
        private static bool _hoverReadReady;
        private static Hotkey.Spec _readScreenKey;
        private static bool _readScreenReady;

        private static bool _active;
        private static readonly List<NavEntry> Entries = new List<NavEntry>();
        private static int _index;
        private static GameObject _lastHovered;
        private static bool _lastHoveredWasWorld;
        private static GameObject _lastPassiveSelected;
        private static int _lastSceneHandle = int.MinValue;

        // 悬停揭示探测状态机：聚焦新控件后拍一次悬停前文本快照，在 +0.08s 与 +0.25s 比对新增/变化文本
        private static Dictionary<int, string> _preHoverSnapshot;
        private static GameObject _hoverProbeTarget;
        private static string _hoverProbeBaseLabel = string.Empty;
        private static int _hoverProbeIndex;
        private static int _hoverProbeTotal;
        private static float _hoverProbeDue1;
        private static float _hoverProbeDue2;
        private static int _hoverProbeStage;
        private static readonly HashSet<string> _hoverProbeSpoken = new HashSet<string>(StringComparer.Ordinal);

        // 反射缓存（Physics2D / Physics 可能在部分游戏被裁剪，故不静态引用）
        private static bool _colliderTypesLoaded;
        private static Type _collider2DType;
        private static Type _collider3DType;
        private static readonly Dictionary<Type, (bool enter, bool down)> MouseMethodCache =
            new Dictionary<Type, (bool enter, bool down)>();

        internal static bool Active => _active;

        internal static void Configure(BepInEx.Configuration.ConfigFile config)
        {
            var enabledCfg = config.Bind("导航", "启用通用控件导航", true,
                "开启后可用 F2 扫描并键盘导航界面按钮、非标准指针选项与世界空间触发器。");
            var passiveCfg = config.Bind("导航", "跟随游戏自带焦点", true,
                "非导航模式下，游戏自己的方向键/手柄切换 EventSystem 焦点时自动朗读控件名与悬停内容。");
            var hoverCfg = config.Bind("导航", "悬停揭示选项内容", true,
                "聚焦按钮/选项时自动发送 PointerEnter/OnMouseEnter，捕捉并朗读悬停后才显现的提示或选项说明。");
            var toggleKey = config.Bind("快捷键", "控件导航开关", "F2",
                "扫描当前界面可交互控件并进入/退出键盘导航；留空表示已因冲突跳过。");
            var hoverKey = config.Bind("快捷键", "朗读悬停提示", "F3",
                "对当前焦点控件重新触发悬停并朗读悬停揭示内容；留空表示已因冲突跳过。");
            var screenKey = config.Bind("快捷键", "朗读整屏文本", "F4",
                "按顺序朗读当前画面上所有可见文本及可操作控件数；留空表示已因冲突跳过。");

            _enabled = enabledCfg.Value;
            _passiveFocusEnabled = passiveCfg.Value;
            _hoverRevealEnabled = hoverCfg.Value;

            _navToggleReady = !string.IsNullOrWhiteSpace(toggleKey.Value) && Hotkey.Parse(toggleKey.Value, out _navToggleKey, out _);
            _hoverReadReady = !string.IsNullOrWhiteSpace(hoverKey.Value) && Hotkey.Parse(hoverKey.Value, out _hoverReadKey, out _);
            _readScreenReady = !string.IsNullOrWhiteSpace(screenKey.Value) && Hotkey.Parse(screenKey.Value, out _readScreenKey, out _);

            A11yHost.Diag("[Nav] 通用控件导航：" + (_enabled ? "开" : "关")
                + "，悬停揭示：" + (_hoverRevealEnabled ? "开" : "关")
                + "，热键=" + toggleKey.Value + "/" + hoverKey.Value + "/" + screenKey.Value);
        }

        internal static void Update()
        {
            if (!_enabled)
            {
                return;
            }

            CheckSceneChange();
            TickHoverProbe();

            if (_readScreenReady && Hotkey.Down(_readScreenKey))
            {
                ReadFullScreen();
                return;
            }

            if (_hoverReadReady && Hotkey.Down(_hoverReadKey))
            {
                RehoverCurrent();
                return;
            }

            if (_navToggleReady && Hotkey.Down(_navToggleKey))
            {
                if (_active)
                {
                    Exit(announce: true);
                }
                else
                {
                    Enter();
                }

                return;
            }

            if (_active)
            {
                TickActiveNavigation();
            }
            else if (_passiveFocusEnabled)
            {
                TickPassiveFocus();
            }
        }

        private static void CheckSceneChange()
        {
            try
            {
                var handle = SceneManager.GetActiveScene().handle;
                if (_lastSceneHandle != int.MinValue && handle != _lastSceneHandle)
                {
                    if (_active)
                    {
                        Exit(announce: false);
                    }

                    CancelHoverProbe();
                    _lastPassiveSelected = null;
                    _lastHovered = null;
                    KeyEdge.Reset();
                }

                _lastSceneHandle = handle;
            }
            catch
            {
                // 忽略场景句柄读取异常
            }
        }

        private static void Enter()
        {
            ScanControls(Entries);
            if (Entries.Count == 0)
            {
                Repeat.Say("当前界面没有找到可交互的控件。", true);
                return;
            }

            // 清掉 EventSystem 选中态，避免 StandaloneInputModule 在按回车/空格时与 UniversalNav 重复触发 onClick
            ClearEventSystemSelection();
            _active = true;
            _index = 0;
            FocusCurrent(prefix: "控件导航，共 " + Entries.Count + " 项。");
        }

        internal static void Exit(bool announce)
        {
            SendPointerExitIfNeeded();
            CancelHoverProbe();
            _active = false;
            Entries.Clear();
            _index = 0;
            if (announce)
            {
                Repeat.Say("已退出控件导航。", true);
            }
        }

        private static void TickActiveNavigation()
        {
            if (KeyEdge.Pressed(KeyCode.Escape))
            {
                if (TryUnfocusActiveInputField())
                {
                    Repeat.Say("已退出输入框编辑。", true);
                    return;
                }

                Exit(announce: true);
                return;
            }

            if (Entries.Count == 0)
            {
                Exit(announce: false);
                return;
            }

            // 当前项已被销毁或隐藏时自动重扫一次
            if (_index < 0 || _index >= Entries.Count || !IsEntryStillAlive(Entries[_index]))
            {
                ScanControls(Entries);
                if (Entries.Count == 0)
                {
                    Exit(announce: false);
                    return;
                }

                _index = Mathf.Clamp(_index, 0, Entries.Count - 1);
                FocusCurrent(prefix: "界面已更新，共 " + Entries.Count + " 项。");
                return;
            }

            // 用户正在输入框里打字时，只响应 Esc 与 Tab，不抢占方向键/空格/回车
            if (IsTypingInInputField())
            {
                if (KeyEdge.Pressed(KeyCode.Tab))
                {
                    TryUnfocusActiveInputField();
                    var tabShift = IsKeyHeldSafe(KeyCode.LeftShift) || IsKeyHeldSafe(KeyCode.RightShift);
                    Move(tabShift ? -1 : 1);
                }

                return;
            }

            var shift = IsKeyHeldSafe(KeyCode.LeftShift) || IsKeyHeldSafe(KeyCode.RightShift);
            var tabPressed = KeyEdge.Pressed(KeyCode.Tab);
            if (KeyEdge.Pressed(KeyCode.DownArrow) || (tabPressed && !shift))
            {
                Move(1);
                return;
            }

            if (KeyEdge.Pressed(KeyCode.UpArrow) || (tabPressed && shift))
            {
                Move(-1);
                return;
            }

            if (KeyEdge.Pressed(KeyCode.Home))
            {
                _index = 0;
                FocusCurrent(prefix: string.Empty);
                return;
            }

            if (KeyEdge.Pressed(KeyCode.End))
            {
                _index = Entries.Count - 1;
                FocusCurrent(prefix: string.Empty);
                return;
            }

            var current = Entries[_index];
            if (KeyEdge.Pressed(KeyCode.LeftArrow))
            {
                if (!TryAdjustSlider(current, -0.05f))
                {
                    Move(-1);
                }

                return;
            }

            if (KeyEdge.Pressed(KeyCode.RightArrow))
            {
                if (!TryAdjustSlider(current, 0.05f))
                {
                    Move(1);
                }

                return;
            }

            if (KeyEdge.Pressed(KeyCode.Return) || KeyEdge.Pressed(KeyCode.KeypadEnter) || KeyEdge.Pressed(KeyCode.Space))
            {
                ActivateCurrent();
            }
        }

        private static void Move(int delta)
        {
            if (Entries.Count == 0)
            {
                return;
            }

            var wrapped = string.Empty;
            var next = _index + delta;
            if (next >= Entries.Count)
            {
                next = 0;
                wrapped = "已回到第 1 项。";
            }
            else if (next < 0)
            {
                next = Entries.Count - 1;
                wrapped = "已跳到最后一项。";
            }

            _index = next;
            FocusCurrent(prefix: wrapped);
        }

        private static void FocusCurrent(string prefix)
        {
            if (_index < 0 || _index >= Entries.Count)
            {
                return;
            }

            var entry = Entries[_index];
            if (!IsEntryStillAlive(entry))
            {
                return;
            }

            SendPointerExitIfNeeded();

            // 1) 悬停前拍可见文本快照（用于精准捕获悬停后新显现的选项说明/Tooltip）
            Dictionary<int, string> preSnapshot = null;
            if (_hoverRevealEnabled)
            {
                preSnapshot = SpeechGate.SnapshotVisibleTexts();
            }

            // 2) 不把 Button/Toggle 设成 EventSystem.currentSelectedGameObject（否则按回车/空格会被 StandaloneInputModule 重复触发）；
            //    改由 PointerEnter / OnMouseEnter 提供视觉高亮与悬停提示。
            ClearEventSystemSelection();

            if (_hoverRevealEnabled)
            {
                SendPointerEnter(entry);
            }

            // 3) 收集控件自身标签并立即播报
            var label = ExtractControlLabel(entry);
            var ordinal = "第 " + (_index + 1) + "/" + Entries.Count + " 项";
            string announcement;
            if (!string.IsNullOrEmpty(label))
            {
                announcement = prefix + entry.Role + "：" + label + "，" + ordinal;
            }
            else
            {
                announcement = prefix + "未命名" + entry.Role + "，" + ordinal
                    + (_hoverRevealEnabled ? "，正在读取悬停提示" : string.Empty);
            }

            A11yHost.Diag("[Nav] 聚焦 " + announcement + " (" + entry.Target.name + ")");
            Repeat.Say(announcement, true);

            // 4) 启动两阶段悬停揭示比对（+80ms 与 +250ms）
            if (_hoverRevealEnabled && preSnapshot != null)
            {
                ScheduleHoverProbe(entry.Target, label, _index + 1, Entries.Count, preSnapshot);
            }
        }

        private static void RehoverCurrent()
        {
            GameObject target = null;
            var isWorld = false;
            var baseLabel = string.Empty;
            var idx = 0;
            var total = 0;

            if (_active && _index >= 0 && _index < Entries.Count && IsEntryStillAlive(Entries[_index]))
            {
                var entry = Entries[_index];
                target = entry.Target;
                isWorld = entry.HasMouseEnter;
                baseLabel = ExtractControlLabel(entry);
                idx = _index + 1;
                total = Entries.Count;
            }
            else
            {
                var es = EventSystem.current;
                if (es != null && es.currentSelectedGameObject != null)
                {
                    target = es.currentSelectedGameObject;
                    baseLabel = ReadHierarchyTexts(target);
                }
            }

            if (target == null)
            {
                Repeat.Say("当前没有聚焦控件，请先按 F2 进入控件导航。", true);
                return;
            }

            var preSnapshot = SpeechGate.SnapshotVisibleTexts();
            SendPointerExitIfNeeded();
            SendPointerEnterRaw(target, isWorld);
            ScheduleHoverProbe(target, baseLabel, idx, total, preSnapshot);
            if (!string.IsNullOrEmpty(baseLabel))
            {
                Repeat.Say("重新悬停：" + baseLabel, true);
            }
        }

        private static void ActivateCurrent()
        {
            if (_index < 0 || _index >= Entries.Count)
            {
                return;
            }

            var entry = Entries[_index];
            if (!IsEntryStillAlive(entry))
            {
                return;
            }

            var label = ExtractControlLabel(entry);
            A11yHost.Diag("[Nav] 激活 " + entry.Target.name + " (" + entry.Kind + ")");

            try
            {
                if (entry.Selectable is TMP_InputField tmpInput)
                {
                    tmpInput.Select();
                    tmpInput.ActivateInputField();
                    Repeat.Say("已聚焦输入框，请直接输入，按 Esc 退出。", true);
                    return;
                }

                if (entry.Selectable is InputField uiInput)
                {
                    uiInput.Select();
                    uiInput.ActivateInputField();
                    Repeat.Say("已聚焦输入框，请直接输入，按 Esc 退出。", true);
                    return;
                }

                if (entry.Selectable is Toggle toggle)
                {
                    toggle.isOn = !toggle.isOn;
                    Repeat.Say((string.IsNullOrEmpty(label) ? "开关" : label) + (toggle.isOn ? "，已开启" : "，已关闭"), true);
                    return;
                }

                if (entry.Selectable is Button button)
                {
                    button.onClick.Invoke();
                    if (!string.IsNullOrEmpty(label))
                    {
                        SpeechGate.RegisterChoiceEcho(label);
                        Repeat.Say("已点击：" + label, true);
                    }
                    else
                    {
                        Repeat.Say("已点击。", true);
                    }

                    return;
                }

                if (entry.Kind == EntryKind.WorldTrigger)
                {
                    if (entry.HasMouseDown)
                    {
                        entry.Target.SendMessage("OnMouseDown", SendMessageOptions.DontRequireReceiver);
                        entry.Target.SendMessage("OnMouseUpAsButton", SendMessageOptions.DontRequireReceiver);
                    }
                    else
                    {
                        SendPointerClick(entry.Target);
                    }

                    Repeat.Say(string.IsNullOrEmpty(label) ? "已触发交互物体。" : "已触发：" + label, true);
                    return;
                }

                // 非 Button 的 IPointerClickHandler / EventTrigger（如 CustomVertexButton、SisterVoiceBubble、TipItem）
                SendPointerClick(entry.Target);
                if (!string.IsNullOrEmpty(label))
                {
                    SpeechGate.RegisterChoiceEcho(label);
                    Repeat.Say("已选择：" + label, true);
                }
                else
                {
                    Repeat.Say("已点击。", true);
                }
            }
            catch (Exception ex)
            {
                A11yHost.Diag("[Nav] 激活失败：" + ex.Message);
                Repeat.Say("激活控件失败。", true);
            }
        }

        private static bool TryAdjustSlider(NavEntry entry, float deltaFraction)
        {
            var slider = entry.Selectable as Slider;
            if (slider == null)
            {
                return false;
            }

            var range = slider.maxValue - slider.minValue;
            if (range <= 0f)
            {
                return false;
            }

            var step = slider.wholeNumbers ? Mathf.Max(1f, Mathf.Round(range * Mathf.Abs(deltaFraction))) * Mathf.Sign(deltaFraction) : range * deltaFraction;
            slider.value = Mathf.Clamp(slider.value + step, slider.minValue, slider.maxValue);
            var pct = Mathf.RoundToInt(((slider.value - slider.minValue) / range) * 100f);
            var label = ExtractControlLabel(entry);
            Repeat.Say((string.IsNullOrEmpty(label) ? "滑杆" : label) + " " + pct + "%", true);
            return true;
        }

        private static void TickPassiveFocus()
        {
            EventSystem es;
            try
            {
                es = EventSystem.current;
            }
            catch
            {
                return;
            }

            if (es == null)
            {
                return;
            }

            var cur = es.currentSelectedGameObject;
            if (cur == _lastPassiveSelected)
            {
                return;
            }

            _lastPassiveSelected = cur;
            if (cur == null || !cur.activeInHierarchy)
            {
                return;
            }

            var label = ReadHierarchyTexts(cur);
            if (!string.IsNullOrEmpty(label))
            {
                Repeat.Say(label, true);
            }

            // 如果游戏自身键盘导航选中的控件没有文本或带悬停处理器，同样触发一次悬停揭示捕捉
            if (_hoverRevealEnabled && (string.IsNullOrEmpty(label) || HasPointerEnterHandler(cur)))
            {
                var preSnapshot = SpeechGate.SnapshotVisibleTexts();
                SendPointerExitIfNeeded();
                SendPointerEnterRaw(cur, isWorld: false);
                ScheduleHoverProbe(cur, label, 0, 0, preSnapshot);
            }
        }

        // ── 悬停揭示探测状态机 ──────────────────────────────────────────

        private static void ScheduleHoverProbe(
            GameObject target,
            string baseLabel,
            int index,
            int total,
            Dictionary<int, string> preSnapshot)
        {
            _preHoverSnapshot = preSnapshot;
            _hoverProbeTarget = target;
            _hoverProbeBaseLabel = baseLabel ?? string.Empty;
            _hoverProbeIndex = index;
            _hoverProbeTotal = total;
            var now = Time.realtimeSinceStartup;
            _hoverProbeDue1 = now + 0.08f;
            _hoverProbeDue2 = now + 0.25f;
            _hoverProbeStage = 1;
            _hoverProbeSpoken.Clear();
        }

        private static void CancelHoverProbe()
        {
            _preHoverSnapshot = null;
            _hoverProbeTarget = null;
            _hoverProbeStage = 0;
            _hoverProbeSpoken.Clear();
        }

        private static void TickHoverProbe()
        {
            if (_hoverProbeStage == 0 || _preHoverSnapshot == null)
            {
                return;
            }

            if (_hoverProbeTarget == null || !_hoverProbeTarget.activeInHierarchy)
            {
                CancelHoverProbe();
                return;
            }

            var now = Time.realtimeSinceStartup;
            if (_hoverProbeStage == 1 && now < _hoverProbeDue1)
            {
                return;
            }

            if (_hoverProbeStage == 2 && now < _hoverProbeDue2)
            {
                return;
            }

            var current = SpeechGate.SnapshotVisibleTexts();
            var revealed = new List<string>();
            foreach (var pair in current)
            {
                var text = pair.Value;
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                if (_preHoverSnapshot.TryGetValue(pair.Key, out var before)
                    && string.Equals(before, text, StringComparison.Ordinal))
                {
                    continue;
                }

                if (string.Equals(text, _hoverProbeBaseLabel, StringComparison.Ordinal))
                {
                    continue;
                }

                if (_hoverProbeSpoken.Add(text))
                {
                    revealed.Add(text);
                    SpeechGate.MarkHoverSpoken(pair.Key, text);
                }
            }

            if (revealed.Count > 0)
            {
                var joined = string.Join("；", revealed.ToArray());
                var speech = string.IsNullOrEmpty(_hoverProbeBaseLabel)
                    ? "悬停内容：" + joined + (_hoverProbeTotal > 0 ? "（第 " + _hoverProbeIndex + "/" + _hoverProbeTotal + " 项）" : string.Empty)
                    : "悬停提示：" + joined;
                A11yHost.Diag("[Nav:hover] " + speech);
                Repeat.Say(speech, interrupt: string.IsNullOrEmpty(_hoverProbeBaseLabel));
            }

            if (_hoverProbeStage == 1)
            {
                _hoverProbeStage = 2;
            }
            else
            {
                CancelHoverProbe();
            }
        }

        // ── 指针与世界触发器事件派发 ────────────────────────────────────

        private static void SendPointerEnter(NavEntry entry)
            => SendPointerEnterRaw(entry.Target, entry.HasMouseEnter);

        private static void SendPointerEnterRaw(GameObject target, bool isWorld)
        {
            if (target == null)
            {
                return;
            }

            try
            {
                var es = EventSystem.current;
                if (es != null)
                {
                    var data = BuildPointerEventData(es, target);
                    ExecuteEvents.ExecuteHierarchy(target, data, ExecuteEvents.pointerEnterHandler);
                }

                if (isWorld)
                {
                    target.SendMessage("OnMouseEnter", SendMessageOptions.DontRequireReceiver);
                }

                _lastHovered = target;
                _lastHoveredWasWorld = isWorld;
            }
            catch (Exception ex)
            {
                A11yHost.Diag("[Nav:hover] PointerEnter 异常：" + ex.Message);
            }
        }

        private static void SendPointerExitIfNeeded()
        {
            var prev = _lastHovered;
            var wasWorld = _lastHoveredWasWorld;
            _lastHovered = null;
            _lastHoveredWasWorld = false;
            if (prev == null)
            {
                return;
            }

            try
            {
                var es = EventSystem.current;
                if (es != null)
                {
                    var data = BuildPointerEventData(es, prev);
                    ExecuteEvents.ExecuteHierarchy(prev, data, ExecuteEvents.pointerExitHandler);
                }

                if (wasWorld)
                {
                    prev.SendMessage("OnMouseExit", SendMessageOptions.DontRequireReceiver);
                }
            }
            catch
            {
                // 忽略退出悬停异常
            }
        }

        private static void SendPointerClick(GameObject target)
        {
            var es = EventSystem.current;
            if (es == null || target == null)
            {
                return;
            }

            var data = BuildPointerEventData(es, target);
            ExecuteEvents.ExecuteHierarchy(target, data, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.ExecuteHierarchy(target, data, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.ExecuteHierarchy(target, data, ExecuteEvents.pointerClickHandler);
        }

        private static PointerEventData BuildPointerEventData(EventSystem es, GameObject target)
        {
            var data = new PointerEventData(es)
            {
                button = PointerEventData.InputButton.Left,
                clickCount = 1,
                pointerEnter = target,
                pointerPress = target,
            };

            if (TryGetScreenPoint(target, out var pt))
            {
                data.position = pt;
                data.pressPosition = pt;
            }

            return data;
        }

        // ── 3 层控件扫描与排序 ──────────────────────────────────────────

        private static void ScanControls(List<NavEntry> destination)
        {
            destination.Clear();
            var seen = new HashSet<int>();

            // Tier 1：标准 uGUI Selectable
            try
            {
                var selectables = UnityEngine.Object.FindObjectsOfType<Selectable>();
                foreach (var sel in selectables)
                {
                    if (sel == null || !sel.IsActive() || !sel.IsInteractable())
                    {
                        continue;
                    }

                    var go = sel.gameObject;
                    if (!IsUiObjectVisibleAndInteractive(go))
                    {
                        continue;
                    }

                    if (!seen.Add(go.GetInstanceID()))
                    {
                        continue;
                    }

                    destination.Add(BuildEntry(go, sel, EntryKind.Selectable, hasMouseEnter: false, hasMouseDown: false));
                }
            }
            catch (Exception ex)
            {
                A11yHost.Diag("[Nav] 扫描 Selectable 异常：" + ex.Message);
            }

            // Tier 2 & Tier 3：非 Selectable 的指针交互控件 & 世界空间悬停/点击触发器
            EnsureColliderTypesLoaded();
            try
            {
                var behaviours = UnityEngine.Object.FindObjectsOfType<MonoBehaviour>();
                foreach (var mb in behaviours)
                {
                    if (mb == null || !mb.enabled || !mb.gameObject.activeInHierarchy)
                    {
                        continue;
                    }

                    var go = mb.gameObject;
                    if (seen.Contains(go.GetInstanceID()))
                    {
                        continue;
                    }

                    var isPointerUi = mb is IPointerClickHandler || mb is IPointerEnterHandler || mb is EventTrigger;
                    if (isPointerUi && go.GetComponent<RectTransform>() != null && IsUiObjectVisibleAndInteractive(go))
                    {
                        if (seen.Add(go.GetInstanceID()))
                        {
                            destination.Add(BuildEntry(go, null, EntryKind.PointerUi, hasMouseEnter: false, hasMouseDown: false));
                        }

                        continue;
                    }

                    var (hasEnter, hasDown) = InspectMouseMethods(mb.GetType());
                    if ((hasEnter || hasDown) && HasActiveCollider(go))
                    {
                        if (seen.Add(go.GetInstanceID()))
                        {
                            destination.Add(BuildEntry(go, null, EntryKind.WorldTrigger, hasEnter, hasDown));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                A11yHost.Diag("[Nav] 扫描扩展控件异常：" + ex.Message);
            }

            // 按最上层 Canvas 优先，其次屏幕从上到下、从左到右稳定排序
            destination.Sort(static (a, b) =>
            {
                var order = b.CanvasOrder.CompareTo(a.CanvasOrder);
                if (order != 0)
                {
                    return order;
                }

                var y = b.ScreenY.CompareTo(a.ScreenY);
                if (Mathf.Abs(a.ScreenY - b.ScreenY) > 12f && y != 0)
                {
                    return y;
                }

                return a.ScreenX.CompareTo(b.ScreenX);
            });
        }

        private static NavEntry BuildEntry(GameObject go, Selectable sel, EntryKind kind, bool hasMouseEnter, bool hasMouseDown)
        {
            var canvasOrder = 0;
            var canvas = go.GetComponentInParent<Canvas>();
            if (canvas != null)
            {
                canvasOrder = canvas.sortingOrder;
            }

            TryGetScreenPoint(go, out var pt);
            return new NavEntry
            {
                Target = go,
                Selectable = sel,
                Kind = kind,
                HasMouseEnter = hasMouseEnter,
                HasMouseDown = hasMouseDown,
                CanvasOrder = canvasOrder,
                ScreenX = pt.x,
                ScreenY = pt.y,
                Role = DescribeRole(sel, kind),
            };
        }

        private static string DescribeRole(Selectable sel, EntryKind kind)
        {
            if (sel is Button) { return "按钮"; }
            if (sel is Toggle) { return "开关"; }
            if (sel is Slider) { return "滑杆"; }
            if (sel is Dropdown || sel is TMP_Dropdown) { return "下拉框"; }
            if (sel is InputField || sel is TMP_InputField) { return "输入框"; }
            if (kind == EntryKind.PointerUi) { return "交互项"; }
            if (kind == EntryKind.WorldTrigger) { return "场景热点"; }
            return "控件";
        }

        private static string ExtractControlLabel(NavEntry entry)
        {
            var text = ReadHierarchyTexts(entry.Target);
            if (entry.Selectable is Toggle toggle)
            {
                var state = toggle.isOn ? "（开）" : "（关）";
                return string.IsNullOrEmpty(text) ? state : text + state;
            }

            if (entry.Selectable is Slider slider)
            {
                var range = slider.maxValue - slider.minValue;
                var pct = range > 0f ? Mathf.RoundToInt(((slider.value - slider.minValue) / range) * 100f) : 0;
                return string.IsNullOrEmpty(text) ? pct + "%" : text + " " + pct + "%";
            }

            if (entry.Selectable is TMP_Dropdown tmpDrop && tmpDrop.captionText != null && !string.IsNullOrEmpty(tmpDrop.captionText.text))
            {
                return SpeechGate.StripRichText(tmpDrop.captionText.text).Trim();
            }

            if (entry.Selectable is Dropdown drop && drop.captionText != null && !string.IsNullOrEmpty(drop.captionText.text))
            {
                return SpeechGate.StripRichText(drop.captionText.text).Trim();
            }

            return text;
        }

        private static string ReadHierarchyTexts(GameObject go)
        {
            if (go == null)
            {
                return string.Empty;
            }

            var parts = new List<string>();
            try
            {
                var tmps = go.GetComponentsInChildren<TMP_Text>(includeInactive: false);
                foreach (var t in tmps)
                {
                    AddUniquePart(parts, t != null ? t.text : null);
                }

                var uis = go.GetComponentsInChildren<Text>(includeInactive: false);
                foreach (var t in uis)
                {
                    AddUniquePart(parts, t != null ? t.text : null);
                }
            }
            catch
            {
                // 忽略文本组件读取异常
            }

            return parts.Count == 0 ? string.Empty : string.Join("，", parts.ToArray());
        }

        private static void AddUniquePart(List<string> parts, string raw)
        {
            if (string.IsNullOrWhiteSpace(raw) || parts.Count >= 3)
            {
                return;
            }

            var clean = SpeechGate.StripRichText(raw).Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (clean.Length == 0)
            {
                return;
            }

            if (!parts.Contains(clean))
            {
                parts.Add(clean);
            }
        }

        private static void ReadFullScreen()
        {
            var texts = SpeechGate.SnapshotVisibleTexts();
            var unique = new List<string>();
            foreach (var pair in texts)
            {
                if (!unique.Contains(pair.Value))
                {
                    unique.Add(pair.Value);
                    if (unique.Count >= 15)
                    {
                        break;
                    }
                }
            }

            var snapshotEntries = new List<NavEntry>();
            ScanControls(snapshotEntries);
            if (unique.Count == 0 && snapshotEntries.Count == 0)
            {
                Repeat.Say("当前画面没有读到可见文本或控件。", true);
                return;
            }

            var summary = "整屏朗读，可交互控件 " + snapshotEntries.Count + " 个。"
                + (unique.Count > 0 ? string.Join("；", unique.ToArray()) : "没有可见文本。");
            Repeat.Say(summary, true);
        }

        private static bool IsKeyHeldSafe(KeyCode key)
        {
            if (GlobalKeys.Reading && GlobalKeys.Held(key))
            {
                return true;
            }

            try
            {
                return Input.GetKey(key);
            }
            catch
            {
                return false;
            }
        }

        private static void ClearEventSystemSelection()
        {
            try
            {
                var es = EventSystem.current;
                if (es != null && es.currentSelectedGameObject != null)
                {
                    es.SetSelectedGameObject(null);
                }
            }
            catch
            {
                // 忽略 EventSystem 清理异常
            }
        }

        private static bool IsTypingInInputField()
        {
            try
            {
                var es = EventSystem.current;
                var cur = es != null ? es.currentSelectedGameObject : null;
                if (cur == null)
                {
                    return false;
                }

                var tmp = cur.GetComponent<TMP_InputField>();
                if (tmp != null && tmp.isFocused)
                {
                    return true;
                }

                var ui = cur.GetComponent<InputField>();
                return ui != null && ui.isFocused;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryUnfocusActiveInputField()
        {
            try
            {
                var es = EventSystem.current;
                var cur = es != null ? es.currentSelectedGameObject : null;
                if (cur == null)
                {
                    return false;
                }

                var tmp = cur.GetComponent<TMP_InputField>();
                if (tmp != null && tmp.isFocused)
                {
                    tmp.DeactivateInputField();
                    es.SetSelectedGameObject(null);
                    return true;
                }

                var ui = cur.GetComponent<InputField>();
                if (ui != null && ui.isFocused)
                {
                    ui.DeactivateInputField();
                    es.SetSelectedGameObject(null);
                    return true;
                }
            }
            catch
            {
                // 忽略
            }

            return false;
        }

        private static bool IsEntryStillAlive(NavEntry entry)
        {
            if (entry == null || entry.Target == null || !entry.Target.activeInHierarchy)
            {
                return false;
            }

            if (entry.Selectable != null && !entry.Selectable.IsInteractable())
            {
                return false;
            }

            return true;
        }

        private static bool IsUiObjectVisibleAndInteractive(GameObject go)
        {
            if (go == null || !go.activeInHierarchy)
            {
                return false;
            }

            var current = go.transform;
            var depth = 0;
            while (current != null && depth < 16)
            {
                var cg = current.GetComponent<CanvasGroup>();
                if (cg != null && (cg.alpha <= 0.05f || !cg.interactable))
                {
                    return false;
                }

                current = current.parent;
                depth++;
            }

            return true;
        }

        private static bool HasPointerEnterHandler(GameObject go)
        {
            try
            {
                var mbs = go.GetComponents<MonoBehaviour>();
                foreach (var mb in mbs)
                {
                    if (mb is IPointerEnterHandler || mb is EventTrigger)
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // 忽略
            }

            return false;
        }

        private static bool TryGetScreenPoint(GameObject go, out Vector2 point)
        {
            point = Vector2.zero;
            if (go == null)
            {
                return false;
            }

            try
            {
                var rect = go.GetComponent<RectTransform>();
                if (rect != null)
                {
                    var canvas = go.GetComponentInParent<Canvas>();
                    var cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
                    point = RectTransformUtility.WorldToScreenPoint(cam, rect.position);
                    return true;
                }

                var mainCam = Camera.main;
                if (mainCam != null)
                {
                    var sp = mainCam.WorldToScreenPoint(go.transform.position);
                    point = new Vector2(sp.x, sp.y);
                    return true;
                }
            }
            catch
            {
                // 忽略坐标转换异常
            }

            return false;
        }

        private static void EnsureColliderTypesLoaded()
        {
            if (_colliderTypesLoaded)
            {
                return;
            }

            _colliderTypesLoaded = true;
            _collider2DType = Type.GetType("UnityEngine.Collider2D, UnityEngine.Physics2DModule");
            _collider3DType = Type.GetType("UnityEngine.Collider, UnityEngine.PhysicsModule");
        }

        private static bool HasActiveCollider(GameObject go)
        {
            try
            {
                if (_collider2DType != null)
                {
                    var c2d = go.GetComponent(_collider2DType) as Behaviour;
                    if (c2d != null && c2d.enabled)
                    {
                        return true;
                    }
                }

                if (_collider3DType != null)
                {
                    var c3d = go.GetComponent(_collider3DType);
                    if (c3d != null)
                    {
                        var enabledProp = _collider3DType.GetProperty("enabled", BindingFlags.Instance | BindingFlags.Public);
                        if (enabledProp != null && enabledProp.GetValue(c3d, null) is bool b && b)
                        {
                            return true;
                        }
                    }
                }
            }
            catch
            {
                // 忽略碰撞体反射异常
            }

            return false;
        }

        private static (bool enter, bool down) InspectMouseMethods(Type type)
        {
            if (MouseMethodCache.TryGetValue(type, out var cached))
            {
                return cached;
            }

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var enter = type.GetMethod("OnMouseEnter", flags) != null;
            var down = type.GetMethod("OnMouseDown", flags) != null;
            var result = (enter, down);
            MouseMethodCache[type] = result;
            return result;
        }
    }
}
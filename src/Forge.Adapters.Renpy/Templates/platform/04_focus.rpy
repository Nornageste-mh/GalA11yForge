# -*- coding: utf-8 -*-
# ═══════════════════════════════════════════════════════════════════════════
# Gal 无障碍辅助 Demo 快速生成工具（GalA11y Demo） · 04_focus —— 界面焦点播报 + 整屏朗读 + 周期调度
#
# 关键事实（实测）：
#   · renpy.display.focus.focus_list 每轮渲染重建 → 只能轮询，不能存引用；
#   · renpy.display.focus.get_focused() 6.99/8.x 都在；
#   · config.periodic_callbacks 约 50ms 一次，回调无参数。
# 所以本文件是补丁的"心跳"：对话、菜单、焦点三条 tick 都挂在它下面，各自节流。
# ═══════════════════════════════════════════════════════════════════════════

init -1500 python:

    _A11Y_FOCUS_INTERVAL = 0.12     # 焦点轮询节流（秒）
    _A11Y_MENU_INTERVAL = 0.25
    _A11Y_SPECIAL_INTERVAL = 0.12   # 输入框/确认框轮询节流（秒）
    _A11Y_VOICE_GUARD_INTERVAL = 3.0

    # 0.2.45：界面切换播报。主菜单由 03_menu 自己播，这里不重复。
    _A11Y_SCREEN_TITLES = {
        u"save": u"保存存档",
        u"load": u"读取存档",
        u"preferences": u"系统设置",
        u"history": u"对话回顾",
        u"about": u"关于",
        u"help": u"帮助",
    }
    _a11y_last_screen = [None]

    def _a11y_say_screen_title():
        try:
            current = None
            for name in _A11Y_SCREEN_TITLES:
                if renpy.get_screen(name):
                    current = name
                    break
            if current == _a11y_last_screen[0]:
                return
            _a11y_last_screen[0] = current
            if not current or not _a11y_speech_ok():
                return
            if A11yHost.speech is not None:
                A11yHost.speech.say(_A11Y_SCREEN_TITLES[current], kind=u"界面", dedupe=1.0)
        except Exception:
            pass

    def _a11y_focus_tick():
        st = A11yHost
        # 有台词还没念 → 先让对话播报，别用"焦点"插队
        if st.pending_seq > st.spoken_seq:
            return
        _a11y_say_screen_title()
        try:
            cur = renpy.display.focus.get_focused()
        except Exception:
            return
        if cur is None:
            st.focus_key = None
            return
        widget = getattr(cur, "widget", cur)
        # 0.2.45：焦点对象可能已经不在当前 focus_list（界面切换后引擎未清旧焦点）。
        # 不认旧对象，否则会把上一个界面的按钮当成当前焦点播报。
        try:
            alive = False
            for f in list(renpy.display.focus.focus_list):
                if getattr(f, "widget", f) is widget:
                    alive = True
                    break
            if not alive:
                st.focus_key = None
                st.focus_text = u""
                return
        except Exception:
            pass
        text = _a11y_control_text(widget)
        role = _a11y_duck_role(widget)
        if not text:
            # 0.2.27：imagebutton 之类没有文字的按钮，也要让用户知道焦点在按钮上
            if role == u"按钮":
                text = u"（没有可读文字，按 Tab 换一个，回车执行）"
            else:
                return
        # 0.2.45/0.2.91：滑杆/滚动条的引擎默认文本常是英文 "Bar"，念出来没有信息量
        if text.strip().lower() in (u"bar", u"滑杆") or text.strip().lower() == u"vbar":
            text = u"滚动条" if renpy.get_screen("history") else u"滑杆"
        # 0.2.45：多个控件共用同一文本（典型：一排无名 imagebutton）时，
        # 只按文本去重会让用户以为焦点没动；加“第 n/N 个”区分。
        same_total = 0
        same_index = 0
        try:
            for f in list(renpy.display.focus.focus_list):
                w = getattr(f, "widget", f)
                t = _a11y_control_text(w)
                if t == text:
                    same_total += 1
                    if w is widget:
                        same_index = same_total
        except Exception:
            same_total = 0
        if same_total > 1 and same_index > 0:
            text = u"%s（%d/%d）" % (text, same_index, same_total)
        key = (id(widget), text)
        if key == st.focus_key:
            # 0.2.91：部分选项/按钮在 hovered 触发后下一帧才更新 tooltip 或屏幕提示文本；
            # 若同一焦点在获得焦点后 0.6s 内出现了新的 tooltip，自动补报一次。
            try:
                if time.time() - getattr(st, "focus_time", 0.0) <= 0.6:
                    tip_late = _a11y_widget_tooltip(widget)
                    last_tip = getattr(st, "focus_tip", u"")
                    if tip_late and tip_late != last_tip and tip_late != text and tip_late not in text:
                        st.focus_tip = tip_late
                        if _a11y_speech_ok() and st.speech is not None:
                            st.speech.say(u"悬停提示：" + tip_late, kind=u"焦点", interrupt=False, dedupe=1.0)
            except Exception:
                pass
            return
        st.focus_key = key
        st.focus_text = text
        st.focus_time = time.time()
        st.focus_tip = u""
        if not _a11y_speech_ok():
            return
        if text == st.last_text:
            return
        tip = u""
        try:
            tip = _a11y_widget_tooltip(widget)
        except Exception:
            tip = u""
        line = text if (not role or text == role) else (u"%s %s" % (role, text))
        if tip and tip != text and tip not in line:
            st.focus_tip = tip
            line = line + u"，提示：" + tip
        if st.speech is not None:
            st.speech.say(line, kind=u"焦点", interrupt=True, dedupe=1.0)

    def _a11y_read_screen():
        """整屏朗读：把当前所有可聚焦控件的文本按顺序念一遍。"""
        if not _a11y_speech_ok():
            return
        texts = []
        for sname, txt, d in _a11y_focus_entries():
            if txt not in texts:
                texts.append(txt)
        if not texts:
            try:
                dl = renpy.get_screen("say")
                if dl is not None:
                    txt = _a11y_displayable_text(dl)
                    if txt:
                        texts = [txt]
            except Exception:
                pass
        if not texts:
            line = A11Y_T["nothing"]
        else:
            line = A11Y_T["screen"] + u"：" + u"；".join(texts[:20])
        if A11yHost.speech is not None:
            A11yHost.speech.say(line, kind=u"整屏", interrupt=True, dedupe=0)

    def _a11y_periodic():
        """约 50ms 一次的心跳；各子任务自己按时间戳节流。"""
        st = A11yHost
        now = time.time()
        if not st.startup_done:
            st.startup_done = True
            try:
                _a11y_probe()
            except Exception as exc:
                _a11y_error("probe", exc)
        # 引擎自语音守卫：偏好可能在 init 之后才从 persistent 载入
        if now - getattr(st, "vo_check", 0.0) > _A11Y_VOICE_GUARD_INTERVAL:
            st.vo_check = now
            try:
                if renpy.game.preferences.self_voicing:
                    renpy.game.preferences.self_voicing = False
                    _a11y_log("自语音", u"再次关闭引擎自语音（持久化偏好把它打开了）")
            except Exception:
                pass
        try:
            _a11y_dialogue_tick()
        except Exception as exc:
            _a11y_error("tick.dialogue", exc)
        if now - getattr(st, "menu_time", 0.0) > _A11Y_MENU_INTERVAL:
            st.menu_time = now
            try:
                _a11y_menu_tick()
            except Exception as exc:
                _a11y_error("tick.menu", exc)
        if now - getattr(st, "focus_tick", 0.0) > _A11Y_FOCUS_INTERVAL:
            st.focus_tick = now
            try:
                _a11y_focus_tick()
            except Exception as exc:
                _a11y_error("tick.focus", exc)
        if now - getattr(st, "special_time", 0.0) > _A11Y_SPECIAL_INTERVAL:
            st.special_time = now
            try:
                _a11y_special_tick()
            except Exception as exc:
                _a11y_error("tick.special", exc)

    try:
        renpy.config.periodic_callbacks.append(_a11y_periodic)
        _a11y_log("挂载", u"config.periodic_callbacks 已登记（心跳 50ms）")
    except Exception as exc:
        _a11y_error("periodic.register", exc)

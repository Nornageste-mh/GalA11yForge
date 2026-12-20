# -*- coding: utf-8 -*-
# ═══════════════════════════════════════════════════════════════════════════
# Gal 无障碍辅助 Demo 快速生成工具（GalA11y Demo） · 05_keys —— 按键登记
#
# 两条硬事实（实测，踩过坑）：
#   1) `config.underlay` 在 renpy/common/00keymap.rpy 里被 **整体赋值**
#      `config.underlay = [ _default_keymap ]`（init -1100），早于它的登记会被冲掉
#      → 本文件必须用 **init 1200**，且 append 而不是替换。
#   2) `renpy.Keymap` 的值是**无参调用**（behavior.py Keymap.event → run(action)），
#      处理函数不能声明 (self, ev)，也不能读 ev。
#   3) 键名先过引擎 compile_event(spec, True) 试解析；解析不了的静默永不匹配，
#      必须记日志丢弃而不是假装登记成功。
#
# 键位（避开引擎 F1/F2/F3/F4/F7/F8 与游戏常用键）：
#   F5  重读上一句
#   F8  朗读开/关（不影响游戏本身）
#   F9  整屏朗读
#   F10 切换朗读后端
#   F11 诊断快照（写日志，不念长文本）
# ═══════════════════════════════════════════════════════════════════════════

init 1200 python:

    def _a11y_key_reread():
        try:
            if A11yHost.speech is not None:
                A11yHost.speech.repeat()
        except Exception as exc:
            _a11y_error("key.reread", exc)

    def _a11y_key_toggle():
        st = A11yHost
        try:
            if st.enabled:
                st.speech.say(A11Y_T["off"], kind=u"开关", dedupe=0)
                st.enabled = False
            else:
                st.enabled = True
                st.speech.say(A11Y_T["on"], kind=u"开关", dedupe=0)
            _a11y_log("开关", u"朗读 enabled=%s" % st.enabled)
        except Exception as exc:
            _a11y_error("key.toggle", exc)

    def _a11y_key_read_screen():
        try:
            _a11y_read_screen()
        except Exception as exc:
            _a11y_error("key.read_screen", exc)

    def _a11y_key_cycle_backend():
        try:
            name = A11yHost.speech.cycle()
            A11yHost.speech.say(u"%s：%s" % (A11Y_T["backend"], name), kind=u"开关", dedupe=0)
        except Exception as exc:
            _a11y_error("key.backend", exc)

    def _a11y_key_snapshot():
        try:
            st = A11yHost
            msgs = [u"snapshot patch=%s build=%s game=%s" % (
                _a11y_u(_A11Y_PATCH_VERSION), _a11y_u(_A11Y_BUILD), _a11y_u(_A11Y_GAME_NAME)),
                u"enabled=%s backend=%s flag=%s errors=%s" % (
                    st.enabled, st.backend_name, st.disabled_by_flag, st.errors)]
            try:
                msgs.append(u"focus=" + repr(st.focus_text))
            except Exception:
                pass
            try:
                msgs.append(u"last=" + repr(st.last_text))
            except Exception:
                pass
            try:
                msgs.append(u"screen=%s choice=%s" % (
                    _a11y_get_screen("say") is not None,
                    _a11y_choice_screen() is not None))
            except Exception:
                pass
            _a11y_log("快照", u" | ".join(msgs))
            if st.speech is not None:
                st.speech.say(_a11y_u("已写入诊断快照"), kind=u"开关", dedupe=0)
        except Exception as exc:
            _a11y_error("key.snapshot", exc)

    # ─── 键盘焦点导航（0.2.45 P1）─────────────────────────────────────
    # 有的作品（真机实测）主菜单没有默认焦点，
    # 且游戏的 config.keymap 里 direction/Tab 不生效；覆盖层用一个
    # 跨版本安全的自实现：直接在 focus_list 上按顺序/空间位置移动焦点，
    # 不依赖 focus_ordered / focus_nearest 的参数差异。
    def _a11y_focus_candidates():
        out = []
        try:
            fl = renpy.display.focus.focus_list
        except Exception:
            return out
        for f in list(fl):
            try:
                x = getattr(f, "x", None)
                if x is None or x is False:
                    continue
                if getattr(f, "arg", None) is not None:
                    continue
                w = getattr(f, "widget", None) or f
                try:
                    if not w.style.keyboard_focus:
                        continue
                except Exception:
                    pass
                out.append(f)
            except Exception:
                continue
        return out

    def _a11y_focus_center(f):
        try:
            x, y, w, h = f.inset_rect()
            return (float(x) + float(w) / 2.0, float(y) + float(h) / 2.0)
        except Exception:
            try:
                return (float(f.x) + float(f.w) / 2.0, float(f.y) + float(f.h) / 2.0)
            except Exception:
                return None

    def _a11y_focus_target_set(f):
        try:
            renpy.display.focus.change_focus(f)
        except Exception as exc:
            _a11y_error("key.focus", exc)
            return False
        try:
            renpy.restart_interaction()
        except Exception:
            pass
        return True

    def _a11y_say_nothing_focusable():
        if not _a11y_speech_ok():
            return
        try:
            if A11yHost.speech is not None:
                A11yHost.speech.say(u"当前界面没有可操作的控件", kind=u"焦点", dedupe=0)
        except Exception:
            pass

    def _a11y_key_focus_cycle(delta):
        try:
            cands = _a11y_focus_candidates()
            if not cands:
                _a11y_say_nothing_focusable()
                return
            cur = renpy.display.focus.get_focused()
            idx = -1
            for i, f in enumerate(cands):
                if getattr(f, "widget", f) is cur:
                    idx = i
                    break
            if idx < 0:
                target = cands[0] if delta > 0 else cands[-1]
            else:
                target = cands[(idx + delta) % len(cands)]
            _a11y_focus_target_set(target)
        except Exception as exc:
            _a11y_error("key.focus_cycle", exc)

    def _a11y_key_focus_move(dx, dy):
        try:
            cands = _a11y_focus_candidates()
            if not cands:
                _a11y_say_nothing_focusable()
                return
            cur = renpy.display.focus.get_focused()
            items = []
            cur_pos = None
            for f in cands:
                pos = _a11y_focus_center(f)
                if pos is not None:
                    items.append((f, pos[0], pos[1]))
                if getattr(f, "widget", f) is cur:
                    cur_pos = pos
            if not items:
                _a11y_say_nothing_focusable()
                return
            if cur_pos is None:
                if dx > 0:
                    target = max(items, key=lambda t: t[1])[0]
                elif dx < 0:
                    target = min(items, key=lambda t: t[1])[0]
                elif dy > 0:
                    target = max(items, key=lambda t: t[2])[0]
                else:
                    target = min(items, key=lambda t: t[2])[0]
                _a11y_focus_target_set(target)
                return
            cx, cy = cur_pos
            best = None
            best_score = 1.0e18
            for f, px, py in items:
                if getattr(f, "widget", f) is cur:
                    continue
                ddx = px - cx
                ddy = py - cy
                if dx > 0:
                    primary = ddx
                elif dx < 0:
                    primary = -ddx
                elif dy > 0:
                    primary = ddy
                else:
                    primary = -ddy
                if primary <= 1.0:
                    continue
                cross = abs(ddy) if dx != 0 else abs(ddx)
                score = primary + cross * 2.0
                if score < best_score:
                    best_score = score
                    best = f
            if best is not None:
                _a11y_focus_target_set(best)
        except Exception as exc:
            _a11y_error("key.focus_move", exc)

    def _a11y_key_open_menu():
        """键盘打开游戏菜单（存档/读档/设置都在这里）。

        注意：_invoke_game_menu()/call_in_new_context 用 Ren'Py 的控制流异常
        （RestartException/_noisy_return）结束当前交互，**不能** try/except 吞掉，
        否则菜单永远打不开（实测被吞后日志只剩“打开游戏菜单失败：_noisy_return”）。
        """
        fn = globals().get("_invoke_game_menu")
        if fn is None:
            fn = getattr(store, "_invoke_game_menu", None)
        if fn is not None:
            fn()
            return
        renpy.call_in_new_context("_game_menu")

    def _a11y_key_quit():
        """键盘退出（带游戏原生确认框）。同样不能吞控制流异常。"""
        act = None
        try:
            act = Quit(confirm=True)
        except Exception:
            act = None
        if act is not None:
            renpy.run(act)
            return
        try:
            renpy.quit()
        except Exception as exc:
            _a11y_error("key.quit", exc)

    try:
        from renpy.display.behavior import compile_event as _a11y_compile_event
    except Exception:
        _a11y_compile_event = None

    # 防御：游戏自己的 init 0 脚本可能重设这两个钩子，init 1200 再确认一次
    try:
        if renpy.config.say_menu_text_filter is not _a11y_say_filter:
            _a11y_log("挂载", u"say filter 被游戏覆盖过，重新挂回")
            renpy.config.say_menu_text_filter = _a11y_say_filter
    except Exception as exc:
        _a11y_error("keys.refilter", exc)
    try:
        if renpy.config.tts_function is not _a11y_tts_function:
            _a11y_log("挂载", u"tts_function 被游戏覆盖过，重新挂回")
            renpy.config.tts_function = _a11y_tts_function
    except Exception as exc:
        _a11y_error("keys.retts", exc)

    _A11Y_KEY_SPECS = [
        ("A11yReread", "@@KEY_REREAD@@", u"重读上一句", _a11y_key_reread, True),
        ("A11yToggle", "@@KEY_TOGGLE@@", u"朗读开关", _a11y_key_toggle, True),
        ("A11yReadScreen", "@@KEY_READ_SCREEN@@", u"整屏朗读", _a11y_key_read_screen, True),
        ("A11yBackend", "@@KEY_BACKEND@@", u"切换后端", _a11y_key_cycle_backend, True),
        ("A11ySnapshot", "@@KEY_SNAPSHOT@@", u"诊断快照", _a11y_key_snapshot, True),
        # 0.2.45 P1：键盘焦点与菜单/退出
        ("A11yFocusNext", "K_TAB", u"焦点下一个",
         lambda: _a11y_key_focus_cycle(1), False),
        ("A11yFocusPrev", "shift_K_TAB", u"焦点上一个",
         lambda: _a11y_key_focus_cycle(-1), False),
        ("A11yFocusLeft", "K_LEFT", u"焦点左",
         lambda: _a11y_key_focus_move(-1, 0), False),
        ("A11yFocusRight", "K_RIGHT", u"焦点右",
         lambda: _a11y_key_focus_move(1, 0), False),
        ("A11yFocusUp", "K_UP", u"焦点上",
         lambda: _a11y_key_focus_move(0, -1), False),
        ("A11yFocusDown", "K_DOWN", u"焦点下",
         lambda: _a11y_key_focus_move(0, 1), False),
        ("A11yMenu", "alt_K_m", u"打开游戏菜单", _a11y_key_open_menu, True),
        # 实测：有的作品把 Esc 和 Alt+字母都吞掉/收不到，F 键最可靠（F11 已验证能到）。
        ("A11yMenuF6", "@@KEY_MENU_F@@", u"打开游戏菜单（F6）", _a11y_key_open_menu, True),
        ("A11yQuit", "alt_K_q", u"退出游戏", _a11y_key_quit, True),
        ("A11yQuitF7", "@@KEY_QUIT_F@@", u"退出游戏（F7）", _a11y_key_quit, True),
    ]

    # 0.2.92：运行期占用键复核——若游戏本身已在 config.keymap 里占用某功能键，则自动跳过该键，绝不抢占游戏原生键位。
    _a11y_game_occupied = {}
    try:
        for _gact, _gkeys in list(renpy.config.keymap.items()):
            if not _gact or str(_gact).startswith("A11y"):
                continue
            if isinstance(_gkeys, (list, tuple, set)):
                for _gk in _gkeys:
                    if isinstance(_gk, basestring if 'basestring' in dir(__builtins__) else str):
                        _a11y_game_occupied[_gk] = _gact
    except Exception:
        pass

    _a11y_keymap = {}
    for _name, _spec, _desc, _fn, _skip_if_occupied in _A11Y_KEY_SPECS:
        if not _spec:
            _a11y_log("键位", u"跳过 %s（%s）：规划阶段因游戏占用键冲突已留空" % (_a11y_u(_name), _desc))
            continue
        if _skip_if_occupied and _spec in _a11y_game_occupied:
            _a11y_log("键位", u"跳过 %s = %s（%s）：已被游戏动作 %s 占用" % (
                _a11y_u(_name), _a11y_u(_spec), _desc, _a11y_u(_a11y_game_occupied[_spec])))
            continue
        try:
            if _a11y_compile_event is not None:
                _a11y_compile_event(_spec, True)
            renpy.config.keymap[_name] = [_spec]
            _a11y_keymap[_name] = _fn
            _a11y_log("键位", u"登记 %s = %s（%s）" % (_a11y_u(_name), _a11y_u(_spec), _desc))
        except Exception as exc:
            _a11y_log("键位", u"丢弃 %s = %s：引擎不认这个键名（%s）" % (
                _a11y_u(_name), _a11y_u(_spec), _a11y_u(exc)))

    # 0.2.45：有的作品把 Esc 从 game_menu 里删了，键盘用户就再也打不开菜单。
    # 通用修复：只要引擎还有 game_menu 这个动作，就保证 Esc 至少触发它。
    try:
        _a11y_gm = renpy.config.keymap.get("game_menu")
        if _a11y_gm is not None and "K_ESCAPE" not in list(_a11y_gm):
            renpy.config.keymap["game_menu"] = list(_a11y_gm) + ["K_ESCAPE"]
            _a11y_log("键位", u"已把 Esc 补回 game_menu")
    except Exception as _a11y_exc:
        _a11y_log("键位", u"补回 Esc 失败：%s" % _a11y_u(_a11y_exc))

    try:
        if not isinstance(renpy.config.underlay, list):
            renpy.config.underlay = []
        renpy.config.underlay.append(renpy.Keymap(**_a11y_keymap))
        _a11y_log("键位", u"config.underlay 已追加 Keymap（init 1200，%d 个动作）" % len(_a11y_keymap))
    except Exception as exc:
        _a11y_error("keys.underlay", exc)

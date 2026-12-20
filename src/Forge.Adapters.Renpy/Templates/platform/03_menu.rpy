# -*- coding: utf-8 -*-
# ═══════════════════════════════════════════════════════════════════════════
# Gal 无障碍辅助 Demo 快速生成工具（GalA11y Demo） · 03_menu —— 选项菜单与主菜单播报
#
# 做法：不猜菜单文本从哪来，直接读"当前屏幕上可聚焦控件"的文本
#   renpy.display.focus.focus_list（每轮渲染重建，只能轮询，不能缓存引用）。
#   - choice 屏出现 → 整体播报一次「选项 N 个：1 … 2 …」
#   - 之后方向键移动 → 04_focus.rpy 逐项播报
#   - 主菜单出现 → 播报一次「主菜单」
# ═══════════════════════════════════════════════════════════════════════════

init -1600 python:

    # _a11y_get_screen 在 00_contract.rpy（init -1850）里，6.99 没有 renpy.get_screen
    # 导出，必须走 renpy.display.screen.get_screen，这里不再重复定义。

    # 屏幕文字清理：去掉零宽字符/不换行空格，统一空白；标题偶尔带尾冒号，
    # 去重时把「Please enter your name:」和「Please enter your name」当同一句。
    _A11Y_INVISIBLE_CHARS = (u"\u200b", u"\ufeff", u"\u00a0")

    def _a11y_clean_text(value):
        text = _a11y_u(value or u"")
        for ch in _A11Y_INVISIBLE_CHARS:
            text = text.replace(ch, u" ")
        return text.strip()

    def _a11y_text_key(value):
        return _a11y_clean_text(value).rstrip(u":").strip()

    def _a11y_add_unique(parts, value, limit=24):
        text = _a11y_clean_text(value)
        if not text:
            return
        key = _a11y_text_key(text)
        for existing in parts:
            if _a11y_text_key(existing) == key:
                return
        if len(parts) < limit:
            parts.append(text)

    # 0.2.26：屏幕里读到的是 source 文本，界面渲染时才翻译
    # （真机证据：中文确认框，播报却是英文原文）。
    # 播报前按当前文本语言翻译一次；拿不到翻译或出错就退回原文。
    def _a11y_translate_text(value):
        text = _a11y_clean_text(value)
        if not text:
            return text
        try:
            translated = renpy.translate_string(text)
        except Exception:
            try:
                translated = renpy.translation.translate_string(text)
            except Exception:
                return text
        translated = _a11y_clean_text(translated)
        return translated or text

    # ─── 图片按钮语义：从 action 反推通用名称（P1）────────────────────
    # 很多 Ren'Py 作品的菜单用 imagebutton（按钮本身上没有文字），
    # 但 action 是引擎语义：Start / ShowMenu / Quit / MainMenu / Return。
    # 这是“游戏原生语义”，比文件名/画面 OCR 可靠，也不需要为某部作品硬编码。
    _A11Y_ACTION_SCREEN_LABELS = {
        u"save": u"保存游戏",
        u"load": u"读取存档",
        u"preferences": u"系统设置",
        u"main_menu": u"标题界面",
        u"about": u"关于",
        u"help": u"帮助",
        u"quit": u"退出游戏",
        u"gallery": u"鉴赏",
        u"history": u"对话回顾",
    }

    # 部分 Preference/自动播放最终会落到 ToggleField(对象, 字段名)，
    # 这里按字段名给通用名称（不依赖作品）。
    _A11Y_FIELD_LABELS = {
        u"afm_enable": u"自动播放",
        u"afm_time": u"自动播放速度",
        u"skip_unseen": u"快进未读文本",
        u"skip_after_choices": u"选项后继续",
        u"self_voicing": u"读屏语音",
        u"transitions": u"忽略转场",
        u"fullscreen": u"全屏模式",
        u"text_cps": u"文本速度",
        u"music_volume": u"音乐音量",
        u"sound_volume": u"音效音量",
        u"sfx_volume": u"音效音量",
        u"voice_volume": u"语音音量",
        u"main_volume": u"主音量",
        u"master_volume": u"主音量",
        u"dialogue_opacity": u"对话框透明度",
        u"window_alpha": u"对话框透明度",
        u"textbox_alpha": u"对话框透明度",
        u"alpha": u"对话框透明度",
        u"opacity": u"透明度",
    }

    _A11Y_MIXER_LABELS = {
        u"music": u"音乐音量",
        u"sfx": u"音效音量",
        u"sound": u"音效音量",
        u"voice": u"语音音量",
        u"main": u"主音量",
        u"master": u"主音量",
        u"ambient": u"环境音量",
        u"movie": u"视频音量",
    }

    def _a11y_action_obj(d):
        """取按钮上的 action 对象；兼容 clicked / action 两种字段。"""
        for attr in (u"clicked", u"action", u"alternate"):
            try:
                value = getattr(d, attr, None)
            except Exception:
                value = None
            if value is None:
                continue
            if isinstance(value, (list, tuple)):
                for item in value:
                    if item is not None:
                        return item
                continue
            return value
        return None

    def _a11y_action_name(act, _depth=0):
        """把一个 action 对象翻成通用中文名；认不出返回空串。"""
        if act is None:
            return u""
        # 一个按钮常常是 action 列表（如存档 [ShowMenu('save')]、
        # 快进 [Function(...), Skip()]）；逐项找“具体”动作，
        # 优先跳过 Hide/Show 这类“界面”包装（真机：确认框是 [Hide, Quit]）。
        if isinstance(act, (list, tuple)):
            first = u""
            for item in act:
                name = _a11y_action_name(item, _depth)
                if not name:
                    continue
                if not first:
                    first = name
                if name not in (u"界面", u"菜单"):
                    return name
            return first
        try:
            cls = _a11y_u(type(act).__name__)
        except Exception:
            cls = u""
        # Ren'Py 的自动/快进常用 If(条件, NullAction, 真动作) 包一层，
        # InvertSelected 等也是包装类；递归取里面真正的动作。
        if _depth < 4 and cls in (u"If", u"InvertSelected", u"SelectedIf"):
            for attr in (u"true", u"false", u"child", u"action"):
                try:
                    inner = getattr(act, attr, None)
                except Exception:
                    inner = None
                if inner is None:
                    continue
                try:
                    cls2 = _a11y_u(type(inner).__name__)
                except Exception:
                    cls2 = u""
                if cls2 in (u"NullAction", u"NoneType", u""):
                    continue
                name = _a11y_action_name(inner, _depth + 1)
                if name:
                    return name
            return u""
        if cls == u"Start":
            return u"开始游戏"
        if cls == u"Quit":
            return u"退出游戏"
        if cls == u"MainMenu":
            return u"返回主菜单"
        if cls == u"Return":
            value = None
            try:
                value = getattr(act, "value", None)
            except Exception:
                value = None
            if value is True:
                return u"确认"
            if value is False:
                return u"取消"
            return u"返回"
        if cls in (u"ShowMenu", u"Show"):
            scr = u""
            try:
                scr = _a11y_u(getattr(act, "screen", u"") or u"")
            except Exception:
                scr = u""
            key = scr.lower()
            if key in _A11Y_ACTION_SCREEN_LABELS:
                return _A11Y_ACTION_SCREEN_LABELS[key]
            if key:
                return u"菜单：" + scr
            return u"菜单"
        if cls in (u"FileLoad", u"FileSave", u"FileDelete", u"FileAction"):
            return u"存档"
        if cls.endswith(u"DisplayAction"):
            # 引擎 Preference("display", ...) 的包装类（真机类型名带有
            # _m1_00preferences__ 前缀），按语义叫“显示模式”。
            return u"显示模式"
        if cls == u"Preference":
            name = u""
            value = u""
            try:
                name = _a11y_u(getattr(act, "name", u"") or u"")
                value = _a11y_u(getattr(act, "value", u"") or u"")
            except Exception:
                name = u""
            key = name.lower()
            if key == u"display":
                return u"窗口模式" if value.lower() == u"window" else u"全屏模式"
            if key == u"skip":
                if value.lower() == u"all":
                    return u"快进所有文本"
                if value.lower() == u"toggle":
                    return u"快进模式"
                return u"快进已读文本"
            if key == u"after choices":
                return u"选项后继续"
            if key == u"transitions":
                return u"忽略转场"
            if key == u"auto-forward":
                return u"自动播放"
            if key == u"text speed":
                return u"文本速度"
            if key == u"music volume":
                return u"音乐音量"
            if key == u"sound volume":
                return u"音效音量"
            if key == u"voice volume":
                return u"语音音量"
            if key == u"all mute":
                return u"全部静音"
            if key == u"self voicing":
                return u"读屏语音"
            if key:
                return u"设置：" + name
            return u"设置"
        if cls == u"Skip":
            return u"快进"
        if cls == u"QuickSave":
            return u"快速保存"
        if cls == u"QuickLoad":
            return u"快速读取"
        if cls == u"Rollback":
            return u"回退"
        if cls == u"RollbackToIdentifier":
            return u"回退到该句"
        if cls == u"VoiceReplay":
            return u"重听语音"
        if cls in (u"ToggleScreen", u"ShowScreen", u"Hide"):
            return u"界面"
        # ToggleField / SetField 等：按被改的字段名给通用名称。
        try:
            field = _a11y_u(getattr(act, "field", u"") or u"")
        except Exception:
            field = u""
        if field:
            fkey = field.lower()
            if fkey == u"skip_unseen":
                # 同一字段的两种写法：勾选=快进未读文本，取消=只快进已读文本
                try:
                    val = getattr(act, "value", None)
                except Exception:
                    val = None
                if val in (False, 0, u""):
                    return u"快进已读文本"
                return u"快进未读文本"
            if fkey in _A11Y_FIELD_LABELS:
                return _A11Y_FIELD_LABELS[fkey]
        return u""

    _a11y_action_diag = set()

    def _a11y_action_label(d, screen_name=u""):
        """按 action 的引擎语义给按钮一个通用名称；认不出返回空串。

        screen_name 用于确认框这类“按钮本身没有文字”的特殊屏幕：
        真机里确认框按钮的 action 是 [Hide("confirm"), Quit(False)] 与
        [Hide("confirm")]，光看 action 只能得到“界面”。因此确认框按
        “是否包含提交类动作”给出 确认/取消（通用约定，不针对作品）。
        """
        found = []
        for attr in (u"clicked", u"action", u"alternate"):
            try:
                value = getattr(d, attr, None)
            except Exception:
                value = None
            if value is None:
                continue
            items = value if isinstance(value, (list, tuple)) else [value]
            found = list(items)
            if _a11y_u(screen_name).lower() == u"confirm":
                committing = False
                interface_only = True
                for item in items:
                    try:
                        cls = _a11y_u(type(item).__name__)
                    except Exception:
                        cls = u""
                    if cls in (u"Hide", u"Show", u"ShowScreen", u"HideScreen",
                               u"ToggleScreen", u"NullAction"):
                        continue
                    if cls == u"Return":
                        try:
                            if getattr(item, "value", None) is False:
                                continue
                        except Exception:
                            pass
                    interface_only = False
                    if cls in (u"Quit", u"MainMenu", u"Jump", u"Start", u"Rollback",
                               u"RollbackToIdentifier",
                               u"FileSave", u"FileDelete", u"FileAction"):
                        committing = True
                if committing:
                    return u"确认"
                if interface_only:
                    return u"取消"
            for item in items:
                name = _a11y_action_name(item, 0)
                if name:
                    return name
            break
        # 临时诊断：把认不出的动作类型写进日志（每种最多记一条），
        # 便于用真机日志确认 If()/Preference 等包装后的实际类型。
        try:
            for act in found[:2]:
                cls = _a11y_u(type(act).__name__)
                sig = cls + u"|" + _a11y_u(repr(getattr(act, "name", None))) + u"|" + _a11y_u(repr(getattr(act, "field", None)))
                if sig not in _a11y_action_diag and len(_a11y_action_diag) < 12:
                    _a11y_action_diag.add(sig)
                    _a11y_log(u"诊断", u"未命名按钮动作 type=%s name=%r field=%r" % (
                        cls, getattr(act, "name", None), getattr(act, "field", None)))
        except Exception:
            pass
        return u""

    def _a11y_screen_name_of(scr):
        """把 Focus.screen（屏幕对象或名字）统一成屏幕名字符串。"""
        if scr is None:
            return u""
        if isinstance(scr, _A11Y_TEXT):
            return scr
        try:
            sn = getattr(scr, "screen_name", None)
            if isinstance(sn, (list, tuple)) and sn:
                return _a11y_u(sn[0])
            if isinstance(sn, _A11Y_TEXT):
                return _a11y_u(sn)
        except Exception:
            pass
        try:
            tag = getattr(scr, "tag", None)
            if isinstance(tag, _A11Y_TEXT):
                return _a11y_u(tag)
        except Exception:
            pass
        return u""

    def _a11y_focus_screen_name(widget):
        """从当前 focus_list 反查某个焦点控件所在屏幕名。"""
        try:
            for f in list(renpy.display.focus.focus_list):
                if getattr(f, "widget", f) is widget:
                    return _a11y_screen_name_of(getattr(f, "screen", None))
        except Exception:
            pass
        return u""

    def _a11y_bar_percent(d):
        """读取滑杆当前百分比文本（如 '65%'）；拿不到返回空串。"""
        for holder in (d, getattr(d, "adjustment", None)):
            if holder is None:
                continue
            try:
                adj = getattr(holder, "adjustment", holder)
                rng = float(getattr(adj, "range", 0) or 0)
                val = float(getattr(adj, "value", 0) or 0)
                if rng > 0:
                    pct = int(round((val / rng) * 100.0))
                    if pct < 0:
                        pct = 0
                    elif pct > 100:
                        pct = 100
                    return u"%d%%" % pct
            except Exception:
                pass
        return u""

    def _a11y_bar_label(d):
        """滑杆/滚动条：按绑定的混音器、偏好字段或变量名给通用语义名称（不依赖作品）。"""
        label = u""
        for attr in (u"value", u"adjustment", u"bar"):
            try:
                v = getattr(d, attr, None)
            except Exception:
                v = None
            if v is None:
                continue
            try:
                vcls = _a11y_u(type(v).__name__)
            except Exception:
                vcls = u""
            # 1) 历史/列表滚动条（YScrollValue / XScrollValue）
            if vcls in (u"YScrollValue", u"XScrollValue", u"ScrollValue"):
                return u"滚动条"
            # 2) MixerValue：Ren'Py 的 Preference("music/sfx/voice/main volume") 绑定对象
            try:
                mixer = _a11y_u(getattr(v, "mixer", u"") or u"").strip().lower()
            except Exception:
                mixer = u""
            if mixer:
                label = _A11Y_MIXER_LABELS.get(mixer, u"%s音量" % mixer)
                break
            # 3) FieldValue / VariableValue / DictValue 等字段名或变量名
            field = u""
            for fname in (u"field", u"variable", u"name"):
                try:
                    raw_f = _a11y_u(getattr(v, fname, u"") or u"").strip()
                except Exception:
                    raw_f = u""
                if raw_f:
                    field = raw_f
                    break
            if not field:
                try:
                    field = _a11y_u(getattr(getattr(v, "adjustment", None), "field", u"") or u"").strip()
                except Exception:
                    field = u""
            if field:
                fkey = field.lower()
                if fkey.startswith(u"persistent."):
                    fkey = fkey[len(u"persistent."):]
                if fkey in _A11Y_FIELD_LABELS:
                    label = _A11Y_FIELD_LABELS[fkey]
                    break
                if u"alpha" in fkey or u"opacity" in fkey:
                    label = u"对话框透明度"
                    break
                if u"volume" in fkey or u"vol" == fkey:
                    label = u"音量"
                    break
        if label:
            pct = _a11y_bar_percent(d)
            return (u"%s %s" % (label, pct)) if pct else label
        return u""

    def _a11y_widget_alt(w):
        """读取 Ren'Py 原生 alt 无障碍文本（若作者已填写且非占位）。"""
        try:
            alt = getattr(w, "alt", None)
        except Exception:
            alt = None
        if isinstance(alt, _A11Y_TEXT):
            alt = _a11y_translate_text(alt)
            if alt and alt.strip().lower() not in (u"bar", u"vbar", u"button", u"imagebutton"):
                return alt
        return u""

    def _a11y_widget_tooltip(w):
        """读取控件的悬停提示（tooltip 属性或 GetTooltip() 悬停值），供悬停揭示选项使用。"""
        raw = None
        try:
            raw = getattr(w, "tooltip", None)
        except Exception:
            raw = None
        if isinstance(raw, _A11Y_TEXT):
            tip = _a11y_translate_text(raw)
            if tip:
                return tip
        try:
            getter = getattr(getattr(renpy.display, "behavior", None), "get_tooltip", None)
            if callable(getter):
                val = getter()
                if isinstance(val, _A11Y_TEXT):
                    tip = _a11y_translate_text(val)
                    if tip:
                        return tip
        except Exception:
            pass
        return u""

    def _a11y_control_text(w, include_actions=True):
        """统一的控件文本：原生 alt → 显示文本 → 滑杆字段名 → action 引擎语义 → 悬停 tooltip（过滤英文默认占位 'Bar'）。"""
        alt = _a11y_widget_alt(w)
        if alt:
            return alt
        try:
            text = _a11y_displayable_text(w)
        except Exception:
            text = u""
        is_generic_bar = False
        if text.strip().lower() in (u"bar", u"滑杆"):
            text = u""
            is_generic_bar = True
        elif text.strip().lower() == u"vbar":
            text = u""
            is_generic_bar = True
        if not text:
            try:
                text = _a11y_bar_label(w)
            except Exception:
                text = u""
        if not text and include_actions:
            try:
                text = _a11y_action_label(w, _a11y_focus_screen_name(w))
            except Exception:
                text = u""
        if not text:
            try:
                text = _a11y_widget_tooltip(w)
            except Exception:
                text = u""
        if not text and is_generic_bar:
            pct = _a11y_bar_percent(w)
            text = (u"滑杆 %s" % pct) if pct else u"滑杆"
        return text

    def _a11y_focus_entries(prefix=u"", include_actions=True):
        """[(screen_name, text, widget)]，按屏幕名可选过滤。"""
        out = []
        try:
            fl = renpy.display.focus.focus_list
        except Exception:
            return out
        for f in list(fl):
            try:
                d = getattr(f, "widget", f)
                scr = getattr(f, "screen", None)
                sname = _a11y_screen_name_of(scr)
                if not sname:
                    sname = _a11y_focus_screen_name(d)
                txt = _a11y_displayable_text(d)
                if not txt and include_actions:
                    # 0.2.45：imagebutton 没有文本时，按 action 语义给通用名称
                    try:
                        txt = _a11y_action_label(d, sname)
                    except Exception:
                        txt = u""
                if not txt:
                    continue
                if prefix and not sname.lower().startswith(prefix):
                    continue
                out.append((sname, txt, d))
            except Exception:
                continue
        return out

    def _a11y_screen_texts(screen_name, limit=24):
        """优先用 focus_list；拿不到就退化为遍历 screen 的显示树（有界）。"""
        key = screen_name.lower()
        texts = []
        for sname, txt, d in _a11y_focus_entries(prefix=key, include_actions=False):
            _a11y_add_unique(texts, txt, limit)
        if texts:
            return texts[:limit]
        scr = _a11y_get_screen(screen_name)
        if scr is None:
            return []
        stack = []
        try:
            kids = getattr(scr, "children", None)
            if kids:
                stack.extend(list(kids))
            else:
                child = getattr(scr, "child", None)
                if child is not None:
                    stack.append(child)
        except Exception:
            return []
        seen = set()
        depth_guard = 0
        while stack and len(texts) < limit and depth_guard < 400:
            depth_guard += 1
            node = stack.pop(0)
            if node is None or id(node) in seen:
                continue
            seen.add(id(node))
            txt = _a11y_displayable_text(node)
            _a11y_add_unique(texts, txt, limit)
            try:
                kids = getattr(node, "children", None)
                if kids:
                    stack.extend(list(kids))
            except Exception:
                pass
        return texts[:limit]

    # ─── 特殊屏幕：输入框 / 确认框 / 退出确认 ───────────────────────────
    # 这几类屏幕的提示文字通常不是可聚焦控件，focus_list 里看不到；只读
    # focus_list 会漏掉「请输入名字」「确定要退出吗」这类关键信息。
    # 做法：按屏幕名探测在场 → 播报一次屏幕内文字；input 屏再逐字回显。
    _A11Y_SPECIAL_SCREENS = [
        (u"input", u"输入框"),
        (u"name_input", u"输入框"),  # DDLC 等作品用自定义屏名做姓名输入
        (u"confirm", u"确认"),
        (u"quit", u"退出确认"),
    ]

    def _a11y_screen_nodes(screen_name, limit=400):
        """按显示树收集屏幕内节点（有界、去重），用于找提示文字与输入控件。"""
        scr = _a11y_get_screen(screen_name)
        if scr is None:
            return []
        out = []
        stack = []
        try:
            kids = getattr(scr, "children", None)
            if kids:
                stack.extend(list(kids))
            else:
                child = getattr(scr, "child", None)
                if child is not None:
                    stack.append(child)
        except Exception:
            return out
        seen = set()
        guard = 0
        while stack and len(out) < limit and guard < 1200:
            guard += 1
            node = stack.pop(0)
            if node is None or id(node) in seen:
                continue
            seen.add(id(node))
            out.append(node)
            try:
                kids = getattr(node, "children", None)
                if kids:
                    stack.extend(list(kids))
            except Exception:
                pass
        return out

    def _a11y_screen_buttons(screen_name):
        """数一数屏幕里像按钮的控件，并尽量取出文字标签。

        0.2.27：确认框这类屏幕常用 imagebutton（按钮上没有文字），
        此时仍要告诉用户“有几个按钮、怎么操作”，而不是只念提示。
        """
        count = 0
        labels = []
        for node in _a11y_screen_nodes(screen_name):
            try:
                if _a11y_duck_role(node) != u"按钮":
                    continue
            except Exception:
                continue
            count += 1
            try:
                txt = _a11y_translate_text(_a11y_displayable_text(node))
            except Exception:
                txt = u""
            if not txt:
                try:
                    txt = _a11y_translate_text(_a11y_action_label(node, screen_name))
                except Exception:
                    txt = u""
            _a11y_add_unique(labels, txt, 6)
        return count, labels

    def _a11y_input_value(nodes):
        """从 input 屏的显示树里取当前输入值；拿不到返回 None。"""
        for node in nodes:
            try:
                val = getattr(node, "value", None)
                if val is not None and hasattr(val, "get_text") and callable(val.get_text):
                    txt = val.get_text()
                    if txt is not None:
                        return _a11y_clean_text(txt)
            except Exception:
                pass
            try:
                content = getattr(node, "content", None)
                if isinstance(content, _A11Y_TEXT):
                    return _a11y_clean_text(content)
            except Exception:
                pass
        return None

    def _a11y_special_tick():
        st = A11yHost
        if not _a11y_speech_ok():
            return
        seen = getattr(st, "special_seen", None)
        if not isinstance(seen, dict):
            seen = {}
            st.special_seen = seen
        for name, label in _A11Y_SPECIAL_SCREENS:
            is_input = (label == u"输入框")
            try:
                present = _a11y_get_screen(name) is not None
            except Exception:
                present = False
            if not present:
                if seen.get(name):
                    seen[name] = False
                    if is_input:
                        st.input_value = u""
                continue
            nodes = []
            if is_input:
                try:
                    nodes = _a11y_screen_nodes(name)
                except Exception:
                    nodes = []
            if not seen.get(name):
                seen[name] = True
                try:
                    texts = _a11y_screen_texts(name)[:8]
                except Exception:
                    texts = []
                texts = [_a11y_translate_text(t) for t in texts]
                cur = _a11y_input_value(nodes) if nodes else None
                parts = []
                for t in texts:
                    if cur and _a11y_text_key(t) == _a11y_text_key(cur):
                        continue
                    _a11y_add_unique(parts, t, 8)
                if is_input:
                    parts.append(u"输入后按回车确认")
                else:
                    try:
                        btn_count, btn_labels = _a11y_screen_buttons(name)
                    except Exception:
                        btn_count, btn_labels = 0, []
                    if btn_labels:
                        parts.append(u"按钮：" + u"、".join(btn_labels))
                    elif btn_count:
                        parts.append(u"有 %d 个按钮。按 Tab 切换，回车确认" % btn_count)
                line = label + ((u"：" + u"；".join(parts)) if parts else u"")
                _a11y_log("屏幕", line)
                if st.speech is not None:
                    st.speech.say(line, kind=u"屏幕", interrupt=True, dedupe=0)
                if is_input:
                    st.input_value = cur or u""
                continue
            if not is_input:
                continue
            # 输入框：只有值变化时才回显，避免每 120ms 重复念
            if not nodes:
                continue
            try:
                cur = _a11y_input_value(nodes)
            except Exception:
                cur = None
            if cur is None:
                continue
            prev = _a11y_u(getattr(st, "input_value", u"") or u"")
            if cur == prev:
                continue
            st.input_value = cur
            if prev and cur.startswith(prev):
                delta = cur[len(prev):]
            elif prev and prev.startswith(cur):
                delta = u"已删除"
            else:
                delta = cur[-12:]
            _a11y_log("输入", u"当前值=%s" % cur)
            if st.speech is not None and delta:
                st.speech.say(delta, kind=u"输入", interrupt=False, dedupe=0)

    # 这个节点是不是「没有动作的假按钮」：choice 屏的题目由
    # `textbutton i.caption action i.action` 渲染，题目的 action 是 None，
    # 仍然会进 focus_list，被当成第 1 个选项（0.2.44 真机实测）。
    def _a11y_button_has_no_action(node):
        try:
            return getattr(node, "action", None) is None
        except Exception:
            return False

    def _a11y_choice_options():
        """choice 屏的选项文本：只算按钮。

        0.2.44 真机发现：choice 屏的题目文字也是 Text，先前列选项时把题目
        当成第 1 项（「选项 3 个：1 问题是…；2 去公园；3 回家」），编号整体错位。
        做法：优先取 focus_list（可聚焦的必是按钮），拿不到再遍历显示树但只认按钮。
        """
        out = []
        for sname, txt, d in _a11y_focus_entries(prefix=u"choice"):
            if _a11y_button_has_no_action(d):
                continue
            _a11y_add_unique(out, txt, 12)
        if out:
            return out[:12]
        try:
            nodes = _a11y_screen_nodes("choice")
        except Exception:
            return out
        for node in nodes:
            try:
                if _a11y_duck_role(node) != u"按钮":
                    continue
                if _a11y_button_has_no_action(node):
                    continue
            except Exception:
                continue
            txt = _a11y_displayable_text(node)
            if txt:
                _a11y_add_unique(out, txt, 12)
        return out[:12]

    def _a11y_choice_prompt():
        """choice 屏上方的提示文字（题目/说明）。这些文字不是按钮，focus_list 读不到。"""
        try:
            nodes = _a11y_screen_nodes("choice")
        except Exception:
            return u""
        option_keys = set()
        for t in _a11y_choice_options():
            option_keys.add(_a11y_text_key(t))
        parts = []
        for node in nodes:
            try:
                if _a11y_duck_role(node) == u"按钮":
                    continue
            except Exception:
                pass
            txt = _a11y_displayable_text(node)
            if not txt:
                continue
            key = _a11y_text_key(txt)
            if not key or key in option_keys:
                continue
            _a11y_add_unique(parts, _a11y_translate_text(txt), 2)
            if len(parts) >= 2:
                break
        return u"；".join(parts)

    def _a11y_menu_tick():
        st = A11yHost
        if not _a11y_speech_ok():
            return
        # 主菜单：只报一次名字，具体按钮交给焦点播报
        try:
            if _a11y_get_screen("main_menu") is not None and not st.main_menu_announced:
                st.main_menu_announced = True
                _a11y_log("菜单", u"主菜单出现")
                if st.speech is not None:
                    st.speech.say(_a11y_u("主菜单"), kind=u"菜单", dedupe=1.0)
        except Exception as exc:
            _a11y_error("menu.main", exc)

        choice = _a11y_choice_screen()
        if choice is None:
            st.choice_sig = u""
            return
        texts = [_a11y_translate_text(t) for t in _a11y_choice_options()]
        if not texts:
            return
        # 选项上方通常有一句题目/说明（不是按钮，focus_list 读不到），
        # 只播选项不播题目，盲人用户会不知道“在选什么”。0.2.16。
        prompt = _a11y_choice_prompt()
        sig = prompt + u"||" + u"|".join(texts)
        if sig == st.choice_sig:
            return
        st.choice_sig = sig
        st.choice_announced = time.time()
        parts = []
        for i, t in enumerate(texts[:12]):
            parts.append(_a11y_u(u"%d %s") % (i + 1, t))
        if prompt:
            line = _a11y_u(u"提示：%s。选项 %d 个：%s") % (prompt, len(texts), u"；".join(parts))
        else:
            line = _a11y_u(u"选项 %d 个：%s") % (len(texts), u"；".join(parts))
        _a11y_log("菜单", line)
        if st.speech is not None:
            st.speech.say(line, kind=u"菜单", interrupt=True, dedupe=0)
        # 抑制焦点播报对第一项的重复朗读
        try:
            cur = renpy.display.focus.get_focused()
            if cur is not None:
                st.focus_key = (id(cur), texts[0])
                st.focus_text = texts[0]
        except Exception:
            pass


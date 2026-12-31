# -*- coding: utf-8 -*-
# ═══════════════════════════════════════════════════════════════════════════
# Gal 无障碍辅助 Demo 快速生成工具（GalA11y Demo） · 01_speech —— Prism v0.18.4 单一语音出口
#
# 架构说明（附录 B2 / B4 / B7）：
#   1) 统一通过 Prism v0.18.4（prism.dll）调用读屏器与系统语音，不再维护 NVDA 直连或 VBS/SAPI 备用后端。
#   2) 引擎自语音保持关闭（init 时强制 False），并接管 config.tts_function 只记日志不发声 → 结构上排除双朗读。
#   3) 自动模式交给 prism_registry_create_best；指定模式严格按后端名初始化，失败绝不静默换路。
# ═══════════════════════════════════════════════════════════════════════════

init -1800 python:
    # os 用 00_contract 里定义的别名 _a11y_os：引擎 00keymap 会 del os（见 00_contract 注释）。
    import sys as _a11y_sys
    import ctypes as _a11y_ctypes

    _A11Y_TTS_PREF = "@@TTS_PREF@@"          # auto / nvda / zdsr / jaws / sapi / log
    _A11Y_SAPI_RATE = @@SAPI_RATE@@          # 保留模板占位符以兼容现有配置

    class _A11yPrismConfig(_a11y_ctypes.Structure):
        _fields_ = [
            ("version", _a11y_ctypes.c_uint8),
            ("registry", _a11y_ctypes.c_void_p),
            ("availability_callback", _a11y_ctypes.c_void_p),
            ("availability_userdata", _a11y_ctypes.c_void_p),
            ("availability_poll_interval_ms", _a11y_ctypes.c_uint32),
            ("availability_debounce_samples", _a11y_ctypes.c_uint32),
            ("availability_backoff_max_ms", _a11y_ctypes.c_uint32),
            ("availability_auto_power_manage", _a11y_ctypes.c_bool),
            ("availability_baseline_callback", _a11y_ctypes.c_void_p),
        ]

    class A11yLogBackend(object):
        """只写日志、不出声；给无声环境与自动化测试用。"""

        name = "日志"

        def available(self):
            return True

        def speak(self, text):
            _a11y_log("朗读", u"[log] %s" % text)

        def stop(self):
            pass

    class A11yPrismBackend(object):
        """Prism v0.18.4 单一语音出口；prism.dll 位数必须与游戏 python 位数一致。"""

        name = "Prism"

        def __init__(self, pref=u"auto"):
            self.pref = _a11y_u(pref).strip().lower()
            self.dll = None
            self.ctx = None
            self.backend = None
            self.reason = u""
            self._load()

        def _candidates(self):
            dirs = []
            env_p = _a11y_os.environ.get("GALA11Y_PRISM_DLL")
            if env_p:
                if _a11y_os.path.isdir(env_p):
                    dirs.append(env_p)
                elif _a11y_os.path.isfile(env_p):
                    return [env_p]
            for getter in ("gamedir", "basedir"):
                try:
                    dirs.append(getattr(renpy.config, getter))
                except Exception:
                    pass
            dirs.append(_a11y_basedir())
            out = []
            for d in dirs:
                if d:
                    out.append(_a11y_os.path.join(d, "prism.dll"))
            out.append("prism.dll")
            return out

        def _load(self):
            if not _a11y_sys.platform.startswith("win"):
                self.reason = u"非 Windows"
                return
            for path in self._candidates():
                try:
                    dll = _a11y_ctypes.CDLL(path)
                    dll.prism_config_init.restype = _A11yPrismConfig
                    dll.prism_init.argtypes = [_a11y_ctypes.POINTER(_A11yPrismConfig)]
                    dll.prism_init.restype = _a11y_ctypes.c_void_p
                    dll.prism_shutdown.argtypes = [_a11y_ctypes.c_void_p]
                    dll.prism_registry_id.argtypes = [_a11y_ctypes.c_void_p, _a11y_ctypes.c_char_p]
                    dll.prism_registry_id.restype = _a11y_ctypes.c_uint64
                    dll.prism_registry_create.argtypes = [_a11y_ctypes.c_void_p, _a11y_ctypes.c_uint64]
                    dll.prism_registry_create.restype = _a11y_ctypes.c_void_p
                    dll.prism_registry_create_best.argtypes = [_a11y_ctypes.c_void_p]
                    dll.prism_registry_create_best.restype = _a11y_ctypes.c_void_p
                    dll.prism_backend_free.argtypes = [_a11y_ctypes.c_void_p]
                    dll.prism_backend_name.argtypes = [_a11y_ctypes.c_void_p]
                    dll.prism_backend_name.restype = _a11y_ctypes.c_char_p
                    dll.prism_backend_initialize.argtypes = [_a11y_ctypes.c_void_p]
                    dll.prism_backend_initialize.restype = _a11y_ctypes.c_int
                    dll.prism_backend_speak.argtypes = [_a11y_ctypes.c_void_p, _a11y_ctypes.c_char_p, _a11y_ctypes.c_bool]
                    dll.prism_backend_speak.restype = _a11y_ctypes.c_int
                    dll.prism_backend_stop.argtypes = [_a11y_ctypes.c_void_p]
                    dll.prism_backend_stop.restype = _a11y_ctypes.c_int

                    cfg = dll.prism_config_init()
                    ctx = dll.prism_init(_a11y_ctypes.byref(cfg))
                    if not ctx:
                        self.reason = u"prism_init 失败 (%s)" % _a11y_u(path)
                        continue

                    backend = None
                    if self.pref in (u"", u"auto"):
                        backend = dll.prism_registry_create_best(ctx)
                    else:
                        mapped = {
                            u"nvda": b"NVDA",
                            u"zdsr": b"ZDSR",
                            u"jaws": b"JAWS",
                            u"sapi": b"SAPI",
                            u"uia": b"UIA",
                        }.get(self.pref, self.pref.encode("utf-8"))
                        bid = dll.prism_registry_id(ctx, mapped)
                        if bid:
                            cand = dll.prism_registry_create(ctx, bid)
                            if cand and dll.prism_backend_initialize(cand) == 0:
                                backend = cand
                            elif cand:
                                dll.prism_backend_free(cand)

                    if backend:
                        self.dll = dll
                        self.ctx = ctx
                        self.backend = backend
                        raw_name = dll.prism_backend_name(backend)
                        if raw_name:
                            try:
                                self.name = u"Prism:" + raw_name.decode("utf-8", "replace")
                            except Exception:
                                self.name = u"Prism"
                        self.reason = u"ok dll=%s" % _a11y_u(path)
                        return

                    dll.prism_shutdown(ctx)
                    self.reason = u"无可用后端 pref=%s dll=%s" % (self.pref, _a11y_u(path))
                    return
                except Exception as exc:
                    self.reason = u"%s (%s)" % (_a11y_u(path), _a11y_u(exc))
            self.dll = None
            self.ctx = None
            self.backend = None

        def available(self):
            return self.dll is not None and self.backend is not None

        def speak(self, text):
            if not self.available():
                return
            try:
                utf8 = _a11y_u(text).encode("utf-8")
                rc = self.dll.prism_backend_speak(self.backend, utf8, True)
                if rc != 0:
                    _a11y_log("错误", u"Prism speak rc=%s" % rc)
            except Exception as exc:
                _a11y_error("prism.speak", exc)

        def stop(self):
            if self.available():
                try:
                    self.dll.prism_backend_stop(self.backend)
                except Exception as exc:
                    _a11y_error("prism.stop", exc)

    class A11ySpeech(object):
        """统一朗读入口：Prism 单一出口 + 日志测试替身；含历史与防重。"""

        def __init__(self):
            self.backends = [A11yPrismBackend(_A11Y_TTS_PREF), A11yLogBackend()]
            self.active = None
            self.history = []
            self.last_text = u""
            self.last_time = 0.0

        def _wanted(self):
            want = _a11y_u(_A11Y_TTS_PREF).strip().lower()
            if want == u"log":
                return [self.backends[-1]]
            return self.backends

        def start(self):
            chain = []
            for b in self._wanted():
                try:
                    ok = b.available()
                except Exception:
                    ok = False
                chain.append(u"%s=%s" % (_a11y_u(b.name), ok))
                if ok and self.active is None:
                    self.active = b
            if self.active is None:
                self.active = self.backends[-1]
            A11yHost.backend = self.active
            A11yHost.backend_name = _a11y_u(self.active.name)
            _a11y_log("后端", u"链条 %s → 采用 %s" % (u" ".join(chain), A11yHost.backend_name))

        def cycle(self):
            avail = []
            for b in self._wanted():
                try:
                    if b.available():
                        avail.append(b)
                except Exception:
                    pass
            if not avail:
                return A11yHost.backend_name
            try:
                idx = avail.index(self.active)
            except Exception:
                idx = -1
            self.active = avail[(idx + 1) % len(avail)]
            A11yHost.backend = self.active
            A11yHost.backend_name = _a11y_u(self.active.name)
            _a11y_log("后端", u"切换到 %s" % A11yHost.backend_name)
            return A11yHost.backend_name

        def say(self, text, kind=u"读", interrupt=True, dedupe=1.2):
            st = A11yHost
            if not _a11y_speech_ok():
                return False
            text = _a11y_clean(text)
            if not text:
                return False
            now = time.time()
            if dedupe and text == self.last_text and (now - self.last_time) < dedupe:
                return False
            if interrupt and self.active is not None:
                try:
                    self.active.stop()
                except Exception:
                    pass
            spoken = False
            try:
                if self.active is not None:
                    self.active.speak(text)
                    spoken = True
            except Exception as exc:
                _a11y_error("speech.say", exc)
            self.last_text = text
            self.last_time = now
            self.history.append(text)
            if len(self.history) > 30:
                del self.history[:-30]
            st.last_text = text
            st.last_time = now
            _a11y_log(kind, u"backend=%s %s" % (A11yHost.backend_name, text))
            return spoken

        def repeat(self):
            if not self.history:
                self.say(A11Y_T["nothing"], kind=u"重读", dedupe=0)
                return
            self.say(self.history[-1], kind=u"重读", dedupe=0)

        def stop(self):
            if self.active is not None:
                try:
                    self.active.stop()
                except Exception:
                    pass

    # ── 接管引擎自语音：只记日志、不发声，结构上排除双朗读 ────────────────
    def _a11y_tts_function(s):
        try:
            _a11y_log("引擎自语音", _a11y_u(s))
        except Exception:
            pass
        return None

    try:
        _a11y_orig_tts = renpy.config.tts_function
        renpy.config.tts_function = _a11y_tts_function
        _a11y_log("接管", u"config.tts_function 已接管（引擎自语音只记日志）")
    except Exception as exc:
        _a11y_error("tts.takeover", exc)

    try:
        renpy.game.preferences.self_voicing = False
        _a11y_log("自语音", u"已强制 preferences.self_voicing=False")
    except Exception as exc:
        _a11y_error("tts.self_voicing", exc)

    A11yHost.speech = A11ySpeech()
    A11yHost.speech.start()

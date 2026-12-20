// 本文件由 Gal 无障碍辅助 Demo 快速生成工具（GalA11y Demo）生成，生成器版本 0.2.92.0。
// 作用：把钩子与兜底轮询抓到的文本整理后交给平台朗读层；集中处理：
//   1) 打字机防抖（五天一夜 DOText/AnimateText、TMP 逐字显现等不再每 0.3 秒打断重念）；
//   2) 增量追加只读新增段（Utage 句内停顿追加、手机聊天/直播间新增消息不重复读旧段）；
//   3) 透明 CanvasGroup 与 maxVisibleCharacters==0 过滤（隐藏缓冲不泄密）；
//   4) 富文本标签与占位噪声清理；
//   5) 与 UniversalNav 悬停揭示联动去重。
// 平台纪律：逐作层只经 Repeat 说话。
using System;
using UnityEngine;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace GalA11y.ForgeGolden
{
    /// <summary>朗读闸门：主钩子走 Say（立即或打字机防抖朗读），辅助钩子走 Note（只进重读缓冲）。</summary>
    internal static class SpeechGate
    {
        private const int MaxTextLength = 1000;
        private const float DuplicateWindowSeconds = 2f;
        private const float MaxTypewriterHoldSeconds = 2.2f;

        private static string _lastSpoken = string.Empty;
        private static float _lastSpokenAt = -999f;
        private static string _lastNoted = string.Empty;

        // 打字机防抖配置（BepInEx/config 可调；0 = 关闭防抖立即朗读）
        private static float _typewriterSettleSeconds = 0.32f;
        private static bool _incrementalAppendOnly = true;
        private static bool _ignoreHiddenCanvas = true;

        // 钩子级打字机防抖槽：只在前缀连续增长（如每字调一次 SetText/DOText）时启用；
        // 正常整句调用 0ms 立即朗读，不增加任何延迟。
        private static string _hookPendingText = string.Empty;
        private static float _hookPendingFirstAt;
        private static float _hookPendingUpdatedAt;
        private static bool _hookHasPending;

        // 选项回显：玩家选完某项后，游戏可能在几秒到几分钟后把同一句作为台词再发一次。
        // 这里登记已选文本，回声到达时只记诊断、不再朗读（避免同一句读两遍）。
        private static readonly HashSet<string> _choiceEchoes = new HashSet<string>(System.StringComparer.Ordinal);

        // 悬停揭示协作：UniversalNav 刚通过悬停读过的文本短时间登记在这里，避免 TickWatcher 重复朗读。
        private static readonly Dictionary<int, string> _hoverSuppressed = new Dictionary<int, string>();
        private static float _hoverSuppressedUntil = -999f;

        // 字段快照：字段是类型级声明，同一类型的多个方法共享同一组字段；
        // 记录每个实例上次读到的字段值，只朗读“本次调用后发生变化”的字段，避免把旧句/调试文本再念一遍。
        private static readonly ConditionalWeakTable<object, Dictionary<string, string>> _fieldSnapshots =
            new ConditionalWeakTable<object, Dictionary<string, string>>();

        // 延迟复查：真机 GalMaster 首句的文本是在钩子返回之后才赋给实例字段的，
        // 当时读不到、之后又没有第二次钩子，于是整句漏读（0.2.6 复验记录 docs/43）。
        // 只在本次读不到时登记，Plugin.Update 里按小间隔复查；等待上限可由配置覆盖（0=关闭）。
        private const float FieldRecheckDelaySeconds = 0.25f;
        private const float DefaultFieldRecheckMaxWaitSeconds = 4.0f;
        private static float _fieldRecheckMaxWaitSeconds = DefaultFieldRecheckMaxWaitSeconds;
        private static readonly List<PendingFieldCheck> _pendingFieldChecks = new List<PendingFieldCheck>();

        private sealed class PendingFieldCheck
        {
            internal System.WeakReference Instance = null!;
            internal string[] FieldNames = System.Array.Empty<string>();
            internal float StartedAt;
            internal float DueAt;
        }

        private sealed class WatchEntry
        {
            internal string SpokenText = string.Empty;
            internal string PendingText = string.Empty;
            internal float FirstChangedAt;
            internal float LastChangedAt;
            internal bool HasPending;
        }

        /// <summary>选中选项后登记文本，供回声去重。</summary>
        internal static void RegisterChoiceEcho(string text)
        {
            if (TryNormalize(text, out var clean))
            {
                _choiceEchoes.Add(clean);
            }
        }

        /// <summary>UniversalNav 悬停揭示朗读后登记：防止文本轮询把刚念过的悬停提示再念一遍。</summary>
        internal static void MarkHoverSpoken(int instanceId, string text)
        {
            if (TryNormalize(text, out var clean))
            {
                _hoverSuppressed[instanceId] = clean;
                _hoverSuppressedUntil = Time.realtimeSinceStartup + 3.0f;
                if (WatchEntries.TryGetValue(instanceId, out var entry))
                {
                    entry.SpokenText = clean;
                    entry.PendingText = clean;
                    entry.HasPending = false;
                }
            }
        }

        /// <summary>供 UniversalNav 悬停前后拍摄屏幕可见文本快照（InstanceID → 清洗后文本）。</summary>
        internal static Dictionary<int, string> SnapshotVisibleTexts()
        {
            var snapshot = new Dictionary<int, string>();
            EnsureWatchTypesLoaded();
            foreach (var type in WatchTypes)
            {
                if (!WatchProps.TryGetValue(type, out var prop))
                {
                    continue;
                }

                UnityEngine.Object[] objects;
                try
                {
                    objects = Resources.FindObjectsOfTypeAll(type);
                }
                catch
                {
                    continue;
                }

                foreach (var obj in objects)
                {
                    var component = obj as Component;
                    if (component == null)
                    {
                        continue;
                    }

                    try
                    {
                        if (!IsComponentEffectivelyVisible(component))
                        {
                            continue;
                        }

                        var raw = prop.GetValue(obj, null) as string;
                        var clean = CleanWatchText(raw);
                        if (!string.IsNullOrEmpty(clean))
                        {
                            snapshot[component.GetInstanceID()] = clean;
                        }
                    }
                    catch
                    {
                        // 忽略单个组件读取失败
                    }
                }
            }

            return snapshot;
        }

        /// <summary>配置延迟复查的等待上限（秒）。0=关闭补读；负数按 0；超过 15 秒按 15 秒。</summary>
        internal static void ConfigureFieldRecheck(float maxWaitSeconds)
        {
            _fieldRecheckMaxWaitSeconds = maxWaitSeconds <= 0f ? 0f : Mathf.Min(maxWaitSeconds, 15f);
        }

        /// <summary>
        /// 字段兜底：有些游戏把台词写在实例字段里（TMP_Text/UI.Text 组件），方法本身没有 string 参数。
        /// 这里按字段名反射取值，拼成一句话再走 Say；读不到就静默，不影响游戏。
        /// </summary>
        internal static void SayFields(object instance, string[] fieldNames)
        {
            var text = CollectFields(instance, fieldNames);
            if (text != null)
            {
                Say(text);
                return;
            }

            ScheduleFieldRecheck(instance, fieldNames);
        }

        /// <summary>字段兜底的辅助出口：只进重读缓冲，不主动出声。</summary>
        internal static void NoteFields(object instance, string[] fieldNames)
        {
            var text = CollectFields(instance, fieldNames);
            if (text != null)
            {
                Note(text);
            }
        }

        /// <summary>
        /// 属性链兜底（0.2.48）：有些框架（如 Utage/宴）的正文入口没有 string 参数，文本挂在实例
        /// 属性链上（例：AdvMessageWindow.Text.OriginalText）。这里按链逐段反射，最后一段取 string 朗读；
        /// 若同实例存在 NameText 说话人属性则自动拼为「说话人：正文」。读不到只记一条诊断，不影响游戏。
        /// </summary>
        internal static void SayPropertyChain(object instance, string[] chain)
        {
            var text = CollectPropertyChain(instance, chain);
            if (text != null)
            {
                var speaker = TryReadSiblingSpeakerName(instance, chain);
                if (!string.IsNullOrEmpty(speaker) && !text.StartsWith(speaker, StringComparison.Ordinal))
                {
                    text = speaker + "：" + text;
                }

                Say(text);
                return;
            }

            A11yHost.Diag("[Speech:chain] 命中钩子但属性链为空（" + DescribeChain(chain) + "），未朗读。");
        }

        /// <summary>属性链兜底的辅助出口：只进重读缓冲，不主动出声。</summary>
        internal static void NotePropertyChain(object instance, string[] chain)
        {
            var text = CollectPropertyChain(instance, chain);
            if (text != null)
            {
                Note(text);
            }
        }

        private static string TryReadSiblingSpeakerName(object instance, string[] chain)
        {
            if (instance == null || chain == null || chain.Length == 0)
            {
                return null;
            }

            try
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                var type = instance.GetType();
                var nameProp = type.GetProperty("NameText", flags) ?? type.GetProperty("CharacterLabel", flags);
                if (nameProp != null && nameProp.GetIndexParameters().Length == 0)
                {
                    var raw = nameProp.GetValue(instance, null) as string;
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        var clean = StripRichText(raw).Trim();
                        if (clean.Length > 0 && clean.Length <= 40)
                        {
                            return clean;
                        }
                    }
                }
            }
            catch
            {
                // 读取说话人失败不影响正文朗读
            }

            return null;
        }

        private static string CollectPropertyChain(object instance, string[] chain)
        {
            if (instance == null || chain == null || chain.Length == 0)
            {
                return null;
            }

            object current = instance;
            try
            {
                for (var i = 0; i < chain.Length; i++)
                {
                    if (current == null || string.IsNullOrEmpty(chain[i]))
                    {
                        return null;
                    }

                    var type = current.GetType();
                    const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                    object next;
                    var property = type.GetProperty(chain[i], flags);
                    if (property != null && property.GetIndexParameters().Length == 0)
                    {
                        next = property.GetValue(current, null);
                    }
                    else
                    {
                        var field = type.GetField(chain[i], flags);
                        next = field != null ? field.GetValue(current) : null;
                    }

                    current = next;
                }

                if (!(current is string raw))
                {
                    return null;
                }

                var clean = raw.Trim();
                return clean.Length == 0 ? null : clean;
            }
            catch (System.Exception ex)
            {
                A11yHost.Diag("[Speech:chain] 读取属性链失败（" + DescribeChain(chain) + "）：" + ex.GetType().Name);
                return null;
            }
        }

        private static string DescribeChain(string[] chain)
        {
            if (chain == null || chain.Length == 0)
            {
                return "空链";
            }

            var parts = new List<string>(chain.Length);
            foreach (var part in chain)
            {
                parts.Add(part ?? "?");
            }

            return string.Join(".", parts.ToArray());
        }

        /// <summary>登记一次延迟复查：同一实例只留一条，避免每个钩子都排一条。</summary>
        private static void ScheduleFieldRecheck(object instance, string[] fieldNames)
        {
            if (_fieldRecheckMaxWaitSeconds <= 0f || instance == null || fieldNames == null || fieldNames.Length == 0)
            {
                return;
            }

            for (var i = 0; i < _pendingFieldChecks.Count; i++)
            {
                if (ReferenceEquals(_pendingFieldChecks[i].Instance.Target, instance))
                {
                    return;
                }
            }

            var now = Time.unscaledTime;
            A11yHost.Diag("[Speech:fields] 已登记延迟复查（" + fieldNames.Length + " 个字段）。");
            _pendingFieldChecks.Add(new PendingFieldCheck
            {
                Instance = new System.WeakReference(instance),
                FieldNames = fieldNames,
                StartedAt = now,
                DueAt = now + FieldRecheckDelaySeconds,
            });
        }

        /// <summary>每帧入口（Plugin.Update 调用）：刷新钩子打字机防抖槽 + 延迟字段复查。</summary>
        internal static void Update()
        {
            FlushHookTypewriterIfReady();

            if (_fieldRecheckMaxWaitSeconds <= 0f || _pendingFieldChecks.Count == 0)
            {
                return;
            }

            var now = Time.unscaledTime;
            for (var i = _pendingFieldChecks.Count - 1; i >= 0; i--)
            {
                var pending = _pendingFieldChecks[i];
                var instance = pending.Instance.Target;
                if (instance == null)
                {
                    _pendingFieldChecks.RemoveAt(i);
                    continue;
                }

                if (now < pending.DueAt)
                {
                    continue;
                }

                _pendingFieldChecks.RemoveAt(i);
                try
                {
                    var text = CollectFields(instance, pending.FieldNames);
                    if (text != null)
                    {
                        A11yHost.Diag("[Speech:fields] 延迟复查补读。");
                        Say(text);
                    }
                    else if (now - pending.StartedAt < _fieldRecheckMaxWaitSeconds)
                    {
                        pending.DueAt = now + FieldRecheckDelaySeconds;
                        _pendingFieldChecks.Add(pending);
                    }
                    else
                    {
                        A11yHost.Diag("[Speech:fields] 延迟复查超时放弃（" + pending.FieldNames.Length + " 个字段）。");
                    }
                }
                catch (System.Exception ex)
                {
                    A11yHost.Diag("[Speech:fields] 延迟复查失败：" + ex.GetType().Name);
                }
            }
        }

        private static void FlushHookTypewriterIfReady()
        {
            if (!_hookHasPending)
            {
                return;
            }

            var now = Time.realtimeSinceStartup;
            if (now - _hookPendingUpdatedAt < _typewriterSettleSeconds
                && now - _hookPendingFirstAt < MaxTypewriterHoldSeconds)
            {
                return;
            }

            var settled = _hookPendingText;
            _hookPendingText = string.Empty;
            _hookHasPending = false;
            SpeakNormalized(settled, allowIncrementalDelta: true);
        }

        private static string CollectFields(object instance, string[] fieldNames)
        {
            if (instance == null || fieldNames == null || fieldNames.Length == 0)
            {
                return null;
            }

            Dictionary<string, string> snapshot = null;
            try
            {
                snapshot = _fieldSnapshots.GetOrCreateValue(instance);
            }
            catch (System.Exception ex)
            {
                A11yHost.Diag("[Speech:fields] 快照失败：" + ex.GetType().Name);
            }

            var all = new List<string>(fieldNames.Length);
            var changed = new List<string>(fieldNames.Length);
            foreach (var name in fieldNames)
            {
                try
                {
                    var field = instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    var text = ExtractText(field != null ? field.GetValue(instance) : null);
                    var clean = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
                    if (snapshot != null)
                    {
                        if (clean != null)
                        {
                            if (!snapshot.TryGetValue(name, out var previous) || !string.Equals(previous, clean, System.StringComparison.Ordinal))
                            {
                                changed.Add(clean);
                            }

                            snapshot[name] = clean;
                        }
                        else
                        {
                            snapshot.Remove(name);
                        }
                    }

                    if (clean != null)
                    {
                        all.Add(clean);
                    }
                }
                catch (System.Exception ex)
                {
                    A11yHost.Diag("[Speech:fields] 读取字段失败 " + name + "：" + ex.GetType().Name);
                }
            }

            var selected = snapshot == null ? all : changed;
            if (selected.Count == 0)
            {
                A11yHost.Diag(all.Count == 0
                    ? "[Speech:fields] 命中钩子但字段为空，未朗读。"
                    : "[Speech:fields] 字段与上次相同，跳过（避免重读旧句）。");
                return null;
            }

            var unique = new List<string>(selected.Count);
            foreach (var part in selected)
            {
                if (!unique.Contains(part))
                {
                    unique.Add(part);
                }
            }

            return string.Join("，", unique.ToArray());
        }

        /// <summary>从字段值里取文本：string 直接返回；组件取 text 属性（TMP_Text/UI.Text/TextMesh）。</summary>
        private static string ExtractText(object value)
        {
            if (value == null)
            {
                return null;
            }

            if (value is string direct)
            {
                return direct;
            }

            var property = value.GetType().GetProperty("text", BindingFlags.Instance | BindingFlags.Public);
            return property != null ? property.GetValue(value, null) as string : null;
        }

        /// <summary>
        /// 主朗读出口：
        /// - 正常新句 0ms 立即朗读；
        /// - 检测到短时间内前缀逐字增长（打字机效果，如 DOText/AnimateText 每帧追加字符）时，
        ///   自动转入打字机防抖缓冲，待文字稳定后一次念完，不再反复打断读屏。
        /// </summary>
        internal static void Say(string text)
        {
            if (!TryNormalize(text, out var clean))
            {
                return;
            }

            if (_choiceEchoes.Remove(clean))
            {
                A11yHost.Diag("[Speech:choice-echo] " + clean);
                return;
            }

            var now = Time.realtimeSinceStartup;

            // 若已有待稳定打字机缓冲：
            if (_hookHasPending)
            {
                if (clean == _hookPendingText)
                {
                    return;
                }

                // 继续按前缀增长（典型打字机逐字推进）→ 更新缓冲，等稳定后再念
                if (clean.Length > _hookPendingText.Length
                    && clean.StartsWith(_hookPendingText, StringComparison.Ordinal))
                {
                    _hookPendingText = clean;
                    _hookPendingUpdatedAt = now;
                    return;
                }

                // 换成了完全不同的新句：先把旧缓冲丢弃/让位给新句
                _hookPendingText = string.Empty;
                _hookHasPending = false;
            }

            // 命中短时间内的前缀扩展（例如第一帧刚念出 "今"，0.1s 后变成 "今天"）→ 进入打字机防抖
            if (_typewriterSettleSeconds > 0f
                && _lastSpoken.Length > 0
                && clean.Length > _lastSpoken.Length
                && clean.StartsWith(_lastSpoken, StringComparison.Ordinal)
                && now - _lastSpokenAt < 0.6f)
            {
                _hookPendingText = clean;
                _hookPendingFirstAt = now;
                _hookPendingUpdatedAt = now;
                _hookHasPending = true;
                return;
            }

            SpeakNormalized(clean, allowIncrementalDelta: true);
        }

        private static void SpeakNormalized(string normalized, bool allowIncrementalDelta)
        {
            if (string.IsNullOrEmpty(normalized))
            {
                return;
            }

            var now = Time.realtimeSinceStartup;
            if (normalized == _lastSpoken && now - _lastSpokenAt < DuplicateWindowSeconds)
            {
                return;
            }

            var clean = normalized;
            if (allowIncrementalDelta
                && _incrementalAppendOnly
                && _lastSpoken.Length >= 2
                && normalized.Length > _lastSpoken.Length
                && normalized.StartsWith(_lastSpoken, StringComparison.Ordinal))
            {
                var delta = normalized.Substring(_lastSpoken.Length).Trim();
                if (delta.Length > 0)
                {
                    A11yHost.Diag("[Speech:delta] 仅朗读新增段：" + delta);
                    clean = delta;
                }
            }

            _lastSpoken = normalized;
            _lastSpokenAt = now;
            A11yHost.Diag("[Speech] " + clean);
            Repeat.Say(clean, true);
        }

        /// <summary>辅助出口：只更新重读缓冲，不主动出声（避免同句多念一遍）。</summary>
        internal static void Note(string text)
        {
            if (!TryNormalize(text, out var clean) || clean == _lastNoted)
            {
                return;
            }

            _lastNoted = clean;
            A11yHost.Diag("[Speech:note] " + clean);
            Repeat.Note(clean);
        }

        // 有些游戏会调用“设置标题/标签”的接口并把占位符当正文传进来
        // （真机例子：Naninovel 的 SetTitleText 反复收到 "[8] Empty"）。
        // 这类值不是台词，念出来只会制造噪声，直接丢弃。
        private static readonly Regex PlaceholderTextRx = new Regex(
            @"^(?:\[\d+\])?\s*(?:empty|none|null|n/a|未设置|无内容)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // ── 文本兜底轮询 + 打字机稳定器（0.2.51 / 0.2.91 增强）─────────────────
        // 有些 Unity 游戏（尤其手机聊天/直播间/打字机/未知框架）没能全靠钩子抓到正文：
        // 这里按组件维护独立稳定窗，文本停止变化达到“打字机防抖秒”后再朗读；
        // 若是同框增量追加则只读新增段，彻底消除打字机刷屏与重复念前文。
        private static bool _watchInitialized;
        private static bool _watchTypesLoaded;
        private static bool _watchEnabled;
        private static float _watchInterval = 0.15f;
        private static float _watchTimer;
        private static readonly List<Type> WatchTypes = new List<Type>();
        private static readonly Dictionary<Type, PropertyInfo> WatchProps = new Dictionary<Type, PropertyInfo>();
        private static readonly Dictionary<Type, PropertyInfo> WatchMaxVisibleProps = new Dictionary<Type, PropertyInfo>();
        private static readonly Dictionary<int, WatchEntry> WatchEntries = new Dictionary<int, WatchEntry>();

        internal static void ConfigureWatcher(BepInEx.Configuration.ConfigFile config)
        {
            var enabled = config.Bind("朗读", "文本兜底轮询", true,
                "没识别到正文入口或遇到手机/直播间等特殊文本界面时的兜底：定时扫描界面上的文本组件，经打字机稳定后朗读。默认开。");
            var interval = config.Bind("朗读", "兜底轮询间隔秒", 0.15f,
                "兜底轮询的间隔（秒），越小越灵敏；范围 0.08–2。");
            var settle = config.Bind("朗读", "打字机防抖秒", 0.32f,
                "文本逐字增长（打字机效果）时等待稳定多少秒再朗读；0 表示立即朗读，范围 0–2。");
            var incremental = config.Bind("朗读", "增量只读新增段", true,
                "同一文本框在前文基础上追加新句子时，只朗读新增部分（适用于 Utage 句内停顿、聊天消息等）。");
            var ignoreHidden = config.Bind("朗读", "忽略透明或隐藏面板", true,
                "过滤 CanvasGroup 透明（alpha<=0.01）或 TMP maxVisibleCharacters==0 的未显示文本。");

            _watchEnabled = enabled.Value;
            _watchInterval = Mathf.Clamp(interval.Value, 0.08f, 2f);
            _typewriterSettleSeconds = Mathf.Clamp(settle.Value, 0f, 2f);
            _incrementalAppendOnly = incremental.Value;
            _ignoreHiddenCanvas = ignoreHidden.Value;
            EnsureWatchTypesLoaded();
            _watchInitialized = true;
            A11yHost.Diag("[Speech:watch] 文本兜底轮询：" + (_watchEnabled ? "开" : "关")
                + "，间隔 " + _watchInterval + " 秒，打字机防抖 " + _typewriterSettleSeconds + " 秒。");
        }

        private static void EnsureWatchTypesLoaded()
        {
            if (_watchTypesLoaded)
            {
                return;
            }

            _watchTypesLoaded = true;
            AddWatchType("UnityEngine.UI.Text, UnityEngine.UI");
            AddWatchType("TMPro.TMP_Text, Unity.TextMeshPro");
        }

        private static void AddWatchType(string assemblyQualifiedName)
        {
            try
            {
                var type = Type.GetType(assemblyQualifiedName);
                if (type == null)
                {
                    return;
                }

                var prop = type.GetProperty("text", BindingFlags.Instance | BindingFlags.Public);
                if (prop == null)
                {
                    return;
                }

                WatchTypes.Add(type);
                WatchProps[type] = prop;
                var maxVis = type.GetProperty("maxVisibleCharacters", BindingFlags.Instance | BindingFlags.Public);
                if (maxVis != null)
                {
                    WatchMaxVisibleProps[type] = maxVis;
                }
            }
            catch (Exception ex)
            {
                A11yHost.Diag("[Speech:watch] 找不到文本类型：" + ex.GetType().Name);
            }
        }

        internal static void TickWatcher()
        {
            if (!_watchInitialized || !_watchEnabled)
            {
                return;
            }

            _watchTimer += Time.unscaledDeltaTime;
            if (_watchTimer < _watchInterval)
            {
                return;
            }

            _watchTimer = 0f;
            var now = Time.realtimeSinceStartup;
            if (now > _hoverSuppressedUntil && _hoverSuppressed.Count > 0)
            {
                _hoverSuppressed.Clear();
            }

            foreach (var type in WatchTypes)
            {
                ScanWatchType(type, now);
            }

            FlushSettledWatchEntries(now);

            if (WatchEntries.Count > 4096)
            {
                WatchEntries.Clear();
            }
        }

        // 0.2.52：TMP 富文本标签与纯数字/页码类文本不念（真机实测：<u><size=50>…</s> 与「9」「1/4」都会被读到）。
        private static readonly Regex WatchMarkupRx = new Regex("<[^>]*>", RegexOptions.Compiled);
        private static readonly Regex WatchNumberRx = new Regex("^[0-9]{1,3}(/[0-9]{1,3})?$", RegexOptions.Compiled);
        private static readonly Regex WatchPlaceholderRx = new Regex("^【[\\s?？]{1,12}】$", RegexOptions.Compiled);
        private static readonly Regex WatchResolutionRx = new Regex("^[0-9]{3,4}x[0-9]{3,4}$", RegexOptions.Compiled);

        // 0.2.54：设置项取值取消念（真机实测：Off / On / Windowed / FullScreen 会被当文本读）。
        private static readonly HashSet<string> WatchIgnoreExact = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "on", "off", "true", "false", "yes", "no", "none", "auto", "default",
            "enable", "enabled", "disable", "disabled", "windowed", "fullscreen", "full screen",
            "new text", "new text (legacy)", "text", "???", "? ?",
        };

        internal static string StripRichText(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            return WatchMarkupRx.Replace(text, string.Empty);
        }

        private static string CleanWatchText(string text)
        {
            if (text == null) { return null; }
            var clean = StripRichText(text).Trim();
            if (clean.Length == 0) { return null; }
            if (WatchNumberRx.IsMatch(clean)) { return null; }
            if (WatchResolutionRx.IsMatch(clean)) { return null; }
            if (WatchPlaceholderRx.IsMatch(clean)) { return null; }
            if (WatchIgnoreExact.Contains(clean)) { return null; }
            return clean;
        }

        private static bool IsComponentEffectivelyVisible(Component component)
        {
            if (component == null || !component.gameObject.activeInHierarchy || !component.gameObject.scene.IsValid())
            {
                return false;
            }

            if (component is Behaviour behaviour && !behaviour.enabled)
            {
                return false;
            }

            if (!_ignoreHiddenCanvas)
            {
                return true;
            }

            // 沿父级检查 CanvasGroup.alpha：淡出/隐藏面板经常仍保持 activeInHierarchy==true
            var current = component.transform;
            var depth = 0;
            while (current != null && depth < 16)
            {
                var cg = current.GetComponent<CanvasGroup>();
                if (cg != null && cg.alpha <= 0.01f)
                {
                    return false;
                }

                current = current.parent;
                depth++;
            }

            // TMP_Text.maxVisibleCharacters == 0 表示整段尚未揭示（典型打字机初始缓冲）
            var type = component.GetType();
            foreach (var pair in WatchMaxVisibleProps)
            {
                if (pair.Key.IsAssignableFrom(type))
                {
                    var val = pair.Value.GetValue(component, null);
                    if (val is int maxVis && maxVis == 0)
                    {
                        return false;
                    }

                    break;
                }
            }

            return true;
        }

        private static void ScanWatchType(Type type, float now)
        {
            if (!WatchProps.TryGetValue(type, out var prop))
            {
                return;
            }

            UnityEngine.Object[] objects;
            try
            {
                objects = Resources.FindObjectsOfTypeAll(type);
            }
            catch (Exception ex)
            {
                A11yHost.Diag("[Speech:watch] 扫描失败：" + ex.GetType().Name);
                return;
            }

            foreach (var obj in objects)
            {
                var component = obj as Component;
                if (component == null)
                {
                    continue;
                }

                try
                {
                    if (!IsComponentEffectivelyVisible(component))
                    {
                        continue;
                    }

                    var text = CleanWatchText(prop.GetValue(obj, null) as string);
                    if (string.IsNullOrEmpty(text))
                    {
                        continue;
                    }

                    var id = component.GetInstanceID();
                    if (_hoverSuppressed.TryGetValue(id, out var hoverText)
                        && string.Equals(hoverText, text, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!WatchEntries.TryGetValue(id, out var entry))
                    {
                        entry = new WatchEntry();
                        WatchEntries[id] = entry;
                    }

                    if (string.Equals(entry.SpokenText, text, StringComparison.Ordinal) && !entry.HasPending)
                    {
                        continue;
                    }

                    if (entry.HasPending && string.Equals(entry.PendingText, text, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    // 文本发生了变化：记录进待稳定槽（若打字机防抖为 0，在 Flush 里会立即念）
                    if (!entry.HasPending)
                    {
                        entry.FirstChangedAt = now;
                    }

                    entry.PendingText = text;
                    entry.LastChangedAt = now;
                    entry.HasPending = true;
                }
                catch (Exception ex)
                {
                    A11yHost.Diag("[Speech:watch] 读取失败：" + ex.GetType().Name);
                }
            }
        }

        private static void FlushSettledWatchEntries(float now)
        {
            foreach (var pair in WatchEntries)
            {
                var entry = pair.Value;
                if (!entry.HasPending)
                {
                    continue;
                }

                var quietFor = now - entry.LastChangedAt;
                var heldFor = now - entry.FirstChangedAt;
                if (_typewriterSettleSeconds > 0f
                    && quietFor < _typewriterSettleSeconds
                    && heldFor < MaxTypewriterHoldSeconds)
                {
                    continue;
                }

                var text = entry.PendingText;
                var prev = entry.SpokenText;
                entry.SpokenText = text;
                entry.HasPending = false;

                if (string.IsNullOrEmpty(text) || string.Equals(text, prev, StringComparison.Ordinal))
                {
                    continue;
                }

                var toSpeak = text;
                if (_incrementalAppendOnly
                    && prev.Length >= 2
                    && text.Length > prev.Length
                    && text.StartsWith(prev, StringComparison.Ordinal))
                {
                    var delta = text.Substring(prev.Length).Trim();
                    if (delta.Length > 0)
                    {
                        toSpeak = delta;
                    }
                }

                A11yHost.Diag("[Speech:watch] 兜底读到：" + (toSpeak.Length > 40 ? toSpeak.Substring(0, 40) + "…" : toSpeak));
                SpeakNormalized(toSpeak, allowIncrementalDelta: false);
            }
        }

        private static bool TryNormalize(string text, out string clean)
        {
            clean = StripRichText(text ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (clean.Length == 0)
            {
                return false;
            }

            if (PlaceholderTextRx.IsMatch(clean))
            {
                A11yHost.Diag("[Speech:placeholder] 跳过占位文本：" + clean);
                return false;
            }

            if (clean.Length > MaxTextLength)
            {
                clean = clean.Substring(0, MaxTextLength);
            }

            return true;
        }
    }
}
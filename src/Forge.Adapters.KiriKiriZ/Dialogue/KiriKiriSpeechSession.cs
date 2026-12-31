using System.Text;
using System.Text.RegularExpressions;
using GalA11yForge.Core.Speech;

namespace GalA11yForge.Adapters.KiriKiriZ.Dialogue;

public enum KiriKiriLayerSide
{
    Foreground = 0,
    Background = 1,
}

public enum KiriKiriWaitKind
{
    LineWait = 0,   // [l]
    PageWait = 1,   // [p]
    Stop = 2,       // [s]
}

public sealed class KiriKiriChoiceItem
{
    public string Id { get; init; } = string.Empty;
    public string? AccessibleLabel { get; init; }
    public string? FallbackAssetName { get; init; }
    public bool Enabled { get; init; } = true;
}

/// <summary>
/// KiriKiri Z 正文 / 选项 / 焦点 / 重读状态机（严格实现 F01–F15 与附录 A3.2）：
/// - 只接受已验证的前台消息层更新，忽略背面层（F10）；
/// - 逐字更新累积到当前段缓冲，按玩家推进边界（l / p）提交一次，不因重绘重复提交（F01/F11）；
/// - 按单调段号 seq 提交，同文不同句绝不按字符串去重（F02）；
/// - 菜单焦点与分支焦点绝不覆盖正文重读缓存（F05/F07）；
/// - 隐藏原样恢复不重读；读档/切换语言递增 epoch 并清空旧正文与旧选项（F13）；
/// - 全部主动播报统一经由 <see cref="PrismSpeechGateway"/> 单一出口提交。
/// </summary>
public sealed class KiriKiriSpeechSession
{
    private static readonly Regex ControlTagRe = new(@"\[[^\]]+\]|<[^>]+>", RegexOptions.Compiled);

    private readonly PrismSpeechGateway _gateway;
    private readonly StringBuilder _pendingText = new();
    private readonly List<KiriKiriChoiceItem> _choices = new();

    private string? _pendingSpeaker;
    private bool _hasPendingSegment;
    private int _epoch = 1;
    private int _seq;
    private string _lastCommittedDialogue = string.Empty;
    private int _lastCommittedSeq;
    private bool _hidden;
    private bool _inFastForward;
    private bool _inTextInput;
    private bool _choiceLocked;
    private int _focusedChoiceIndex = -1;
    private bool _choiceConfirmedThisScreen;
    private bool _nativeMenuSufficient;
    private bool _foregroundSourceAvailable = true;

    public KiriKiriSpeechSession(PrismSpeechGateway gateway)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
    }

    public int Epoch => _epoch;
    public int CommittedSequence => _seq;
    public string LastCommittedDialogue => _lastCommittedDialogue;
    public bool HasActiveChoices => _choices.Count > 0;
    public int FocusedChoiceIndex => _focusedChoiceIndex;

    public void SetNativeMenuSufficient(bool sufficient) => _nativeMenuSufficient = sufficient;
    public void SetTextInputActive(bool active) => _inTextInput = active;
    public void SetChoiceLocked(bool locked) => _choiceLocked = locked;
    public void SetFastForward(bool active)
    {
        _inFastForward = active;
        if (active)
        {
            // 快进期间清除尚未稳定的旧增量，避免停止后集中补读过期内容（F06）
            _pendingText.Clear();
            _hasPendingSegment = false;
        }
    }

    public void SetForegroundWindowActive(bool active) => _gateway.SetForegroundAndUnlocked(active);

    /// <summary>F10：当前台正文来源依赖历史记录且历史被禁用失效时，明确提示而不重播旧历史。</summary>
    public PrismSpeechOutcome ReportForegroundSourceUnavailable()
    {
        _foregroundSourceAvailable = false;
        _pendingText.Clear();
        _hasPendingSegment = false;
        return _gateway.Submit("正文来源不可用。", "status", _epoch, _seq, interrupt: true);
    }

    /// <summary>接收一次前台/背面字符更新（逐字或换行增量）。</summary>
    public void OnTextUpdate(string? speaker, string textChunk, KiriKiriLayerSide side = KiriKiriLayerSide.Foreground, bool isLineBreak = false)
    {
        if (side != KiriKiriLayerSide.Foreground || !_foregroundSourceAvailable || _hidden)
        {
            return;
        }

        var cleaned = CleanText(textChunk);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            // 空白不清空上一句，也不触发播报（F04）
            return;
        }

        if (!_hasPendingSegment)
        {
            _pendingSpeaker = CleanText(speaker);
            _hasPendingSegment = true;
        }

        if (_pendingText.Length > 0 && isLineBreak)
        {
            _pendingText.Append(' ');
        }
        _pendingText.Append(cleaned);
    }

    /// <summary>
    /// 到达行等待（l）或页等待（p）稳定边界时提交当前段（F01/F02/F03/F04/F11/F12）。
    /// 注意：页等待（p）时即使当前历史行为空，只要前台增量已累积，仍完整提交本段。
    /// </summary>
    public PrismSpeechOutcome? CommitOnWait(KiriKiriWaitKind waitKind)
    {
        if (!_foregroundSourceAvailable || _hidden)
        {
            return null;
        }

        if (waitKind == KiriKiriWaitKind.Stop && _choices.Count > 0)
        {
            // F12：选项停留的 [s] 通知不把选项拼入正文
            _pendingText.Clear();
            _hasPendingSegment = false;
            return null;
        }

        if (!_hasPendingSegment)
        {
            // 同一段重绘或无新增量：绝不重复提交（F01）
            return null;
        }

        var body = _pendingText.ToString().Trim();
        var speaker = _pendingSpeaker;
        _pendingText.Clear();
        _pendingSpeaker = null;
        _hasPendingSegment = false;

        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        var composed = string.IsNullOrWhiteSpace(speaker) ? body : $"{speaker}：{body}";
        _seq++;
        _lastCommittedDialogue = composed;
        _lastCommittedSeq = _seq;

        if (_inFastForward)
        {
            // 快进中不积压播报，只保留最后稳定的一句供停止后听取/重读（F06）
            return null;
        }

        return _gateway.Submit(composed, "dialogue", _epoch, _seq, interrupt: true);
    }

    /// <summary>F06：停止快进后播报最后稳定停住的那一句。</summary>
    public PrismSpeechOutcome? OnFastForwardStopped()
    {
        _inFastForward = false;
        if (string.IsNullOrEmpty(_lastCommittedDialogue))
        {
            return null;
        }
        return _gateway.Submit(_lastCommittedDialogue, "dialogue", _epoch, _lastCommittedSeq, interrupt: true);
    }

    /// <summary>F05：重读最近一条正文。绝不推进剧情；菜单焦点不覆盖正文缓存；空缓存明确提示。</summary>
    public PrismSpeechOutcome RepeatLastDialogue()
    {
        if (_inTextInput)
        {
            return new PrismSpeechOutcome { Skipped = true, Error = PrismError.Ok, Message = "输入框内打字，不抢键。" };
        }

        if (string.IsNullOrEmpty(_lastCommittedDialogue))
        {
            return _gateway.Submit("暂无可重读正文。", "repeat", _epoch, 0, interrupt: true);
        }

        return _gateway.Submit(_lastCommittedDialogue, "repeat", _epoch, _lastCommittedSeq, interrupt: true);
    }

    /// <summary>F05 / F14：菜单焦点变化。若原生菜单通道已可读则跳过避免双读；绝不覆盖正文重读缓存。</summary>
    public PrismSpeechOutcome AnnounceMenuFocus(string label)
    {
        var clean = CleanText(label);
        if (string.IsNullOrWhiteSpace(clean))
        {
            return new PrismSpeechOutcome { Skipped = true, Error = PrismError.Ok };
        }
        return _gateway.Submit(clean, "menu", _epoch, _seq, interrupt: true, nativeChannelSufficient: _nativeMenuSufficient);
    }

    /// <summary>F07 / F14：进入选项界面，清空旧焦点并记录可见选项。</summary>
    public void EnterChoices(IEnumerable<KiriKiriChoiceItem> items)
    {
        _choices.Clear();
        _choices.AddRange(items.Where(i => i.Enabled));
        _focusedChoiceIndex = -1;
        _choiceConfirmedThisScreen = false;
    }

    /// <summary>F07 / F14：观察游戏自身焦点变化。无可靠名称时明确提示，绝不拿文件名当可读选项。</summary>
    public PrismSpeechOutcome? ObserveChoiceFocus(int index)
    {
        if (_choices.Count == 0 || index < 0 || index >= _choices.Count) return null;
        if (index == _focusedChoiceIndex) return null; // 焦点未变不重复提示

        _focusedChoiceIndex = index;
        var item = _choices[index];
        var label = CleanText(item.AccessibleLabel);
        var text = string.IsNullOrWhiteSpace(label)
            ? $"选项名称缺失，{index + 1}/{_choices.Count}"
            : $"{label}，{index + 1}/{_choices.Count}";
        return _gateway.Submit(text, "choice", _epoch, _seq, interrupt: true);
    }

    /// <summary>F07 / A4：确认当前选项。同一屏只允许确认一次，输入框或选择锁期间不拦截。</summary>
    public bool TryConfirmFocusedChoice(out KiriKiriChoiceItem? confirmed)
    {
        confirmed = null;
        if (_inTextInput || _choiceLocked || _choiceConfirmedThisScreen) return false;
        if (_focusedChoiceIndex < 0 || _focusedChoiceIndex >= _choices.Count) return false;
        _choiceConfirmedThisScreen = true;
        confirmed = _choices[_focusedChoiceIndex];
        return true;
    }

    public void ExitChoices()
    {
        _choices.Clear();
        _focusedChoiceIndex = -1;
        _choiceConfirmedThisScreen = false;
    }

    /// <summary>F13：隐藏与原样恢复——暂停提交，恢复后不重读旧句。</summary>
    public void SetHidden(bool hidden)
    {
        _hidden = hidden;
    }

    /// <summary>F13：读档、重开或切换语言——递增 epoch，彻底清空旧正文、重读缓存与旧选项。</summary>
    public void ResetSceneEpoch()
    {
        _epoch++;
        _pendingText.Clear();
        _pendingSpeaker = null;
        _hasPendingSegment = false;
        _lastCommittedDialogue = string.Empty;
        _lastCommittedSeq = 0;
        ExitChoices();
    }

    public static string CleanText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var stripped = ControlTagRe.Replace(raw, string.Empty);
        stripped = stripped.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Replace('\u3000', ' ');
        var sb = new StringBuilder(stripped.Length);
        var prevSpace = false;
        foreach (var c in stripped)
        {
            var isSpace = c == ' ';
            if (isSpace && prevSpace) continue;
            sb.Append(c);
            prevSpace = isSpace;
        }
        return sb.ToString().Trim();
    }
}

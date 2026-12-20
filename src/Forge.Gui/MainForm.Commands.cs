using GalA11yForge.Gui.Core;

namespace GalA11yForge.Gui;

/// <summary>主窗口的交互：输入快照、按钮可用性、执行、二次确认、键盘快捷键。</summary>
public sealed partial class MainForm
{
    private const string EmptyResultHint = "（还没有执行任何命令。先选游戏目录，然后按「识别引擎」或「一键」。）";

    // ───────────────────────── 生命周期 ─────────────────────────

    private void OnFormLoad(object? sender, EventArgs e)
    {
        ApplyStartupOptions();
        ResolveForgeExecutable();
        RefreshAvailability();
        if (!string.IsNullOrWhiteSpace(_startup.GamePath))
        {
            foreach (TabPage page in _mainTabs.TabPages)
            {
                if (page.Name == "MainTab")
                {
                    _mainTabs.SelectedTab = page;
                    break;
                }
            }

            ActiveControl = _gamePathBox;
        }
        else
        {
            ActiveControl = _libraryList;
        }
    }

    private void OnFormShown(object? sender, EventArgs e)
    {
        // 状态行 + LiveSetting 会自动念；测试注入 RecordingNarrationSink 时能断言这句话。
        _narration.Announce(NarrationMessages.Ready(
            File.Exists(EnvironmentPathExpansion.Expand(_forgeExeBox.Text) ?? string.Empty),
            SnapshotInputs().HasGamePath,
            _startup.Problems));

        // 首页「游戏库」：静默只读扫描本机 Steam 与工作区游戏；
        // 「工具与 AI 接口」页：静默刷新工具清单并检查 MCP 健康状态。
        _ = RefreshLibraryOnShownAsync();
        _ = RefreshToolsOnShownAsync();
        BeginInitialMcpHealthCheck();
    }

    private async Task RefreshToolsOnShownAsync()
    {
        try
        {
            await RefreshToolsAsync(announce: false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 启动时静默失败：用户切到工具页点「刷新」会看到具体原因。
        }
    }

    private void ApplyStartupOptions()
    {
        if (!string.IsNullOrWhiteSpace(_startup.GamePath))
        {
            _gamePathBox.Text = _startup.GamePath;
        }

        if (!string.IsNullOrWhiteSpace(_startup.WorkspacePath))
        {
            _workspaceBox.Text = _startup.WorkspacePath;
        }

        if (!string.IsNullOrWhiteSpace(_startup.ForgeExePath))
        {
            _forgeExeBox.Text = _startup.ForgeExePath;
        }

        if (_startup.DryRun)
        {
            _dryRunCheck.Checked = true;
        }
    }

    private void ResolveForgeExecutable()
    {
        var current = EnvironmentPathExpansion.Expand(_forgeExeBox.Text)?.Trim() ?? string.Empty;
        if (current.Length > 0 && File.Exists(current))
        {
            return;
        }

        var resolution = ForgeExeLocator.Resolve(ForgeExeSearchOptions.CreateDefault(current));
        if (resolution.Found)
        {
            _forgeExeBox.Text = resolution.Path!;
            _toolTip.SetToolTip(_forgeExeBox, $"自动找到（{resolution.Source}）：{resolution.Path}");
            return;
        }

        _hintLabel.Text = @"没找到 forge.exe：点「forge.exe(&4)」旁的「浏览…」选 src\Forge.Cli\bin\Release\net8.0\forge.exe。";
        _toolTip.SetToolTip(_hintLabel, _hintLabel.Text);
    }

    // ───────────────────────── 输入与可用性 ─────────────────────────

    private GuiInputs SnapshotInputs()
        => GuiInputs.Create(
            EnvironmentPathExpansion.Expand(_gamePathBox.Text),
            EnvironmentPathExpansion.Expand(_workspaceBox.Text),
            EnvironmentPathExpansion.Expand(_bepInExBox.Text),
            EnvironmentPathExpansion.Expand(_forgeExeBox.Text),
            _dryRunCheck.Checked,
            _busy,
            _running,
            path => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path),
            path => !string.IsNullOrWhiteSpace(path) && File.Exists(path),
            EnvironmentPathExpansion.Expand(_speechLogBox.Text),
            _advancedCheck.Checked,
            EnvironmentPathExpansion.Expand(_ghidraExeBox.Text),
            _advancedCheck.Checked ? TryGetFileSize(EnvironmentPathExpansion.Expand(_ghidraExeBox.Text)) : null,
            _forceCheck.Checked);

    /// <summary>把「工作区」输入框变成可传给播报逻辑的路径；留空返回 null（CLI 会用默认工作区）。</summary>
    private string? WorkspacePathOrNull()
    {
        var path = EnvironmentPathExpansion.Expand(_workspaceBox.Text)?.Trim() ?? string.Empty;
        return path.Length == 0 ? null : path;
    }

    private void RefreshAvailability()
    {
        var inputs = SnapshotInputs();

        foreach (var (kind, button) in _actionButtons)
        {
            var descriptor = ForgeCommands.Of(kind);
            var availability = GuiStateMachine.Evaluate(kind, inputs);
            button.Enabled = availability.Enabled;
            var tip = availability.Enabled ? descriptor.Description : availability.Reason ?? descriptor.Description;
            _toolTip.SetToolTip(button, tip);
            // 禁用按钮也能被读屏读到：把「为什么不能按」写进可访问描述。
            button.AccessibleDescription = availability.Enabled
                ? descriptor.AccessibleDescription
                : $"{descriptor.Title}当前不可用：{availability.Reason}";
        }

        var oneClick = GuiStateMachine.EvaluateOneClick(inputs);
        _oneClickButton.Enabled = oneClick.Enabled;
        _oneClickButton.AccessibleDescription = oneClick.Enabled
            ? "依次执行识别、分析、生成、构建四步；Ren'Py 或 RPG Maker 游戏没有构建步骤，改为生成后安装（会先弹确认框）再自检；任一步失败就停下。Alt 加 O。"
            : $"一键当前不可用：{oneClick.Reason}";
        _toolTip.SetToolTip(_oneClickButton, oneClick.Enabled
            ? "依次执行识别→分析→生成→构建（不安装）。Ren'Py / RPG Maker 游戏会改为生成→安装→自检。Alt+O"
            : oneClick.Reason ?? string.Empty);

        var stop = GuiStateMachine.EvaluateStop(inputs);
        _stopButton.Enabled = stop.Enabled;
        _toolTip.SetToolTip(_stopButton, stop.Enabled ? "中止正在执行的命令（Esc）。" : "当前没有正在执行的操作。");

        if (!_busy)
        {
            _hintLabel.Text = GuiStateMachine.HintText(inputs);
            _toolTip.SetToolTip(_hintLabel, _hintLabel.Text);
        }

        UpdateLibraryActionStates();
    }

    // ───────────────────────── 浏览对话框 ─────────────────────────

    private void BrowseFolder(TextBox target, string title, bool allowCreate)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = title,
            UseDescriptionForTitle = true,
            ShowNewFolderButton = allowCreate,
        };

        var current = EnvironmentPathExpansion.Expand(target.Text)?.Trim() ?? string.Empty;
        if (current.Length > 0 && Directory.Exists(current))
        {
            dialog.SelectedPath = current;
        }

        if (dialog.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            target.Text = dialog.SelectedPath;
            RefreshAvailability();
        }
    }

    private void BrowseFile(TextBox target, string title, string filter)
    {
        using var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = filter,
            CheckFileExists = true,
            Multiselect = false,
        };

        var current = EnvironmentPathExpansion.Expand(target.Text)?.Trim() ?? string.Empty;
        if (current.Length > 0)
        {
            var directory = Path.GetDirectoryName(current);
            if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
            {
                dialog.InitialDirectory = directory;
                dialog.FileName = Path.GetFileName(current);
            }
        }

        if (dialog.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.FileName))
        {
            target.Text = dialog.FileName;
            RefreshAvailability();
        }
    }

    /// <summary>读取文件大小（字节）；文件不存在或读不到时返回 null，不抛异常。</summary>
    private static long? TryGetFileSize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var info = new FileInfo(path.Trim());
            return info.Exists && info.Length > 0 ? info.Length : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ───────────────────────── 执行 ─────────────────────────

    private async Task RunCommandAsync(ForgeCommandKind kind)
    {
        if (!TryBeginCommand(kind, out var inputs))
        {
            return;
        }

        await RunSequenceAsync(new[] { kind }, inputs);
    }

    private async Task RunOneClickAsync()
    {
        if (!TryBeginOneClick(out var inputs))
        {
            return;
        }

        await RunSequenceAsync(ForgeCommands.OneClickSequence, inputs);
    }

    private bool TryBeginCommand(ForgeCommandKind kind, out GuiInputs inputs)
    {
        inputs = SnapshotInputs();
        if (_busy)
        {
            _narration.Announce(NarrationMessages.BusyRejected());
            return false;
        }

        var reason = GuiStateMachine.ValidateBeforeRun(kind, inputs);
        if (reason is not null)
        {
            ShowBlocked(kind, reason);
            return false;
        }

        var descriptor = ForgeCommands.Of(kind);
        if (descriptor.RequiresConfirmation && !inputs.DryRun && !ConfirmWrite(descriptor, inputs))
        {
            _narration.Announce(NarrationMessages.Canceled(descriptor.Title));
            return false;
        }

        return true;
    }

    private bool TryBeginOneClick(out GuiInputs inputs)
    {
        inputs = SnapshotInputs();
        if (_busy)
        {
            _narration.Announce(NarrationMessages.BusyRejected());
            return false;
        }

        var availability = GuiStateMachine.EvaluateOneClick(inputs);
        if (!availability.Enabled)
        {
            ShowBlocked(ForgeCommandKind.Detect, availability.Reason ?? "一键现在不能执行。");
            return false;
        }

        return true;
    }

    private async Task RunSequenceAsync(IReadOnlyList<ForgeCommandKind> sequence, GuiInputs inputs)
    {
        var multiStep = sequence.Count > 1;
        var steps = new List<ForgeCommandKind>(sequence);
        var allGood = true;
        var adapterlessStop = false;
        var renpyRoute = false;
        var rpgmakerRoute = false;
        var tyranoRoute = false;
        var installDeclined = false;
        _cts = new CancellationTokenSource();

        try
        {
            for (var index = 0; index < steps.Count; index++)
            {
                var kind = steps[index];
                var descriptor = ForgeCommands.Of(kind);

                // 多步里碰到要写游戏目录的步骤（Ren'Py 一键会走到「安装」）照样先问一句，默认「否」。
                if (multiStep
                    && descriptor.RequiresConfirmation
                    && !inputs.DryRun
                    && !ConfirmWrite(descriptor, inputs))
                {
                    installDeclined = true;
                    allGood = false;
                    _narration.Announce(NarrationMessages.Canceled(descriptor.Title));
                    break;
                }

                // 开始也要说一声：盲人用户按完 Alt+O 后，第一件事就是确认「它动了没有」。
                _narration.Announce(NarrationMessages.CommandStarted(descriptor.Title, index + 1, steps.Count));
                SetBusy(true, kind);
                var outcome = await ExecuteOneAsync(kind, inputs, _cts.Token).ConfigureAwait(true);
                PresentOutcome(kind, outcome, append: multiStep);

                if (!outcome.IsGood)
                {
                    // 已知引擎但没有内置适配器：不白跑后续构建，改为“高级分析 + 导出报告”。
                    if (multiStep
                        && kind == ForgeCommandKind.Analyze
                        && AdapterlessFlow.IsAdapterlessAnalyzeFailure(outcome.Envelope))
                    {
                        adapterlessStop = true;
                        var family = AdapterlessFlow.TryGetEngineFamily(outcome.Envelope);

                        if (!inputs.Advanced)
                        {
                            SetBusy(true, ForgeCommandKind.Analyze);
                            var advancedOutcome = await ExecuteOneAsync(
                                ForgeCommandKind.Analyze, inputs, _cts.Token, advancedOverride: true).ConfigureAwait(true);
                            PresentOutcome(ForgeCommandKind.Analyze, advancedOutcome, append: true);
                        }

                        SetBusy(true, ForgeCommandKind.Report);
                        var reportOutcome = await ExecuteOneAsync(
                            ForgeCommandKind.Report, inputs, _cts.Token, advancedOverride: true).ConfigureAwait(true);
                        PresentOutcome(ForgeCommandKind.Report, reportOutcome, append: true);
                        allGood = reportOutcome.IsGood;

                        var explanation = AdapterlessFlow.Explain(family);
                        _hintLabel.Text = explanation;
                        _toolTip.SetToolTip(_hintLabel, explanation);
                        _narration.Announce(explanation);
                        break;
                    }

                    allGood = false;
                    break;
                }

                // 识别完才知道引擎家族：Ren'Py 没有 dotnet 构建器，继续构建必然失败，
                // 所以把后面的步骤换成「生成→安装→自检」，让一键在 Ren'Py 上也能走完。
                if (multiStep && !renpyRoute && !rpgmakerRoute && !tyranoRoute && index == 0 && kind == ForgeCommandKind.Detect)
                {
                    var family = AdapterlessFlow.TryGetEngineFamily(outcome.Envelope);
                    if (ForgeCommands.IsRenpy(family))
                    {
                        renpyRoute = true;
                        steps = new List<ForgeCommandKind>(ForgeCommands.RenpyOneClickSequence);
                        index = 0; // 两个序列都以「识别」开头，下一轮自然从「分析」继续
                    }
                    else if (ForgeCommands.IsRpgMaker(family))
                    {
                        rpgmakerRoute = true;
                        steps = new List<ForgeCommandKind>(ForgeCommands.RpgMakerOneClickSequence);
                        index = 0;
                        var note = "识别为 RPG Maker MV/MZ：JS 插件不需要构建，一键将改为 生成→安装→自检。";
                        _hintLabel.Text = note;
                        _toolTip.SetToolTip(_hintLabel, note);
                        _narration.Announce(note);
                    }
                    else if (ForgeCommands.IsTyrano(family))
                    {
                        tyranoRoute = true;
                        steps = new List<ForgeCommandKind>(ForgeCommands.TyranoOneClickSequence);
                        index = 0;
                        var note = "识别为 TyranoScript：JS 注入不需要构建，一键将改为 生成→安装→自检。";
                        _hintLabel.Text = note;
                        _toolTip.SetToolTip(_hintLabel, note);
                        _narration.Announce(note);
                    }
                }

                if (_cts.IsCancellationRequested)
                {
                    allGood = false;
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            allGood = false;
            _resultBox.Text = $"【界面错误】执行中断{Environment.NewLine}{Environment.NewLine}{ex.GetType().Name}：{ex.Message}{Environment.NewLine}";
            _resultBox.SelectionStart = 0;
            _narration.Announce(NarrationMessages.InterfaceError());
        }
        finally
        {
            SetBusy(false, null);
            try
            {
                _cts?.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // 释放失败不影响结果
            }

            _cts = null;
        }

        if (multiStep && !adapterlessStop)
        {
            var summary = installDeclined
                ? "一键已停止：工程已生成，但没有安装（你取消了确认）。要安装请按 Alt+I，装完按 Alt+Y 自检。"
                : allGood
                    ? (renpyRoute || rpgmakerRoute || tyranoRoute
                        ? "一键完成：识别、分析、生成、安装、自检都成功。"
                        : "一键完成：识别、分析、生成、构建都成功。")
                    : "一键已停止：有步骤未成功，结果区里保留了每一步的输出。";
            _hintLabel.Text = summary;
            _toolTip.SetToolTip(_hintLabel, summary);
            _narration.Announce(summary);
        }
    }

    private async Task<ForgeRunOutcome> ExecuteOneAsync(ForgeCommandKind kind, GuiInputs inputs, CancellationToken cancellationToken, bool? advancedOverride = null)
    {
        var descriptor = ForgeCommands.Of(kind);
        var request = new ForgeRequest
        {
            Command = kind,
            GamePath = inputs.GamePath,
            WorkspacePath = inputs.WorkspacePath,
            BepInExPath = inputs.BepInExPath,
            SpeechLogPath = inputs.SpeechLogPath,
            Advanced = advancedOverride ?? inputs.Advanced,
            GhidraExecutablePath = inputs.GhidraExecutablePath,
            DryRun = inputs.DryRun,
            Force = inputs.Force,
        };

        var arguments = ForgeArgumentBuilder.Build(request);
        var commandLine = ForgeArgumentBuilder.Describe(arguments, "forge");

        _hintLabel.Text = $"正在执行「{descriptor.Title}」……按 Esc 或 Alt+X 可停止。";
        _toolTip.SetToolTip(_hintLabel, _hintLabel.Text);

        var progress = new Progress<ProcessLine>(OnProcessLine);
        return await _runner.RunAsync(inputs.ForgeExePath!, commandLine, arguments, progress, cancellationToken);
    }

    private void OnProcessLine(ProcessLine line)
    {
        if (!_busy)
        {
            return;
        }

        if (AutoProgressParser.TryParse(line.Text, out var stage) && stage is not null)
        {
            if (_progress.Style != ProgressBarStyle.Continuous)
            {
                _progress.Style = ProgressBarStyle.Continuous;
                _progress.Minimum = 0;
                _progress.Maximum = 100;
            }

            _progress.Value = stage.Percent;
            var statusLine = stage.FormatStatusLine();
            _hintLabel.Text = statusLine;
            _toolTip.SetToolTip(_hintLabel, statusLine);
            _progress.AccessibleDescription = $"一键流水线进度：{stage.Percent}%，第 {stage.Index}/{stage.Total} 阶段。按 Esc 可停止。";
            return;
        }

        var text = line.Text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        if (text.Length > 120)
        {
            text = text[..120] + "…";
        }

        var title = _running is { } running ? ForgeCommands.Of(running).Title : "操作";
        _hintLabel.Text = $"正在执行「{title}」…… 最近输出（{(line.IsError ? "错误流" : "标准流")}）：{text}";
        _toolTip.SetToolTip(_hintLabel, _hintLabel.Text);
    }

    private void PresentOutcome(ForgeCommandKind kind, ForgeRunOutcome outcome, bool append)
    {
        var descriptor = ForgeCommands.Of(kind);
        var text = ForgeResultTextBuilder.Build(outcome);

        var existing = _resultBox.Text;
        var keepExisting = append && existing.Length > 0 && !string.Equals(existing, EmptyResultHint, StringComparison.Ordinal);
        _resultBox.Text = keepExisting
            ? existing + Environment.NewLine + "————————" + Environment.NewLine + text
            : text;
        _resultBox.SelectionStart = 0;
        _resultBox.SelectionLength = 0;
        _resultBox.ScrollToCaret();

        AddHistory(kind, descriptor, outcome, text);

        // 播报统一走 DiagnoseFlow：成功念结论；失败念错误码并提示「按 Alt+K 诊断」；
        // 诊断命令自己则念「已生成修复简报：<路径>」。状态行走 LiveSetting，读屏会自动念。
        _narration.Announce(DiagnoseFlow.Announcement(kind, outcome, WorkspacePathOrNull()));

        if (Visible)
        {
            // 焦点兜底：UIA 通知在部分读屏（实测 NVDA + WinForms）不会念，
            // 所以执行完成后把焦点放到结果区，让读屏按“控件获得焦点”念出结果首段；
            // 用户按 Shift+Tab 即可回到操作区。失败时同样走这里（更早的版本只处理失败）。
            _resultBox.Focus();
            _resultBox.SelectionStart = 0;
            _resultBox.SelectionLength = 0;
        }
    }

    private void AddHistory(ForgeCommandKind kind, ForgeCommandDescriptor descriptor, ForgeRunOutcome outcome, string text)
    {
        var label = $"{DateTime.Now:HH:mm:ss}　{descriptor.Title}：{outcome.StatusText}（退出码 {outcome.ExitCode}）";
        _history.Insert(0, new HistoryEntry(label, text, outcome.Status));
        _historyList.Items.Insert(0, label);
        while (_history.Count > 50)
        {
            _history.RemoveAt(_history.Count - 1);
            _historyList.Items.RemoveAt(_historyList.Items.Count - 1);
        }
    }

    private void ShowSelectedHistory()
    {
        var index = _historyList.SelectedIndex;
        if (index < 0 || index >= _history.Count)
        {
            _narration.Announce(NarrationMessages.NoHistorySelected());
            return;
        }

        var entry = _history[index];
        _resultBox.Text = entry.Text;
        _resultBox.SelectionStart = 0;
        _resultBox.SelectionLength = 0;
        _resultBox.ScrollToCaret();
        _narration.Announce(NarrationMessages.HistoryRecalled(entry.Label));
    }

    private void OnHistoryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter)
        {
            return;
        }

        ShowSelectedHistory();
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    private void SetBusy(bool busy, ForgeCommandKind? running)
    {
        _busy = busy;
        _running = running;
        _progress.Visible = busy;
        UseWaitCursor = busy;

        foreach (var box in new[] { _gamePathBox, _workspaceBox, _bepInExBox, _forgeExeBox })
        {
            box.ReadOnly = busy;
        }

        _dryRunCheck.Enabled = !busy;
        foreach (var browse in _browseButtons)
        {
            browse.Enabled = !busy;
        }

        RefreshAvailability();

        if (!busy)
        {
            _progress.Visible = false;
            _progress.Style = ProgressBarStyle.Marquee;
            _progress.Value = 0;
            _progress.AccessibleDescription = "正在执行，无法确定进度；按 Esc 可停止。";
        }
    }

    private void StopCurrent()
    {
        if (!_busy)
        {
            _hintLabel.Text = "当前没有正在执行的操作。";
            _toolTip.SetToolTip(_hintLabel, _hintLabel.Text);
            _narration.Announce(NarrationMessages.StopIdle());
            return;
        }

        RequestStop();
    }

    private void RequestStop()
    {
        var cts = _cts;
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
            _hintLabel.Text = "正在停止……（连同子进程一起结束）";
            _toolTip.SetToolTip(_hintLabel, _hintLabel.Text);
            _narration.Announce(NarrationMessages.StopRequested());
        }
        catch (ObjectDisposedException)
        {
            // 刚好执行完并释放了令牌，视为已经停止。
        }
    }

    private void ClearResult()
    {
        _resultBox.Text = "（结果已清空。执行记录仍然保留在下方列表里，选中后按回车可以调回来。）";
        _resultBox.SelectionStart = 0;
        _narration.Announce(NarrationMessages.Cleared());
    }

    private void AnnounceAgain()
    {
        var text = _resultBox.Text;
        if (text.Length > 400)
        {
            text = text[..400] + "……（还有更多，请到结果区阅读）";
        }

        Announce(_statusLabel.Text + "。" + text);
        if (_resultBox.CanFocus)
        {
            _resultBox.Focus();
            _resultBox.SelectionStart = 0;
            _resultBox.SelectionLength = 0;
        }
    }

    private void ShowBlocked(ForgeCommandKind kind, string reason)
    {
        var title = ForgeCommands.Of(kind).Title;
        // 原因必须进状态行并念出来：盲人用户按了 Alt+字母 却什么都不响，会以为界面卡死。
        _narration.Announce(NarrationMessages.CommandBlocked(title, reason));
        _hintLabel.Text = reason;
        _toolTip.SetToolTip(_hintLabel, reason);

        var availability = GuiStateMachine.Evaluate(kind, SnapshotInputs());
        switch (availability.BlockingKind)
        {
            case BlockingKind.MissingGamePath:
            case BlockingKind.GamePathNotFound:
                _gamePathBox.Focus();
                _gamePathBox.SelectAll();
                break;
            case BlockingKind.MissingExecutable:
                _forgeExeBox.Focus();
                _forgeExeBox.SelectAll();
                break;
        }
    }

    private bool ConfirmWrite(ForgeCommandDescriptor descriptor, GuiInputs inputs)
    {
        var lines = new List<string>
        {
            descriptor.Title,
            string.Empty,
            "目标游戏目录：",
            inputs.GamePath ?? "（未指定）",
            string.Empty,
            descriptor.Description,
            string.Empty,
        };

        lines.Add(descriptor.Kind == ForgeCommandKind.Rollback
            ? "回滚会按安装清单移除补丁并还原备份。"
            : "安装前会逐文件备份；之后可以用「回滚补丁」还原。");
        lines.Add(string.Empty);
        lines.Add("确定继续吗？");

        var answer = MessageBox.Show(
            this,
            string.Join(Environment.NewLine, lines),
            $"确认{descriptor.Title}",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);

        return answer == DialogResult.Yes;
    }

    private void Announce(string? text) => _announcer.Announce(text);

    /// <summary>
    /// Alt+字母 的兜底：按钮可用时返回 false，交给 WinForms 正常触发助记符；
    /// 按钮被禁用时当场把原因念出来并返回 true。
    /// 原因：禁用控件不响应助记符，原来按 Alt+O 一点声音都没有，盲人用户会以为界面卡死。
    /// </summary>
    internal bool HandleMnemonicWhenUnavailable(char letter)
    {
        var mnemonic = char.ToUpperInvariant(letter);
        if (!char.IsAsciiLetter(mnemonic))
        {
            return false;
        }

        if (mnemonic == ForgeShortcuts.OneClick)
        {
            var availability = GuiStateMachine.EvaluateOneClick(SnapshotInputs());
            if (availability.Enabled)
            {
                return false;
            }

            ShowBlocked(ForgeCommandKind.Detect, availability.Reason ?? "一键现在不能执行。");
            return true;
        }

        if (mnemonic == ForgeShortcuts.Stop)
        {
            if (_busy)
            {
                return false;
            }

            _narration.Announce(NarrationMessages.StopIdle());
            return true;
        }

        foreach (var shortcut in ForgeShortcuts.Buttons)
        {
            if (shortcut.Mnemonic != mnemonic)
            {
                continue;
            }

            if (!_actionButtons.TryGetValue(shortcut.Kind, out var button) || button.Enabled)
            {
                return false;
            }

            var reason = GuiStateMachine.Evaluate(shortcut.Kind, SnapshotInputs()).Reason
                         ?? $"{ForgeCommands.Of(shortcut.Kind).Title}现在不能执行。";
            ShowBlocked(shortcut.Kind, reason);
            return true;
        }

        return false;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape:
                StopCurrent();
                return true;

            case Keys.F5:
                _ = RunOneClickAsync();
                return true;

            case Keys.Control | Keys.Shift | Keys.R:
                AnnounceAgain();
                return true;

            case Keys.Control | Keys.L:
                ClearResult();
                return true;
        }

        // 只有 Alt（不带 Ctrl/Shift）+ 字母 才走「按了必须有回应」的兜底；其它组合交回 WinForms。
        if ((keyData & Keys.Modifiers) == Keys.Alt
            && (keyData & Keys.KeyCode) is >= Keys.A and <= Keys.Z
            && HandleMnemonicWhenUnavailable((char)(keyData & Keys.KeyCode)))
        {
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }
}

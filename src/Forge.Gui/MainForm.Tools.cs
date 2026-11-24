using System.Text;
using GalA11yForge.Gui.Core;

namespace GalA11yForge.Gui;

/// <summary>
/// 「工具与 AI 接口」页里的工具管理：表格 + 刷新 / 安装下载 / 清理缓存 / 自检。
/// 所有 forge 调用都走 <see cref="ForgeProcessRunner"/>，异步执行，不阻塞界面线程。
/// </summary>
public sealed partial class MainForm
{
    private const string ToolsEmptyHint = "（还没有执行工具命令。先点「刷新清单」。）";

    private readonly List<ToolEntry> _toolEntries = new();

    private ListView _toolsList = null!;
    private Button _toolsRefreshButton = null!;
    private Button _toolsInstallButton = null!;
    private Button _toolsPruneButton = null!;
    private Button _toolsSelfcheckButton = null!;
    private Label _toolsStatusLabel = null!;
    private TextBox _toolsOutputBox = null!;
    private TextBox _toolDetailBox = null!;
    private ToolInventory? _toolInventory;
    private bool _toolsBusy;
    private int _toolsButtonTabIndex;

    /// <summary>工具页整个 TabPage（由 <see cref="BuildMainTabs"/> 挂到主窗口）。</summary>
    private TabPage BuildToolsTabPage()
    {
        var page = new TabPage("工具与 AI 接口")
        {
            Name = "ToolsTab",
            TabIndex = 1,
            Padding = new Padding(2),
            AccessibleName = "工具与 AI 接口",
            AccessibleDescription =
                "工具管理页：列出随包、可下载和仅探测的工具，可刷新、安装/下载、清理缓存、自检；下方是 MCP AI 接口的启动与健康检查。",
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            TabIndex = 0,
            AccessibleName = "工具与 AI 接口布局",
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 112F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 212F));

        layout.Controls.Add(BuildToolsGroup(), 0, 0);
        layout.Controls.Add(BuildToolDetailGroup(), 0, 1);
        layout.Controls.Add(BuildMcpGroup(), 0, 2);

        page.Controls.Add(layout);
        return page;
    }

    private GroupBox BuildToolsGroup()
    {
        var group = new GroupBox
        {
            Text = "工具管理（forge tools list / install / prune / selfcheck）",
            Dock = DockStyle.Fill,
            Padding = new Padding(10, 24, 10, 8),
            TabIndex = 0,
            AccessibleName = "工具管理",
            AccessibleDescription =
                "工具清单表格和四个按钮：刷新清单、安装/下载选中项、清理缓存、自检选中项。命令在后台执行，结果在下方状态行和输出框。",
        };

        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            TabIndex = 0,
            AccessibleName = "工具管理布局",
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 42F));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 24F));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 96F));

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            TabIndex = 0,
            Margin = new Padding(0),
            AccessibleName = "工具操作按钮",
        };

        _toolsRefreshButton = CreateToolButton(
            "刷新清单(&F)",
            "刷新工具清单",
            "重新读取 forge tools list --json，更新状态和缓存占用。",
            () => RefreshToolsAsync(announce: true));
        _toolsInstallButton = CreateToolButton(
            "安装/下载选中项(&N)",
            "安装或下载选中的工具",
            "对选中的工具执行 forge tools install <id> --yes；会先弹确认框。",
            InstallSelectedToolAsync);
        _toolsPruneButton = CreateToolButton(
            "清理缓存(&C)",
            "清理工具缓存",
            "先只读检查可清理量并弹确认框，确认后执行 forge tools prune --apply。",
            PruneToolsCacheAsync);
        _toolsSelfcheckButton = CreateToolButton(
            "自检选中项(&S)",
            "自检选中的工具",
            "执行 forge tools selfcheck <id> --json；旧版组件没有该命令时会给出提示。",
            SelfcheckSelectedToolAsync);

        buttons.Controls.AddRange(new Control[]
        {
            _toolsRefreshButton,
            _toolsInstallButton,
            _toolsPruneButton,
            _toolsSelfcheckButton,
        });
        table.Controls.Add(buttons, 0, 0);

        _toolsList = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            TabIndex = 1,
            AccessibleName = "工具清单",
            AccessibleDescription =
                "工具清单：名称、id、类型（随包/可下载/仅探测）、状态、版本、路径和缓存占用。上下方向键选择，回车朗读选中项详情。",
        };
        _toolsList.Columns.Add("名称", 170);
        _toolsList.Columns.Add("id", 100);
        _toolsList.Columns.Add("类型", 70);
        _toolsList.Columns.Add("状态", 80);
        _toolsList.Columns.Add("版本", 110);
        _toolsList.Columns.Add("路径", 300);
        _toolsList.Columns.Add("缓存占用", 80);
        _toolsList.SelectedIndexChanged += (_, _) => UpdateSelectedToolDetail();
        _toolsList.KeyDown += OnToolsListKeyDown;
        table.Controls.Add(_toolsList, 0, 1);

        _toolsStatusLabel = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Text = "还没有读取工具清单。点「刷新清单」开始。",
            TabIndex = 2,
            AccessibleName = "工具状态",
            AccessibleDescription = "工具清单汇总，或最近一次工具命令的结论。",
        };
        table.Controls.Add(_toolsStatusLabel, 0, 2);

        _toolsOutputBox = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            WordWrap = true,
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Window,
            Text = ToolsEmptyHint,
            TabIndex = 3,
            AccessibleName = "工具命令输出",
            AccessibleDescription = "最近一次工具命令的命令行、退出码、摘要和错误输出节选。",
        };
        table.Controls.Add(_toolsOutputBox, 0, 3);

        group.Controls.Add(table);
        return group;
    }

    private GroupBox BuildToolDetailGroup()
    {
        var group = new GroupBox
        {
            Text = "④ 选中工具详情（只读）",
            Dock = DockStyle.Fill,
            Padding = new Padding(10, 24, 10, 8),
            TabIndex = 1,
            AccessibleName = "工具详情",
        };

        _toolDetailBox = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            WordWrap = true,
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Window,
            Text = "在「工具管理」清单里选一个工具，这里显示版本、路径、用途、许可和安装提示。",
            TabIndex = 0,
            AccessibleName = "选中工具详情",
            AccessibleDescription = "只读文本：版本、路径、缓存占用、来源、用途、说明。",
        };
        group.Controls.Add(_toolDetailBox);
        return group;
    }

    private Button CreateToolButton(string text, string accessibleName, string description, Func<Task> action)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(3),
            TabIndex = _toolsButtonTabIndex++,
            AccessibleName = accessibleName,
            AccessibleDescription = description,
        };
        button.Click += async (_, _) => await RunToolUiTaskAsync(action, "工具操作");
        _toolTip.SetToolTip(button, description);
        return button;
    }

    /// <summary>按钮点击统一兜底：任何异常都变成状态行里的中文提示，不让界面崩。</summary>
    private async Task RunToolUiTaskAsync(Func<Task> action, string operation)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            // 取消不算失败，状态行已经由发起方更新。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var text = $"{operation}失败：{ex.Message}";
            _toolsOutputBox.Text = text;
            AnnounceTools(text);
        }
    }

    private void AssignToolsAutomationIds()
    {
        _toolsList.Name = "ToolList";
        _toolsRefreshButton.Name = "ButtonToolsRefresh";
        _toolsInstallButton.Name = "ButtonToolsInstall";
        _toolsPruneButton.Name = "ButtonToolsPrune";
        _toolsSelfcheckButton.Name = "ButtonToolsSelfcheck";
        _toolsStatusLabel.Name = "ToolsStatusLabel";
        _toolsOutputBox.Name = "ToolsOutputBox";
        _toolDetailBox.Name = "ToolDetailBox";
    }

    // ───────────────────────── 刷新清单 ─────────────────────────

    private async Task RefreshToolsAsync(bool announce)
    {
        if (_toolsBusy)
        {
            return;
        }

        var exe = ToolsForgeExePath();
        if (string.IsNullOrWhiteSpace(exe))
        {
            const string text = "没有找到 forge.exe，无法读取工具清单。请回到「主流程」页，在「forge 可执行文件」里选 src\\Forge.Cli\\bin\\Release\\net8.0\\forge.exe。";
            AnnounceTools(text);
            _toolsOutputBox.Text = text;
            return;
        }

        var command = ToolCommandPlanner.List();
        var outcome = await RunToolCommandAsync(command, "正在读取工具清单……");
        if (outcome is null)
        {
            return;
        }

        if (outcome.Status == ForgeRunStatus.LaunchFailed)
        {
            ShowToolsResult(command, outcome, ToolFeedback.DescribeFailure(outcome, "读取工具清单失败"));
            return;
        }

        var parsed = ToolInventoryParser.Parse(outcome.Stdout);
        if (!parsed.Succeeded || parsed.Inventory is null)
        {
            var error = parsed.Error ?? "工具清单解析失败。";
            if (!outcome.IsGood)
            {
                error = ToolFeedback.DescribeFailure(outcome, "读取工具清单失败") + " " + error;
            }

            ShowToolsResult(command, outcome, error);
            return;
        }

        PopulateToolList(parsed.Inventory);
        var summary = parsed.Inventory.SummaryText;
        if (!outcome.IsGood && !summary.Contains('失', StringComparison.Ordinal))
        {
            summary = ToolFeedback.DescribeFailure(outcome, "读取工具清单失败") + " " + summary;
        }

        _toolsStatusLabel.Text = summary;
        _toolTip.SetToolTip(_toolsStatusLabel, summary);
        _toolsOutputBox.Text = BuildToolCommandText(command, outcome, summary);
        if (announce)
        {
            _narration.Announce(summary);
        }
    }

    private void PopulateToolList(ToolInventory inventory)
    {
        _toolInventory = inventory;
        _toolEntries.Clear();
        _toolEntries.AddRange(inventory.Tools);

        _toolsList.BeginUpdate();
        try
        {
            _toolsList.Items.Clear();
            foreach (var entry in inventory.Tools)
            {
                var item = new ListViewItem(entry.Title) { Tag = entry };
                item.SubItems.Add(entry.Id);
                item.SubItems.Add(entry.KindLabel);
                item.SubItems.Add(entry.StatusText);
                item.SubItems.Add(entry.DisplayVersion);
                item.SubItems.Add(entry.DisplayPath);
                item.SubItems.Add(entry.DisplaySize);
                if (entry.Readiness != ToolReadiness.Ready)
                {
                    item.ForeColor = Color.DarkRed;
                }

                _toolsList.Items.Add(item);
            }
        }
        finally
        {
            _toolsList.EndUpdate();
        }

        if (_toolsList.Items.Count > 0)
        {
            _toolsList.Items[0].Selected = true;
            _toolsList.Items[0].Focused = true;
        }

        UpdateSelectedToolDetail();
    }

    // ───────────────────────── 安装 / 下载 ─────────────────────────

    private async Task InstallSelectedToolAsync()
    {
        if (_toolsBusy)
        {
            return;
        }

        var tool = SelectedTool();
        if (tool is null)
        {
            AnnounceTools("先在工具清单里选一个工具，再点「安装/下载选中项」。");
            return;
        }

        if (!tool.CanInstall)
        {
            AnnounceTools($"「{tool.Title}」是仅探测类工具，forge 不能下载安装；请手动安装后点「刷新清单」。");
            return;
        }

        var answer = MessageBox.Show(
            this,
            ToolFeedback.DescribeInstallConfirmation(tool),
            "确认安装/下载",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes)
        {
            AnnounceTools("已取消安装/下载。");
            return;
        }

        var command = ToolCommandPlanner.Install(tool)!;
        var outcome = await RunToolCommandAsync(command, "正在安装/下载……");
        if (outcome is null)
        {
            return;
        }

        var summary = outcome.IsGood
            ? ToolFeedback.BuildInstallSummary(outcome.Stdout)
            : ToolFeedback.DescribeFailure(outcome, "安装/下载失败");
        ShowToolsResult(command, outcome, summary);
        await RefreshToolsAsync(announce: false);
        _toolsStatusLabel.Text = summary;
        _toolTip.SetToolTip(_toolsStatusLabel, summary);
    }

    // ───────────────────────── 清理缓存 ─────────────────────────

    private async Task PruneToolsCacheAsync()
    {
        if (_toolsBusy)
        {
            return;
        }

        var previewCommand = ToolCommandPlanner.Prune();
        var preview = await RunToolCommandAsync(previewCommand, "正在检查工具缓存……");
        if (preview is null)
        {
            return;
        }

        if (!preview.IsGood)
        {
            ShowToolsResult(previewCommand, preview, ToolFeedback.DescribeFailure(preview, "缓存检查失败"));
            return;
        }

        var previewText = ToolFeedback.BuildPruneSummary(preview.Stdout, applied: false);
        var answer = MessageBox.Show(
            this,
            previewText + Environment.NewLine + Environment.NewLine + "继续清理吗？",
            "确认清理工具缓存",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes)
        {
            AnnounceTools(previewText + " 已取消清理。");
            _toolsStatusLabel.Text = previewText;
            _toolTip.SetToolTip(_toolsStatusLabel, previewText);
            _toolsOutputBox.Text = BuildToolCommandText(previewCommand, preview, previewText);
            return;
        }

        var applyCommand = ToolCommandPlanner.PruneApply();
        var outcome = await RunToolCommandAsync(applyCommand, "正在清理工具缓存……");
        if (outcome is null)
        {
            return;
        }

        var summary = outcome.IsGood
            ? ToolFeedback.BuildPruneSummary(outcome.Stdout, applied: true)
            : ToolFeedback.DescribeFailure(outcome, "清理缓存失败");
        ShowToolsResult(applyCommand, outcome, summary);
        await RefreshToolsAsync(announce: false);
        _toolsStatusLabel.Text = summary;
        _toolTip.SetToolTip(_toolsStatusLabel, summary);
    }

    // ───────────────────────── 自检 ─────────────────────────

    private async Task SelfcheckSelectedToolAsync()
    {
        if (_toolsBusy)
        {
            return;
        }

        var tool = SelectedTool();
        if (tool is null)
        {
            AnnounceTools("先在工具清单里选一个工具，再点「自检选中项」。");
            return;
        }

        var command = ToolCommandPlanner.Selfcheck(tool)!;
        var outcome = await RunToolCommandAsync(command, "正在自检……");
        if (outcome is null)
        {
            return;
        }

        string summary;
        if (outcome.IsGood)
        {
            summary = ToolFeedback.BuildSelfcheckSummary(outcome.Stdout)
                ?? $"自检完成：「{tool.Title}」。" + (string.IsNullOrWhiteSpace(outcome.Message) ? "退出码 0" : outcome.Message!.Trim());
        }
        else if (ToolFeedback.IsUnknownToolSubcommand(outcome, "selfcheck"))
        {
            summary = $"「{tool.Title}」的自检没有执行：{ToolFeedback.SelfcheckUnavailableHint}";
        }
        else
        {
            summary = ToolFeedback.DescribeSelfcheckFailure(outcome);
        }

        ShowToolsResult(command, outcome, summary);
        await RefreshToolsAsync(announce: false);
        _toolsStatusLabel.Text = summary;
        _toolTip.SetToolTip(_toolsStatusLabel, summary);
    }

    // ───────────────────────── 通用 ─────────────────────────

    private string? ToolsForgeExePath()
    {
        var path = SnapshotInputs().ForgeExePath;
        return string.IsNullOrWhiteSpace(path) ? null : path;
    }

    private async Task<ForgeRunOutcome?> RunToolCommandAsync(ToolCommand command, string busyText)
    {
        var exe = ToolsForgeExePath();
        if (string.IsNullOrWhiteSpace(exe))
        {
            AnnounceTools("没有找到 forge.exe，工具命令无法执行。请先回到「主流程」页选择 forge.exe。");
            return null;
        }

        SetToolsBusy(true, busyText);
        _toolsOutputBox.Text = "正在执行：" + command.Describe;
        try
        {
            return await _runner.RunAsync(
                exe,
                command.CommandLine,
                command.Arguments,
                liveProgress: null,
                CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AnnounceTools($"{busyText.TrimEnd('…', '.')}出错：{ex.Message}");
            return null;
        }
        finally
        {
            SetToolsBusy(false);
        }
    }

    private void SetToolsBusy(bool busy, string? statusText = null)
    {
        _toolsBusy = busy;
        if (!string.IsNullOrWhiteSpace(statusText))
        {
            _toolsStatusLabel.Text = statusText!;
            _toolTip.SetToolTip(_toolsStatusLabel, statusText!);
        }

        UpdateToolButtonStates();
    }

    private void UpdateToolButtonStates()
    {
        var idle = !_toolsBusy;
        var tool = SelectedTool();
        _toolsRefreshButton.Enabled = idle;
        _toolsPruneButton.Enabled = idle;
        _toolsInstallButton.Enabled = idle && tool is { CanInstall: true };
        _toolsSelfcheckButton.Enabled = idle && tool is not null;

        _toolsInstallButton.AccessibleDescription = tool is null
            ? "先在工具清单里选一个工具。"
            : tool.CanInstall
                ? $"安装或下载「{tool.Title}」；会先弹出确认框。"
                : $"「{tool.Title}」是仅探测类工具，forge 不能下载安装。";
        _toolsSelfcheckButton.AccessibleDescription = tool is null
            ? "先在工具清单里选一个工具。"
            : $"检查「{tool.Title}」是否可用；需要 0.2.90 及以上的组件。";
    }

    private ToolEntry? SelectedTool()
    {
        if (_toolsList.SelectedIndices.Count == 0)
        {
            return null;
        }

        var index = _toolsList.SelectedIndices[0];
        return index >= 0 && index < _toolEntries.Count ? _toolEntries[index] : null;
    }

    private void UpdateSelectedToolDetail()
    {
        var tool = SelectedTool();
        _toolDetailBox.Text = tool?.Describe()
            ?? (_toolInventory is null
                ? "还没有读取工具清单。点「刷新清单」开始。"
                : "清单里没有工具。");
        UpdateToolButtonStates();
    }

    private void OnToolsListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter)
        {
            return;
        }

        var tool = SelectedTool();
        if (tool is null)
        {
            AnnounceTools("清单里还没有工具，先点「刷新清单」。");
        }
        else
        {
            _narration.Announce(tool.Describe());
        }

        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    private void AnnounceTools(string text)
    {
        _toolsStatusLabel.Text = text;
        _toolTip.SetToolTip(_toolsStatusLabel, text);
        _narration.Announce(text);
    }

    private void ShowToolsResult(ToolCommand command, ForgeRunOutcome outcome, string summary)
    {
        _toolsStatusLabel.Text = summary;
        _toolTip.SetToolTip(_toolsStatusLabel, summary);
        _toolsOutputBox.Text = BuildToolCommandText(command, outcome, summary);
        _narration.Announce(summary);
    }

    private static string BuildToolCommandText(ToolCommand command, ForgeRunOutcome outcome, string summary)
    {
        var builder = new StringBuilder();
        builder.AppendLine("命令：" + command.Describe);
        builder.AppendLine(
            $"结果：{outcome.StatusText}（退出码 {outcome.ExitCode}，耗时 {outcome.Elapsed.TotalSeconds:0.0} 秒）");
        if (outcome.Status == ForgeRunStatus.LaunchFailed && !string.IsNullOrWhiteSpace(outcome.LaunchError))
        {
            builder.AppendLine("启动失败：" + outcome.LaunchError);
        }

        if (!string.IsNullOrWhiteSpace(summary))
        {
            builder.AppendLine("摘要：" + summary);
        }

        AppendRawOutput(builder, "标准错误", outcome.Stderr);
        if (!outcome.IsGood)
        {
            AppendRawOutput(builder, "标准输出", outcome.Stdout);
        }

        return builder.ToString().TrimEnd();
    }

    private static void AppendRawOutput(StringBuilder builder, string label, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var lines = text!
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Take(20);
        var joined = string.Join(Environment.NewLine, lines);
        if (joined.Length > 2000)
        {
            joined = joined[..2000] + "…";
        }

        builder.AppendLine();
        builder.AppendLine(label + "（节选）：");
        builder.AppendLine(joined);
    }
}

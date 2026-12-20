using GalA11yForge.Gui.Core;

namespace GalA11yForge.Gui;

/// <summary>
/// 「游戏库（一键无障碍）」首页签——「幸运破解器」式交互体验（只做无障碍，不破解）：
/// 打开自动发现本机 Steam 与自定义目录中的全部 Galgame，按状态色彩与语义标签清晰分组，
/// 选中即可一键无障碍化、续跑、可视化自定义微调、自检或一键还原。
/// 全部控件手写 TabIndex 与 AccessibleName/Description，NVDA/纯键盘零障碍。
/// </summary>
public sealed partial class MainForm
{
    private readonly List<GameLibraryEntry> _allLibraryGames = new();
    private readonly List<GameLibraryEntry> _visibleLibraryGames = new();
    private readonly List<string> _extraScanRoots = new();

    private TabControl _mainTabs = null!;
    private ListView _libraryList = null!;
    private ComboBox _libraryFilterCombo = null!;
    private TextBox _librarySearchBox = null!;
    private Button _libraryScanButton = null!;
    private Button _libraryAddFolderButton = null!;
    private Button _libraryAutoButton = null!;
    private Button _libraryResumeButton = null!;
    private Button _libraryTuningButton = null!;
    private Button _libraryVerifyButton = null!;
    private Button _libraryRollbackButton = null!;
    private Button _libraryAdvancedButton = null!;
    private Label _librarySummaryLabel = null!;
    private TextBox _libraryDetailBox = null!;
    private ContextMenuStrip _libraryContextMenu = null!;
    private bool _libraryBusy;

    private TabPage BuildLibraryTabPage()
    {
        var page = new TabPage("游戏库")
        {
            Name = "LibraryTab",
            UseVisualStyleBackColor = true,
            TabIndex = 0,
            Padding = new Padding(4, 6, 4, 4),
            AccessibleName = "游戏库页",
            AccessibleDescription = "自动发现本机 Steam 与自定义目录中的游戏，按状态分类显示；选中任意游戏可一键无障碍化、自定义微调、自检或一键还原。",
        };

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            TabIndex = 0,
            AccessibleName = "游戏库布局",
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 150F));

        // 1) 顶部工具栏：扫描 / 添加目录 / 状态筛选 / 搜索
        var toolbar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 1,
            TabIndex = 0,
            AccessibleName = "游戏库工具栏",
        };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 128F));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126F));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48F));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 148F));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48F));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

        _libraryScanButton = new Button
        {
            Text = "扫描本机游戏",
            Dock = DockStyle.Fill,
            Margin = new Padding(2, 4, 4, 4),
            TabIndex = 0,
            AccessibleName = "扫描本机游戏",
            AccessibleDescription = "只读扫描本机 Steam 库、自定义目录和工作区历史，刷新所有游戏的引擎与补丁状态。",
        };
        _libraryScanButton.Click += async (_, _) => await RefreshLibraryAsync(announce: true);
        _toolTip.SetToolTip(_libraryScanButton, "只读扫描本机 Steam 与自定义目录中的所有游戏（F5 也可刷新）。");

        _libraryAddFolderButton = new Button
        {
            Text = "添加游戏目录…",
            Dock = DockStyle.Fill,
            Margin = new Padding(2, 4, 8, 4),
            TabIndex = 1,
            AccessibleName = "添加游戏目录",
            AccessibleDescription = "添加一个自定义游戏目录或游戏库根目录并立即扫描。",
        };
        _libraryAddFolderButton.Click += async (_, _) => await AddLibraryFolderAsync();
        _toolTip.SetToolTip(_libraryAddFolderButton, "添加非 Steam 的游戏目录或总库文件夹。");

        var filterLabel = new Label
        {
            Text = "筛选：",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            TabIndex = 2,
        };

        _libraryFilterCombo = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = new Padding(2, 6, 8, 4),
            TabIndex = 3,
            AccessibleName = "状态筛选",
            AccessibleDescription = "按无障碍状态筛选游戏列表：全部、可一键无障碍、已安装补丁、需准备或异常、已有外部补丁、需人工分析或受限。",
        };
        _libraryFilterCombo.Items.AddRange(new object[]
        {
            "全部游戏",
            "可一键无障碍",
            "已安装补丁",
            "需准备 / 异常",
            "已有外部补丁",
            "需人工 / 受限",
        });
        _libraryFilterCombo.SelectedIndex = 0;
        _libraryFilterCombo.SelectedIndexChanged += (_, _) => ApplyLibraryFilter();

        var searchLabel = new Label
        {
            Text = "搜索：",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            TabIndex = 4,
        };

        _librarySearchBox = new TextBox
        {
            Dock = DockStyle.Fill,
            PlaceholderText = "按游戏名、引擎或路径快速过滤…",
            Margin = new Padding(2, 6, 2, 4),
            TabIndex = 5,
            AccessibleName = "搜索游戏",
            AccessibleDescription = "输入关键词实时过滤游戏列表，支持游戏名、引擎名、状态和路径。",
        };
        _librarySearchBox.TextChanged += (_, _) => ApplyLibraryFilter();

        toolbar.Controls.Add(_libraryScanButton, 0, 0);
        toolbar.Controls.Add(_libraryAddFolderButton, 1, 0);
        toolbar.Controls.Add(filterLabel, 2, 0);
        toolbar.Controls.Add(_libraryFilterCombo, 3, 0);
        toolbar.Controls.Add(searchLabel, 4, 0);
        toolbar.Controls.Add(_librarySearchBox, 5, 0);
        root.Controls.Add(toolbar, 0, 0);

        // 2) 游戏库主列表（ListView）+ 右键/键盘上下文菜单
        var listGroup = new GroupBox
        {
            Text = "本机游戏列表（↑↓ 选择，回车或右键打开无障碍补丁菜单）",
            Dock = DockStyle.Fill,
            Padding = new Padding(8, 22, 8, 6),
            TabIndex = 1,
            AccessibleName = "游戏库列表区",
        };
        var listPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            TabIndex = 0,
        };
        listPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        listPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 22F));

        _libraryContextMenu = BuildLibraryContextMenu();
        _libraryList = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            ContextMenuStrip = _libraryContextMenu,
            TabIndex = 0,
            AccessibleName = "本机游戏列表",
            AccessibleDescription = "显示本机扫描到的全部游戏：无障碍状态、游戏名、引擎与版本、位数、微调/历史和路径。按上下键选择，回车查看详情或执行补丁菜单。",
        };
        _libraryList.Columns.Add("状态", 112);
        _libraryList.Columns.Add("游戏名", 210);
        _libraryList.Columns.Add("引擎与版本", 205);
        _libraryList.Columns.Add("位数", 64);
        _libraryList.Columns.Add("微调/历史", 120);
        _libraryList.Columns.Add("目录", 280);
        _libraryList.SelectedIndexChanged += (_, _) => UpdateSelectedLibraryDetail();
        _libraryList.KeyDown += OnLibraryListKeyDown;
        _libraryList.DoubleClick += (_, _) => ShowLibraryPatchMenuAtSelection();

        _librarySummaryLabel = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Text = "正在准备自动扫描本机游戏……",
            TabIndex = 1,
            AccessibleName = "游戏库统计",
            AccessibleDescription = "当前扫描到的游戏总数和各状态数量。",
        };

        listPanel.Controls.Add(_libraryList, 0, 0);
        listPanel.Controls.Add(_librarySummaryLabel, 0, 1);
        listGroup.Controls.Add(listPanel);
        root.Controls.Add(listGroup, 0, 1);

        // 3) 「无障碍补丁菜单」操作栏（幸运破解器式清晰动作按钮）
        var actionGroup = new GroupBox
        {
            Text = "选中游戏的无障碍菜单",
            Dock = DockStyle.Fill,
            Padding = new Padding(8, 18, 8, 4),
            TabIndex = 2,
            AccessibleName = "无障碍补丁菜单",
        };
        var actions = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 1,
            TabIndex = 0,
        };
        for (var i = 0; i < 6; i++)
        {
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 6F));
        }

        _libraryAutoButton = CreateLibraryActionButton(
            "一键无障碍化",
            "一键无障碍化选中游戏",
            "自动完成识别、分析、策略评估、生成、构建、备份、安装与初检；写盘前会弹出确认框，失败自动回滚。",
            0,
            async () => await RunLibraryCommandAsync(ForgeCommandKind.Auto));

        _libraryResumeButton = CreateLibraryActionButton(
            "续跑流水线",
            "续跑选中游戏的流水线",
            "当游戏停在人工待办或依赖准备节点时，从断点继续执行，不重跑已完成阶段。",
            1,
            async () => await RunLibraryCommandAsync(ForgeCommandKind.AutoResume));

        _libraryTuningButton = CreateLibraryActionButton(
            "自定义微调…",
            "自定义补丁微调",
            "打开可视化补丁微调窗口：勾选/屏蔽钩子、指定主朗读入口、调整最大钩子数或从候选添加自定义钩子。",
            2,
            OpenLibraryTuningEditorAsync);

        _libraryVerifyButton = CreateLibraryActionButton(
            "自检 / 诊断",
            "自检选中游戏补丁",
            "已安装补丁时执行安装后自检，否则生成诊断简报。",
            3,
            RunLibraryVerifyOrDiagnoseAsync);

        _libraryRollbackButton = CreateLibraryActionButton(
            "一键还原/卸载",
            "一键还原选中游戏",
            "按 WAL 事务与安装账本干净移除补丁并恢复全部原始文件，执行前会弹出确认框。",
            4,
            async () => await RunLibraryCommandAsync(ForgeCommandKind.Rollback));

        _libraryAdvancedButton = CreateLibraryActionButton(
            "转到高级分步",
            "转到高级分步页",
            "把当前选中的游戏目录填入「主流程」页并切换过去，用于逐阶段精细调试。",
            5,
            () =>
            {
                OpenSelectedGameInMainTab();
                return Task.CompletedTask;
            });

        actions.Controls.Add(_libraryAutoButton, 0, 0);
        actions.Controls.Add(_libraryResumeButton, 1, 0);
        actions.Controls.Add(_libraryTuningButton, 2, 0);
        actions.Controls.Add(_libraryVerifyButton, 3, 0);
        actions.Controls.Add(_libraryRollbackButton, 4, 0);
        actions.Controls.Add(_libraryAdvancedButton, 5, 0);
        actionGroup.Controls.Add(actions);
        root.Controls.Add(actionGroup, 0, 2);

        // 4) 选中游戏详情卡片
        var detailGroup = new GroupBox
        {
            Text = "选中游戏体检详情（只读；Ctrl+C 可复制）",
            Dock = DockStyle.Fill,
            Padding = new Padding(8, 22, 8, 6),
            TabIndex = 3,
            AccessibleName = "游戏详情区",
        };
        _libraryDetailBox = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            WordWrap = true,
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Window,
            Text = "在上方列表中选一个游戏，这里显示它的引擎、位数、加载器预检、安装状态与推荐操作。",
            TabIndex = 0,
            AccessibleName = "选中游戏详情",
            AccessibleDescription = "只读文本：显示选中游戏的无障碍状态、引擎版本、加载器兼容性、补丁版本与证据。",
        };
        detailGroup.Controls.Add(_libraryDetailBox);
        root.Controls.Add(detailGroup, 0, 3);

        page.Controls.Add(root);
        return page;
    }

    private ContextMenuStrip BuildLibraryContextMenu()
    {
        var menu = new ContextMenuStrip { Name = "LibraryContextMenu" };
        menu.Items.Add("⚡ 一键无障碍化", null, async (_, _) => await RunLibraryCommandAsync(ForgeCommandKind.Auto));
        menu.Items.Add("▶ 续跑流水线", null, async (_, _) => await RunLibraryCommandAsync(ForgeCommandKind.AutoResume));
        menu.Items.Add("🎛️ 自定义微调（开关钩子/主出口）…", null, async (_, _) => await OpenLibraryTuningEditorAsync());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("🔍 安装后自检 / 诊断", null, async (_, _) => await RunLibraryVerifyOrDiagnoseAsync());
        menu.Items.Add("♻️ 一键还原 / 卸载补丁", null, async (_, _) => await RunLibraryCommandAsync(ForgeCommandKind.Rollback));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("⚙ 转到「主流程」高级分步页", null, (_, _) => OpenSelectedGameInMainTab());
        menu.Items.Add("📂 在资源管理器中打开游戏目录", null, (_, _) => OpenSelectedGameFolderInExplorer());
        return menu;
    }

    private Button CreateLibraryActionButton(
        string text,
        string accessibleName,
        string description,
        int tabIndex,
        Func<Task> action)
    {
        var button = new Button
        {
            Text = text,
            Dock = DockStyle.Fill,
            Margin = new Padding(3, 2, 3, 2),
            TabIndex = tabIndex,
            AccessibleName = accessibleName,
            AccessibleDescription = description,
        };
        button.Click += async (_, _) => await RunLibraryUiTaskAsync(action, accessibleName);
        _toolTip.SetToolTip(button, description);
        return button;
    }

    private void AssignLibraryAutomationIds()
    {
        _libraryList.Name = "LibraryGameList";
        _libraryFilterCombo.Name = "LibraryFilterCombo";
        _librarySearchBox.Name = "LibrarySearchBox";
        _libraryScanButton.Name = "ButtonLibraryScan";
        _libraryAddFolderButton.Name = "ButtonLibraryAddFolder";
        _libraryAutoButton.Name = "ButtonLibraryAuto";
        _libraryResumeButton.Name = "ButtonLibraryResume";
        _libraryTuningButton.Name = "ButtonLibraryTuning";
        _libraryVerifyButton.Name = "ButtonLibraryVerify";
        _libraryRollbackButton.Name = "ButtonLibraryRollback";
        _libraryAdvancedButton.Name = "ButtonLibraryOpenAdvanced";
        _librarySummaryLabel.Name = "LibrarySummaryLabel";
        _libraryDetailBox.Name = "LibraryDetailBox";
    }

    private async Task RefreshLibraryOnShownAsync()
    {
        try
        {
            await RefreshLibraryAsync(announce: false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 启动静默扫描失败不弹窗；状态栏已显示原因。
        }
    }

    private async Task RefreshLibraryAsync(bool announce, string? singleGame = null)
    {
        if (_libraryBusy)
        {
            return;
        }

        var exe = ToolsForgeExePath();
        if (string.IsNullOrWhiteSpace(exe))
        {
            const string msg = "尚未找到 forge.exe，无法扫描本机游戏库。请到「主流程」页指定 forge.exe。";
            _librarySummaryLabel.Text = msg;
            if (announce)
            {
                _narration.Announce(msg);
            }

            return;
        }

        _libraryBusy = true;
        UpdateLibraryActionStates();
        _librarySummaryLabel.Text = "正在只读扫描本机游戏库……";
        try
        {
            var command = LibraryCommandPlanner.Scan(WorkspacePathOrNull(), _extraScanRoots, singleGame);
            var outcome = await _runner.RunAsync(exe, command.CommandLine, command.Arguments, liveProgress: null, CancellationToken.None);
            if (outcome.Status == ForgeRunStatus.LaunchFailed)
            {
                var err = "扫描启动失败：" + (outcome.LaunchError ?? "未知错误");
                _librarySummaryLabel.Text = err;
                if (announce)
                {
                    _narration.Announce(err);
                }

                return;
            }

            var parsed = GameLibraryParser.Parse(outcome.Stdout);
            if (!parsed.Succeeded || parsed.Snapshot is null)
            {
                var err = "解析游戏库失败：" + (parsed.Error ?? "返回格式异常");
                _librarySummaryLabel.Text = err;
                if (announce)
                {
                    _narration.Announce(err);
                }

                return;
            }

            var previousPath = SelectedLibraryGame()?.GamePath;
            _allLibraryGames.Clear();
            _allLibraryGames.AddRange(parsed.Snapshot.Games);
            _librarySummaryLabel.Text = parsed.Snapshot.SummaryText;
            _toolTip.SetToolTip(_librarySummaryLabel, parsed.Snapshot.SummaryText);
            ApplyLibraryFilter(previousPath ?? singleGame);

            if (announce)
            {
                _narration.Announce(parsed.Snapshot.SummaryText);
            }
        }
        finally
        {
            _libraryBusy = false;
            UpdateLibraryActionStates();
        }
    }

    private void ApplyLibraryFilter(string? selectGamePath = null)
    {
        var filter = (LibraryStatusFilter)Math.Max(0, _libraryFilterCombo.SelectedIndex);
        var filtered = GameLibraryFilter.Apply(_allLibraryGames, filter, _librarySearchBox.Text);
        _visibleLibraryGames.Clear();
        _visibleLibraryGames.AddRange(filtered);

        _libraryList.BeginUpdate();
        try
        {
            _libraryList.Items.Clear();
            ListViewItem? toSelect = null;
            foreach (var g in _visibleLibraryGames)
            {
                var item = new ListViewItem(g.StatusLabel) { Tag = g };
                item.SubItems.Add(g.Name);
                item.SubItems.Add(g.EngineWithVersion);
                item.SubItems.Add(g.BitnessText);
                item.SubItems.Add(g.HistoryTag);
                item.SubItems.Add(g.GamePath);
                item.ForeColor = ColorForStatus(g.Status);
                _libraryList.Items.Add(item);

                if (!string.IsNullOrWhiteSpace(selectGamePath)
                    && string.Equals(g.GamePath, selectGamePath, StringComparison.OrdinalIgnoreCase))
                {
                    toSelect = item;
                }
            }

            toSelect ??= _libraryList.Items.Count > 0 ? _libraryList.Items[0] : null;
            if (toSelect is not null)
            {
                toSelect.Selected = true;
                toSelect.Focused = true;
            }
        }
        finally
        {
            _libraryList.EndUpdate();
        }

        UpdateSelectedLibraryDetail();
    }

    private static Color ColorForStatus(string status) => status.ToLowerInvariant() switch
    {
        "patched" => Color.DarkGreen,
        "ready_for_auto" => Color.DarkBlue,
        "needs_dependency" or "partial_install" or "dirty_transaction" => Color.SaddleBrown,
        "patched_external" => Color.Indigo,
        "blocked" => Color.DarkRed,
        _ => Color.DimGray,
    };

    private GameLibraryEntry? SelectedLibraryGame()
    {
        if (_libraryList.SelectedIndices.Count == 0)
        {
            return null;
        }

        var idx = _libraryList.SelectedIndices[0];
        return idx >= 0 && idx < _visibleLibraryGames.Count ? _visibleLibraryGames[idx] : null;
    }

    private void UpdateSelectedLibraryDetail()
    {
        var game = SelectedLibraryGame();
        _libraryDetailBox.Text = game?.Describe()
            ?? (_allLibraryGames.Count == 0
                ? "暂未扫描到游戏。可点「扫描本机游戏」或「添加游戏目录…」。"
                : "当前筛选条件下没有匹配的游戏；请切换筛选或清空搜索框。");
        UpdateLibraryActionStates();
    }

    private void UpdateLibraryActionStates()
    {
        var idle = !_libraryBusy && !_busy;
        var hasForge = !string.IsNullOrWhiteSpace(ToolsForgeExePath());
        var game = SelectedLibraryGame();

        _libraryScanButton.Enabled = idle && hasForge;
        _libraryAddFolderButton.Enabled = idle;
        _libraryAutoButton.Enabled = idle && hasForge && game is { IsBlocked: false };
        _libraryResumeButton.Enabled = idle && hasForge && game is { CanResume: true };
        _libraryTuningButton.Enabled = idle && hasForge && game is { IsBlocked: false };
        _libraryVerifyButton.Enabled = idle && hasForge && game is not null;
        _libraryRollbackButton.Enabled = idle && hasForge && game is { CanRollback: true };
        _libraryAdvancedButton.Enabled = !_busy && game is not null;
    }

    private async Task AddLibraryFolderAsync()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "选择一个游戏安装目录，或包含多个游戏的库根目录",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
        };

        if (dialog.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            return;
        }

        var selected = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dialog.SelectedPath));
        // 如果所选目录本身包含 exe/game 目录则当作单个游戏；否则当作总库根目录扫描其子目录。
        var looksLikeSingleGame = Directory.EnumerateFiles(selected, "*.exe", SearchOption.TopDirectoryOnly).Any()
                                  || Directory.Exists(Path.Combine(selected, "game"))
                                  || File.Exists(Path.Combine(selected, "index.html"));
        if (looksLikeSingleGame)
        {
            var parent = Path.GetDirectoryName(selected);
            if (!string.IsNullOrWhiteSpace(parent) && !_extraScanRoots.Contains(parent, StringComparer.OrdinalIgnoreCase))
            {
                _extraScanRoots.Add(parent);
            }

            await RefreshLibraryAsync(announce: true, singleGame: selected);
        }
        else
        {
            if (!_extraScanRoots.Contains(selected, StringComparer.OrdinalIgnoreCase))
            {
                _extraScanRoots.Add(selected);
            }

            await RefreshLibraryAsync(announce: true);
        }
    }

    private async Task RunLibraryCommandAsync(ForgeCommandKind kind)
    {
        var game = SelectedLibraryGame();
        if (game is null)
        {
            _narration.Announce("请先在游戏列表里选一个游戏。");
            return;
        }

        _gamePathBox.Text = game.GamePath;
        RefreshAvailability();
        await RunCommandAsync(kind);
        await RefreshLibraryAsync(announce: false, singleGame: game.GamePath);
    }

    private async Task RunLibraryVerifyOrDiagnoseAsync()
    {
        var game = SelectedLibraryGame();
        if (game is null)
        {
            _narration.Announce("请先在游戏列表里选一个游戏。");
            return;
        }

        var kind = game.CanRollback ? ForgeCommandKind.Verify : ForgeCommandKind.Diagnose;
        _gamePathBox.Text = game.GamePath;
        RefreshAvailability();
        await RunCommandAsync(kind);
    }

    private async Task OpenLibraryTuningEditorAsync()
    {
        var game = SelectedLibraryGame();
        if (game is null)
        {
            _narration.Announce("请先在游戏列表里选一个游戏。");
            return;
        }

        var exe = ToolsForgeExePath();
        if (string.IsNullOrWhiteSpace(exe))
        {
            _narration.Announce("未找到 forge.exe，无法读取补丁微调配置。");
            return;
        }

        _libraryBusy = true;
        UpdateLibraryActionStates();
        TuningSnapshot? snapshot = null;
        try
        {
            var showCmd = LibraryCommandPlanner.TuningShow(game.GamePath, WorkspacePathOrNull());
            var outcome = await _runner.RunAsync(exe, showCmd.CommandLine, showCmd.Arguments, liveProgress: null, CancellationToken.None);
            var parsed = TuningEditorCodec.ParseShowOutput(outcome.Stdout);
            if (!parsed.Succeeded || parsed.Snapshot is null)
            {
                _narration.Announce("读取微调配置失败：" + (parsed.Error ?? outcome.Message ?? "未知错误"));
                return;
            }

            snapshot = parsed.Snapshot;
        }
        finally
        {
            _libraryBusy = false;
            UpdateLibraryActionStates();
        }

        using var dialog = new TuningEditorDialog(game.Name, snapshot);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        if (dialog.ResetRequested)
        {
            var resetCmd = LibraryCommandPlanner.TuningReset(game.GamePath, WorkspacePathOrNull());
            var resetOutcome = await _runner.RunAsync(exe, resetCmd.CommandLine, resetCmd.Arguments, liveProgress: null, CancellationToken.None);
            _narration.Announce(resetOutcome.IsGood ? $"已清除「{game.Name}」的自定义微调，恢复默认方案。" : "重置微调失败。");
            await RefreshLibraryAsync(announce: false, singleGame: game.GamePath);
            return;
        }

        if (string.IsNullOrWhiteSpace(dialog.BuiltTuningJson))
        {
            return;
        }

        var tempFile = Path.Combine(Path.GetTempPath(), $"gala11y-tuning-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(tempFile, dialog.BuiltTuningJson);
            var applyCmd = LibraryCommandPlanner.TuningApply(game.GamePath, WorkspacePathOrNull(), tempFile);
            var applyOutcome = await _runner.RunAsync(exe, applyCmd.CommandLine, applyCmd.Arguments, liveProgress: null, CancellationToken.None);
            if (!applyOutcome.IsGood)
            {
                _narration.Announce("保存微调配置失败：" + (applyOutcome.Message ?? applyOutcome.Stderr));
                return;
            }

            _narration.Announce($"已保存「{game.Name}」的自定义微调。");
        }
        finally
        {
            try
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
            catch (IOException)
            {
                // 忽略临时文件清理异常。
            }
        }

        if (dialog.ReapplyRequested)
        {
            _gamePathBox.Text = game.GamePath;
            var prevForce = _forceCheck.Checked;
            if (game.IsPatched)
            {
                _forceCheck.Checked = true;
            }

            try
            {
                RefreshAvailability();
                await RunCommandAsync(ForgeCommandKind.Auto);
            }
            finally
            {
                _forceCheck.Checked = prevForce;
                RefreshAvailability();
            }
        }

        await RefreshLibraryAsync(announce: false, singleGame: game.GamePath);
    }

    private void OpenSelectedGameInMainTab()
    {
        var game = SelectedLibraryGame();
        if (game is null)
        {
            return;
        }

        _gamePathBox.Text = game.GamePath;
        RefreshAvailability();
        foreach (TabPage page in _mainTabs.TabPages)
        {
            if (page.Name == "MainTab")
            {
                _mainTabs.SelectedTab = page;
                break;
            }
        }

        _narration.Announce($"已载入「{game.Name}」到主流程页，可按 Alt 快捷键分步调试。");
    }

    private void OpenSelectedGameFolderInExplorer()
    {
        var game = SelectedLibraryGame();
        if (game is null || !Directory.Exists(game.GamePath))
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{game.GamePath}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            _narration.Announce("无法打开目录：" + ex.Message);
        }
    }

    private void OnLibraryListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.F5)
        {
            _ = RefreshLibraryAsync(announce: true);
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        if (e.KeyCode == Keys.Enter)
        {
            var game = SelectedLibraryGame();
            if (game is not null)
            {
                _narration.Announce(game.Describe());
                ShowLibraryPatchMenuAtSelection();
            }

            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    private void ShowLibraryPatchMenuAtSelection()
    {
        if (_libraryList.SelectedItems.Count == 0)
        {
            return;
        }

        var bounds = _libraryList.SelectedItems[0].Bounds;
        _libraryContextMenu.Show(_libraryList, new Point(Math.Max(12, bounds.Left + 40), Math.Max(12, bounds.Bottom)));
    }

    private async Task RunLibraryUiTaskAsync(Func<Task> action, string operation)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            // 取消不报错。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _narration.Announce($"{operation}失败：{ex.Message}");
        }
    }
}

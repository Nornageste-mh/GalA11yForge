using GalA11yForge.Gui.Core;

namespace GalA11yForge.Gui;

/// <summary>
/// 「自定义补丁微调」可视化对话框（对应 games/&lt;slug&gt;/tuning.json）：
/// 玩家无需手写 JSON，可直接勾选/关闭补丁点、指定主朗读钩子、调整最大钩子数或从分析候选添加自定义钩子。
/// 全部控件手写 TabIndex 与 AccessibleName/Description，保证 NVDA / 纯键盘完整可用。
/// </summary>
internal sealed class TuningEditorDialog : Form
{
    private readonly TuningSnapshot _snapshot;
    private readonly List<TuningCustomHookItem> _customHooks;

    private readonly CheckedListBox _pointsList = new();
    private readonly ComboBox _mainHookCombo = new();
    private readonly NumericUpDown _maxHooksInput = new();
    private readonly CheckBox _allowMissingCheck = new();
    private readonly ListBox _customHooksList = new();
    private readonly ComboBox _candidateCombo = new();
    private readonly TextBox _customTargetBox = new();
    private readonly TextBox _customSignatureBox = new();
    private readonly Button _addHookButton = new();
    private readonly Button _removeHookButton = new();
    private readonly Button _saveButton = new();
    private readonly Button _saveAndApplyButton = new();
    private readonly Button _resetButton = new();
    private readonly Button _cancelButton = new();

    public TuningEditorDialog(string gameName, TuningSnapshot snapshot)
    {
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _customHooks = snapshot.CustomHooks.ToList();

        SuspendLayout();
        BuildUi(gameName);
        PopulateFromSnapshot();
        ResumeLayout(performLayout: true);
    }

    /// <summary>用户点了「保存并重新应用」时为 true。</summary>
    public bool ReapplyRequested { get; private set; }

    /// <summary>用户点了「恢复默认（清除微调）」时为 true。</summary>
    public bool ResetRequested { get; private set; }

    /// <summary>保存时生成的合法 tuning.json 文本。</summary>
    public string? BuiltTuningJson { get; private set; }

    private void BuildUi(string gameName)
    {
        Text = $"自定义补丁微调 — {gameName}";
        AccessibleName = $"自定义补丁微调对话框，{gameName}";
        AccessibleDescription = "勾选要启用的补丁点、指定主朗读入口、调整最大钩子数或追加自定义钩子；保存后会写入工作区 tuning.json。";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Font;
        MinimumSize = new Size(760, 620);
        Size = new Size(820, 660);
        ShowInTaskbar = false;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(12),
            TabIndex = 0,
            AccessibleName = "微调布局",
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 74F));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42F));

        var infoLabel = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Text = _snapshot.HasPlan
                ? $"配置文件：{_snapshot.TuningPath}（勾选=启用，取消勾选=屏蔽进 dropPoints）"
                : $"当前尚未生成 plan.json：可先配置最大钩子数或自定义钩子，保存后运行一键流水线生效。",
            TabIndex = 0,
            AccessibleName = "微调说明",
        };
        root.Controls.Add(infoLabel, 0, 0);

        // 1) 补丁点开关列表
        var pointsGroup = new GroupBox
        {
            Text = "① 自动识别的补丁点（空格切换启用/屏蔽）",
            Dock = DockStyle.Fill,
            Padding = new Padding(8, 22, 8, 8),
            TabIndex = 1,
            AccessibleName = "补丁点列表区",
        };
        _pointsList.Name = "TuningPointsList";
        _pointsList.Dock = DockStyle.Fill;
        _pointsList.CheckOnClick = true;
        _pointsList.IntegralHeight = false;
        _pointsList.TabIndex = 0;
        _pointsList.AccessibleName = "补丁点开关列表";
        _pointsList.AccessibleDescription = "用上下方向键浏览补丁点，空格键切换启用或屏蔽。";
        pointsGroup.Controls.Add(_pointsList);
        root.Controls.Add(pointsGroup, 0, 1);

        // 2) 主钩子与上限设置
        var optionsGroup = new GroupBox
        {
            Text = "② 主朗读入口与生成选项",
            Dock = DockStyle.Fill,
            Padding = new Padding(8, 22, 8, 6),
            TabIndex = 2,
            AccessibleName = "生成选项区",
        };
        var optionsRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 5,
            RowCount = 1,
            TabIndex = 0,
        };
        optionsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88F));
        optionsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        optionsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 86F));
        optionsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 68F));
        optionsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 185F));

        var mainLabel = new Label
        {
            Text = "主朗读钩子：",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            TabIndex = 0,
        };
        _mainHookCombo.Name = "TuningMainHookCombo";
        _mainHookCombo.Dock = DockStyle.Fill;
        _mainHookCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _mainHookCombo.TabIndex = 1;
        _mainHookCombo.AccessibleName = "主朗读钩子";
        _mainHookCombo.AccessibleDescription = "指定作为主朗读出口的补丁点；选自动默认则按分析得分选择。";

        var maxLabel = new Label
        {
            Text = "最大钩子数：",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            TabIndex = 2,
        };
        _maxHooksInput.Name = "TuningMaxHooksInput";
        _maxHooksInput.Dock = DockStyle.Fill;
        _maxHooksInput.Minimum = 1;
        _maxHooksInput.Maximum = 32;
        _maxHooksInput.Value = 6;
        _maxHooksInput.TabIndex = 3;
        _maxHooksInput.AccessibleName = "最大钩子数";
        _maxHooksInput.AccessibleDescription = "最多生成的朗读钩子数量，范围 1 到 32，默认 6。";

        _allowMissingCheck.Name = "TuningAllowMissingCheck";
        _allowMissingCheck.Text = "允许未验证自定义钩子";
        _allowMissingCheck.Dock = DockStyle.Fill;
        _allowMissingCheck.TextAlign = ContentAlignment.MiddleLeft;
        _allowMissingCheck.TabIndex = 4;
        _allowMissingCheck.AccessibleName = "允许未验证自定义钩子";
        _allowMissingCheck.AccessibleDescription = "勾选后写入 allowMissingHook=true，放行分析未直接发现的方法目标。";

        optionsRow.Controls.Add(mainLabel, 0, 0);
        optionsRow.Controls.Add(_mainHookCombo, 1, 0);
        optionsRow.Controls.Add(maxLabel, 2, 0);
        optionsRow.Controls.Add(_maxHooksInput, 3, 0);
        optionsRow.Controls.Add(_allowMissingCheck, 4, 0);
        optionsGroup.Controls.Add(optionsRow);
        root.Controls.Add(optionsGroup, 0, 2);

        // 3) 自定义追加钩子
        var customGroup = new GroupBox
        {
            Text = "③ 追加自定义钩子（addHooks，可从分析候选快速填入）",
            Dock = DockStyle.Fill,
            Padding = new Padding(8, 22, 8, 8),
            TabIndex = 3,
            AccessibleName = "自定义钩子区",
        };
        var customLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 4,
            TabIndex = 0,
        };
        customLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 86F));
        customLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        customLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96F));
        customLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28F));
        customLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28F));
        customLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28F));
        customLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        customLayout.Controls.Add(new Label { Text = "分析候选：", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        _candidateCombo.Name = "TuningCandidateCombo";
        _candidateCombo.Dock = DockStyle.Fill;
        _candidateCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _candidateCombo.TabIndex = 0;
        _candidateCombo.AccessibleName = "分析候选下拉框";
        _candidateCombo.AccessibleDescription = "从 analyze 发现的高分候选中选一项，会自动填入下方目标框。";
        _candidateCombo.SelectedIndexChanged += (_, _) => OnCandidateSelected();
        customLayout.Controls.Add(_candidateCombo, 1, 0);
        customLayout.SetColumnSpan(_candidateCombo, 2);

        customLayout.Controls.Add(new Label { Text = "目标方法：", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 1);
        _customTargetBox.Name = "TuningCustomTargetBox";
        _customTargetBox.Dock = DockStyle.Fill;
        _customTargetBox.PlaceholderText = "例如 DialogueManager:ShowText";
        _customTargetBox.TabIndex = 1;
        _customTargetBox.AccessibleName = "自定义钩子目标方法";
        customLayout.Controls.Add(_customTargetBox, 1, 1);

        _addHookButton.Name = "ButtonTuningAddHook";
        _addHookButton.Text = "添加(&A)";
        _addHookButton.Dock = DockStyle.Fill;
        _addHookButton.TabIndex = 3;
        _addHookButton.AccessibleName = "添加自定义钩子";
        _addHookButton.Click += (_, _) => AddCustomHook();
        customLayout.Controls.Add(_addHookButton, 2, 1);

        customLayout.Controls.Add(new Label { Text = "完整签名：", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 2);
        _customSignatureBox.Name = "TuningCustomSignatureBox";
        _customSignatureBox.Dock = DockStyle.Fill;
        _customSignatureBox.PlaceholderText = "例如 System.Void DialogueManager::ShowText(System.String)";
        _customSignatureBox.TabIndex = 2;
        _customSignatureBox.AccessibleName = "自定义钩子完整签名";
        customLayout.Controls.Add(_customSignatureBox, 1, 2);

        _removeHookButton.Name = "ButtonTuningRemoveHook";
        _removeHookButton.Text = "移除选中(&D)";
        _removeHookButton.Dock = DockStyle.Fill;
        _removeHookButton.TabIndex = 4;
        _removeHookButton.AccessibleName = "移除选中的自定义钩子";
        _removeHookButton.Click += (_, _) => RemoveSelectedCustomHook();
        customLayout.Controls.Add(_removeHookButton, 2, 2);

        _customHooksList.Name = "TuningCustomHooksList";
        _customHooksList.Dock = DockStyle.Fill;
        _customHooksList.IntegralHeight = false;
        _customHooksList.TabIndex = 5;
        _customHooksList.AccessibleName = "已添加的自定义钩子列表";
        customLayout.Controls.Add(_customHooksList, 0, 3);
        customLayout.SetColumnSpan(_customHooksList, 3);

        customGroup.Controls.Add(customLayout);
        root.Controls.Add(customGroup, 0, 3);

        // 4) 底部按钮栏
        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            TabIndex = 4,
            AccessibleName = "对话框操作按钮",
        };

        _cancelButton.Name = "ButtonTuningCancel";
        _cancelButton.Text = "取消";
        _cancelButton.AutoSize = true;
        _cancelButton.DialogResult = DialogResult.Cancel;
        _cancelButton.TabIndex = 3;
        _cancelButton.AccessibleName = "取消微调";

        _saveButton.Name = "ButtonTuningSave";
        _saveButton.Text = "仅保存(&S)";
        _saveButton.AutoSize = true;
        _saveButton.TabIndex = 1;
        _saveButton.AccessibleName = "保存微调配置";
        _saveButton.Click += (_, _) => CommitAndClose(reapply: false);

        _saveAndApplyButton.Name = "ButtonTuningSaveAndApply";
        _saveAndApplyButton.Text = "保存并重新应用补丁(&P)";
        _saveAndApplyButton.AutoSize = true;
        _saveAndApplyButton.TabIndex = 0;
        _saveAndApplyButton.AccessibleName = "保存并重新应用补丁";
        _saveAndApplyButton.AccessibleDescription = "保存 tuning.json 后立即重新运行一键流水线并应用到游戏。";
        _saveAndApplyButton.Click += (_, _) => CommitAndClose(reapply: true);

        _resetButton.Name = "ButtonTuningReset";
        _resetButton.Text = "恢复默认(&R)";
        _resetButton.AutoSize = true;
        _resetButton.TabIndex = 2;
        _resetButton.AccessibleName = "恢复默认方案";
        _resetButton.AccessibleDescription = "删除 tuning.json，恢复自动生成的默认方案。";
        _resetButton.Click += (_, _) =>
        {
            var confirm = MessageBox.Show(
                this,
                "确定要删除当前游戏的自定义微调（tuning.json），恢复默认方案吗？",
                "确认恢复默认",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2);
            if (confirm == DialogResult.Yes)
            {
                ResetRequested = true;
                DialogResult = DialogResult.OK;
                Close();
            }
        };

        footer.Controls.Add(_cancelButton);
        footer.Controls.Add(_resetButton);
        footer.Controls.Add(_saveButton);
        footer.Controls.Add(_saveAndApplyButton);
        root.Controls.Add(footer, 0, 4);

        CancelButton = _cancelButton;
        AcceptButton = _saveButton;
        Controls.Add(root);
    }

    private void PopulateFromSnapshot()
    {
        _pointsList.Items.Clear();
        _mainHookCombo.Items.Clear();
        _mainHookCombo.Items.Add("（自动默认）");
        var selectedMainIndex = 0;

        foreach (var pt in _snapshot.PatchPoints)
        {
            _pointsList.Items.Add(pt.DisplayText, pt.Enabled);
            _mainHookCombo.Items.Add(pt.Id + " — " + pt.Target);
            if (pt.IsMain || (!string.IsNullOrWhiteSpace(_snapshot.MainPointId)
                              && string.Equals(_snapshot.MainPointId, pt.Id, StringComparison.OrdinalIgnoreCase)))
            {
                selectedMainIndex = _mainHookCombo.Items.Count - 1;
            }
        }

        _mainHookCombo.SelectedIndex = selectedMainIndex;
        _maxHooksInput.Value = Math.Clamp(_snapshot.MaxHooks ?? 6, 1, 32);
        _allowMissingCheck.Checked = _snapshot.AllowMissingHook;

        _candidateCombo.Items.Clear();
        _candidateCombo.Items.Add("（可选：从分析候选中挑选一条）");
        foreach (var c in _snapshot.Candidates)
        {
            _candidateCombo.Items.Add(c.DisplayText);
        }

        _candidateCombo.SelectedIndex = 0;
        RefreshCustomHooksList();
    }

    private void OnCandidateSelected()
    {
        var idx = _candidateCombo.SelectedIndex - 1;
        if (idx < 0 || idx >= _snapshot.Candidates.Count)
        {
            return;
        }

        var cand = _snapshot.Candidates[idx];
        var source = cand.Source;
        var bang = source.IndexOf("!/", StringComparison.Ordinal);
        if (bang >= 0 && bang + 2 < source.Length)
        {
            source = source[(bang + 2)..];
        }

        _customTargetBox.Text = source.Replace("::", ":", StringComparison.Ordinal);
        var sigEvidence = cand.Evidence.FirstOrDefault(e => e.Contains('(') && e.Contains(')'));
        if (!string.IsNullOrWhiteSpace(sigEvidence))
        {
            _customSignatureBox.Text = sigEvidence;
        }
    }

    private void AddCustomHook()
    {
        var target = _customTargetBox.Text.Trim();
        var sig = _customSignatureBox.Text.Trim();
        if (target.Length == 0)
        {
            MessageBox.Show(this, "请先填写目标方法（例如 DialogueManager:ShowText）。", "缺少目标", MessageBoxButtons.OK, MessageBoxIcon.Information);
            _customTargetBox.Focus();
            return;
        }

        _customHooks.Add(new TuningCustomHookItem(target, sig, null));
        _customTargetBox.Clear();
        _customSignatureBox.Clear();
        RefreshCustomHooksList();
    }

    private void RemoveSelectedCustomHook()
    {
        var idx = _customHooksList.SelectedIndex;
        if (idx < 0 || idx >= _customHooks.Count)
        {
            return;
        }

        _customHooks.RemoveAt(idx);
        RefreshCustomHooksList();
    }

    private void RefreshCustomHooksList()
    {
        _customHooksList.Items.Clear();
        foreach (var hook in _customHooks)
        {
            _customHooksList.Items.Add(string.IsNullOrWhiteSpace(hook.Signature)
                ? hook.Target
                : $"{hook.Target}  |  {hook.Signature}");
        }
    }

    private void CommitAndClose(bool reapply)
    {
        var dropPoints = new List<string>();
        for (var i = 0; i < _snapshot.PatchPoints.Count && i < _pointsList.Items.Count; i++)
        {
            if (!_pointsList.GetItemChecked(i))
            {
                dropPoints.Add(_snapshot.PatchPoints[i].Id);
            }
        }

        string? mainPointId = null;
        if (_mainHookCombo.SelectedIndex > 0 && _mainHookCombo.SelectedIndex - 1 < _snapshot.PatchPoints.Count)
        {
            mainPointId = _snapshot.PatchPoints[_mainHookCombo.SelectedIndex - 1].Id;
        }

        int? maxHooks = (int)_maxHooksInput.Value == 6 && _snapshot.MaxHooks is null
            ? null
            : (int)_maxHooksInput.Value;

        BuiltTuningJson = TuningEditorCodec.BuildTuningJson(
            mainPointId,
            dropPoints,
            _customHooks,
            maxHooks,
            _allowMissingCheck.Checked,
            _snapshot.ExtraReferences);
        ReapplyRequested = reapply;
        DialogResult = DialogResult.OK;
        Close();
    }
}

using System.Diagnostics;
using System.Net.Sockets;
using GalA11yForge.Gui.Core;

namespace GalA11yForge.Gui;

/// <summary>
/// 「工具与 AI 接口」页里的 MCP 服务区：启动 / 停止 / 健康检查 / 复制客户端配置。
/// serve 是长驻进程，所以启动时把 <see cref="ForgeProcessRunner"/> 的返回任务保存下来，
/// 停止时取消令牌 —— 运行器会连同子进程树一起结束，不需要另造一套进程抽象。
/// </summary>
public sealed partial class MainForm
{
    private static readonly TimeSpan McpStartupGrace = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan McpCheckInterval = TimeSpan.FromSeconds(3);

    private readonly System.Windows.Forms.Timer _mcpTimer = new() { Interval = (int)McpCheckInterval.TotalMilliseconds };
    private readonly HttpClient _mcpHttp = CreateMcpHttpClient();

    private Label _mcpEndpointLabel = null!;
    private Label _mcpStatusLabel = null!;
    private Label _mcpHintLabel = null!;
    private Button _mcpStartButton = null!;
    private Button _mcpStopButton = null!;
    private Button _mcpCheckButton = null!;
    private Button _mcpCopyConfigButton = null!;
    private TextBox _mcpConfigBox = null!;
    private int _mcpButtonTabIndex;

    private CancellationTokenSource? _serveCts;
    private Task<ForgeRunOutcome>? _serveTask;
    private string? _serveStartError;
    private McpProbeResult? _mcpProbe;
    private McpHealth _mcpHealth = McpHealthEvaluator.Evaluate(processRunning: false);
    private bool _mcpBusy;
    private bool _mcpCheckInFlight;
    private bool _mcpInitialCheckRequested;

    private bool IsServeRunning => _serveTask is { IsCompleted: false };

    private static HttpClient CreateMcpHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(2),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };

        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4) };
    }

    private GroupBox BuildMcpGroup()
    {
        var group = new GroupBox
        {
            Text = "AI 接口（MCP 服务，本机 127.0.0.1:30705）",
            Dock = DockStyle.Fill,
            Padding = new Padding(10, 24, 10, 8),
            TabIndex = 2,
            AccessibleName = "AI 接口",
            AccessibleDescription =
                "本机 MCP 服务：显示 MCP 地址，可启动、停止、检查健康状态，并把客户端配置复制到剪贴板。",
        };

        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            TabIndex = 0,
            AccessibleName = "AI 接口布局",
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 22F));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 24F));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 56F));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        _mcpEndpointLabel = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Text = $"MCP 地址：{McpEndpoint.Url()}（健康检查：{McpEndpoint.HealthUrl()}）",
            TabIndex = 0,
            AccessibleName = "MCP 地址",
            AccessibleDescription = "本机 MCP 服务地址与健康检查地址。",
        };
        table.Controls.Add(_mcpEndpointLabel, 0, 0);

        _mcpStatusLabel = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Text = _mcpHealth.Text,
            Font = new Font(Font, FontStyle.Bold),
            TabIndex = 1,
            AccessibleName = "MCP 服务状态",
            AccessibleDescription = "已连接 / 未启动 / 启动中 / 不可达 / 端口被占用 / 组件不含 AI 服务。",
        };
        table.Controls.Add(_mcpStatusLabel, 0, 1);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            TabIndex = 2,
            Margin = new Padding(0),
            AccessibleName = "AI 接口操作按钮",
        };

        _mcpStartButton = CreateMcpButton(
            "启动 AI 服务(&E)",
            "启动 AI 服务",
            "以 forge serve --port 30705 --workspace <当前工作区> 在后台启动本机 MCP 服务。",
            StartMcpAsync);
        _mcpStopButton = CreateMcpButton(
            "停止(&Q)",
            "停止 AI 服务",
            "结束本窗口启动的 MCP 服务进程（连同子进程）。",
            StopMcpAsync);
        _mcpCheckButton = CreateMcpButton(
            "检查(&H)",
            "检查 AI 服务状态",
            "立即请求 http://127.0.0.1:30705/health 并更新状态；服务运行时会每 3 秒自动检查。",
            () => CheckMcpHealthAsync(announce: true));
        _mcpCopyConfigButton = CreateMcpButton(
            "复制配置(&W)",
            "复制 MCP 客户端配置",
            "把 {\"mcpServers\":{\"gala11y-forge\":{\"url\":\"http://127.0.0.1:30705/mcp\"}}} 复制到剪贴板。",
            CopyMcpConfigAsync);

        buttons.Controls.AddRange(new Control[]
        {
            _mcpStartButton,
            _mcpStopButton,
            _mcpCheckButton,
            _mcpCopyConfigButton,
        });
        table.Controls.Add(buttons, 0, 2);

        _mcpConfigBox = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            WordWrap = false,
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Window,
            Text = McpEndpoint.BuildConfigJson(),
            TabIndex = 3,
            AccessibleName = "MCP 客户端配置",
            AccessibleDescription = "可复制到 AI 客户端的 mcpServers 配置片段。",
        };
        table.Controls.Add(_mcpConfigBox, 0, 3);

        _mcpHintLabel = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Text = McpHintText(),
            TabIndex = 4,
            AccessibleName = "AI 接口提示",
        };
        table.Controls.Add(_mcpHintLabel, 0, 4);

        _mcpTimer.Tick += OnMcpTimerTick;
        group.Controls.Add(table);
        UpdateMcpUi();
        return group;
    }

    private Button CreateMcpButton(string text, string accessibleName, string description, Func<Task> action)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(3),
            TabIndex = _mcpButtonTabIndex++,
            AccessibleName = accessibleName,
            AccessibleDescription = description,
        };
        button.Click += async (_, _) => await RunToolUiTaskAsync(action, "AI 接口操作");
        _toolTip.SetToolTip(button, description);
        return button;
    }

    private string McpHintText()
    {
        if (_mcpHealth.Status == McpHealthStatus.CommandMissing)
        {
            return ToolFeedback.ServeUnavailableHint;
        }

        if (_mcpHealth.Status == McpHealthStatus.LaunchFailed)
        {
            var detail = string.IsNullOrWhiteSpace(_mcpHealth.Detail) ? "未知原因。" : _mcpHealth.Detail!;
            return $"启动失败：{detail} 可检查端口 30705 是否被别的程序占用、工作区是否可写，然后重试。";
        }

        if (_mcpHealth.Status == McpHealthStatus.PortConflict)
        {
            return $"{_mcpHealth.Detail} 关掉占用端口的程序后点「检查」。";
        }

        if (_mcpHealth.Status is McpHealthStatus.Connected or McpHealthStatus.Starting)
        {
            return $"服务地址：{McpEndpoint.Url()}；启动命令：{McpEndpoint.DescribeServeCommand(WorkspacePathOrNull())}。服务在后台常驻，关闭窗口时会自动停止。";
        }

        return $"启动命令：{McpEndpoint.DescribeServeCommand(WorkspacePathOrNull())}。服务启动后常驻后台，AI 客户端即可通过 {McpEndpoint.Url()} 连接。";
    }

    private void UpdateMcpUi()
    {
        var running = IsServeRunning;
        var busy = _mcpBusy;
        _mcpStatusLabel.Text = _mcpHealth.Text;
        _toolTip.SetToolTip(_mcpStatusLabel, _mcpHealth.Text);
        _mcpStartButton.Enabled = !busy && !running;
        _mcpStopButton.Enabled = !busy && (running || _serveCts is not null);
        _mcpCheckButton.Enabled = !busy && !_mcpCheckInFlight;
        _mcpCopyConfigButton.Enabled = true;
        _mcpHintLabel.Text = McpHintText();
        _toolTip.SetToolTip(_mcpHintLabel, _mcpHintLabel.Text);
    }

    private void AssignMcpAutomationIds()
    {
        _mcpEndpointLabel.Name = "McpEndpointLabel";
        _mcpStatusLabel.Name = "McpStatusLabel";
        _mcpHintLabel.Name = "McpHintLabel";
        _mcpConfigBox.Name = "McpConfigBox";
        _mcpStartButton.Name = "ButtonMcpStart";
        _mcpStopButton.Name = "ButtonMcpStop";
        _mcpCheckButton.Name = "ButtonMcpCheck";
        _mcpCopyConfigButton.Name = "ButtonMcpCopyConfig";
    }

    // ───────────────────────── 启动 / 停止 ─────────────────────────

    private async Task StartMcpAsync()
    {
        if (_mcpBusy)
        {
            return;
        }

        if (IsServeRunning)
        {
            AnnounceMcp("AI 服务已经在运行。地址：" + McpEndpoint.Url());
            return;
        }

        var exe = ToolsForgeExePath();
        if (string.IsNullOrWhiteSpace(exe))
        {
            AnnounceMcp("没有找到 forge.exe，无法启动 AI 服务。请先回到「主流程」页选择 forge.exe。");
            return;
        }

        _mcpBusy = true;
        _serveStartError = null;
        _mcpProbe = null;
        _mcpHealth = new McpHealth
        {
            Status = McpHealthStatus.Starting,
            Detail = "正在启动服务进程……",
        };
        UpdateMcpUi();
        AnnounceMcp("正在启动 AI 服务……");

        var cts = new CancellationTokenSource();
        var arguments = McpEndpoint.BuildServeArguments(WorkspacePathOrNull());
        _serveCts = cts;
        _serveTask = _runner.RunAsync(exe, "serve", arguments, liveProgress: null, cts.Token);

        try
        {
            var first = await Task.WhenAny(_serveTask, Task.Delay(McpStartupGrace));
            if (first == _serveTask)
            {
                var outcome = await ReadServeOutcomeAsync(_serveTask);
                _serveTask = null;
                _serveCts = null;
                try
                {
                    cts.Dispose();
                }
                catch (ObjectDisposedException)
                {
                    // 已经释放，忽略。
                }

                _serveStartError = BuildServeStartError(outcome);
                _mcpProbe = null;
                _mcpTimer.Stop();
                _mcpHealth = McpHealthEvaluator.Evaluate(processRunning: false, probe: null, serveStartError: _serveStartError);
                UpdateMcpUi();
                AnnounceMcp(_mcpHealth.Text);
                return;
            }

            _mcpHealth = McpHealthEvaluator.Evaluate(processRunning: true);
            _mcpTimer.Start();
            UpdateMcpUi();
            AnnounceMcp($"AI 服务进程已启动，正在等待健康检查。地址：{McpEndpoint.Url()}");
            await CheckMcpHealthAsync(announce: true);
        }
        finally
        {
            _mcpBusy = false;
            UpdateMcpUi();
        }
    }

    private async Task StopMcpAsync()
    {
        if (_mcpBusy)
        {
            return;
        }

        var task = _serveTask;
        var cts = _serveCts;
        _serveTask = null;
        _serveCts = null;

        if (task is null && cts is null)
        {
            _serveStartError = null;
            _mcpProbe = null;
            _mcpTimer.Stop();
            _mcpHealth = McpHealthEvaluator.Evaluate(processRunning: false);
            UpdateMcpUi();
            AnnounceMcp("AI 服务没有在运行。地址：" + McpEndpoint.Url());
            return;
        }

        _mcpBusy = true;
        UpdateMcpUi();
        AnnounceMcp("正在停止 AI 服务……");
        try
        {
            try
            {
                cts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 令牌已经释放，视为停止完成。
            }

            if (task is not null)
            {
                await ReadServeOutcomeAsync(task);
            }
        }
        finally
        {
            try
            {
                cts?.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // 忽略重复释放。
            }

            _serveStartError = null;
            _mcpProbe = null;
            _mcpTimer.Stop();
            _mcpHealth = McpHealthEvaluator.Evaluate(processRunning: false);
            _mcpBusy = false;
            UpdateMcpUi();
            AnnounceMcp("已停止 AI 服务。");
        }
    }

    /// <summary>等待 serve 任务结束；运行器把取消/启动失败都翻译成结果对象，这里再兜一层异常。</summary>
    private static async Task<ForgeRunOutcome> ReadServeOutcomeAsync(Task<ForgeRunOutcome> task)
    {
        try
        {
            return await task;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return ForgeRunOutcome.LaunchFailed("serve", ex.Message, TimeSpan.Zero);
        }
    }

    private static string BuildServeStartError(ForgeRunOutcome outcome)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(outcome.Message))
        {
            parts.Add(outcome.Message!.Trim());
        }

        if (!string.IsNullOrWhiteSpace(outcome.Suggestion))
        {
            parts.Add("建议：" + outcome.Suggestion!.Trim());
        }

        if (!string.IsNullOrWhiteSpace(outcome.LaunchError))
        {
            parts.Add(outcome.LaunchError!.Trim());
        }

        if (!string.IsNullOrWhiteSpace(outcome.Stderr))
        {
            var firstLine = outcome.Stderr!
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Split('\n')
                .Select(line => line.Trim())
                .FirstOrDefault(line => line.Length > 0);
            if (!string.IsNullOrWhiteSpace(firstLine))
            {
                parts.Add(firstLine!);
            }
        }

        if (parts.Count == 0)
        {
            return $"forge serve 启动后立即退出（退出码 {outcome.ExitCode}）。可检查端口 30705 是否被占用。";
        }

        return string.Join(" ", parts);
    }

    // ───────────────────────── 健康检查 ─────────────────────────

    private async void BeginInitialMcpHealthCheck()
    {
        if (_mcpInitialCheckRequested)
        {
            return;
        }

        _mcpInitialCheckRequested = true;
        try
        {
            // 启动时静默检查一次：如果用户已经在别处跑着服务，这里直接显示「已连接」。
            await CheckMcpHealthAsync(announce: false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 初始检查失败不打扰用户，状态行保持「未启动」，点「检查」可重试。
        }
    }

    private async Task CheckMcpHealthAsync(bool announce)
    {
        if (_mcpCheckInFlight)
        {
            return;
        }

        _mcpCheckInFlight = true;
        UpdateMcpUi();
        try
        {
            await ReapServeTaskAsync();
            var probe = await ProbeMcpAsync();
            _mcpProbe = probe;
            _mcpHealth = McpHealthEvaluator.Evaluate(IsServeRunning, probe, _serveStartError);
            UpdateMcpUi();
            if (announce)
            {
                AnnounceMcp(_mcpHealth.Text);
            }
        }
        finally
        {
            _mcpCheckInFlight = false;
            UpdateMcpUi();
        }
    }

    /// <summary>serve 进程如果意外退出，把退出原因收进来并停掉定时检查。</summary>
    private async Task ReapServeTaskAsync()
    {
        var task = _serveTask;
        if (task is null || !task.IsCompleted)
        {
            return;
        }

        var outcome = await ReadServeOutcomeAsync(task);
        _serveTask = null;
        try
        {
            _serveCts?.Dispose();
        }
        catch (ObjectDisposedException)
        {
            // 忽略重复释放。
        }

        _serveCts = null;
        _mcpTimer.Stop();
        if (!outcome.IsGood)
        {
            _serveStartError = BuildServeStartError(outcome);
        }
    }

    private async void OnMcpTimerTick(object? sender, EventArgs e)
    {
        try
        {
            await CheckMcpHealthAsync(announce: false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 定时检查失败不弹窗；状态行会显示「不可达」。
        }
    }

    private async Task<McpProbeResult> ProbeMcpAsync()
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var response = await _mcpHttp.GetAsync(McpEndpoint.HealthUrl());
            var status = (int)response.StatusCode;
            var body = await response.Content.ReadAsStringAsync();
            if (body.Length > 500)
            {
                body = body[..500];
            }

            return status is >= 200 and < 300
                ? McpProbeResult.Ok(status, body, stopwatch.Elapsed)
                : McpProbeResult.HttpError(status, body);
        }
        catch (TaskCanceledException)
        {
            return McpProbeResult.Timeout("健康检查超时（4 秒）。");
        }
        catch (HttpRequestException ex)
        {
            if (ex.InnerException is SocketException socket && socket.SocketErrorCode == SocketError.ConnectionRefused)
            {
                return McpProbeResult.Refused(ex.Message);
            }

            return McpProbeResult.Failed(ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return McpProbeResult.Failed(ex.Message);
        }
    }

    // ───────────────────────── 复制配置 / 播报 ─────────────────────────

    private Task CopyMcpConfigAsync()
    {
        var json = McpEndpoint.BuildConfigJson();
        _mcpConfigBox.Text = json;
        try
        {
            Clipboard.SetText(json);
            AnnounceMcp("MCP 配置已复制到剪贴板，可直接粘到 AI 客户端的 mcpServers 里。地址：" + McpEndpoint.Url());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AnnounceMcp("复制到剪贴板失败：" + ex.Message + " 可以手动复制配置框里的内容。");
        }

        return Task.CompletedTask;
    }

    private void AnnounceMcp(string text) => _narration.Announce(text);

    // ───────────────────────── 收尾 ─────────────────────────

    /// <summary>关闭窗口时停掉定时器、结束 serve 进程树、释放 HttpClient；不弹窗。</summary>
    private void ShutdownMcp()
    {
        _mcpTimer.Stop();
        _mcpTimer.Dispose();

        var task = _serveTask;
        var cts = _serveCts;
        _serveTask = null;
        _serveCts = null;
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 忽略。
            }
        }

        if (task is not null)
        {
            // 给运行器一点时间结束子进程树；不阻塞太久。
            try
            {
                task.Wait(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // 进程已经结束或取消，忽略。
            }
        }

        try
        {
            cts?.Dispose();
        }
        catch (ObjectDisposedException)
        {
            // 忽略。
        }

        _mcpHttp.Dispose();
    }
}

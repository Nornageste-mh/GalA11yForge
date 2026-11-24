using System.Text;
using System.Text.Json;
using GalA11yForge.Cli.ControlScan;
using GalA11yForge.Cli.KeyboardScan;

namespace GalA11yForge.Cli.Tests;

/// <summary>
/// task-71：RPG Maker MV/MZ 的键盘面与控件面填充。
/// 键盘面：<c>Input.keyMapper</c>（核心脚本 js-keymap 0.85 / 插件覆盖 0.8）+ 插件 keydown（js-keydown 0.55）；
/// 控件面：<c>Window_Command</c>/<c>Window_ChoiceList</c> 类与 <c>addCommand(</c>/<c>setHandler(</c> 邻近字符串。
/// 夹具只在临时目录里造 www/js 或 js/ 结构；不启动游戏、不写真实游戏目录。
/// </summary>
public sealed class RpgMakerKeyboardControlTests : IDisposable
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "forge-cli-tests", Guid.NewGuid().ToString("N"));

    public RpgMakerKeyboardControlTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private string Workspace => Path.Combine(_root, "ws");

    // ---- 夹具 -----------------------------------------------------------------

    private string CreateMvGame()
    {
        var game = Path.Combine(_root, "MvGame");
        Directory.CreateDirectory(Path.Combine(game, "www", "js", "plugins"));
        Directory.CreateDirectory(Path.Combine(game, "www", "data"));
        File.WriteAllText(Path.Combine(game, "www", "js", "plugins.js"),
            "var $plugins = [{\"name\":\"OtherPlugin\",\"status\":true,\"description\":\"\"}];" + Environment.NewLine, Utf8);
        File.WriteAllText(Path.Combine(game, "www", "js", "rpg_core.js"), MvCoreScript(), Utf8);
        File.WriteAllText(Path.Combine(game, "www", "js", "plugins", "OtherPlugin.js"), MvPluginScript(), Utf8);
        File.WriteAllText(Path.Combine(game, "www", "data", "System.json"),
            "{\"gameTitle\":\"Fake MV Game\"}" + Environment.NewLine, Utf8);
        return game;
    }

    private string CreateMzGame()
    {
        var game = Path.Combine(_root, "MzGame");
        Directory.CreateDirectory(Path.Combine(game, "js", "plugins"));
        Directory.CreateDirectory(Path.Combine(game, "data"));
        File.WriteAllText(Path.Combine(game, "js", "plugins.js"), "var $plugins = [];" + Environment.NewLine, Utf8);
        File.WriteAllText(Path.Combine(game, "js", "rmmz_core.js"),
            string.Join(Environment.NewLine, new[]
            {
                "// rmmz_core.js v1.4.3",
                "function Input() { throw new Error('This is a static class'); }",
                "Input.keyMapper = {",
                "    9: 'tab', 13: 'ok', 27: 'cancel', 38: 'up', 40: 'down', 37: 'left', 39: 'right'",
                "};",
            }) + Environment.NewLine, Utf8);
        File.WriteAllText(Path.Combine(game, "js", "plugins", "MzPlugin.js"),
            string.Join(Environment.NewLine, new[]
            {
                "// MzPlugin.js（合成夹具）",
                "document.addEventListener('keydown', function(event) {",
                "    if (event.keyCode === 9) { togglePanel(); }",
                "});",
            }) + Environment.NewLine, Utf8);
        File.WriteAllText(Path.Combine(game, "data", "System.json"),
            "{\"gameTitle\":\"Fake MZ Game\"}" + Environment.NewLine, Utf8);
        return game;
    }

    private static string MvCoreScript()
        => string.Join(Environment.NewLine, new[]
        {
            "// rpg_core.js v1.6.2（合成夹具：默认 Input.keyMapper 片段）",
            "function Input() { throw new Error('This is a static class'); }",
            "Input.keyMapper = {",
            "    9: 'tab', 13: 'ok', 16: 'shift', 17: 'control', 27: 'escape', 32: 'ok',",
            "    33: 'pageup', 34: 'pagedown', 37: 'left', 38: 'up', 39: 'right', 40: 'down',",
            "    65: 'left', 68: 'right', 83: 'down', 87: 'up', 88: 'escape', 90: 'ok'",
            "};",
        }) + Environment.NewLine;

    private static string MvPluginScript()
        => string.Join(Environment.NewLine, new[]
        {
            "// OtherPlugin.js（合成夹具：keydown + 命令/选项窗口）",
            "(function() {",
            "    document.addEventListener('keydown', function(event) {",
            "        if (event.keyCode === 70) { Input.keyMapper[70] = 'debug'; }",
            "        if (event.keyCode === 112) { SceneManager.push(DebugScene); }",
            "        if (event.key === 'Tab') { togglePanel(); }",
            "    });",
            "})();",
            "function Window_DebugChoiceList() { this.initialize.apply(this, arguments); }",
            "Window_DebugChoiceList.prototype = Object.create(Window_ChoiceList.prototype);",
            "Window_DebugChoiceList.prototype.initialize = function() {",
            "    this.addCommand('接受', 'accept');",
            "    this.addCommand('拒绝', 'decline');",
            "    this.setHandler('accept', this.acceptCommand.bind(this));",
            "};",
            "function Window_DebugCommand() { this.initialize.apply(this, arguments); }",
            "Window_DebugCommand.prototype = Object.create(Window_Command.prototype);",
            "Window_DebugCommand.prototype.makeCommandList = function() {",
            "    this.addCommand('存档', 'save');",
            "    this.addCommand('读档', 'load');",
            "};",
        }) + Environment.NewLine;

    // ---- CLI 辅助 -------------------------------------------------------------

    private static async Task<(int ExitCode, JsonDocument? Json, string Stdout, string Stderr)> RunAsync(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = await CliApplication.RunAsync(args, stdout, stderr);
        var output = stdout.ToString();
        var line = output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(item => item.Trim())
            .LastOrDefault(item => item.StartsWith('{'));
        var json = line is null ? null : JsonDocument.Parse(line);
        return (exitCode, json, output, stderr.ToString());
    }

    private static JsonElement Data(JsonDocument? json)
    {
        Assert.NotNull(json);
        Assert.True(json!.RootElement.TryGetProperty("data", out var data), "JSON 信封里没有 data。");
        return data;
    }

    private string AnalysisPath(JsonElement data)
    {
        var slug = data.GetProperty("slug").GetString();
        Assert.False(string.IsNullOrWhiteSpace(slug), "analyze --json 的 data 里没有 slug。");
        return Path.Combine(Workspace, "games", slug!, "01-analyze", "analysis.json");
    }

    private static bool HasBinding(IEnumerable<JsonElement> bindings, string key, string action, string source, string? evidenceSuffix = null)
    {
        return bindings.Any(binding =>
            string.Equals(binding.GetProperty("key").GetString(), key, StringComparison.Ordinal)
            && string.Equals(binding.GetProperty("action").GetString(), action, StringComparison.Ordinal)
            && string.Equals(binding.GetProperty("source").GetString(), source, StringComparison.Ordinal)
            && (evidenceSuffix is null
                || (binding.TryGetProperty("evidencePath", out var evidence)
                    && evidence.GetString() is { } path
                    && path.EndsWith(evidenceSuffix, StringComparison.OrdinalIgnoreCase))));
    }

    private static string[] Strings(JsonElement array)
        => array.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray();

    // ---- 端到端：MV ----------------------------------------------------------

    [Fact]
    public async Task Analyze_Mv_PopulatesKeyboardSurfaceAndControlSurface()
    {
        var game = CreateMvGame();
        var (exitCode, json, stdout, stderr) = await RunAsync("analyze", "--game", game, "--workspace", Workspace, "--json");

        Assert.True(exitCode == ExitCodes.Success, $"analyze 失败：{stderr}\n{stdout}");
        var data = Data(json);
        Assert.Equal("rpgmaker_mv", data.GetProperty("engine").GetString());
        // 信封计数至少说明适配器真的把键盘面/控件面填进了 AnalysisReport。
        Assert.True(data.GetProperty("keyboard").GetProperty("bindings").GetInt32() >= 10);
        Assert.True(data.GetProperty("controlSurface").GetProperty("controls").GetInt32() >= 5);

        var analysisPath = AnalysisPath(data);
        Assert.True(File.Exists(analysisPath), $"没有写 analysis.json：{analysisPath}");
        using var document = JsonDocument.Parse(File.ReadAllText(analysisPath));
        var root = document.RootElement;

        var keyboard = root.GetProperty("keyboard");
        var bindings = keyboard.GetProperty("bindings").EnumerateArray().ToArray();

        // 核心脚本 Input.keyMapper：键名规范化 + 引擎语义动作。
        Assert.True(HasBinding(bindings, "Enter", "ok", "js-keymap", "www/js/rpg_core.js"),
            "缺少 rpg_core.js 的 Enter→ok（js-keymap）。");
        Assert.True(HasBinding(bindings, "UpArrow", "up", "js-keymap", "www/js/rpg_core.js"));
        Assert.True(HasBinding(bindings, "Escape", "escape", "js-keymap", "www/js/rpg_core.js"));

        // 插件覆盖 Input.keyMapper：置信度低于核心脚本。
        Assert.True(HasBinding(bindings, "F", "debug", "js-keymap", "www/js/plugins/OtherPlugin.js"),
            "缺少插件覆盖的 Input.keyMapper[70]='debug'。");
        var pluginKeyMap = bindings.Single(binding =>
            binding.GetProperty("key").GetString() == "F"
            && binding.GetProperty("source").GetString() == "js-keymap");
        Assert.InRange(pluginKeyMap.GetProperty("confidence").GetDouble(), 0.79, 0.81);

        // 插件 keydown：keyCode 与 event.key 两种写法。
        Assert.True(HasBinding(bindings, "F1", "keydown-handler", "js-keydown", "www/js/plugins/OtherPlugin.js"),
            "缺少插件 keydown 的 keyCode 112→F1（js-keydown）。");
        Assert.True(HasBinding(bindings, "Tab", "keydown-handler", "js-keydown", "www/js/plugins/OtherPlugin.js"),
            "缺少插件 keydown 的 event.key === 'Tab'（js-keydown）。");

        var occupiedKeys = Strings(keyboard.GetProperty("occupiedKeys"));
        Assert.Contains("Enter", occupiedKeys);
        Assert.Contains("UpArrow", occupiedKeys);
        Assert.Contains("F", occupiedKeys);
        Assert.Equal(6, keyboard.GetProperty("engineDefaults").GetArrayLength());
        Assert.False(keyboard.GetProperty("keyboardOnlyEvidence").GetBoolean());
        Assert.Equal(0, keyboard.GetProperty("unscannable").GetArrayLength());
        Assert.Contains(keyboard.GetProperty("notes").EnumerateArray(),
            note => (note.GetString() ?? string.Empty).Contains("静态", StringComparison.Ordinal));

        var controlSurface = root.GetProperty("controlSurface");
        var controls = controlSurface.GetProperty("controls").EnumerateArray().ToArray();
        var accept = controls.Single(control =>
            control.GetProperty("ownerType").GetString() == "Window_DebugChoiceList"
            && control.GetProperty("member").GetString() == "addCommand"
            && control.GetProperty("labelField").GetString() == "接受");
        Assert.Equal("choice", accept.GetProperty("kind").GetString());
        Assert.Equal("review", accept.GetProperty("suggestedAction").GetString());
        Assert.InRange(accept.GetProperty("confidence").GetDouble(), 0.64, 0.66);
        Assert.Contains(accept.GetProperty("evidence").EnumerateArray(),
            evidence => (evidence.GetString() ?? string.Empty).Contains("OtherPlugin.js", StringComparison.Ordinal));

        var navigation = controlSurface.GetProperty("navigation").EnumerateArray().ToArray();
        var acceptId = accept.GetProperty("id").GetString();
        Assert.Contains(navigation, candidate =>
            candidate.GetProperty("controlId").GetString() == acceptId
            && candidate.GetProperty("suggest").GetString() == "include");

        var save = controls.Single(control =>
            control.GetProperty("ownerType").GetString() == "Window_DebugCommand"
            && control.GetProperty("member").GetString() == "addCommand"
            && control.GetProperty("labelField").GetString() == "存档");
        Assert.Equal("command", save.GetProperty("kind").GetString());
        Assert.Contains(navigation, candidate =>
            candidate.GetProperty("controlId").GetString() == save.GetProperty("id").GetString()
            && candidate.GetProperty("suggest").GetString() == "review");

        // 类级候选（Window_* 定义本身）也在，方便人工知道命令窗口来自哪个插件。
        Assert.Contains(controls, control =>
            control.GetProperty("ownerType").GetString() == "Window_DebugChoiceList"
            && control.GetProperty("member").GetString() == "class");

        // 简报端到端：a11y-brief.json 的 summary 计数与 analysis.json 一致。
        var briefPath = Path.Combine(Path.GetDirectoryName(analysisPath)!, "a11y-brief.json");
        Assert.True(File.Exists(briefPath), $"没有写 a11y-brief.json：{briefPath}");
        using var briefDocument = JsonDocument.Parse(File.ReadAllText(briefPath));
        var briefRoot = briefDocument.RootElement;
        Assert.Equal(bindings.Length, briefRoot.GetProperty("summary").GetProperty("keyboardBindings").GetInt32());
        Assert.Equal(occupiedKeys.Length, briefRoot.GetProperty("summary").GetProperty("occupiedKeys").GetInt32());
        Assert.Equal(controls.Length, briefRoot.GetProperty("controlSurface").GetProperty("controls").GetArrayLength());
        Assert.Equal(bindings.Length, briefRoot.GetProperty("keyboard").GetProperty("bindings").GetArrayLength());
    }

    // ---- 端到端：MZ ----------------------------------------------------------

    [Fact]
    public async Task Analyze_Mz_UsesRmmzCoreLayoutAndPluginScripts()
    {
        var game = CreateMzGame();
        var (exitCode, json, stdout, stderr) = await RunAsync("analyze", "--game", game, "--workspace", Workspace, "--json");

        Assert.True(exitCode == ExitCodes.Success, $"analyze 失败：{stderr}\n{stdout}");
        var data = Data(json);
        Assert.Equal("rpgmaker_mz", data.GetProperty("engine").GetString());
        Assert.True(data.GetProperty("keyboard").GetProperty("bindings").GetInt32() >= 3);

        using var document = JsonDocument.Parse(File.ReadAllText(AnalysisPath(data)));
        var bindings = document.RootElement.GetProperty("keyboard").GetProperty("bindings").EnumerateArray().ToArray();
        Assert.True(HasBinding(bindings, "Enter", "ok", "js-keymap", "js/rmmz_core.js"),
            "MZ 应从 js/rmmz_core.js 读 Input.keyMapper。");
        Assert.True(HasBinding(bindings, "UpArrow", "up", "js-keymap", "js/rmmz_core.js"));
        Assert.True(HasBinding(bindings, "Tab", "keydown-handler", "js-keydown", "js/plugins/MzPlugin.js"));
    }

    // ---- 直接扫描：缺失/不可读/未知键码 -------------------------------------

    [Fact]
    public void Scan_MissingCore_WritesUnscannableInsteadOfGuessing()
    {
        var game = Path.Combine(_root, "BrokenMv");
        Directory.CreateDirectory(Path.Combine(game, "www", "js", "plugins"));
        Directory.CreateDirectory(Path.Combine(game, "www", "data"));
        File.WriteAllText(Path.Combine(game, "www", "js", "plugins.js"), "var $plugins = [];" + Environment.NewLine, Utf8);
        File.WriteAllText(Path.Combine(game, "www", "data", "System.json"), "{\"gameTitle\":\"Broken\"}" + Environment.NewLine, Utf8);

        var report = RpgMakerKeyboardScan.Scan(game, isMz: false);

        Assert.Empty(report.Bindings);
        var unscannable = Assert.Single(report.Unscannable.Where(item => item.Source.Contains("rpg_core.js", StringComparison.Ordinal)));
        Assert.Contains("没有找到", unscannable.Reason);
        Assert.Equal("runtime-probe", unscannable.SuggestedAction);
        Assert.Equal(6, report.EngineDefaults.Count);
        Assert.NotEmpty(report.Notes);
        Assert.False(report.KeyboardOnlyEvidence);
    }

    [Fact]
    public void Scan_UnmappedKeyCode_KeepsRawKeyCodeName()
    {
        var game = Path.Combine(_root, "OddKeyMv");
        Directory.CreateDirectory(Path.Combine(game, "www", "js", "plugins"));
        File.WriteAllText(Path.Combine(game, "www", "js", "rpg_core.js"),
            "// rpg_core.js\nInput.keyMapper = { 13: 'ok' };\n", Utf8);
        File.WriteAllText(Path.Combine(game, "www", "js", "plugins", "WeirdPlugin.js"),
            string.Join(Environment.NewLine, new[]
            {
                "document.addEventListener('keydown', function(event) {",
                "    if (event.keyCode === 250) { openSecret(); }",
                "});",
            }) + Environment.NewLine, Utf8);

        var report = RpgMakerKeyboardScan.Scan(game, isMz: false);

        var odd = Assert.Single(report.Bindings.Where(binding => binding.Key == "KeyCode250"));
        Assert.Equal("js-keydown", odd.Source);
        Assert.Equal(0.5, odd.Confidence, 3);
        Assert.Contains(report.Bindings, binding =>
            binding.Key == "Enter"
            && binding.Action == "ok"
            && binding.Source == "js-keymap"
            && binding.EvidencePath == "www/js/rpg_core.js");
    }

    [Fact]
    public void Scan_PluginKeyMapperOverride_IsLowerConfidenceThanCore()
    {
        var game = Path.Combine(_root, "OverrideMv");
        Directory.CreateDirectory(Path.Combine(game, "www", "js", "plugins"));
        File.WriteAllText(Path.Combine(game, "www", "js", "rpg_core.js"),
            "// rpg_core.js\nInput.keyMapper = { 13: 'ok' };\n", Utf8);
        File.WriteAllText(Path.Combine(game, "www", "js", "plugins", "RebindPlugin.js"),
            string.Join(Environment.NewLine, new[]
            {
                "// RebindPlugin.js（合成夹具）",
                "Input.keyMapper[70] = 'debug';",
                "Input.keyMapper[112] = 'menu';",
            }) + Environment.NewLine, Utf8);

        var report = RpgMakerKeyboardScan.Scan(game, isMz: false);

        var debug = Assert.Single(report.Bindings.Where(binding => binding.Key == "F" && binding.Action == "debug"));
        Assert.Equal("js-keymap", debug.Source);
        Assert.Equal(0.8, debug.Confidence, precision: 3);
        Assert.Equal("www/js/plugins/RebindPlugin.js", debug.EvidencePath);
        var coreOk = Assert.Single(report.Bindings.Where(binding => binding.Key == "Enter"));
        Assert.Equal(0.85, coreOk.Confidence, precision: 3);
        Assert.Contains("F", report.OccupiedKeys);
        Assert.Contains("F1", report.OccupiedKeys);
    }
}

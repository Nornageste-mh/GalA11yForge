using System.Text;
using System.Text.Json;
using GalA11yForge.Cli.ControlScan;
using GalA11yForge.Cli.KeyboardScan;

namespace GalA11yForge.Cli.Tests;

/// <summary>
/// task-71：TyranoScript 的键盘面与控件面填充。
/// 键盘面：KeyConfig.js/KeyConfig.tjs/Config.tjs（keyconfig 0.75–0.8）+ .ks 的 [key] 标签（ks-tag 0.65）
/// + tyrano/plugins、data/others 下 JS 的 keydown（js-keydown 0.55）；
/// 控件面：.ks 的 [link]/[glink]/[button]/[cm] 标签（标签文本 + target/storage 跳转）。
/// 同时覆盖 Electron 打包布局（resources/app）与“读不到就写 Unscannable、不编造”。
/// 夹具只在临时目录里造结构；不启动游戏、不写真实游戏目录。
/// </summary>
public sealed class TyranoKeyboardControlTests : IDisposable
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "forge-cli-tests", Guid.NewGuid().ToString("N"));

    public TyranoKeyboardControlTests()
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

    private string CreateTyranoGame(string name = "TyranoGame")
    {
        var game = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.Combine(game, "data", "scenario"));
        Directory.CreateDirectory(Path.Combine(game, "data", "system"));
        Directory.CreateDirectory(Path.Combine(game, "tyrano", "plugins", "kag"));
        Directory.CreateDirectory(Path.Combine(game, "data", "others"));

        File.WriteAllText(
            Path.Combine(game, "data", "scenario", "first.ks"),
            "*test" + Environment.NewLine + "测试台词（夹具，不参与任何断言）。" + Environment.NewLine,
            Utf8);
        File.WriteAllText(Path.Combine(game, "data", "scenario", "second.ks"), "; second" + Environment.NewLine, Utf8);
        File.WriteAllText(Path.Combine(game, "data", "system", "Config.tjs"), "; config" + Environment.NewLine, Utf8);
        File.WriteAllText(
            Path.Combine(game, "tyrano", "plugins", "kag", "kag.js"),
            "// kag shell" + Environment.NewLine,
            Utf8);
        File.WriteAllText(
            Path.Combine(game, "index.html"),
            "<html><body><div id=\"tyrano_base\"></div></body></html>" + Environment.NewLine,
            Utf8);
        File.WriteAllText(
            Path.Combine(game, "package.json"),
            "{\"name\":\"fake-tyrano\",\"main\":\"app://./index.html\"}" + Environment.NewLine,
            Utf8);
        File.WriteAllBytes(Path.Combine(game, "nw.pak"), new byte[] { 0x00 });
        File.WriteAllText(Path.Combine(game, "data", "others", "keep.txt"), "keep me" + Environment.NewLine, Utf8);
        return game;
    }

    /// <summary>真实 TyranoBuilder v5 的 KeyConfig.js 形状（取自语料样本的字段结构）。</summary>
    private static string V5KeyConfigJs()
        => string.Join(Environment.NewLine, new[]
        {
            "var __tyrano_key_config = {",
            "    \"key\": { \"13\": \"next\", \"17\": \"skip\", \"32\": \"hidemessage\", \"91\": \"skip\" },",
            "    \"mouse\": { \"right\": \"hidemessage\", \"center\": \"menu\", \"wheel_up\": \"backlog\", \"wheel_down\": \"next\" },",
            "    \"gesture\": { \"swipe_left\": \"backlog\", \"swipe_right\": \"skip\" }",
            "};",
        }) + Environment.NewLine;

    private static string InteractiveScenario()
        => string.Join(Environment.NewLine, new[]
        {
            "*start",
            "[glink color=\"ts23\" storage=\"second.ks\" target=\"*choice1\" text=\"去第二章\"]",
            "[button graphic=\"ui/yes.png\" enterimg=\"ui/yes_hover.png\" target=\"*backtitle\"]",
            "[cm]",
            "[key key=\"VK_F5\" action=\"save\"]",
            "测试台词。",
        }) + Environment.NewLine;

    private static string KeyDownPluginJs()
        => string.Join(Environment.NewLine, new[]
        {
            "// custom.js（合成夹具：keydown 监听）",
            "document.addEventListener('keydown', function(event) {",
            "    if (event.keyCode === 70) { openDebugPanel(); }",
            "});",
        }) + Environment.NewLine;

    /// <summary>把普通 Tyrano 夹具升级成“有键位配置 + 有交互标签”的端到端夹具。</summary>
    private string CreateInteractiveTyranoGame(string name = "TyranoGame")
    {
        var game = CreateTyranoGame(name);
        File.WriteAllText(Path.Combine(game, "data", "system", "KeyConfig.js"), V5KeyConfigJs(), Utf8);
        File.WriteAllText(Path.Combine(game, "data", "scenario", "first.ks"), InteractiveScenario(), Utf8);
        File.WriteAllText(Path.Combine(game, "data", "others", "custom.js"), KeyDownPluginJs(), Utf8);
        return game;
    }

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

    // ---- 端到端：键位配置 + 交互标签 -----------------------------------------

    [Fact]
    public async Task Analyze_Tyrano_PopulatesKeyboardSurfaceAndControlSurface()
    {
        var game = CreateInteractiveTyranoGame();
        var (exitCode, json, stdout, stderr) = await RunAsync("analyze", "--game", game, "--workspace", Workspace, "--json");

        Assert.True(exitCode == ExitCodes.Success, $"analyze 失败：{stderr}\n{stdout}");
        var data = Data(json);
        Assert.Equal("tyranoscript", data.GetProperty("engine").GetString());
        Assert.True(data.GetProperty("keyboard").GetProperty("bindings").GetInt32() >= 5);
        Assert.Equal(0, data.GetProperty("keyboard").GetProperty("unscannable").GetInt32());
        Assert.True(data.GetProperty("controlSurface").GetProperty("controls").GetInt32() >= 3);
        Assert.True(data.GetProperty("controlSurface").GetProperty("bindings").GetInt32() >= 2);

        using var document = JsonDocument.Parse(File.ReadAllText(AnalysisPath(data)));
        var root = document.RootElement;

        var keyboard = root.GetProperty("keyboard");
        var bindings = keyboard.GetProperty("bindings").EnumerateArray().ToArray();
        Assert.True(HasBinding(bindings, "Enter", "next", "keyconfig", "data/system/KeyConfig.js"),
            "缺少 KeyConfig.js 的 Enter→next（keyconfig）。");
        Assert.True(HasBinding(bindings, "Ctrl", "skip", "keyconfig", "data/system/KeyConfig.js"));
        Assert.True(HasBinding(bindings, "Space", "hidemessage", "keyconfig", "data/system/KeyConfig.js"));
        // .ks 的 [key] 标签与插件 keydown 是低级证据，不能丢。
        Assert.True(HasBinding(bindings, "F5", "save", "ks-tag", "data/scenario/first.ks"));
        Assert.True(HasBinding(bindings, "F", "keydown-handler", "js-keydown", "data/others/custom.js"));

        var keyconfigEnter = bindings.Single(binding =>
            binding.GetProperty("key").GetString() == "Enter"
            && binding.GetProperty("source").GetString() == "keyconfig");
        Assert.InRange(keyconfigEnter.GetProperty("confidence").GetDouble(), 0.79, 0.81);

        var occupiedKeys = Strings(keyboard.GetProperty("occupiedKeys"));
        Assert.Contains("Enter", occupiedKeys);
        Assert.Contains("Ctrl", occupiedKeys);
        Assert.Contains("Space", occupiedKeys);
        Assert.Contains("F5", occupiedKeys);
        Assert.Equal(6, keyboard.GetProperty("engineDefaults").GetArrayLength());
        Assert.False(keyboard.GetProperty("keyboardOnlyEvidence").GetBoolean());
        Assert.Contains(keyboard.GetProperty("notes").EnumerateArray(),
            note => (note.GetString() ?? string.Empty).Contains("鼠标映射", StringComparison.Ordinal));

        var controlSurface = root.GetProperty("controlSurface");
        var controls = controlSurface.GetProperty("controls").EnumerateArray().ToArray();
        var glink = controls.Single(control => control.GetProperty("member").GetString() == "[glink]");
        Assert.Equal("link", glink.GetProperty("kind").GetString());
        Assert.Equal("去第二章", glink.GetProperty("labelField").GetString());
        Assert.Equal("data/scenario/first.ks", glink.GetProperty("ownerType").GetString());
        Assert.Equal("include", glink.GetProperty("suggestedAction").GetString());
        Assert.InRange(glink.GetProperty("confidence").GetDouble(), 0.84, 0.86);

        var button = controls.Single(control => control.GetProperty("member").GetString() == "[button]");
        Assert.Equal("button", button.GetProperty("kind").GetString());
        // ForgeJson 默认省略 null，因此无文本标签的 [button] 可能根本没有 labelField 字段。
        Assert.False(button.TryGetProperty("labelField", out var buttonLabel)
            && buttonLabel.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined);
        Assert.Equal("include", button.GetProperty("suggestedAction").GetString());

        var clickWait = controls.Single(control => control.GetProperty("member").GetString() == "[cm]");
        Assert.Equal("choice", clickWait.GetProperty("kind").GetString());
        Assert.Equal("review", clickWait.GetProperty("suggestedAction").GetString());
        Assert.InRange(clickWait.GetProperty("confidence").GetDouble(), 0.54, 0.56);

        var controlBindings = controlSurface.GetProperty("bindings").EnumerateArray().ToArray();
        Assert.Contains(controlBindings, binding =>
            binding.GetProperty("from").GetString() == glink.GetProperty("id").GetString()
            && binding.GetProperty("to").GetString() == "second.ks#*choice1"
            && binding.GetProperty("kind").GetString() == "jump");
        Assert.Contains(controlBindings, binding =>
            binding.GetProperty("from").GetString() == button.GetProperty("id").GetString()
            && binding.GetProperty("to").GetString() == "*backtitle");

        var navigation = controlSurface.GetProperty("navigation").EnumerateArray().ToArray();
        Assert.Contains(navigation, candidate =>
            candidate.GetProperty("controlId").GetString() == glink.GetProperty("id").GetString()
            && candidate.GetProperty("suggest").GetString() == "include");
        Assert.Contains(navigation, candidate =>
            candidate.GetProperty("controlId").GetString() == clickWait.GetProperty("id").GetString()
            && candidate.GetProperty("suggest").GetString() == "review");
    }

    // ---- 端到端：配置读不出时不编造 -----------------------------------------

    [Fact]
    public async Task Analyze_Tyrano_BrokenKeyConfig_WritesUnscannable()
    {
        var game = CreateTyranoGame("BrokenKeyConfigGame");
        File.WriteAllText(Path.Combine(game, "data", "system", "KeyConfig.js"),
            "var __tyrano_key_config = { \"mouse\": { \"right\": \"hidemessage\" } };" + Environment.NewLine, Utf8);

        var (exitCode, json, stdout, stderr) = await RunAsync("analyze", "--game", game, "--workspace", Workspace, "--json");

        Assert.True(exitCode == ExitCodes.Success, $"analyze 失败：{stderr}\n{stdout}");
        var data = Data(json);
        Assert.Equal(0, data.GetProperty("keyboard").GetProperty("bindings").GetInt32());
        Assert.True(data.GetProperty("keyboard").GetProperty("unscannable").GetInt32() >= 1);

        using var document = JsonDocument.Parse(File.ReadAllText(AnalysisPath(data)));
        var keyboard = document.RootElement.GetProperty("keyboard");
        var unscannable = keyboard.GetProperty("unscannable").EnumerateArray().ToArray();
        var keyconfigItem = Assert.Single(unscannable.Where(item =>
            item.GetProperty("source").GetString() == "keyconfig"));
        Assert.Contains("没解析出键位映射", keyconfigItem.GetProperty("reason").GetString()!);
        Assert.Equal("runtime-probe", keyconfigItem.GetProperty("suggestedAction").GetString());
        Assert.Equal(0, keyboard.GetProperty("bindings").GetArrayLength());
    }

    // ---- 直接扫描：Electron 打包布局 ---------------------------------------

    [Fact]
    public void Scan_ElectronResourcesAppLayout_FindsConfigAndScenarioTags()
    {
        var gameRoot = Path.Combine(_root, "ElectronTyrano");
        var appRoot = Path.Combine(gameRoot, "resources", "app");
        Directory.CreateDirectory(Path.Combine(appRoot, "data", "scenario"));
        Directory.CreateDirectory(Path.Combine(appRoot, "data", "system"));
        File.WriteAllBytes(Path.Combine(gameRoot, "Kaede.exe"), new byte[] { 0x4D, 0x5A });
        File.WriteAllText(Path.Combine(appRoot, "data", "system", "KeyConfig.js"), V5KeyConfigJs(), Utf8);
        File.WriteAllText(Path.Combine(appRoot, "data", "scenario", "first.ks"), InteractiveScenario(), Utf8);
        File.WriteAllText(Path.Combine(appRoot, "index.html"),
            "<html><body><div id=\"tyrano_base\"></div></body></html>" + Environment.NewLine, Utf8);

        var keyboard = TyranoKeyboardScan.Scan(gameRoot);
        Assert.Contains(keyboard.Bindings, binding =>
            binding.Key == "Enter"
            && binding.Action == "next"
            && binding.Source == "keyconfig"
            && binding.EvidencePath == "resources/app/data/system/KeyConfig.js");
        Assert.Contains(keyboard.Bindings, binding =>
            binding.Key == "F5"
            && binding.Source == "ks-tag"
            && binding.EvidencePath == "resources/app/data/scenario/first.ks");
        Assert.Empty(keyboard.Unscannable);

        var controls = TyranoControlScan.Scan(gameRoot);
        var glink = Assert.Single(controls.Controls.Where(control => control.Member == "[glink]"));
        Assert.Equal("去第二章", glink.LabelField);
        Assert.Equal("resources/app/data/scenario/first.ks", glink.OwnerType);
        Assert.Contains(controls.Bindings, binding => binding.To == "second.ks#*choice1");
    }

    // ---- 直接扫描：Classic TJS 回退路径 ------------------------------------

    [Fact]
    public void Scan_ConfigTjsKeyConfig_FallbackWhenNoKeyConfigFile()
    {
        var game = Path.Combine(_root, "TjsConfigGame");
        Directory.CreateDirectory(Path.Combine(game, "data", "system"));
        Directory.CreateDirectory(Path.Combine(game, "data", "scenario"));
        File.WriteAllText(Path.Combine(game, "data", "scenario", "first.ks"), "*start" + Environment.NewLine + "台词。" + Environment.NewLine, Utf8);
        File.WriteAllText(Path.Combine(game, "data", "system", "Config.tjs"),
            string.Join(Environment.NewLine, new[]
            {
                "; config",
                "[KeyConfig]",
                "key_ok = \"VK_RETURN\";",
                "skip_key = \"VK_CONTROL\";",
            }) + Environment.NewLine, Utf8);

        var keyboard = TyranoKeyboardScan.Scan(game);

        Assert.Contains(keyboard.Bindings, binding =>
            binding.Key == "Enter"
            && binding.Source == "keyconfig"
            && binding.EvidencePath == "data/system/Config.tjs"
            && Math.Abs(binding.Confidence - 0.75) < 1e-9);
        Assert.Contains(keyboard.Bindings, binding => binding.Key == "Ctrl" && binding.Action == "skip_key");
        Assert.Empty(keyboard.Unscannable);
    }

    [Fact]
    public void Scan_KeyConfigTjs_ReadsVirtualKeyPairs()
    {
        var game = Path.Combine(_root, "TjsKeyConfigGame");
        Directory.CreateDirectory(Path.Combine(game, "data", "system"));
        Directory.CreateDirectory(Path.Combine(game, "data", "scenario"));
        File.WriteAllText(Path.Combine(game, "data", "scenario", "first.ks"), "*start" + Environment.NewLine, Utf8);
        File.WriteAllText(Path.Combine(game, "data", "system", "KeyConfig.tjs"),
            string.Join(Environment.NewLine, new[]
            {
                "[KeyConfig]",
                "key_next = \"VK_RETURN\";",
                "save_key = \"VK_F5\";",
            }) + Environment.NewLine, Utf8);
        File.WriteAllText(Path.Combine(game, "data", "system", "Config.tjs"), "; config" + Environment.NewLine, Utf8);

        var keyboard = TyranoKeyboardScan.Scan(game);

        Assert.Contains(keyboard.Bindings, binding =>
            binding.Key == "Enter"
            && binding.Action == "key_next"
            && binding.Source == "keyconfig"
            && binding.EvidencePath == "data/system/KeyConfig.tjs"
            && Math.Abs(binding.Confidence - 0.8) < 1e-9);
        Assert.Contains(keyboard.Bindings, binding => binding.Key == "F5" && binding.Action == "save_key");
        Assert.Empty(keyboard.Unscannable);
    }

    [Fact]
    public void Scan_NoKeyConfig_FindsKeyTagsButWritesUnscannableForConfig()
    {
        var game = Path.Combine(_root, "NoConfigTyrano");
        Directory.CreateDirectory(Path.Combine(game, "data", "system"));
        Directory.CreateDirectory(Path.Combine(game, "data", "scenario"));
        File.WriteAllText(Path.Combine(game, "data", "scenario", "first.ks"),
            string.Join(Environment.NewLine, new[]
            {
                "*start",
                "[key key=\"VK_F5\" action=\"save\"]",
                "[glink text=\"继续\" target=\"*next\"]",
            }) + Environment.NewLine, Utf8);

        var keyboard = TyranoKeyboardScan.Scan(game);

        Assert.Contains(keyboard.Bindings, binding =>
            binding.Key == "F5"
            && binding.Source == "ks-tag"
            && binding.Action == "save"
            && binding.EvidencePath == "data/scenario/first.ks");
        var unscannable = Assert.Single(keyboard.Unscannable.Where(item =>
            item.Source == "keyconfig"));
        Assert.Contains("没有找到", unscannable.Reason);
        Assert.Equal(6, keyboard.EngineDefaults.Count);

        var controls = TyranoControlScan.Scan(game);
        var glink = Assert.Single(controls.Controls.Where(control => control.Member == "[glink]"));
        Assert.Equal("继续", glink.LabelField);
        Assert.Contains(controls.Bindings, binding => binding.To == "*next");
    }
}

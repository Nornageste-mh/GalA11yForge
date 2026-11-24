using GalA11yForge.Adapters.UnityMono.Internal;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Adapters.UnityMono.Tests;

/// <summary>
/// 键盘面（<see cref="KeyboardSurfaceReport"/>）静态扫描测试：InputManager.asset、*.inputactions、
/// 程序集 IL 里的 KeyCode 常量，以及 Input System / Rewired 的不可扫描边界。
/// 全部在临时目录夹具里做，不启动游戏、不写真实游戏目录。
/// </summary>
public sealed class KeyboardSurfaceTests
{
    private const string InputManagerYaml = """
        %YAML 1.1
        %TAG !u! tag:unity3d.com,2011:
        --- !u!13 &1
        InputManager:
          m_ObjectHideFlags: 0
          serializedVersion: 2
          m_Axes:
          - serializedVersion: 3
            m_Name: Horizontal
            descriptiveName: 
            negativeButton: left
            positiveButton: right
            altNegativeButton: a
            altPositiveButton: d
          - serializedVersion: 3
            m_Name: Backlog
            negativeButton: 
            positiveButton: tab
            altPositiveButton: 
          - serializedVersion: 3
            m_Name: Confirm
            negativeButton: 
            positiveButton: return
            altPositiveButton: space
          - serializedVersion: 3
            m_Name: Skip
            negativeButton: 
            positiveButton: left shift
            altPositiveButton: f5
          - serializedVersion: 3
            m_Name: Weird
            negativeButton: 
            positiveButton: mystery key
            altPositiveButton: 
          - serializedVersion: 3
            m_Name: Stick
            negativeButton: 
            positiveButton: joystick button 0
            altPositiveButton: 
        """;

    private const string InputActionsJson = """
        {
          "name": "GameControls",
          "maps": [
            {
              "name": "UI",
              "bindings": [
                { "path": "<Keyboard>/tab", "action": "Backlog", "name": "kb-tab" },
                { "path": "<Keyboard>/f5", "action": "Skip" },
                { "path": "<Gamepad>/buttonSouth", "action": "Confirm" }
              ]
            }
          ],
          "bindings": [
            { "path": "<Keyboard>/escape", "action": "Menu" }
          ]
        }
        """;

    [Fact]
    public async Task Analyze_InputManagerAndInputActions_CollectsNormalizedBindings()
    {
        using var bed = new TestBed();
        bed.InstallTestAssemblyAsGame();
        WriteProjectSettings(bed);
        WriteInputActions(bed, InputActionsJson);

        var keyboard = await AnalyzeKeyboardAsync(bed);

        Assert.NotEmpty(keyboard.Bindings);
        Assert.All(keyboard.Bindings, binding => Assert.False(string.IsNullOrWhiteSpace(binding.Key)));

        // InputManager：左右/AD 归一到同一轴，特殊键名 return/left shift 规范化。
        var horizontal = keyboard.Bindings
            .Where(b => b.Source == "input-manager" && b.Action == "Horizontal")
            .ToList();
        Assert.Contains(horizontal, b => b.Key == "RightArrow");
        Assert.Contains(horizontal, b => b.Key == "LeftArrow");
        Assert.Contains(horizontal, b => b.Key == "A");
        Assert.Contains(horizontal, b => b.Key == "D");

        Assert.Contains(keyboard.Bindings, b => b.Source == "input-manager" && b.Action == "Backlog" && b.Key == "Tab");
        Assert.Contains(keyboard.Bindings, b => b.Source == "input-manager" && b.Action == "Confirm" && b.Key == "Enter");
        Assert.Contains(keyboard.Bindings, b => b.Source == "input-manager" && b.Action == "Confirm" && b.Key == "Space");
        Assert.Contains(keyboard.Bindings, b => b.Source == "input-manager" && b.Action == "Skip" && b.Key == "Shift");
        Assert.Contains(keyboard.Bindings, b => b.Source == "input-manager" && b.Action == "Skip" && b.Key == "F5");

        var inputManagerBinding = keyboard.Bindings.First(b => b.Source == "input-manager");
        Assert.Equal("ProjectSettings/InputManager.asset", inputManagerBinding.EvidencePath);
        Assert.Equal(0.8, inputManagerBinding.Confidence);
        Assert.Contains("InputManager 轴", inputManagerBinding.Note, StringComparison.Ordinal);

        // 未识别键名原样保留 + Note 说明，不猜成别的键；手柄按键不进键盘面。
        var unknown = keyboard.Bindings.Single(b => b.Key == "mystery key");
        Assert.Equal("Weird", unknown.Action);
        Assert.Contains("未识别", unknown.Note, StringComparison.Ordinal);
        Assert.DoesNotContain(keyboard.Bindings, b => b.Key.Contains("joystick", StringComparison.OrdinalIgnoreCase));

        // Input System 资产：只收 <Keyboard>/ 绑定，手柄路径忽略。
        Assert.Contains(keyboard.Bindings, b => b.Source == "input-actions" && b.Action == "Backlog" && b.Key == "Tab");
        Assert.Contains(keyboard.Bindings, b => b.Source == "input-actions" && b.Action == "Skip" && b.Key == "F5");
        Assert.Contains(keyboard.Bindings, b => b.Source == "input-actions" && b.Action == "Menu" && b.Key == "Escape");
        var inputActionsBinding = keyboard.Bindings.First(b => b.Source == "input-actions");
        Assert.Equal("Assets/GameControls.inputactions", inputActionsBinding.EvidencePath);
        Assert.Equal(0.7, inputActionsBinding.Confidence);
        Assert.DoesNotContain(keyboard.Bindings, b => b.Note!.Contains("Gamepad", StringComparison.OrdinalIgnoreCase));

        // IL 常量：测试夹具 FakeGame.KeyboardProbe 写死了 F5/Escape/Tab/UpArrow；字符串重载不应被猜成按键。
        var ilF5 = keyboard.Bindings.First(b => b.Source == "il-keycode" && b.Key == "F5");
        Assert.Equal(0.45, ilF5.Confidence);
        Assert.Contains("IL 常量推断", ilF5.Note, StringComparison.Ordinal);
        Assert.Equal("FakeGame_Data/Managed/Assembly-CSharp.dll", ilF5.EvidencePath);
        Assert.Contains(keyboard.Bindings, b => b.Source == "il-keycode" && b.Key == "Escape");
        Assert.Contains(keyboard.Bindings, b => b.Source == "il-keycode" && b.Key == "UpArrow");
        Assert.DoesNotContain(keyboard.Bindings, b => b.Key == "space" && b.Source == "il-keycode");

        // OccupiedKeys 是绑定键的去重排序投影。
        var expectedOccupied = keyboard.Bindings
            .Select(b => b.Key)
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.Equal(expectedOccupied, keyboard.OccupiedKeys);

        Assert.False(keyboard.KeyboardOnlyEvidence);
        Assert.Empty(keyboard.EngineDefaults);
        Assert.NotEmpty(keyboard.Notes);
    }

    [Fact]
    public async Task Analyze_WithoutProjectSettings_ExplainsStaticBoundaryInNotes()
    {
        using var bed = new TestBed();
        bed.InstallTestAssemblyAsGame();

        var keyboard = await AnalyzeKeyboardAsync(bed);

        Assert.DoesNotContain(keyboard.Bindings, b => b.Source == "input-manager");
        Assert.DoesNotContain(keyboard.Bindings, b => b.Source == "input-actions");
        Assert.Contains(keyboard.Notes, n => n.Contains("InputManager.asset", StringComparison.Ordinal));
        Assert.Contains(keyboard.Notes, n => n.Contains("Input System", StringComparison.Ordinal));
        Assert.False(keyboard.KeyboardOnlyEvidence);
        Assert.Empty(keyboard.EngineDefaults);
    }

    [Fact]
    public async Task Analyze_InputManagerUnreadable_ReportsUnscannableNotBindings()
    {
        using var bed = new TestBed();
        bed.InstallTestAssemblyAsGame();
        WriteProjectSettings(bed);

        var assetPath = Path.Combine(bed.GameDirectory, "ProjectSettings", "InputManager.asset");
        using var locked = new FileStream(assetPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var keyboard = await AnalyzeKeyboardAsync(bed);

        Assert.DoesNotContain(keyboard.Bindings, b => b.Source == "input-manager");
        var entry = keyboard.Unscannable.Single(u => u.Source.Contains("InputManager", StringComparison.Ordinal));
        Assert.Equal("runtime-probe", entry.SuggestedAction);
        Assert.Contains("无法读取", entry.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Analyze_BrokenInputActions_ReportsUnscannable()
    {
        using var bed = new TestBed();
        bed.InstallTestAssemblyAsGame();
        WriteInputActions(bed, "{ \"maps\": [ { \"name\": \"UI\", \"bindings\": [");

        var keyboard = await AnalyzeKeyboardAsync(bed);

        Assert.DoesNotContain(keyboard.Bindings, b => b.Source == "input-actions");
        var entry = keyboard.Unscannable.Single(
            u => u.Source.Contains("Input System action 资产", StringComparison.Ordinal));
        Assert.Equal("runtime-probe", entry.SuggestedAction);
        Assert.Contains("JSON 解析失败", entry.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Analyze_InputSystemAssemblyWithoutReadableAssets_ReportsUnscannable()
    {
        using var bed = new TestBed();
        bed.InstallTestAssemblyAsGame();
        Directory.CreateDirectory(bed.ManagedDirectory);
        File.WriteAllBytes(Path.Combine(bed.ManagedDirectory, "Unity.InputSystem.dll"), Array.Empty<byte>());

        var keyboard = await AnalyzeKeyboardAsync(bed);

        Assert.DoesNotContain(keyboard.Bindings, b => b.Source == "input-actions");
        var entry = Assert.Single(keyboard.Unscannable,
            u => u.Source.Contains("Input System", StringComparison.Ordinal));
        Assert.Contains("Unity.InputSystem.dll", entry.Source, StringComparison.Ordinal);
        Assert.Equal("runtime-probe", entry.SuggestedAction);
        Assert.NotEmpty(entry.Reason);
    }

    [Fact]
    public async Task Analyze_RewiredAssembly_ReportsUnscannable()
    {
        using var bed = new TestBed();
        bed.InstallTestAssemblyAsGame();
        File.WriteAllBytes(Path.Combine(bed.ManagedDirectory, "Rewired_Core.dll"), Array.Empty<byte>());

        var keyboard = await AnalyzeKeyboardAsync(bed);

        var entry = Assert.Single(keyboard.Unscannable, u => u.Source == "Rewired 输入系统");
        Assert.Equal("runtime-probe", entry.SuggestedAction);
        Assert.Contains("Rewired_Core.dll", entry.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(keyboard.Bindings, b => b.Source.Contains("rewired", StringComparison.OrdinalIgnoreCase));
    }

    [RealGameFact]
    public async Task RealGame_Analyze_KeyboardReportIsHonestAboutBoundaries()
    {
        using var bed = new TestBed();
        var context = GameContext.Create(RealGamePaths.GameDirectory, bed.Workspace, "5omeday");
        var adapter = new UnityMonoAdapter();

        var detection = await adapter.DetectAsync(context);
        Assert.True(detection.Ok, detection.Error?.ToString());

        var analysis = await adapter.AnalyzeAsync(context, detection.Value!);
        Assert.True(analysis.Ok, analysis.Error?.ToString());
        var keyboard = analysis.Value!.Keyboard;

        Assert.False(keyboard.KeyboardOnlyEvidence);
        Assert.Empty(keyboard.EngineDefaults);
        Assert.NotEmpty(keyboard.Notes);
        Assert.All(keyboard.Bindings, binding => Assert.False(string.IsNullOrWhiteSpace(binding.Key)));
        Assert.All(keyboard.Bindings, binding => Assert.False(string.IsNullOrEmpty(binding.Source)));

        // 真实游戏 5omeday 的 Managed 里带 Unity.InputSystem.dll 但没有 *.inputactions：
        // 必须明确进 Unscannable，而不是假装没有键盘输入。
        var inputSystem = Path.Combine(RealGamePaths.GameDirectory, "5omeday_Data", "Managed", "Unity.InputSystem.dll");
        if (File.Exists(inputSystem))
        {
            Assert.Contains(keyboard.Unscannable,
                u => u.Source.Contains("Input System", StringComparison.Ordinal));
        }

        // 真实游戏没有工程 InputManager：不能凭空产出 input-manager 绑定。
        Assert.DoesNotContain(keyboard.Bindings, b => b.Source == "input-manager");
    }

    private static async Task<KeyboardSurfaceReport> AnalyzeKeyboardAsync(TestBed bed)
    {
        var result = await new UnityMonoAnalyzer().AnalyzeAsync(
            bed.Context(),
            TestBed.UnityMonoDetection());
        Assert.True(result.Ok, result.Error?.ToString());
        return result.Value!.Keyboard;
    }

    private static void WriteProjectSettings(TestBed bed)
    {
        var directory = Path.Combine(bed.GameDirectory, "ProjectSettings");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "InputManager.asset"), InputManagerYaml);
    }

    private static void WriteInputActions(TestBed bed, string json)
    {
        var directory = Path.Combine(bed.GameDirectory, "Assets");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "GameControls.inputactions"), json);
    }
}

using GalA11yForge.Adapters.Il2Cpp.Internal;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Adapters.Il2Cpp.Tests;

/// <summary>
/// IL2CPP 键盘面边界：C# 方法体已被转成原生代码，dump.cs/interop 只有签名，
/// 因此只允许一条 Unscannable 边界说明，绝不允许伪造按键绑定。
/// </summary>
public sealed class KeyboardUnscannableTests : IDisposable
{
    private readonly string _root;
    private readonly string _game;
    private readonly string _workspace;
    private readonly GameContext _context;
    private readonly Il2CppOptions _options;
    private readonly Il2CppAnalyzer _analyzer = new();

    public KeyboardUnscannableTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "gala11y-kb-" + Guid.NewGuid().ToString("N"));
        _game = Path.Combine(_root, "SiliconHeart");
        _workspace = Path.Combine(_root, "workspace");
        Directory.CreateDirectory(_game);
        Directory.CreateDirectory(_workspace);
        File.WriteAllBytes(Path.Combine(_game, "GameAssembly.dll"), [0x4D, 0x5A, 0x00, 0x00]);

        _context = Facts.Context(_game, _workspace);
        _options = Il2CppOptions.From(_context);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响测试结论。
        }
    }

    [Fact]
    public void Analyze_KeyboardSurface_IsExactlyOneUnscannableBoundary()
    {
        var report = _analyzer.Analyze(
            _context,
            Detection(),
            _options,
            Facts.NaninovelScan(),
            null,
            CancellationToken.None);

        var keyboard = report.Keyboard;

        // 不伪造绑定：IL2CPP 下绑定、占用键、引擎默认键、仅键盘证据都必须为空/false。
        Assert.Empty(keyboard.Bindings);
        Assert.Empty(keyboard.OccupiedKeys);
        Assert.Empty(keyboard.EngineDefaults);
        Assert.False(keyboard.KeyboardOnlyEvidence);

        var entry = Assert.Single(keyboard.Unscannable);
        Assert.Contains("IL2CPP", entry.Source, StringComparison.Ordinal);
        Assert.Contains("dump.cs", entry.Source, StringComparison.Ordinal);
        Assert.Contains("无 IL 常量", entry.Source, StringComparison.Ordinal);
        Assert.Equal("runtime-probe", entry.SuggestedAction);
        Assert.NotEmpty(entry.Reason);

        Assert.NotEmpty(keyboard.Notes);
        Assert.Contains(keyboard.Notes, note => note.Contains("不推断", StringComparison.Ordinal));
        Assert.Contains(keyboard.Notes, note => note.Contains("KeyboardOnlyEvidence", StringComparison.Ordinal));
    }

    private static EngineDetection Detection() => new()
    {
        Family = "unity_il2cpp",
        Version = "2021.3.15f1",
        Bitness = 64,
        Confidence = 0.95,
        Evidence = ["GameAssembly.dll"],
    };
}

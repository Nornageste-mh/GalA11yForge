using System.Text.Json;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Cli.Tests;

public sealed class A11yBriefWriterTests
{
    private static AnalysisReport SampleReport() => new()
    {
        GamePath = @"C:\games\demo",
        Detection = new EngineDetection
        {
            Family = "unity_mono",
            Version = "2022.3.43f1",
            Bitness = 64,
            Confidence = 0.95,
        },
        Candidates =
        {
            new TextCandidate
            {
                Id = "tc-001",
                Kind = TextCandidateKind.Dialogue,
                Source = "assembly:Assembly-CSharp.dll!/Demo.Dialogue::ShowText",
                Score = 88,
                Evidence =
                {
                    "tier=S9; confidence=high",
                    "程序集内调用者 7 个",
                    "签名：[Assembly-CSharp.dll] System.Void Demo.Dialogue::ShowText(System.String text)",
                },
            },
            new TextCandidate
            {
                Id = "tc-002",
                Kind = TextCandidateKind.Choice,
                Source = "assembly:Assembly-CSharp.dll!/Demo.Choice::Echo",
                Score = 42,
                Evidence = { "tier=S2; confidence=low", "程序集内调用者 0 个" },
            },
        },
        Unverified = { "运行期未实测。" },
    };

    [Fact]
    public void BuildMarkdown_ContainsCandidatesControlSurfaceAndPasteableActions()
    {
        var markdown = A11yBriefWriter.BuildMarkdown(SampleReport());

        Assert.Contains("# AI / 人工协作简报", markdown, StringComparison.Ordinal);
        Assert.Contains("正文候选", markdown, StringComparison.Ordinal);
        Assert.Contains("tc-001", markdown, StringComparison.Ordinal);
        Assert.Contains("S9/high", markdown, StringComparison.Ordinal);
        Assert.Contains("System.Void Demo.Dialogue::ShowText", markdown, StringComparison.Ordinal);
        Assert.Contains("mainHook", markdown, StringComparison.Ordinal);
        Assert.Contains("Assembly-CSharp.dll!/Demo.Dialogue:ShowText", markdown, StringComparison.Ordinal);
        Assert.Contains("addHooks", markdown, StringComparison.Ordinal);
        Assert.Contains("System.Void Demo.Dialogue:ShowText(System.String text)", markdown, StringComparison.Ordinal);
        Assert.Contains("边界与未验证", markdown, StringComparison.Ordinal);
        Assert.Contains("没有高置信导航控件", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildMarkdown_NoCandidatesOrControls_ExplainsGapInsteadOfInventing()
    {
        var report = SampleReport();
        report.Candidates.Clear();
        report.ControlSurface = new ControlSurfaceReport();

        var markdown = A11yBriefWriter.BuildMarkdown(report);

        Assert.Contains("没有达到阈值的文本候选", markdown, StringComparison.Ordinal);
        Assert.Contains("本次静态规则没有识别到控件", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("mainHook", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_CreatesBothFiles_AndJsonRoundTripsControlSurface()
    {
        var directory = Path.Combine(Path.GetTempPath(), "gala11y-brief-" + Guid.NewGuid().ToString("N"));

        try
        {
            var (markdownPath, jsonPath) = A11yBriefWriter.Write(SampleReport(), directory);

            Assert.True(File.Exists(markdownPath));
            Assert.True(File.Exists(jsonPath));
            Assert.Equal("a11y-brief.md", Path.GetFileName(markdownPath));
            Assert.Equal("a11y-brief.json", Path.GetFileName(jsonPath));
            Assert.Contains("tc-001", File.ReadAllText(markdownPath), StringComparison.Ordinal);

            using var document = JsonDocument.Parse(File.ReadAllText(jsonPath));
            var root = document.RootElement;
            Assert.Equal("unity_mono", root.GetProperty("engine").GetProperty("family").GetString());
            Assert.Equal(2, root.GetProperty("summary").GetProperty("textCandidates").GetInt32());
            Assert.Equal(0, root.GetProperty("summary").GetProperty("controls").GetInt32());
            Assert.Equal(0, root.GetProperty("summary").GetProperty("bindings").GetInt32());
            Assert.Equal(2, root.GetProperty("textCandidates").GetArrayLength());
            Assert.Equal(
                "System.Void Demo.Dialogue::ShowText(System.String text)",
                root.GetProperty("textCandidates")[0].GetProperty("signature").GetString());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
    [Fact]
    public void BuildMarkdown_ContainsKeyboardOccupancyDefaultsAndUnscannable()
    {
        var report = SampleReport();
        report.Keyboard.Bindings.Add(new KeyboardBinding
        {
            Key = "F5",
            Action = "rewind",
            Source = "rpy-key",
            EvidencePath = "game/screens.rpy",
            Confidence = 0.8,
            Note = "游戏自定义",
        });
        report.Keyboard.EngineDefaults.AddRange(new[] { "Enter", "Escape", "UpArrow", "DownArrow" });
        report.Keyboard.Unscannable.Add(new KeyboardUnscannable
        {
            Source = "IL2CPP 方法体",
            Reason = "dump.cs 只有签名，没有 IL",
            SuggestedAction = "runtime-probe",
        });
        report.Keyboard.RebuildOccupiedKeys();

        var markdown = A11yBriefWriter.BuildMarkdown(report);

        Assert.Contains("## 2.5 键盘占用", markdown, StringComparison.Ordinal);
        Assert.Contains("F5", markdown, StringComparison.Ordinal);
        Assert.Contains("game/screens.rpy", markdown, StringComparison.Ordinal);
        Assert.Contains("引擎默认键", markdown, StringComparison.Ordinal);
        Assert.Contains("IL2CPP 方法体", markdown, StringComparison.Ordinal);
        Assert.Contains("runtime-probe", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildJson_IncludesKeyboardCountsAndReport()
    {
        var report = SampleReport();
        report.Keyboard.Bindings.Add(new KeyboardBinding { Key = "Tab", Action = "menu", Source = "js-keymap", Confidence = 0.85 });
        report.Keyboard.EngineDefaults.Add("Enter");
        report.Keyboard.RebuildOccupiedKeys();

        using var document = JsonDocument.Parse(A11yBriefWriter.BuildJson(report));
        var root = document.RootElement;

        Assert.Equal(1, root.GetProperty("summary").GetProperty("keyboardBindings").GetInt32());
        Assert.Equal(1, root.GetProperty("summary").GetProperty("occupiedKeys").GetInt32());
        Assert.Equal("Tab", root.GetProperty("keyboard").GetProperty("occupiedKeys")[0].GetString());
        Assert.Equal(1, root.GetProperty("keyboard").GetProperty("bindings").GetArrayLength());
    }
}


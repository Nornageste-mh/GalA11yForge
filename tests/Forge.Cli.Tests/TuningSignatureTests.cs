using System.Text.Json.Nodes;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Cli.Tests;

/// <summary>
/// R6-01：CLI 从分析证据提取的签名必须是纯 Cecil 签名（去程序集前缀、去「依据：」等散文），
/// 这样 tuning.json 按 README 写裸签名也能通过签名校验。
/// </summary>
public sealed class TuningSignatureTests
{
    [Fact]
    public void ExtractCecilSignature_StripsAssemblyPrefixAndTrailingProse()
    {
        var evidence = new[]
        {
            "签名：[Assembly-CSharp.dll] System.Void UIText::AnimateText(TMPro.TextMeshProUGUI targetText, System.String text)。"
            + "依据：候选 tc-001（0.2.83）。 类型文本字段：targetText, text",
        };

        var signature = PipelineCommands.ExtractCecilSignature(evidence);

        Assert.Equal(
            "System.Void UIText::AnimateText(TMPro.TextMeshProUGUI targetText, System.String text)",
            signature);
        Assert.DoesNotContain("[Assembly-CSharp.dll]", signature);
        Assert.DoesNotContain("依据：", signature);
    }

    [Fact]
    public void ExtractCecilSignature_AcceptsPlainSignatureLine()
    {
        var evidence = new[]
        {
            "签名：System.Void Game.Text::SetText(System.String text)",
        };

        Assert.Equal("System.Void Game.Text::SetText(System.String text)", PipelineCommands.ExtractCecilSignature(evidence));
    }

    [Fact]
    public void BuildKnownMethods_StripsBracketAssemblyPrefixFromSource()
    {
        var analysis = new AnalysisReport
        {
            Candidates = new List<TextCandidate>
            {
                new()
                {
                    Id = "tc-001",
                    Source = "[Assembly-CSharp.dll] UIText::AnimateText",
                    Evidence = new List<string>
                    {
                        "签名：[Assembly-CSharp.dll] System.Void UIText::AnimateText(System.String text)。依据：候选 tc-001",
                    },
                },
            },
        };

        var known = PipelineCommands.BuildKnownMethods(analysis);

        Assert.Contains("UIText:AnimateText", known.Targets);
        Assert.Equal(
            "System.Void UIText::AnimateText(System.String text)",
            known.Signatures["UIText:AnimateText"]);
    }

    [Fact]
    public void BuildKnownMethods_HandlesDllBangPrefixedSource()
    {
        var analysis = new AnalysisReport
        {
            Candidates = new List<TextCandidate>
            {
                new()
                {
                    Id = "tc-002",
                    Source = "assembly:Assembly-CSharp.dll!/UIText::AdvanceOnClick",
                    Evidence = new List<string>(),
                },
            },
        };

        var known = PipelineCommands.BuildKnownMethods(analysis);

        Assert.Contains("UIText:AdvanceOnClick", known.Targets);
        Assert.Empty(known.Signatures);
    }

    [Fact]
    public void BuildKnownMethods_KeepsIl2CppAssemblyAndParameterTable()
    {
        // 实机 A3 回归：古剑/SiliconHeart 的候选 Source 形如
        // il2cpp:Assembly.dll!Type::Method(System.String|value)，没有 "!/" 分隔符；
        // 旧的 IndexOf("!/") 会留下 "il2cpp:" + "!"，导致 addHooks 合法短形式永远匹配不上。
        var analysis = new AnalysisReport
        {
            Candidates = new List<TextCandidate>
            {
                new()
                {
                    Id = "tc-011",
                    Source = "il2cpp:Elringus.Naninovel.Runtime.dll!Naninovel.UI.UITextPrinterPanel::set_PrintedText(System.String|value)",
                    Evidence = new List<string>(),
                },
            },
        };

        var known = PipelineCommands.BuildKnownMethods(analysis);

        Assert.Contains(
            "Elringus.Naninovel.Runtime.dll!Naninovel.UI.UITextPrinterPanel::set_PrintedText(System.String|value)",
            known.Targets);
        Assert.DoesNotContain(known.Targets, target => target.Contains("il2cpp:", StringComparison.Ordinal));
    }

    [Fact]
    public void AddPatchPointSignatures_WritesPureSignatureFromDescription()
    {
        var node = new JsonObject
        {
            ["patchPoints"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "hook-001",
                    ["description"] = "完整签名（Cecil）：[Assembly-CSharp.dll] "
                        + "System.Void UIText::AnimateText(System.String text)。依据：候选 tc-001（0.2.83）。",
                },
                new JsonObject
                {
                    ["id"] = "hook-002",
                    ["description"] = "没有签名描述",
                },
            },
        };

        PipelineCommands.AddPatchPointSignatures(node);

        var points = Assert.IsType<JsonArray>(node["patchPoints"]);
        var first = Assert.IsType<JsonObject>(points[0]);
        var second = Assert.IsType<JsonObject>(points[1]);
        Assert.Equal(
            "System.Void UIText::AnimateText(System.String text)",
            first["signature"]?.GetValue<string>());
        Assert.Null(second["signature"]);
    }
}

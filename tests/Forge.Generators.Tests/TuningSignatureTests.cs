using System.Text.Json;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Generators;

namespace GalA11yForge.Generators.Tests;

/// <summary>
/// 0.2.87 F2：tuning.json 的 addHooks 签名不带 [程序集] 前缀，生成器必须照样取出文本参数；
/// tuning.json 的 mainHook（PatchPoint.IsPrimary）必须优先于旧启发式，并如实写进 profile.json。
/// </summary>
public sealed class TuningSignatureTests : GeneratorTestBase
{
    /// <summary>tuning.json addHooks 生成的描述：无 [程序集] 前缀（契约 §3 的格式）。</summary>
    private const string TuningSignature =
        "tuning.json 指定。完整签名（Cecil）：System.Void GameNS.ADV.Dialogue:SetText(System.String text)";

    /// <summary>分析器产出的旧格式：带 [程序集] 前缀，必须继续可用（回归）。</summary>
    private const string AnalyzerSignature =
        "台词 setter。完整签名（Cecil）：[Assembly-CSharp.dll] System.Void GameNS.ADV.Dialogue::SetText(System.String text)。";

    private static JsonDocument ReadJson(string path) => JsonDocument.Parse(ReadText(path));

    private static Dictionary<string, string> HookStatuses(JsonDocument profile)
        => profile.RootElement.GetProperty("hooks")
            .EnumerateArray()
            .ToDictionary(
                e => e.GetProperty("id").GetString()!,
                e => e.GetProperty("status").GetString()!);

    [Fact]
    public async Task Tuning_style_signature_without_assembly_prefix_reaches_speech()
    {
        var plan = Plan(Hook("dialogue", "GameNS.ADV.Dialogue:SetText", description: TuningSignature));

        var result = await CreateGenerator().GenerateAsync(Context(), plan, OutDir);

        Assert.True(result.Ok, result.Error?.Message);
        var hookFile = ReadText(Path.Combine(OutDir, "Hooks", "Hook_dialogue.cs"));
        Assert.Contains("Postfix(string text)", hookFile);
        Assert.Contains("SpeechGate.Say(text)", hookFile);
    }

    [Fact]
    public async Task Analyzer_signature_with_assembly_prefix_still_parses()
    {
        var plan = Plan(Hook("dialogue", "GameNS.ADV.Dialogue:SetText", description: AnalyzerSignature));

        var result = await CreateGenerator().GenerateAsync(Context(), plan, OutDir);

        Assert.True(result.Ok, result.Error?.Message);
        var hookFile = ReadText(Path.Combine(OutDir, "Hooks", "Hook_dialogue.cs"));
        Assert.Contains("Postfix(string text)", hookFile);
        Assert.Contains("SpeechGate.Say(text)", hookFile);
    }

    [Fact]
    public async Task Both_signature_formats_generate_identical_hook_code()
    {
        var plainDir = Path.Combine(Workspace, "plain");
        var bracketDir = Path.Combine(Workspace, "bracket");

        var plain = await CreateGenerator().GenerateAsync(
            Context(), Plan(Hook("dialogue", "GameNS.ADV.Dialogue:SetText", description: TuningSignature)), plainDir);
        var bracket = await CreateGenerator().GenerateAsync(
            Context(), Plan(Hook("dialogue", "GameNS.ADV.Dialogue:SetText", description: AnalyzerSignature)), bracketDir);

        Assert.True(plain.Ok, plain.Error?.Message);
        Assert.True(bracket.Ok, bracket.Error?.Message);
        Assert.Equal(
            ReadText(Path.Combine(plainDir, "Hooks", "Hook_dialogue.cs")),
            ReadText(Path.Combine(bracketDir, "Hooks", "Hook_dialogue.cs")));
    }

    [Fact]
    public async Task Declared_primary_hook_beats_property_chain_heuristic()
    {
        // 旧启发式会选属性链钩子；tuning 的 mainHook 声明必须赢。
        var chainHook = Hook("chain", "GameNS.ADV.Text:Flush", description: "文本属性链：Text.OriginalText。");
        var declared = Hook("declared", "GameNS.ADV.Dialogue:SetText", description: TuningSignature);
        declared.IsPrimary = true;

        var result = await CreateGenerator().GenerateAsync(Context(), Plan(chainHook, declared), OutDir);

        Assert.True(result.Ok, result.Error?.Message);
        using var profile = ReadJson(Path.Combine(OutDir, "profile.json"));
        Assert.Equal(
            "declared",
            profile.RootElement.GetProperty("settings").GetProperty("primaryHookPointId").GetString());
        var statuses = HookStatuses(profile);
        Assert.Equal("speaks", statuses["declared"]);
        Assert.Equal("buffered", statuses["chain"]);
        Assert.Contains("SpeechGate.Say(text)", ReadText(Path.Combine(OutDir, "Hooks", "Hook_declared.cs")));
    }

    [Fact]
    public async Task Declared_primary_on_non_hook_point_is_rejected()
    {
        var config = NonHook("config-volume");
        config.IsPrimary = true;
        var dialogue = Hook("dialogue", "GameNS.ADV.Dialogue:SetText");

        var result = await CreateGenerator().GenerateAsync(Context(), Plan(dialogue, config), OutDir);

        AssertError(result, ForgeErrorCodes.ArgumentInvalid, "tuning.json mainHook 指定的点不能用");
    }

    [Fact]
    public async Task Declared_primary_with_invalid_target_is_rejected()
    {
        var bad = Hook("bad", "GameNS.ADV.Dialogue:SetText 这是一句台词");
        bad.IsPrimary = true;

        var result = await CreateGenerator().GenerateAsync(Context(), Plan(bad), OutDir);

        AssertError(result, ForgeErrorCodes.ArgumentInvalid, "tuning.json mainHook 指定的点不能用");
    }

    [Fact]
    public async Task Multiple_declared_primaries_are_rejected()
    {
        var first = Hook("first", "GameNS.ADV.First:Run");
        var second = Hook("second", "GameNS.ADV.Second:Run");
        first.IsPrimary = true;
        second.IsPrimary = true;

        var result = await CreateGenerator().GenerateAsync(Context(), Plan(first, second), OutDir);

        AssertError(result, ForgeErrorCodes.ArgumentInvalid, "只能有一个");
    }

    [Fact]
    public async Task Declared_primary_without_text_channel_is_reported_as_skeleton()
    {
        var declared = Hook("count-only", "GameNS.ADV.CountOnly:Run");
        declared.IsPrimary = true;
        var dialogue = Hook("dialogue", "GameNS.ADV.Dialogue:SetText", description: TuningSignature);

        var result = await CreateGenerator().GenerateAsync(Context(), Plan(declared, dialogue), OutDir);

        Assert.True(result.Ok, result.Error?.Message);
        using var profile = ReadJson(Path.Combine(OutDir, "profile.json"));
        Assert.Equal(
            "count-only",
            profile.RootElement.GetProperty("settings").GetProperty("primaryHookPointId").GetString());
        var statuses = HookStatuses(profile);
        Assert.Equal("skeleton_unwired", statuses["count-only"]);
        Assert.Equal("buffered", statuses["dialogue"]);
        Assert.Contains("SpeechGate.Note(text)", ReadText(Path.Combine(OutDir, "Hooks", "Hook_dialogue.cs")));
    }

    [Fact]
    public async Task No_declared_primary_keeps_old_heuristic()
    {
        var dialogue = Hook("dialogue", "GameNS.ADV.Dialogue:SetText", description: TuningSignature);
        var silent = Hook("silent", "GameNS.ADV.Other:Run");

        var result = await CreateGenerator().GenerateAsync(Context(), Plan(silent, dialogue), OutDir);

        Assert.True(result.Ok, result.Error?.Message);
        using var profile = ReadJson(Path.Combine(OutDir, "profile.json"));
        Assert.Equal(
            "dialogue",
            profile.RootElement.GetProperty("settings").GetProperty("primaryHookPointId").GetString());
        var statuses = HookStatuses(profile);
        Assert.Equal("speaks", statuses["dialogue"]);
        Assert.Equal("skeleton_unwired", statuses["silent"]);
    }
}

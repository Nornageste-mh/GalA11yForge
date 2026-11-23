using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GalA11yForge.Core;
using GalA11yForge.Core.Generation;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Generators;

namespace GalA11yForge.Generators.Tests;

/// <summary>
/// TyranoGenerator：固定 6 件产物、ES5 JS 注入、UTF-8 无 BOM、manifest 账本、
/// 无 index.html 明确失败、幂等与防覆盖。只走 public API。
/// </summary>
public sealed class TyranoGeneratorTests
{
    private static readonly string[] ExpectedFiles =
    {
        "GalA11y_Tyrano.js",
        "install.ps1",
        "uninstall.ps1",
        "forge.manifest.json",
        "README-A11Y.txt",
        "NOTICE-A11Y.txt",
    };

    private const string DialogueSentinel = "これはテスト台詞です。秘密のセリフ。";

    [Fact]
    public void Generate_WritesSixFilesWithManifestNoBom()
    {
        using var temp = new TempWorkspace();
        var plan = Plan(temp);

        var result = Generate(temp, plan);

        Assert.True(result.Ok, result.Error?.ToString());
        var generation = result.Value!;
        Assert.Equal(temp.Output, generation.ProjectDirectory);
        Assert.Equal(6, generation.Artifacts.Count);
        Assert.Equal(
            ExpectedFiles.OrderBy(n => n, StringComparer.Ordinal),
            generation.Artifacts.Select(a => a.Name).OrderBy(n => n, StringComparer.Ordinal));

        var disk = Snapshot(temp.Output);
        Assert.Equal(ExpectedFiles.OrderBy(n => n, StringComparer.Ordinal), disk.Keys.OrderBy(n => n, StringComparer.Ordinal));
        foreach (var (name, bytes) in disk)
        {
            Assert.False(HasUtf8Bom(bytes), $"{name} 不应带 UTF-8 BOM");
        }

        var manifest = ReadManifest(temp.Output);
        Assert.Equal(1, manifest.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(TyranoGenerator.GeneratorName, manifest.RootElement.GetProperty("generator").GetString());
        Assert.Equal(TyranoGenerator.EngineId, manifest.RootElement.GetProperty("engine").GetString());
        Assert.Equal("tyrano-game", manifest.RootElement.GetProperty("gameSlug").GetString());
        Assert.Equal(ForgeInfo.Version, manifest.RootElement.GetProperty("generatorVersion").GetString());
        Assert.Equal(PlanFingerprint.Compute(plan), manifest.RootElement.GetProperty("planFingerprint").GetString());
        Assert.Equal(5, manifest.RootElement.GetProperty("files").GetArrayLength());
        Assert.True(manifest.RootElement.TryGetProperty("sources", out var sources));
        Assert.Equal(JsonValueKind.Array, sources.ValueKind);
        Assert.DoesNotContain(
            manifest.RootElement.GetProperty("files").EnumerateArray(),
            entry => entry.GetProperty("path").GetString() == "forge.manifest.json");
    }

    [Fact]
    public void Generate_JsContainsAriaLiveAnnouncerAndTyranoHooks()
    {
        using var temp = new TempWorkspace();
        var result = Generate(temp, Plan(temp));
        Assert.True(result.Ok, result.Error?.ToString());

        var js = ReadText(temp.Output, "GalA11y_Tyrano.js");
        Assert.Contains("gala11y-live", js);
        Assert.Contains("gala11y-assert", js);
        Assert.Contains("gala11y-log", js);
        Assert.Contains("aria-live", js);
        Assert.Contains("aria-atomic", js);
        Assert.Contains("polite", js);
        Assert.Contains("assertive", js);
        Assert.Contains("MutationObserver", js);
        Assert.Contains("root_layer_system", js);
        Assert.Contains("message_inner", js);
        Assert.Contains("current_span", js);
        Assert.Contains("chara_name_area", js);
        Assert.Contains("glink_button", js);
        Assert.Contains("backlog_text", js);
        Assert.Contains("[A11ySpeech]", js);
        Assert.Contains("gala11y-speech.log", js);
        Assert.Contains("textLog", js);
        Assert.Contains("dedupe", js, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("debounce", js, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Ctrl+Alt+R", js);
        Assert.Contains("window.GalA11y", js);
    }

    [Fact]
    public void Generate_DoesNotReadOrEmbedDialogueText()
    {
        using var temp = new TempWorkspace();
        var plan = Plan(temp);
        plan.PatchPoints[0].Description = "分析说明：" + DialogueSentinel;
        var result = Generate(temp, plan);
        Assert.True(result.Ok, result.Error?.ToString());

        foreach (var file in Directory.GetFiles(temp.Output, "*", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file, Encoding.UTF8);
            Assert.DoesNotContain(DialogueSentinel, text);
            Assert.DoesNotContain("秘密のセリフ", text);
        }
    }

    [Fact]
    public void Generate_InstallScriptBacksUpAndInjectsBeforeBodyEnd()
    {
        using var temp = new TempWorkspace();
        var result = Generate(temp, Plan(temp));
        Assert.True(result.Ok, result.Error?.ToString());

        var install = ReadText(temp.Output, "install.ps1");
        Assert.Contains("index.html.gala11y.bak", install);
        Assert.Contains("</body>", install);
        Assert.Contains("<!-- gala11y:tyrano:begin -->", install);
        Assert.Contains("<!-- gala11y:tyrano:end -->", install);
        Assert.Contains("data/others/gala11y/GalA11y_Tyrano.js", install);
        Assert.Contains("Copy-Item", install);
        Assert.Contains("forge.manifest.json", install);

        var uninstall = ReadText(temp.Output, "uninstall.ps1");
        Assert.Contains("index.html.gala11y.bak", uninstall);
        Assert.Contains("<!-- gala11y:tyrano:begin -->", uninstall);
        Assert.Contains("already clean", uninstall);
    }

    [Fact]
    public void Generate_PowerShellScriptsAreAsciiOnly()
    {
        using var temp = new TempWorkspace();
        var result = Generate(temp, Plan(temp));
        Assert.True(result.Ok, result.Error?.ToString());

        foreach (var name in new[] { "install.ps1", "uninstall.ps1" })
        {
            var bytes = File.ReadAllBytes(Path.Combine(temp.Output, name));
            foreach (var value in bytes)
            {
                Assert.True(value < 0x80, $"{name} 必须是纯 ASCII（无 BOM PowerShell 5.1 兼容）；发现 0x{value:X2}");
            }
        }
    }

    [Fact]
    public void Generate_ReadmeAndNoticeExplainInstallAndLimits()
    {
        using var temp = new TempWorkspace();
        var result = Generate(temp, Plan(temp));
        Assert.True(result.Ok, result.Error?.ToString());

        var readme = ReadText(temp.Output, "README-A11Y.txt");
        Assert.Contains("install.ps1", readme);
        Assert.Contains("uninstall.ps1", readme);
        Assert.Contains("gala11y-speech.log", readme);
        Assert.Contains("[A11ySpeech]", readme);
        Assert.Contains("Ctrl+Alt+R", readme);
        Assert.Contains("textLog", readme);
        Assert.Contains("已知限制", readme);
        Assert.Contains("NOTICE-A11Y.txt", readme);
        Assert.Contains("MIT", readme);
        Assert.DoesNotContain("万能", readme);

        var notice = ReadText(temp.Output, "NOTICE-A11Y.txt");
        Assert.Contains("MIT License", notice);
        Assert.Contains("Copyright (c) 2026 GalA11y Forge contributors", notice);
        Assert.Contains("Permission is hereby granted, free of charge", notice);
        Assert.Contains("THE SOFTWARE IS PROVIDED \"AS IS\"", notice);
        Assert.Contains("TyranoScript", notice);
        Assert.Contains("不在本包内", notice);
        Assert.DoesNotContain("BepInEx", notice, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Generate_ManifestHashesMatchEveryFile()
    {
        using var temp = new TempWorkspace();
        var plan = Plan(temp);
        var result = Generate(temp, plan);
        Assert.True(result.Ok, result.Error?.ToString());

        var disk = Snapshot(temp.Output);
        var manifest = ReadManifest(temp.Output);
        foreach (var entry in manifest.RootElement.GetProperty("files").EnumerateArray())
        {
            var path = entry.GetProperty("path").GetString()!;
            var sha = entry.GetProperty("sha256").GetString()!;
            Assert.Matches("^[0-9a-f]{64}$", sha);
            Assert.True(disk.ContainsKey(path), $"manifest 记录的文件不存在：{path}");
            Assert.Equal(sha, Sha256Hex(disk[path]));
        }

        Assert.Equal(PlanFingerprint.Compute(plan), manifest.RootElement.GetProperty("planFingerprint").GetString());
        var artifactPaths = result.Value!.Artifacts.Select(a => a.RelativePath).OrderBy(p => p, StringComparer.Ordinal);
        Assert.Equal(disk.Keys.OrderBy(p => p, StringComparer.Ordinal), artifactPaths);
    }

    [Fact]
    public void Generate_SamePlanTwice_IsByteIdentical()
    {
        using var temp = new TempWorkspace();
        var plan = Plan(temp);

        Assert.True(Generate(temp, plan).Ok);
        var before = Snapshot(temp.Output);

        Assert.True(Generate(temp, plan).Ok);
        var after = Snapshot(temp.Output);

        Assert.Equal(before.Keys.OrderBy(k => k, StringComparer.Ordinal), after.Keys.OrderBy(k => k, StringComparer.Ordinal));
        foreach (var name in before.Keys)
        {
            Assert.Equal(before[name], after[name]);
        }
    }

    [Fact]
    public void Generate_RefusesNonEmptyDirectoryWithoutManifest()
    {
        using var temp = new TempWorkspace();
        Directory.CreateDirectory(temp.Output);
        File.WriteAllText(Path.Combine(temp.Output, "user-file.txt"), "do not touch");

        var result = Generate(temp, Plan(temp));

        Assert.False(result.Ok);
        Assert.Equal("E_ARG_INVALID", result.Error!.Code);
        Assert.Contains("forge.manifest.json", result.Error.Message);
        Assert.True(File.Exists(Path.Combine(temp.Output, "user-file.txt")));
    }

    [Fact]
    public void Generate_RefusesForeignGeneratorManifest()
    {
        using var temp = new TempWorkspace();
        Directory.CreateDirectory(temp.Output);
        File.WriteAllText(
            Path.Combine(temp.Output, "forge.manifest.json"),
            """{"schemaVersion":1,"generator":"rpgmaker","stylesheet":true}""");

        var result = Generate(temp, Plan(temp));

        Assert.False(result.Ok);
        Assert.Equal("E_ARTIFACT_INVALID", result.Error!.Code);
        Assert.Contains("其它生成器", result.Error.Message);
    }

    [Fact]
    public void Generate_RefusesManifestForAnotherSlug()
    {
        using var temp = new TempWorkspace();
        Assert.True(Generate(temp, Plan(temp, slug: "game-one")).Ok);
        var result = Generate(temp, Plan(temp, slug: "game-two"));

        Assert.False(result.Ok);
        Assert.Equal("E_ARTIFACT_INVALID", result.Error!.Code);
        Assert.Contains("slug", result.Error.Message);
    }

    [Fact]
    public void Generate_MissingIndexHtml_FailsExplicitly()
    {
        using var temp = new TempWorkspace(withIndexHtml: false);
        var result = Generate(temp, Plan(temp));

        Assert.False(result.Ok);
        Assert.Equal("E_ARG_INVALID", result.Error!.Code);
        Assert.Contains("index.html", result.Error.Message);
    }

    [Fact]
    public async Task Generate_WithoutGameDirectory_FailsExplicitly()
    {
        using var temp = new TempWorkspace();
        var plan = Plan(temp);
        plan.Target!.GamePath = string.Empty;
        var context = GameContext.Create(string.Empty, temp.Workspace, "tyrano-game");

        var result = await new TyranoGenerator().GenerateAsync(context, plan, temp.Output);

        Assert.False(result.Ok);
        Assert.Equal("E_ARG_INVALID", result.Error!.Code);
        Assert.Contains("index.html", result.Error.Message);
    }

    [Fact]
    public void Generate_WrongEngine_ReturnsEngineUnsupported()
    {
        using var temp = new TempWorkspace();
        var result = Generate(temp, Plan(temp, engine: "unity_mono"));

        Assert.False(result.Ok);
        Assert.Equal("E_ENGINE_UNSUPPORTED", result.Error!.Code);
    }

    [Fact]
    public async Task Generate_DryRun_ReturnsArtifactsButWritesNothing()
    {
        using var temp = new TempWorkspace();
        var plan = Plan(temp);
        var context = GameContext.Create(temp.GameDirectory, temp.Workspace, "tyrano-game");
        context.DryRun = true;

        var result = await new TyranoGenerator().GenerateAsync(context, plan, temp.Output);

        Assert.True(result.Ok, result.Error?.ToString());
        Assert.Equal(6, result.Value!.Artifacts.Count);
        Assert.False(Directory.Exists(temp.Output));
    }

    [Fact]
    public async Task Generate_RefusesOutputUnderGameDirectory()
    {
        using var temp = new TempWorkspace();
        var plan = Plan(temp);
        var context = GameContext.Create(temp.GameDirectory, temp.Workspace, "tyrano-game");
        var output = Path.Combine(temp.GameDirectory, "data", "others", "gala11y");

        var result = await new TyranoGenerator().GenerateAsync(context, plan, output);

        Assert.False(result.Ok);
        Assert.Contains(result.Error!.Code, new[] { "E_GAME_WRITE_DENIED", "E_PATH_UNSAFE" });
    }

    [Fact]
    public void Generate_SecondRun_RemovesFilesOnlyListedInPreviousManifest()
    {
        using var temp = new TempWorkspace();
        var plan = Plan(temp);
        Assert.True(Generate(temp, plan).Ok);

        var manifestPath = Path.Combine(temp.Output, "forge.manifest.json");
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        const string staleRelative = "stale/old.txt";
        var staleFull = Path.Combine(temp.Output, "stale", "old.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(staleFull)!);
        File.WriteAllText(staleFull, "stale");
        manifest["files"]!.AsArray().Add(new JsonObject
        {
            ["path"] = staleRelative,
            ["sha256"] = Sha256Hex(Encoding.UTF8.GetBytes("stale")),
            ["kind"] = "other",
        });
        File.WriteAllText(manifestPath, manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        Assert.True(Generate(temp, plan).Ok);
        Assert.False(File.Exists(staleFull));
        Assert.True(File.Exists(Path.Combine(temp.Output, "GalA11y_Tyrano.js")));
    }

    private static ForgeResult<GenerationResult> Generate(TempWorkspace temp, PatchPlan plan)
    {
        var context = GameContext.Create(temp.GameDirectory, temp.Workspace, plan.GameSlug ?? "tyrano-game");
        return new TyranoGenerator().GenerateAsync(context, plan, temp.Output).GetAwaiter().GetResult();
    }

    private static PatchPlan Plan(
        TempWorkspace temp,
        string slug = "tyrano-game",
        string engine = TyranoGenerator.EngineId)
    {
        return new PatchPlan
        {
            SchemaVersion = 1,
            GameSlug = slug,
            Route = PlanRoute.AutomaticWithConfirmation,
            Target = new PlanTarget
            {
                GamePath = temp.GameDirectory,
                Engine = engine,
                EngineVersion = "0.0.0",
                Bitness = 64,
            },
            Confidence = 0.9,
            PatchPoints =
            {
                new PatchPoint
                {
                    Id = "ts-msg-start",
                    Kind = PatchPointKind.Hook,
                    Target = "root_layer_system:message",
                    Confidence = 0.9,
                    Description = "DOM 锚点：消息开始（只用于生成文档，不读取内容）",
                },
                new PatchPoint
                {
                    Id = "ts-choice",
                    Kind = PatchPointKind.Hook,
                    Target = "div.glink_button",
                    Confidence = 0.8,
                    Description = "DOM 锚点：选项按钮",
                },
            },
        };
    }

    private static JsonDocument ReadManifest(string outputDirectory)
        => JsonDocument.Parse(File.ReadAllText(Path.Combine(outputDirectory, "forge.manifest.json")));

    private static string ReadText(string outputDirectory, string fileName)
        => File.ReadAllText(Path.Combine(outputDirectory, fileName), Encoding.UTF8);

    private static Dictionary<string, byte[]> Snapshot(string directory)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var path in Directory.GetFiles(directory, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
            result[relative] = File.ReadAllBytes(path);
        }

        return result;
    }

    private static bool HasUtf8Bom(byte[] bytes)
        => bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

    private static string Sha256Hex(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed class TempWorkspace : IDisposable
    {
        public TempWorkspace(bool withIndexHtml = true)
        {
            Root = Path.Combine(Path.GetTempPath(), "gaforge-tyrano-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(GameDirectory);
            if (withIndexHtml)
            {
                File.WriteAllText(
                    Path.Combine(GameDirectory, "index.html"),
                    """
                    <!DOCTYPE html>
                    <html>
                    <head><meta charset="utf-8"><title>tyrano</title></head>
                    <body>
                    <div id="tyrano_base"></div>
                    <div id="root_layer_system"></div>
                    </body>
                    </html>
                    """,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }

            var scenario = Path.Combine(GameDirectory, "data", "scenario");
            Directory.CreateDirectory(scenario);
            File.WriteAllText(
                Path.Combine(scenario, "first.ks"),
                "*test\n" + DialogueSentinel + "\n[p]\n",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        public string Root { get; }

        public string Workspace => Path.Combine(Root, "workspace");

        public string GameDirectory => Path.Combine(Root, "game");

        public string Output => Path.Combine(Workspace, "03-generate");

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

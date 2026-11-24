using System.Globalization;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GalA11yForge.Core.Generation;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Generators;

namespace GalA11yForge.Generators.Tests;

/// <summary>
/// RpgMakerGenerator：固定 6 件产物、UTF-8 无 BOM、manifest 账本、MV/MZ 差异、幂等与防覆盖。
/// 只走 public API（Forge.Generators 没有 InternalsVisibleTo）。
/// </summary>
public sealed class RpgMakerGeneratorTests
{
    private static readonly string[] ExpectedFiles =
    {
        "GalA11y_RPGMaker.js",
        "install.ps1",
        "uninstall.ps1",
        "forge.manifest.json",
        "README-A11Y.txt",
        "NOTICE-A11Y.txt",
    };

    [Fact]
    public void Generate_Mv_WritesSixFilesWithManifestNoBom()
    {
        using var temp = new TempWorkspace();
        var plan = Plan();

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
        Assert.Equal(RpgMakerGenerator.GeneratorName, manifest.RootElement.GetProperty("generator").GetString());
        Assert.Equal(RpgMakerGenerator.EngineIdMv, manifest.RootElement.GetProperty("engine").GetString());
        Assert.Equal("rpgmaker-game", manifest.RootElement.GetProperty("gameSlug").GetString());
        Assert.Equal(PlanFingerprint.Compute(plan), manifest.RootElement.GetProperty("planFingerprint").GetString());
        Assert.Equal(5, manifest.RootElement.GetProperty("files").GetArrayLength());
        Assert.DoesNotContain(
            manifest.RootElement.GetProperty("files").EnumerateArray(),
            entry => entry.GetProperty("path").GetString() == "forge.manifest.json");

        foreach (var entry in manifest.RootElement.GetProperty("files").EnumerateArray())
        {
            var path = entry.GetProperty("path").GetString()!;
            var sha = entry.GetProperty("sha256").GetString()!;
            Assert.Matches("^[0-9a-f]{64}$", sha);
            Assert.Equal(sha, Sha256Hex(disk[path]));
        }

        var sources = manifest.RootElement.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("id").GetString()).ToArray();
        Assert.Equal(2, sources.Length);
        Assert.Contains("aefren-fear-and-hunger-accessibility", sources);
        Assert.Contains("craigbrett17-rpgmaker-mv-access", sources);
    }

    [Fact]
    public void Generate_Mv_JsContainsAriaLiveAnnouncerAndHooks()
    {
        using var temp = new TempWorkspace();
        var result = Generate(temp, Plan());
        Assert.True(result.Ok, result.Error?.ToString());

        var js = ReadText(temp.Output, "GalA11y_RPGMaker.js");
        Assert.Contains("gala11y-announce", js);
        Assert.Contains("gala11y-assert", js);
        Assert.Contains("gala11y-log", js);
        Assert.Contains("aria-live", js);
        Assert.Contains("polite", js);
        Assert.Contains("assertive", js);
        Assert.Contains("window.GalA11y", js);
        Assert.Contains("announce", js);
        Assert.Contains("startMessage", js);
        Assert.Contains("convertEscapeCharacters", js);
        Assert.Contains("processNormalCharacter", js);
        Assert.Contains("Window_Selectable", js);
        Assert.Contains("Window_MapName", js);
        Assert.Contains("Window_SavefileList", js);
        Assert.Contains("Window_BattleLog", js);
        Assert.Contains("Window_ScrollText", js);
        Assert.Contains("Window_ChoiceList", js);
        Assert.Contains("[A11ySpeech]", js);
        Assert.Contains("GalA11ySpeech.log", js);
        Assert.Contains("speechSynthesis", js);
        Assert.Contains("dedupe", js, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Generate_Mz_UsesMzPathsAndNameBoxHook()
    {
        using var temp = new TempWorkspace();
        var plan = Plan(engine: RpgMakerGenerator.EngineIdMz);
        var result = Generate(temp, plan);
        Assert.True(result.Ok, result.Error?.ToString());

        var manifest = ReadManifest(temp.Output);
        Assert.Equal(RpgMakerGenerator.EngineIdMz, manifest.RootElement.GetProperty("engine").GetString());

        var js = ReadText(temp.Output, "GalA11y_RPGMaker.js");
        Assert.Contains("Window_NameBox", js);
        Assert.Contains("setName", js);

        var readme = ReadText(temp.Output, "README-A11Y.txt");
        Assert.Contains("RPG Maker MZ", readme);
        Assert.Contains("js/plugins", readme);
        Assert.Contains("js/plugins.js", readme);

        var install = ReadText(temp.Output, "install.ps1");
        Assert.Contains("install --game", install);
        Assert.Contains("app\\forge.exe", install);
    }

    [Fact]
    public void Generate_NoticeKeepsBothUpstreamMitCopyrightsAndFullText()
    {
        using var temp = new TempWorkspace();
        var result = Generate(temp, Plan());
        Assert.True(result.Ok, result.Error?.ToString());
        var notice = ReadText(temp.Output, "NOTICE-A11Y.txt");

        Assert.Contains("fear-and-hunger-accessibility", notice);
        Assert.Contains("rpgmaker-mv-access", notice);
        Assert.Contains("Copyright (c) 2026 aefren (Fear & Hunger Accessibility Mod)", notice);
        Assert.Contains("Copyright (c) Craig Brett", notice);
        Assert.Contains("MIT License", notice);
        Assert.Contains("Permission is hereby granted, free of charge", notice);
        Assert.Contains("THE SOFTWARE IS PROVIDED \"AS IS\"", notice);
        Assert.True(notice.Split("Permission is hereby granted", StringSplitOptions.None).Length - 1 >= 3,
            "NOTICE 应至少包含三段 MIT 许可全文（两段上游 + 本插件）");
        Assert.DoesNotContain("BepInEx", notice, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Generate_ReadmeExplainsInstallVerifyAndLimits()
    {
        using var temp = new TempWorkspace();
        var result = Generate(temp, Plan());
        Assert.True(result.Ok, result.Error?.ToString());
        var readme = ReadText(temp.Output, "README-A11Y.txt");

        Assert.Contains("forge.exe install", readme);
        Assert.Contains("forge.exe verify --rollback", readme);
        Assert.DoesNotContain("forge.exe rollback", readme);
        Assert.Contains("GalA11ySpeech.log", readme);
        Assert.Contains("verify", readme);
        Assert.Contains("已知限制", readme);
        Assert.Contains("textLog", readme);
        Assert.Contains("NOTICE-A11Y.txt", readme);
        Assert.Contains("MIT", readme);
        Assert.DoesNotContain("万能", readme);
    }

    [Fact]
    public void Generate_UninstallScript_RunsVerifyRollbackAgainstGame()
    {
        var powershell = FindWindowsPowerShell();
        if (powershell is null)
        {
            return;
        }

        using var temp = new TempWorkspace();
        var result = Generate(temp, Plan());
        Assert.True(result.Ok, result.Error?.ToString());
        Directory.CreateDirectory(Path.Combine(temp.GameDirectory, "www", "js"));

        var stub = Path.Combine(temp.Root, "fake-forge.cmd");
        File.WriteAllText(
            stub,
            "@echo off\r\necho %* > \"%~dp0forge-args.txt\"\r\nexit /b 0\r\n",
            new UTF8Encoding(false));

        var script = Path.Combine(temp.Output, "uninstall.ps1");
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = powershell,
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" -Game \"{temp.GameDirectory}\" -ForgeExe \"{stub}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit(60000);

        Assert.True(process.ExitCode == 0, $"exit={process.ExitCode}\nstdout={stdout}\nstderr={stderr}");
        var argsPath = Path.Combine(temp.Root, "forge-args.txt");
        Assert.True(File.Exists(argsPath), $"uninstall.ps1 未调用 -ForgeExe。stdout={stdout}\nstderr={stderr}");
        var args = File.ReadAllText(argsPath);
        Assert.Contains("verify --rollback", args);
        Assert.Contains("--game", args);
        Assert.DoesNotContain("forge.exe rollback", ReadText(temp.Output, "uninstall.ps1"));
    }

    [Fact]
    public void Generate_SamePlanTwice_IsByteIdentical()
    {
        using var temp = new TempWorkspace();
        var plan = Plan();

        var first = Generate(temp, plan);
        Assert.True(first.Ok, first.Error?.ToString());
        var before = Snapshot(temp.Output);

        var second = Generate(temp, plan);
        Assert.True(second.Ok, second.Error?.ToString());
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

        var result = Generate(temp, Plan());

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
            """{"schemaVersion":1,"generator":"unity_mono","stylesheet":true}""");

        var result = Generate(temp, Plan());

        Assert.False(result.Ok);
        Assert.Equal("E_ARTIFACT_INVALID", result.Error!.Code);
        Assert.Contains("其它生成器", result.Error.Message);
    }

    [Fact]
    public void Generate_RefusesManifestForAnotherSlug()
    {
        using var temp = new TempWorkspace();
        Assert.True(Generate(temp, Plan(slug: "game-one")).Ok);
        var result = Generate(temp, Plan(slug: "game-two"));

        Assert.False(result.Ok);
        Assert.Equal("E_ARTIFACT_INVALID", result.Error!.Code);
        Assert.Contains("slug", result.Error.Message);
    }

    [Fact]
    public async Task Generate_RefusesOutputUnderGameDirectory()
    {
        using var temp = new TempWorkspace();
        var gameDirectory = Path.Combine(temp.Root, "game");
        Directory.CreateDirectory(gameDirectory);
        Directory.CreateDirectory(temp.Workspace);
        var plan = Plan(gamePath: gameDirectory);
        var context = GameContext.Create(gameDirectory, temp.Workspace, "rpgmaker-game");
        var output = Path.Combine(gameDirectory, "www", "js", "plugins");

        var result = await new RpgMakerGenerator().GenerateAsync(context, plan, output);

        Assert.False(result.Ok);
        Assert.Contains(result.Error!.Code, new[] { "E_GAME_WRITE_DENIED", "E_PATH_UNSAFE" });
    }

    [Fact]
    public void Generate_WrongEngine_ReturnsEngineUnsupported()
    {
        using var temp = new TempWorkspace();
        var result = Generate(temp, Plan(engine: "unity_mono"));

        Assert.False(result.Ok);
        Assert.Equal("E_ENGINE_UNSUPPORTED", result.Error!.Code);
    }

    [Fact]
    public async Task Generate_DryRun_ReturnsArtifactsButWritesNothing()
    {
        using var temp = new TempWorkspace();
        var plan = Plan();
        var context = GameContext.Create(temp.GameDirectory, temp.Workspace, "rpgmaker-game");
        context.DryRun = true;

        var result = await new RpgMakerGenerator().GenerateAsync(context, plan, temp.Output);

        Assert.True(result.Ok, result.Error?.ToString());
        Assert.Equal(6, result.Value!.Artifacts.Count);
        Assert.False(Directory.Exists(temp.Output));
    }

    [Fact]
    public async Task Generate_WithoutGamePath_EmitsPlaceholders()
    {
        using var temp = new TempWorkspace();
        var plan = Plan(gamePath: null);
        var context = GameContext.Create(string.Empty, temp.Workspace, "rpgmaker-game");

        var result = await new RpgMakerGenerator().GenerateAsync(context, plan, temp.Output);

        Assert.True(result.Ok, result.Error?.ToString());
        Assert.Contains("<game folder>", ReadText(temp.Output, "install.ps1"));
        Assert.Contains("<游戏目录>", ReadText(temp.Output, "README-A11Y.txt"));
    }

    [Fact]
    public void Generate_SecondRun_RemovesFilesOnlyListedInPreviousManifest()
    {
        using var temp = new TempWorkspace();
        var plan = Plan();
        Assert.True(Generate(temp, plan).Ok);

        var manifestPath = Path.Combine(temp.Output, "forge.manifest.json");
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        var staleRelative = "stale/old.txt";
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
        Assert.True(File.Exists(Path.Combine(temp.Output, "GalA11y_RPGMaker.js")));
    }

    private static ForgeResult<GenerationResult> Generate(TempWorkspace temp, PatchPlan plan)
    {
        var context = GameContext.Create(temp.GameDirectory, temp.Workspace, plan.GameSlug ?? "rpgmaker-game");
        return new RpgMakerGenerator().GenerateAsync(context, plan, temp.Output).GetAwaiter().GetResult();
    }

    private static PatchPlan Plan(
        string slug = "rpgmaker-game",
        string engine = RpgMakerGenerator.EngineIdMv,
        string? gamePath = @"C:\Games\FakeGame")
    {
        return new PatchPlan
        {
            SchemaVersion = 1,
            GameSlug = slug,
            Route = PlanRoute.Automatic,
            Target = new PlanTarget
            {
                GamePath = gamePath,
                Engine = engine,
                EngineVersion = "1.6.2",
                Bitness = 64,
            },
            Confidence = 0.9,
            PatchPoints =
            {
                new PatchPoint
                {
                    Id = "rm-msg-start",
                    Kind = PatchPointKind.Hook,
                    Target = "Window_Message:startMessage",
                    Confidence = 0.9,
                    Description = "完整签名（Cecil）：System.Void Window_Message::startMessage()",
                },
                new PatchPoint
                {
                    Id = "rm-selectable",
                    Kind = PatchPointKind.Hook,
                    Target = "Window_Selectable:select",
                    Confidence = 0.8,
                    Description = "完整签名（Cecil）：System.Void Window_Selectable::select(System.Int32 index)",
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

    private static string? FindWindowsPowerShell()
    {
        var systemRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        var powershell = Path.Combine(systemRoot, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        return File.Exists(powershell) ? powershell : null;
    }

    private static string Sha256Hex(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed class TempWorkspace : IDisposable
    {
        public TempWorkspace()
        {
            Root = Path.Combine(Path.GetTempPath(), "gaforge-rpgmaker-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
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

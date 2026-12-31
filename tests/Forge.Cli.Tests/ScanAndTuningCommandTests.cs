using System.Text.Json;
using GalA11yForge.Adapters;
using GalA11yForge.Cli;
using GalA11yForge.Core.Auto;
using GalA11yForge.Core.Tuning;

namespace GalA11yForge.Cli.Tests;

public sealed class ScanAndTuningCommandTests
{
    private static string CreateTempDir(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"gala11y-{prefix}-{Guid.NewGuid():N}"[..32]);
        Directory.CreateDirectory(path);
        return path;
    }

    private static string CreateSyntheticRenpyGame(string parent, string name)
    {
        var dir = Path.Combine(parent, name);
        Directory.CreateDirectory(Path.Combine(dir, "renpy", "display"));
        Directory.CreateDirectory(Path.Combine(dir, "game"));
        Directory.CreateDirectory(Path.Combine(dir, "lib", "windows-i686"));
        File.WriteAllBytes(Path.Combine(dir, $"{name}.exe"), MakeMinimalPe64());
        File.WriteAllText(Path.Combine(dir, "lib", "windows-i686", "pythonw.exe"), string.Empty);
        File.WriteAllText(Path.Combine(dir, "renpy", "vc_version.py"), "vc_version = 2187\n");
        File.WriteAllText(Path.Combine(dir, "renpy", "__init__.py"), "version_tuple = (8, 3, 0, 1)\n");
        File.WriteAllText(Path.Combine(dir, "renpy", "ast.py"), "class Say:\n    def execute(self):\n        return renpy.config.say_menu_text_filter(text)\n");
        File.WriteAllText(Path.Combine(dir, "renpy", "config.py"), "say_menu_text_filter = None\ntts_function = None\nperiodic_callbacks = []\n");
        File.WriteAllText(Path.Combine(dir, "renpy", "display", "focus.py"), "focus_list = []\n");
        File.WriteAllText(Path.Combine(dir, "game", "script.rpy"), "label start:\n    \"Hello world\"\n    return\n");
        var rpa = new byte[4096];
        System.Text.Encoding.ASCII.GetBytes("RPA-3.0 0000000000000000 00000000\n").CopyTo(rpa, 0);
        File.WriteAllBytes(Path.Combine(dir, "game", "archive.rpa"), rpa);
        return dir;
    }

    private static byte[] MakeMinimalPe64()
    {
        var bytes = new byte[128];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.GetBytes(64).CopyTo(bytes, 60);
        bytes[64] = (byte)'P';
        bytes[65] = (byte)'E';
        BitConverter.GetBytes((ushort)0x8664).CopyTo(bytes, 68);
        return bytes;
    }

    [Fact]
    public void AdapterEvidence_DoesNotClaimIl2CppRealGameValidation()
    {
        var fact = BuiltInAdapters.Find("unity_il2cpp")!.ToFact()!;
        Assert.Equal(EngineEvidenceLevel.SyntheticOnly, fact.Evidence);
        Assert.True(fact.RequiresIl2CppInterop);
        Assert.True(fact.HasBuilder && fact.HasGenerator && fact.HasDeployer);
        Assert.Contains(fact.KnownLimitations, s => s.Contains("真机"));
        Assert.Equal(EngineEvidenceLevel.RealGamePartial, BuiltInAdapters.Find("unity_mono")!.Evidence);
    }

    [Fact]
    public async Task Scan_NoSteam_ClassifiesReadyExternalAndUnknownGames()
    {
        var root = CreateTempDir("scanroot");
        var ws = CreateTempDir("scanws");
        try
        {
            CreateSyntheticRenpyGame(root, "CleanRenpy");

            var extDir = CreateSyntheticRenpyGame(root, "AlreadyExternal");
            Directory.CreateDirectory(Path.Combine(extDir, "game", "a11y_platform"));

            var unknownDir = Path.Combine(root, "UnknownApp");
            Directory.CreateDirectory(unknownDir);
            File.WriteAllText(Path.Combine(unknownDir, "readme.txt"), "hello");

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await CliApplication.RunAsync(
                new[] { "scan", "--root", root, "--no-steam", "--workspace", ws, "--json" },
                stdout,
                stderr);

            Assert.Equal(ExitCodes.Success, exit);
            using var doc = JsonDocument.Parse(stdout.ToString().Trim());
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(ws, data.GetProperty("workspace").GetString());
            Assert.Equal(root, Assert.Single(data.GetProperty("rootsScanned").EnumerateArray()).GetString());
            Assert.Equal(3, data.GetProperty("total").GetInt32());
            Assert.Equal(1, data.GetProperty("counts").GetProperty("patched_external").GetInt32());
            var games = data.GetProperty("games");
            Assert.Equal(3, games.GetArrayLength());
            Assert.Equal("CleanRenpy", games[0].GetProperty("name").GetString());
            Assert.Equal("not_applicable", games[0].GetProperty("loaderVerdict").GetString());

            var byName = games.EnumerateArray().ToDictionary(
                el => el.GetProperty("name").GetString()!,
                el => el.GetProperty("status").GetString()!);
            Assert.Equal("ready_for_auto", byName["CleanRenpy"]);
            Assert.Equal("patched_external", byName["AlreadyExternal"]);
            Assert.Equal("manual_analysis", byName["UnknownApp"]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(ws, recursive: true);
        }
    }

    [Fact]
    public async Task Tuning_ShowApplyReset_RoundTripsCleanly()
    {
        var root = CreateTempDir("tunegame");
        var ws = CreateTempDir("tunews");
        try
        {
            var game = CreateSyntheticRenpyGame(root, "SampleNovel");
            var draftPath = Path.Combine(root, "draft-tuning.json");
            File.WriteAllText(draftPath, """
{
  "schemaVersion": 1,
  "maxHooks": 10,
  "dropPoints": ["hook-002"],
  "allowMissingHook": true
}
""");

            // 1) show (empty)
            using (var so = new StringWriter())
            using (var se = new StringWriter())
            {
                var exit = await CliApplication.RunAsync(
                    new[] { "tuning", "show", "--game", game, "--workspace", ws, "--json" }, so, se);
                Assert.Equal(ExitCodes.Success, exit);
                using var doc = JsonDocument.Parse(so.ToString().Trim());
                Assert.False(doc.RootElement.GetProperty("data").GetProperty("exists").GetBoolean());
            }

            // 2) apply
            using (var so = new StringWriter())
            using (var se = new StringWriter())
            {
                var exit = await CliApplication.RunAsync(
                    new[] { "tuning", "apply", "--game", game, "--workspace", ws, "--from", draftPath, "--json" }, so, se);
                Assert.Equal(ExitCodes.Success, exit);
                using var doc = JsonDocument.Parse(so.ToString().Trim());
                Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            }

            // 3) show (persisted)
            using (var so = new StringWriter())
            using (var se = new StringWriter())
            {
                var exit = await CliApplication.RunAsync(
                    new[] { "tuning", "show", "--game", game, "--workspace", ws, "--json" }, so, se);
                Assert.Equal(ExitCodes.Success, exit);
                using var doc = JsonDocument.Parse(so.ToString().Trim());
                var data = doc.RootElement.GetProperty("data");
                Assert.True(data.GetProperty("exists").GetBoolean());
                Assert.Equal(10, data.GetProperty("tuning").GetProperty("maxHooks").GetInt32());
            }

            // 4) reset
            using (var so = new StringWriter())
            using (var se = new StringWriter())
            {
                var exit = await CliApplication.RunAsync(
                    new[] { "tuning", "reset", "--game", game, "--workspace", ws, "--json" }, so, se);
                Assert.Equal(ExitCodes.Success, exit);
                using var doc = JsonDocument.Parse(so.ToString().Trim());
                Assert.True(doc.RootElement.GetProperty("data").GetProperty("deleted").GetBoolean());
            }

            Assert.Null(TuningStore.LoadForSlug(ws, PipelineCommands.SlugFrom(game)).Value);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(ws, recursive: true);
        }
    }

    [Fact]
    public async Task Auto_EmitsStructuredStageProgressOnStderr_WhileKeepingPureJsonStdout()
    {
        var root = CreateTempDir("autoproggame");
        var ws = CreateTempDir("autoprogws");
        try
        {
            var game = CreateSyntheticRenpyGame(root, "ProgNovel");
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await CliApplication.RunAsync(
                new[] { "auto", "--game", game, "--workspace", ws, "--dry-run", "--json" },
                stdout,
                stderr);

            Assert.Equal(ExitCodes.Success, exit);
            using var doc = JsonDocument.Parse(stdout.ToString().Trim());
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Contains("[forge:stage 1/13 detect running]", stderr.ToString(), StringComparison.Ordinal);
            Assert.Contains("[forge:stage 13/13 report succeeded]", stderr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(ws, recursive: true);
        }
    }
}

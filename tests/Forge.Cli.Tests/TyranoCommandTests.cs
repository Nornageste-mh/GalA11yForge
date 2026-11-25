using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace GalA11yForge.Cli.Tests;

/// <summary>
/// 0.2.89 引擎扩展：TyranoScript 的 CLI 全链接线。
/// 用合成夹具（临时目录里造 data/scenario/*.ks、tyrano/plugins/kag/kag.js、index.html 等）
/// 验证：detect → analyze/plan（6 个钩子）→ generate（6 件套）→ build（成功跳过，不静默）
/// → install（备份并改写 index.html + .gala11y 账本）→ verify（ts-* 检查）→ rollback。
/// 不启动游戏、不联网、不写真实游戏目录。
/// </summary>
public sealed class TyranoCommandTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "forge-cli-tests", Guid.NewGuid().ToString("N"));

    public TyranoCommandTests()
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

    /// <summary>工作区里唯一游戏目录的 slug（命令把 --game 路径转成小写 slug）。</summary>
    private string Slug()
        => Directory.GetDirectories(Path.Combine(Workspace, "games"))
            .Select(Path.GetFileName)
            .Single()!;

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
            new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(game, "data", "scenario", "second.ks"), "; second" + Environment.NewLine, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(game, "data", "system", "Config.tjs"), "; config" + Environment.NewLine, new UTF8Encoding(false));
        File.WriteAllText(
            Path.Combine(game, "tyrano", "plugins", "kag", "kag.js"),
            "// kag shell" + Environment.NewLine,
            new UTF8Encoding(false));
        File.WriteAllText(
            Path.Combine(game, "index.html"),
            "<html><body><div id=\"tyrano_base\"></div></body></html>" + Environment.NewLine,
            new UTF8Encoding(false));
        File.WriteAllText(
            Path.Combine(game, "package.json"),
            "{\"name\":\"fake-tyrano\",\"main\":\"app://./index.html\"}" + Environment.NewLine,
            new UTF8Encoding(false));
        File.WriteAllBytes(Path.Combine(game, "nw.pak"), new byte[] { 0x00 });
        File.WriteAllText(Path.Combine(game, "data", "others", "keep.txt"), "keep me" + Environment.NewLine, new UTF8Encoding(false));
        return game;
    }

    private void WriteSpeechLog(string game)
    {
        var log = Path.Combine(game, "gala11y-speech.log");
        var content = string.Join(Environment.NewLine, new[]
        {
            "[A11ySpeech] t=1763870000000 len=12 hash=abcdef12 seq=1",
            "[A11ySpeech] t=1763870000500 len=8 hash=abcdef13 seq=2",
        }) + Environment.NewLine;
        File.WriteAllText(log, content, new UTF8Encoding(false));
    }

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

    [Fact]
    public async Task Detect_RecognizesTyranoScript()
    {
        var game = CreateTyranoGame();
        var (exitCode, json, _, _) = await RunAsync("detect", "--game", game, "--json");

        Assert.Equal(ExitCodes.Success, exitCode);
        var data = Data(json);
        Assert.Equal("tyranoscript", data.GetProperty("family").GetString());
        Assert.True(data.GetProperty("known").GetBoolean());
    }

    [Fact]
    public async Task Plan_ForTyrano_HasSixHooksAndMessageStartPrimary()
    {
        var game = CreateTyranoGame();
        var (exitCode, json, _, stderr) = await RunAsync("plan", "--game", game, "--workspace", Workspace, "--json");

        Assert.Equal(ExitCodes.Success, exitCode);
        var data = Data(json);
        Assert.Equal("tyranoscript", data.GetProperty("engine").GetString());
        // F-5：JSON 信封与 plan.json 必须用同一份枚举写法（ForgeJson 小写下划线）。
        Assert.Equal("automatic_with_confirmation", data.GetProperty("route").GetString());

        // F-1：Tyrano 生成物用 aria-live + MutationObserver 朗读，不得再误报“只能记录调用次数，不会朗读”。
        Assert.DoesNotContain("不会朗读", stderr);

        var points = data.GetProperty("patchPoints");
        Assert.Equal(6, points.GetArrayLength());
        var primary = points.EnumerateArray().Single(point => point.GetProperty("isPrimary").GetBoolean());
        Assert.Equal("ts-msg-start", primary.GetProperty("id").GetString());
        Assert.Contains("ts-msg-start", points.EnumerateArray().Select(point => point.GetProperty("id").GetString()));

        // plan.json 内 route 与信封一致。
        var planJsonPath = Path.Combine(Workspace, "games", Slug(), "02-decide", "plan.json");
        Assert.True(File.Exists(planJsonPath), $"没有写 plan.json：{planJsonPath}");
        using var planJson = JsonDocument.Parse(File.ReadAllText(planJsonPath));
        Assert.Equal(
            data.GetProperty("route").GetString(),
            planJson.RootElement.GetProperty("route").GetString());
    }

    [Fact]
    public async Task Build_ForTyrano_SucceedsAndMarksSkipped()
    {
        var game = CreateTyranoGame();
        var (exitCode, json, stdout, stderr) = await RunAsync("build", "--game", game, "--workspace", Workspace, "--json");

        Assert.Equal(ExitCodes.Success, exitCode);
        var data = Data(json);
        Assert.Equal("js-plugin-no-build", data.GetProperty("skipped").GetString());
        Assert.Equal("js-plugin-no-build", data.GetProperty("buildMode").GetString());
        Assert.DoesNotContain("E_NOT_IMPLEMENTED", stdout + stderr);
        Assert.DoesNotContain("不会朗读", stderr);

        var outputDirectory = data.GetProperty("outputDirectory").GetString()!;
        var files = Directory.GetFiles(outputDirectory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetFileName(path))
            .ToArray();
        Assert.Contains("GalA11y_Tyrano.js", files);
        Assert.Contains("install.ps1", files);
        Assert.Contains("uninstall.ps1", files);
        Assert.Contains("README-A11Y.txt", files);
        Assert.Contains("NOTICE-A11Y.txt", files);
        Assert.Contains("forge.manifest.json", files);
    }

    [Fact]
    public async Task Generate_ForTyrano_CountsContentFilesPlusGenerationRecord()
    {
        var game = CreateTyranoGame();
        var (exitCode, json, _, stderr) = await RunAsync("generate", "--game", game, "--workspace", Workspace, "--json");

        Assert.Equal(ExitCodes.Success, exitCode);
        var data = Data(json);
        // F-3：6 个补丁文件 + generation.json（生成记录），目录里一共 7 个文件。
        Assert.Equal(6, data.GetProperty("artifactFiles").GetInt32());
        Assert.Equal(7, data.GetProperty("files").GetInt32());
        Assert.Contains("6 个补丁文件 + generation.json", stderr);

        var projectDirectory = data.GetProperty("projectDirectory").GetString()!;
        Assert.Equal(7, Directory.GetFiles(projectDirectory, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task Install_ForTyrano_InjectsIndexHtmlAndWritesLedger()
    {
        var game = CreateTyranoGame();
        var index = Path.Combine(game, "index.html");
        var originalIndex = File.ReadAllText(index);
        var (exitCode, json, stdout, stderr) = await RunAsync("install", "--game", game, "--workspace", Workspace, "--json");

        Assert.True(exitCode == ExitCodes.Success, $"install 失败：{exitCode}；{stdout}{stderr}");
        var data = Data(json);
        Assert.Equal("tyranoscript", data.GetProperty("engine").GetString());

        var injected = File.ReadAllText(index);
        Assert.NotEqual(originalIndex, injected);
        Assert.Contains("GalA11y_Tyrano.js", injected);

        var backup = Path.Combine(game, "index.html.gala11y.bak");
        Assert.True(File.Exists(backup), "install 没有备份 index.html。");
        Assert.Equal(originalIndex, File.ReadAllText(backup));

        var manifest = Path.Combine(game, ".gala11y", "install-manifest.json");
        Assert.True(File.Exists(manifest), "没有写 .gala11y 安装账本。");
        Assert.Equal(manifest, data.GetProperty("manifestPath").GetString());

        var plugin = Path.Combine(game, "data", "others", "gala11y", "GalA11y_Tyrano.js");
        Assert.True(File.Exists(plugin), "注入插件没有复制进游戏目录。");

        // 完成消息要同时报“新增文件”和“改写文件”（index.html 被注入属于改写，不是新增）。
        var message = json!.RootElement.GetProperty("message").GetString() ?? string.Empty;
        Assert.Contains("1 个新增文件", message, StringComparison.Ordinal);
        Assert.Contains("1 个改写文件", message, StringComparison.Ordinal);

        // 只新增本工具文件：既有 data/others 内容应保持不变。
        Assert.Equal("keep me" + Environment.NewLine, File.ReadAllText(Path.Combine(game, "data", "others", "keep.txt")));
    }

    [Fact]
    public async Task Verify_WhenNotInstalled_ReturnsNotInstalled()
    {
        var game = CreateTyranoGame();
        var (exitCode, json, _, _) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--json");

        Assert.Equal(ExitCodes.DependencyMissing, exitCode);
        Assert.Equal("E_NOT_INSTALLED", json!.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Verify_AfterInstallWithoutSpeechLog_IsPassWithSkipsAndSpeechUnverified()
    {
        var game = CreateTyranoGame();
        var (installExit, _, _, installError) = await RunAsync("install", "--game", game, "--workspace", Workspace, "--json");
        Assert.True(installExit == ExitCodes.Success, $"install 失败：{installError}");

        var (exitCode, json, _, stderr) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--json");
        Assert.True(exitCode is ExitCodes.Success or ExitCodes.PartialSuccess,
            $"verify 退出码 {exitCode}；stderr={stderr}");

        var data = Data(json);
        Assert.Equal("tyrano-js", data.GetProperty("installer").GetString());
        Assert.Equal("pass_with_skips", data.GetProperty("overall").GetString());
        var speech = data.GetProperty("speech");
        Assert.Equal("Skip", speech.GetProperty("status").GetString());
        Assert.Contains("未提供语音日志", speech.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Verify_WithDefaultSpeechLog_ReportsSpeechPass()
    {
        var game = CreateTyranoGame();
        var (installExit, _, _, installError) = await RunAsync("install", "--game", game, "--workspace", Workspace, "--json");
        Assert.True(installExit == ExitCodes.Success, $"install 失败：{installError}");
        WriteSpeechLog(game);

        var (exitCode, json, _, stderr) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--json");

        Assert.True(exitCode == ExitCodes.Success, $"verify 退出码 {exitCode}；stderr={stderr}");
        var data = Data(json);
        // 默认日志能被自动发现，朗读检查必须判 Pass。
        Assert.Equal("Pass", data.GetProperty("speech").GetProperty("status").GetString());
        // 整体：task-57 统一账本契约前 ts-installed/ts-backup 为 Skip → pass_with_skips；
        // 修好后 4/4 Pass → pass。两种状态都接受，但绝不能是 partial/fail。
        var overall = data.GetProperty("overall").GetString();
        Assert.True(
            overall is "pass" or "pass_with_skips",
            $"overall={overall}（应为 pass 或 pass_with_skips）");
        Assert.True(data.GetProperty("failed").GetInt32() == 0);
    }

    [Fact]
    public async Task Rollback_ForTyrano_RestoresIndexHtmlAndRemovesPlugin()
    {
        var game = CreateTyranoGame();
        var index = Path.Combine(game, "index.html");
        var originalIndex = File.ReadAllText(index);
        var (installExit, _, _, installError) = await RunAsync("install", "--game", game, "--workspace", Workspace, "--json");
        Assert.True(installExit == ExitCodes.Success, $"install 失败：{installError}");

        var (exitCode, json, _, stderr) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--rollback", "--json");

        Assert.True(exitCode == ExitCodes.Success, $"回滚退出码 {exitCode}；stderr={stderr}");
        var data = Data(json);
        Assert.Equal("rollback", data.GetProperty("mode").GetString());
        Assert.Equal(originalIndex, File.ReadAllText(index));
        Assert.False(File.Exists(Path.Combine(game, "data", "others", "gala11y", "GalA11y_Tyrano.js")));

        // F-4：回滚自检的 ts-registered 只能是 Skip（已还原=不再适用，不判通过），不能 Fail。
        using var report = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(Workspace, "games", Slug(), "06-verify", "verify.json")));
        Assert.Equal("pass_with_skips", report.RootElement.GetProperty("overall").GetString());
        var registered = report.RootElement.GetProperty("checks").EnumerateArray()
            .Single(check => check.GetProperty("id").GetString() == "ts-registered");
        Assert.Equal("skip", registered.GetProperty("status").GetString(), ignoreCase: true);
    }

    [Fact]
    public async Task Verify_RollbackAfterForceTakeover_RegisteredSkipAndExitZero()
    {
        // F-4 回归：index.html 里本来就有外部注入（例如用户手动装过其它补丁），
        // --force 接管后回滚会把 index.html 精确还原到“接管前”状态——标记仍然存在是正确结果，
        // 不是“回滚未清干净”；ts-registered 必须 Skip，命令 exit 0。
        var game = CreateTyranoGame();
        var index = Path.Combine(game, "index.html");
        File.AppendAllText(
            index,
            "<script src=\"./data/others/gala11y/GalA11y_Tyrano.js\"></script>" + Environment.NewLine);
        var externalState = File.ReadAllText(index);

        var (blockedExit, blockedJson, _, _) = await RunAsync("install", "--game", game, "--workspace", Workspace, "--json");
        Assert.NotEqual(ExitCodes.Success, blockedExit);
        Assert.Equal("E_ARTIFACT_INVALID", blockedJson!.RootElement.GetProperty("code").GetString());

        var (forceExit, forceJson, _, forceError) = await RunAsync(
            "install", "--game", game, "--workspace", Workspace, "--force", "--json");
        Assert.True(forceExit == ExitCodes.Success, $"--force 接管失败：{forceExit}；{forceError}");
        Assert.Contains("GalA11y_Tyrano.js", File.ReadAllText(index));

        var (exitCode, json, _, stderr) = await RunAsync(
            "verify", "--game", game, "--workspace", Workspace, "--rollback", "--json");

        Assert.True(exitCode == ExitCodes.Success, $"回滚退出码 {exitCode}；stderr={stderr}");
        Assert.Equal(externalState, File.ReadAllText(index));
        var data = Data(json);
        Assert.Equal("pass_with_skips", data.GetProperty("overall").GetString());

        using var report = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(Workspace, "games", Slug(), "06-verify", "verify.json")));
        var registered = report.RootElement.GetProperty("checks").EnumerateArray()
            .Single(check => check.GetProperty("id").GetString() == "ts-registered");
        Assert.Equal("skip", registered.GetProperty("status").GetString(), ignoreCase: true);
        Assert.Contains("已还原", registered.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Verify_RollbackTwice_SecondTimeIsAlreadyCleanAndExitZero()
    {
        var game = CreateTyranoGame();
        var (installExit, _, _, installError) = await RunAsync("install", "--game", game, "--workspace", Workspace, "--json");
        Assert.True(installExit == ExitCodes.Success, $"install 失败：{installError}");

        var (firstExit, _, _, firstError) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--rollback", "--json");
        Assert.True(firstExit == ExitCodes.Success, $"第一次回滚失败：{firstError}");

        var (secondExit, secondJson, secondStdout, secondError) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--rollback", "--json");

        Assert.True(secondExit == ExitCodes.Success, $"第二次回滚退出码 {secondExit}；stderr={secondError}");
        var message = secondJson!.RootElement.GetProperty("message").GetString() ?? string.Empty;
        Assert.Contains("已是干净状态", message, StringComparison.Ordinal);
        Assert.DoesNotContain("E_ARG_INVALID", secondStdout + secondError);
        var data = Data(secondJson);
        Assert.True(data.GetProperty("alreadyClean").GetBoolean());
        Assert.Equal(0, data.GetProperty("restoredFiles").GetInt32());
        Assert.Equal(0, data.GetProperty("deletedFiles").GetInt32());
    }

    [Fact]
    public async Task Verify_RollbackWhenNeverInstalled_IsAlreadyCleanAndExitZero()
    {
        var game = CreateTyranoGame();
        var (exitCode, json, _, stderr) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--rollback", "--json");

        Assert.True(exitCode == ExitCodes.Success, $"退出码 {exitCode}；stderr={stderr}");
        var message = json!.RootElement.GetProperty("message").GetString() ?? string.Empty;
        Assert.Contains("已是干净状态", message, StringComparison.Ordinal);
        Assert.True(Data(json).GetProperty("alreadyClean").GetBoolean());
    }

    [Fact]
    public async Task Verify_RollbackAfterLedgerDeleted_ReportsResidualsInsteadOfClean()
    {
        // round10 P1 回归：账本被删但 index.html 注入/插件/备份仍在，回滚必须报残留，不能假称已干净。
        var game = CreateTyranoGame();
        var index = Path.Combine(game, "index.html");
        var originalIndex = File.ReadAllText(index);
        var plugin = Path.Combine(game, "data", "others", "gala11y", "GalA11y_Tyrano.js");
        var (installExit, _, _, installError) = await RunAsync("install", "--game", game, "--workspace", Workspace, "--json");
        Assert.True(installExit == ExitCodes.Success, $"install 失败：{installError}");
        Assert.True(File.Exists(plugin), "安装后缺少插件文件，夹具不成立。");

        File.Delete(Path.Combine(game, ".gala11y", "install-manifest.json"));

        // 普通 verify：残留存在但没有账本，必须报 E_ARTIFACT_INVALID 并列出残留，不能报“尚未安装”。
        var (verifyExit, verifyJson, _, verifyError) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--json");
        Assert.Equal(ExitCodes.PartialSuccess, verifyExit);
        Assert.Equal("E_ARTIFACT_INVALID", verifyJson!.RootElement.GetProperty("code").GetString());
        Assert.Contains("残留", verifyError + verifyJson.RootElement.GetProperty("message").GetString());

        // 不带 --force 的回滚：必须拒绝并说明残留，而不是假称已干净。
        var (blockedExit, blockedJson, _, blockedError) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--rollback", "--json");
        Assert.Equal(ExitCodes.PartialSuccess, blockedExit);
        Assert.Equal("E_ARTIFACT_INVALID", blockedJson!.RootElement.GetProperty("code").GetString());
        var blockedMessage = (blockedJson.RootElement.GetProperty("message").GetString() ?? string.Empty) + blockedError;
        Assert.Contains("补丁残留", blockedMessage);
        Assert.DoesNotContain("已是干净状态", blockedMessage);
        Assert.True(File.Exists(plugin));
        Assert.NotEqual(originalIndex, File.ReadAllText(index));

        // --force 按残留接管：备份当前 index.html、用安装前备份还原、删除插件与备份。
        var (forceExit, forceJson, _, forceError) = await RunAsync(
            "verify", "--game", game, "--workspace", Workspace, "--rollback", "--force", "--json");
        Assert.True(forceExit == ExitCodes.Success, $"接管回滚失败：{forceExit}；{forceError}");
        var forceData = Data(forceJson);
        Assert.True(forceData.GetProperty("residualTakeover").GetBoolean());
        Assert.False(forceData.GetProperty("alreadyClean").GetBoolean());
        Assert.Equal(originalIndex, File.ReadAllText(index));
        Assert.False(File.Exists(plugin));
        Assert.False(File.Exists(index + ".gala11y.bak"));

        // 接管后再回滚一次：已无残留，按“已是干净状态”退出 0（幂等）。
        var (cleanExit, cleanJson, _, cleanError) = await RunAsync(
            "verify", "--game", game, "--workspace", Workspace, "--rollback", "--json");
        Assert.True(cleanExit == ExitCodes.Success, $"二次回滚退出码 {cleanExit}；stderr={cleanError}");
        Assert.True(Data(cleanJson).GetProperty("alreadyClean").GetBoolean());
    }

    [Fact]
    public async Task Help_MentionsTyranoScriptSkipAndSpeechLog()
    {
        var (exitCode, _, stdout, _) = await RunAsync("--help");

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Contains("TyranoScript", stdout);
        Assert.Contains("js-plugin-no-build", stdout);
        Assert.Contains("gala11y-speech.log", stdout);
    }

    [Fact]
    public async Task Detect_RpgMakerFixture_IsNotMisidentifiedAsTyrano()
    {
        // 反向：MV 夹具只有 js/www 结构，不能被 Tyrano 规则命中（引擎族不能互相污染）。
        var game = Path.Combine(_root, "MvGame");
        Directory.CreateDirectory(Path.Combine(game, "www", "js", "plugins"));
        Directory.CreateDirectory(Path.Combine(game, "www", "data"));
        File.WriteAllText(Path.Combine(game, "www", "js", "plugins.js"), "var $plugins = [];", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(game, "www", "js", "rpg_core.js"), "// rpg_core.js v1.6.2", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(game, "www", "data", "System.json"), "{\"gameTitle\":\"Fake MV\"}", new UTF8Encoding(false));

        var (exitCode, json, _, _) = await RunAsync("detect", "--game", game, "--json");

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Equal("rpgmaker_mv", Data(json).GetProperty("family").GetString());
    }

    [Fact]
    public async Task Plan_JsEngine_RejectsAddHooksWithProfileError()
    {
        // JSON/DOM 引擎没有 Cecil 方法证据：addHooks 必须明确拒绝，不能“接受后只计数、不朗读”。
        var game = CreateTyranoGame();
        var analyze = await RunAsync("analyze", "--game", game, "--workspace", Workspace, "--json");
        Assert.Equal(ExitCodes.Success, analyze.ExitCode);

        var tuningDirectory = Path.Combine(Workspace, "games", Slug());
        Directory.CreateDirectory(tuningDirectory);
        File.WriteAllText(
            Path.Combine(tuningDirectory, "tuning.json"),
            "{\"schemaVersion\":1,\"addHooks\":[{\"target\":\"tyrano_hook:.chara_name_area\",\"signature\":\"System.Void Demo::X()\"}]}",
            new UTF8Encoding(false));

        var (exitCode, json, _, _) = await RunAsync("plan", "--game", game, "--workspace", Workspace, "--json");

        Assert.Equal(ExitCodes.ArgumentError, exitCode);
        Assert.Equal("E_PROFILE_INVALID", json!.RootElement.GetProperty("code").GetString());
        Assert.Contains("addHooks 不适用", json.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task GeneratedUninstallScript_RestoresIndexAndRemovesBackup()
    {
        // round12 P1-01 回归：forge install 的注入必须带 begin/end 标记；
        // 生成工程里的 uninstall.ps1 真正跑一遍，必须还原 index.html 后才删备份/插件，且二次运行幂等。
        var game = CreateTyranoGame("TyranoUninstall");
        var index = Path.Combine(game, "index.html");
        var originalBytes = File.ReadAllBytes(index);

        var (installExit, _, installOut, installErr) = await RunAsync(
            "install", "--game", game, "--workspace", Workspace, "--json");
        Assert.True(installExit == ExitCodes.Success, $"install 失败：{installExit}；{installOut}{installErr}");

        var injected = File.ReadAllText(index);
        Assert.Contains("<!-- gala11y:tyrano:begin -->", injected, StringComparison.Ordinal);
        Assert.Contains("<!-- gala11y:tyrano:end -->", injected, StringComparison.Ordinal);

        var uninstall = Directory.GetFiles(Workspace, "uninstall.ps1", SearchOption.AllDirectories).Single();
        var (runExit, runOutput) = RunPowerShell(uninstall, game);
        Assert.True(runExit == 0, $"生成的 uninstall.ps1 退出码 {runExit}：{runOutput}");
        Assert.Equal(originalBytes, File.ReadAllBytes(index));
        Assert.False(File.Exists(index + ".gala11y.bak"), "还原后备份应删除。");
        Assert.False(
            File.Exists(Path.Combine(game, "data", "others", "gala11y", "GalA11y_Tyrano.js")),
            "还原后插件目录应删除。");

        var (secondExit, secondOutput) = RunPowerShell(uninstall, game);
        Assert.True(secondExit == 0, $"二次运行退出码 {secondExit}：{secondOutput}");
        Assert.Contains("already clean", secondOutput, StringComparison.OrdinalIgnoreCase);

        // 官方命令接手：此时应已干净，不应再报残留。
        var (verifyExit, verifyJson, _, verifyErr) = await RunAsync(
            "verify", "--game", game, "--workspace", Workspace, "--rollback", "--json");
        Assert.True(verifyExit == ExitCodes.Success, $"verify --rollback 退出码 {verifyExit}；{verifyErr}");
        Assert.True(Data(verifyJson).GetProperty("alreadyClean").GetBoolean());
    }

    private static (int ExitCode, string Output) RunPowerShell(string script, string game)
    {
        var systemRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(systemRoot, "System32", "WindowsPowerShell", "v1.0", "powershell.exe"),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(script);
        startInfo.ArgumentList.Add("-Game");
        startInfo.ArgumentList.Add(game);

        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        if (!process.WaitForExit(60_000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            return (-1, "uninstall.ps1 超时（60s）");
        }

        return (process.ExitCode, output);
    }

    [Fact]
    public async Task Clarify_Json_ListsQuestionsWithDefaults()
    {
        var game = CreateTyranoGame();
        var (exitCode, json, _, stderr) = await RunAsync(
            "clarify", "--game", game, "--workspace", Workspace, "--json");

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Contains("澄清表", stderr);
        var data = Data(json);
        Assert.Equal(10, data.GetProperty("total").GetInt32());
        Assert.Equal(0, data.GetProperty("answered").GetInt32());
        Assert.Equal(10, data.GetProperty("unanswered").GetArrayLength());

        var questions = data.GetProperty("questions").EnumerateArray().ToList();
        Assert.Contains(questions, q => q.GetProperty("id").GetString() == "full-keyboard");
        var keyboard = questions.Single(q => q.GetProperty("id").GetString() == "full-keyboard");
        Assert.False(keyboard.GetProperty("answered").GetBoolean());
        Assert.Equal("不确定", keyboard.GetProperty("defaultValue").GetString());
    }

    [Fact]
    public async Task Clarify_Answers_AreMergedIntoAnalysisAndPlan()
    {
        var game = CreateTyranoGame();
        var (clarifyExit, _, _, _) = await RunAsync(
            "clarify", "--game", game, "--workspace", Workspace, "--json",
            "--answer", "full-keyboard=是（完全键盘可玩）",
            "--answer", "occupied-keys-list=F5,回车",
            "--answer", "qte=有快速反应环节");
        Assert.Equal(ExitCodes.Success, clarifyExit);

        var (analyzeExit, _, _, _) = await RunAsync("analyze", "--game", game, "--workspace", Workspace, "--json");
        Assert.Equal(ExitCodes.Success, analyzeExit);

        var analysisPath = Path.Combine(Workspace, "games", Slug(), "01-analyze", "analysis.json");
        using var analysis = JsonDocument.Parse(File.ReadAllText(analysisPath));
        var keyboard = analysis.RootElement.GetProperty("keyboard");
        Assert.True(keyboard.GetProperty("keyboardOnlyEvidence").GetBoolean());
        var occupied = keyboard.GetProperty("occupiedKeys").EnumerateArray()
            .Select(item => item.GetString()).ToList();
        Assert.Contains("F5", occupied);
        Assert.Contains("Enter", occupied); // 用户写“回车”，合并时规范化为 Enter
        Assert.Contains(
            keyboard.GetProperty("bindings").EnumerateArray(),
            binding => binding.GetProperty("source").GetString() == "user-clarify");

        var (planExit, _, _, _) = await RunAsync("plan", "--game", game, "--workspace", Workspace, "--json");
        Assert.Equal(ExitCodes.Success, planExit);
        var planPath = Path.Combine(Workspace, "games", Slug(), "02-decide", "plan.json");
        using var plan = JsonDocument.Parse(File.ReadAllText(planPath));
        var todoIds = plan.RootElement.GetProperty("manualTodo").EnumerateArray()
            .Select(item => item.GetProperty("id").GetString()).ToList();
        Assert.Contains("clarify-qte", todoIds);
        Assert.DoesNotContain("clarify-occupied-keys", todoIds);
        Assert.Contains("clarify-voice-over", todoIds);
    }
}

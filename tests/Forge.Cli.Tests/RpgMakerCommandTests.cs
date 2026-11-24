using System.Text;
using System.Text.Json;

namespace GalA11yForge.Cli.Tests;

/// <summary>
/// 0.2.88 引擎扩展：RPG Maker MV/MZ 的 CLI 全链接线。
/// 用合成夹具（只在临时目录里造 www/js 或 js/ 结构）验证：
/// detect → analyze/plan（9 个钩子）→ generate（6 件套）→ build（成功跳过，不静默）
/// → install（.gala11y 账本 + plugins.js 注册）→ verify（rm-* 检查）→ rollback。
/// 不启动游戏、不联网、不写真实游戏目录。
/// </summary>
public sealed class RpgMakerCommandTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "forge-cli-tests", Guid.NewGuid().ToString("N"));

    public RpgMakerCommandTests()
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

    private string CreateMvGame()
    {
        var game = Path.Combine(_root, "MvGame");
        Directory.CreateDirectory(Path.Combine(game, "www", "js", "plugins"));
        Directory.CreateDirectory(Path.Combine(game, "www", "data"));
        File.WriteAllText(Path.Combine(game, "www", "js", "plugins.js"),
            "var $plugins = [{\"name\":\"OtherPlugin\",\"status\":true,\"description\":\"\"}];" + Environment.NewLine, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(game, "www", "js", "rpg_core.js"),
            "// rpg_core.js v1.6.2" + Environment.NewLine, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(game, "www", "data", "System.json"),
            "{\"gameTitle\":\"Fake MV Game\"}" + Environment.NewLine, new UTF8Encoding(false));
        return game;
    }

    private string CreateMzGame()
    {
        var game = Path.Combine(_root, "MzGame");
        Directory.CreateDirectory(Path.Combine(game, "js", "plugins"));
        Directory.CreateDirectory(Path.Combine(game, "data"));
        File.WriteAllText(Path.Combine(game, "js", "plugins.js"),
            "var $plugins = [];" + Environment.NewLine, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(game, "js", "rmmz_core.js"),
            "// rmmz_core.js v1.4.3" + Environment.NewLine, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(game, "data", "System.json"),
            "{\"gameTitle\":\"Fake MZ Game\"}" + Environment.NewLine, new UTF8Encoding(false));
        return game;
    }

    private void WriteSpeechLog(string game)
    {
        var log = Path.Combine(game, "GalA11ySpeech.log");
        var content = string.Join(Environment.NewLine, new[]
        {
            "[A11ySpeech] t=2026-11-23T10:00:00.000Z len=12 hash=abcdef12 seq=1",
            "[A11ySpeech] t=2026-11-23T10:00:01.000Z len=8 hash=abcdef13 seq=2",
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

    [Theory]
    [InlineData("mv", "rpgmaker_mv")]
    [InlineData("mz", "rpgmaker_mz")]
    public async Task Detect_RecognizesRpgMakerFamily(string kind, string expectedFamily)
    {
        var game = kind == "mv" ? CreateMvGame() : CreateMzGame();
        var (exitCode, json, _, _) = await RunAsync("detect", "--game", game, "--json");

        Assert.Equal(ExitCodes.Success, exitCode);
        var data = Data(json);
        Assert.Equal(expectedFamily, data.GetProperty("family").GetString());
        Assert.True(data.GetProperty("known").GetBoolean());
    }

    [Fact]
    public async Task Plan_ForRpgMakerMv_HasNineHooksAndStartMessagePrimary()
    {
        var game = CreateMvGame();
        var (exitCode, json, _, stderr) = await RunAsync("plan", "--game", game, "--workspace", Workspace, "--json");

        Assert.Equal(ExitCodes.Success, exitCode);
        var data = Data(json);
        Assert.Equal("rpgmaker_mv", data.GetProperty("engine").GetString());
        Assert.Equal("automatic_with_confirmation", data.GetProperty("route").GetString());

        // F-1：RPG Maker 生成物同样用运行时钩子 + aria-live 朗读，不得误报“不会朗读”。
        Assert.DoesNotContain("不会朗读", stderr);

        var points = data.GetProperty("patchPoints");
        Assert.Equal(9, points.GetArrayLength());
        var primary = points.EnumerateArray().Single(point => point.GetProperty("isPrimary").GetBoolean());
        Assert.Equal("rm-msg-start", primary.GetProperty("id").GetString());
        Assert.Contains("Window_Message.startMessage", primary.GetProperty("target").GetString());
        Assert.Contains("rm-msg-start", points.EnumerateArray().Select(point => point.GetProperty("id").GetString()));

        // 计划写进 02-decide/plan.json，里面有 9 个补丁点。
        var planPath = Path.Combine(Workspace, "games", data.GetProperty("slug").GetString()!, "02-decide", "plan.json");
        Assert.True(File.Exists(planPath), $"没有写计划文件：{planPath}");
    }

    [Fact]
    public async Task Build_ForRpgMakerMv_SucceedsAndMarksSkipped()
    {
        var game = CreateMvGame();
        var (exitCode, json, stdout, stderr) = await RunAsync("build", "--game", game, "--workspace", Workspace, "--json");

        Assert.Equal(ExitCodes.Success, exitCode);
        var data = Data(json);
        Assert.Equal("js-plugin-no-build", data.GetProperty("skipped").GetString());
        Assert.Equal("js-plugin-no-build", data.GetProperty("buildMode").GetString());
        Assert.DoesNotContain("E_NOT_IMPLEMENTED", stdout + stderr);

        // 生成工程里应有 6 件套；JS 插件不需要 dotnet 构建。
        var outputDirectory = data.GetProperty("outputDirectory").GetString()!;
        var files = Directory.GetFiles(outputDirectory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetFileName(path))
            .ToArray();
        Assert.Contains("GalA11y_RPGMaker.js", files);
        Assert.Contains("install.ps1", files);
        Assert.Contains("uninstall.ps1", files);
        Assert.Contains("README-A11Y.txt", files);
        Assert.Contains("NOTICE-A11Y.txt", files);
        Assert.Contains("forge.manifest.json", files);
    }

    [Fact]
    public async Task Install_ForRpgMakerMv_WritesLedgerAndRegistersPlugin()
    {
        var game = CreateMvGame();
        var (exitCode, json, _, _) = await RunAsync("install", "--game", game, "--workspace", Workspace, "--json");

        Assert.Equal(ExitCodes.Success, exitCode);
        var data = Data(json);
        Assert.Equal("rpgmaker_mv", data.GetProperty("engine").GetString());

        var manifestPath = Path.Combine(game, ".gala11y", "install-manifest.json");
        Assert.True(File.Exists(manifestPath), "没有写 .gala11y 安装账本。");
        Assert.Equal(manifestPath, data.GetProperty("manifestPath").GetString());

        var pluginPath = Path.Combine(game, "www", "js", "plugins", "GalA11y_RPGMaker.js");
        Assert.True(File.Exists(pluginPath), "插件没有复制进游戏目录。");

        var pluginsJs = File.ReadAllText(Path.Combine(game, "www", "js", "plugins.js"));
        Assert.Contains("GalA11y_RPGMaker", pluginsJs);

        // 只读游戏目录里的源码文件：安装应保留既有插件，不做别的破坏。
        Assert.Contains("OtherPlugin", pluginsJs);
    }

    [Fact]
    public async Task Verify_WhenNotInstalled_ReturnsNotInstalled()
    {
        var game = CreateMvGame();
        var (exitCode, json, _, _) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--json");

        Assert.Equal(ExitCodes.DependencyMissing, exitCode);
        Assert.Equal("E_NOT_INSTALLED", json!.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Verify_AfterInstallWithoutSpeechLog_IsPassWithSkipsAndSpeechUnverified()
    {
        var game = CreateMvGame();
        var (installExit, _, _, installError) = await RunAsync("install", "--game", game, "--workspace", Workspace, "--json");
        Assert.Equal(ExitCodes.Success, installExit);

        var (exitCode, json, _, stderr) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--json");
        Assert.True(exitCode is ExitCodes.Success or ExitCodes.PartialSuccess,
            $"verify 退出码 {exitCode}；stderr={installError}{stderr}");

        var data = Data(json);
        Assert.Equal("rpgmaker-js", data.GetProperty("installer").GetString());
        Assert.Equal("pass_with_skips", data.GetProperty("overall").GetString());
        var speech = data.GetProperty("speech");
        Assert.Equal("skip", speech.GetProperty("status").GetString());
        Assert.Contains("未提供语音日志", speech.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Verify_WithSpeechLog_ReportsSpeechPass()
    {
        var game = CreateMvGame();
        var (installExit, _, _, _) = await RunAsync("install", "--game", game, "--workspace", Workspace, "--json");
        Assert.Equal(ExitCodes.Success, installExit);
        WriteSpeechLog(game);

        var (exitCode, json, _, _) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--json");

        Assert.Equal(ExitCodes.Success, exitCode);
        var data = Data(json);
        Assert.Equal("pass", data.GetProperty("overall").GetString());
        Assert.Equal("pass", data.GetProperty("speech").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Rollback_ForRpgMakerMv_RestoresPluginsJsAndRemovesPlugin()
    {
        var game = CreateMvGame();
        var originalPluginsJs = File.ReadAllText(Path.Combine(game, "www", "js", "plugins.js"));
        var (installExit, _, _, _) = await RunAsync("install", "--game", game, "--workspace", Workspace, "--json");
        Assert.Equal(ExitCodes.Success, installExit);

        var (exitCode, json, _, _) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--rollback", "--json");

        Assert.Equal(ExitCodes.Success, exitCode);
        var data = Data(json);
        Assert.Equal("rollback", data.GetProperty("mode").GetString());
        Assert.Equal(originalPluginsJs, File.ReadAllText(Path.Combine(game, "www", "js", "plugins.js")));
        Assert.False(File.Exists(Path.Combine(game, "www", "js", "plugins", "GalA11y_RPGMaker.js")));
    }

    [Fact]
    public async Task BuildAndInstall_ForRpgMakerMz_UsesMzLayout()
    {
        var game = CreateMzGame();
        var (buildExit, buildJson, _, _) = await RunAsync("build", "--game", game, "--workspace", Workspace, "--json");
        Assert.Equal(ExitCodes.Success, buildExit);
        Assert.Equal("js-plugin-no-build", Data(buildJson).GetProperty("skipped").GetString());

        var (installExit, installJson, _, installError) = await RunAsync("install", "--game", game, "--workspace", Workspace, "--json");
        Assert.True(installExit == ExitCodes.Success, $"MZ install 失败：{installError}");
        Assert.Equal("rpgmaker_mz", Data(installJson).GetProperty("engine").GetString());
        Assert.True(File.Exists(Path.Combine(game, "js", "plugins", "GalA11y_RPGMaker.js")));
        Assert.Contains("GalA11y_RPGMaker", File.ReadAllText(Path.Combine(game, "js", "plugins.js")));
    }

    [Fact]
    public async Task Help_MentionsRpgMakerSkipAndSpeechLog()
    {
        var (exitCode, _, stdout, _) = await RunAsync("--help");

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Contains("RPG Maker", stdout);
        Assert.Contains("js-plugin-no-build", stdout);
        Assert.Contains("--speech-log", stdout);
    }

    [Fact]
    public async Task Verify_RollbackTwice_SecondTimeIsAlreadyCleanAndExitZero()
    {
        // D-1 回归：二次回滚必须幂等（设计 22-rpgmaker-adapter-design.md §7），不能再报 E_ARG_INVALID。
        var game = CreateMvGame();
        var (installExit, _, _, installError) = await RunAsync("install", "--game", game, "--workspace", Workspace, "--json");
        Assert.True(installExit == ExitCodes.Success, $"install 失败：{installError}");

        var (firstExit, _, _, firstError) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--rollback", "--json");
        Assert.True(firstExit == ExitCodes.Success, $"第一次回滚失败：{firstError}");

        var (secondExit, secondJson, secondStdout, secondError) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--rollback", "--json");

        Assert.True(secondExit == ExitCodes.Success, $"第二次回滚退出码 {secondExit}；stderr={secondError}");
        var secondMessage = secondJson!.RootElement.GetProperty("message").GetString() ?? string.Empty;
        Assert.Contains("已是干净状态", secondMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("E_ARG_INVALID", secondStdout + secondError);
        var data = Data(secondJson);
        Assert.True(data.GetProperty("alreadyClean").GetBoolean());
        Assert.Equal(0, data.GetProperty("restoredFiles").GetInt32());
        Assert.Equal(0, data.GetProperty("deletedFiles").GetInt32());
    }

    [Fact]
    public async Task Verify_RollbackWhenNeverInstalled_IsAlreadyCleanAndExitZero()
    {
        // 从未安装时回滚也按“已是干净状态”处理，而不是“找不到安装清单”错误。
        var game = CreateMvGame();
        var (exitCode, json, stdout, stderr) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--rollback", "--json");

        Assert.True(exitCode == ExitCodes.Success, $"退出码 {exitCode}；stderr={stderr}");
        var message = json!.RootElement.GetProperty("message").GetString() ?? string.Empty;
        Assert.Contains("已是干净状态", message, StringComparison.Ordinal);
        Assert.True(Data(json).GetProperty("alreadyClean").GetBoolean());
    }

    [Fact]
    public async Task Verify_RollbackWithCorruptLedger_ReturnsArtifactInvalid()
    {
        // 真损坏不能吞：账本存在但不是合法 JSON 时仍要报错（E_ARTIFACT_INVALID）。
        var game = CreateMvGame();
        var (installExit, _, _, installError) = await RunAsync("install", "--game", game, "--workspace", Workspace, "--json");
        Assert.True(installExit == ExitCodes.Success, $"install 失败：{installError}");

        var manifestPath = Path.Combine(game, ".gala11y", "install-manifest.json");
        File.WriteAllText(manifestPath, "{ 这不是合法 JSON", new UTF8Encoding(false));

        var (exitCode, json, _, stderr) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--rollback", "--json");

        Assert.Equal(ExitCodes.PartialSuccess, exitCode);
        Assert.Equal("E_ARTIFACT_INVALID", json!.RootElement.GetProperty("code").GetString());
        Assert.Contains("安装清单损坏", stderr + json.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Verify_AfterPluginTampered_ReportsFailInsteadOfNotInstalled()
    {
        var game = CreateMvGame();
        var (installExit, _, _, installError) = await RunAsync("install", "--game", game, "--workspace", Workspace, "--json");
        Assert.True(installExit == ExitCodes.Success, $"install 失败：{installError}");

        var plugin = Directory.GetFiles(Path.Combine(game, "www", "js", "plugins"), "GalA11y*.js").Single();
        File.AppendAllText(plugin, "// 手工改过" + Environment.NewLine, new UTF8Encoding(false));

        var (exitCode, json, _, stderr) = await RunAsync("verify", "--game", game, "--workspace", Workspace, "--json");

        // 安装后被篡改属于“验收失败”（exit 5），不能误报成“尚未安装”（exit 3）。
        Assert.Equal(ExitCodes.PartialSuccess, exitCode);
        Assert.NotEqual("E_NOT_INSTALLED", json!.RootElement.GetProperty("code").GetString());
        Assert.True(json.RootElement.GetProperty("data").GetProperty("failed").GetInt32() >= 1);
        Assert.DoesNotContain("尚未安装", stderr);
    }

    [Fact]
    public async Task Verify_RollbackAfterLedgerDeleted_ReportsResidualsInsteadOfClean()
    {
        // round10 P1 回归：删掉账本但补丁还在时，不能把“有残留”误报成“已是干净状态”。
        var game = CreateMvGame();
        var pluginsJsPath = Path.Combine(game, "www", "js", "plugins.js");
        var originalPluginsJs = File.ReadAllText(pluginsJsPath);
        var pluginPath = Path.Combine(game, "www", "js", "plugins", "GalA11y_RPGMaker.js");
        var (installExit, _, _, installError) = await RunAsync("install", "--game", game, "--workspace", Workspace, "--json");
        Assert.True(installExit == ExitCodes.Success, $"install 失败：{installError}");
        Assert.True(File.Exists(pluginPath), "安装后缺少插件文件，夹具不成立。");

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
        Assert.True(File.Exists(pluginPath));
        Assert.Contains("GalA11y_RPGMaker", File.ReadAllText(pluginsJsPath));

        // --force 按残留接管：备份当前 plugins.js、用安装前备份还原注册文件、删除插件与备份。
        var (forceExit, forceJson, _, forceError) = await RunAsync(
            "verify", "--game", game, "--workspace", Workspace, "--rollback", "--force", "--json");
        Assert.True(forceExit == ExitCodes.Success, $"接管回滚失败：{forceExit}；{forceError}");
        var forceData = Data(forceJson);
        Assert.True(forceData.GetProperty("residualTakeover").GetBoolean());
        Assert.False(forceData.GetProperty("alreadyClean").GetBoolean());
        Assert.Equal(originalPluginsJs, File.ReadAllText(pluginsJsPath));
        Assert.False(File.Exists(pluginPath));
        Assert.False(File.Exists(pluginsJsPath + ".gala11y.bak"));

        // 接管后再回滚一次：已无残留，按“已是干净状态”退出 0（幂等）。
        var (cleanExit, cleanJson, _, cleanError) = await RunAsync(
            "verify", "--game", game, "--workspace", Workspace, "--rollback", "--json");
        Assert.True(cleanExit == ExitCodes.Success, $"二次回滚退出码 {cleanExit}；stderr={cleanError}");
        Assert.True(Data(cleanJson).GetProperty("alreadyClean").GetBoolean());
    }

    [Fact]
    public async Task Build_ReuseAfterInstall_SucceedsBecauseOwnRegistrationIsIgnored()
    {
        // round12 P1-02 回归：安装会写自己的 plugins.js 注册项；重新 analyze 时不能因此让计划指纹变化，
        // 否则 build/install --reuse 在“已安装”的游戏上永远 E_GENERATE_STALE。
        var game = CreateMvGame();
        var (installExit, _, installOut, installErr) = await RunAsync(
            "install", "--game", game, "--workspace", Workspace, "--json");
        Assert.True(installExit == ExitCodes.Success, $"install 失败：{installOut}{installErr}");
        Assert.Contains("GalA11y_RPGMaker", File.ReadAllText(Path.Combine(game, "www", "js", "plugins.js")));

        var (exitCode, json, stdout, stderr) = await RunAsync(
            "build", "--game", game, "--workspace", Workspace, "--reuse", "--json");

        Assert.True(exitCode == ExitCodes.Success, $"build --reuse 退出码 {exitCode}：{stdout}{stderr}");
        Assert.DoesNotContain("E_GENERATE_STALE", stdout + stderr);
        Assert.NotNull(json);
    }

    [Fact]
    public async Task Install_WhenBackupTampered_WarnsAndRollbackKeepsIt()
    {
        // round12 P2-02 回归：账本记录的安装前备份被改过时，重复 install 与回滚都必须提示，不能静默。
        var game = CreateMvGame();
        var (installExit, _, installOut, installErr) = await RunAsync(
            "install", "--game", game, "--workspace", Workspace, "--json");
        Assert.True(installExit == ExitCodes.Success, $"install 失败：{installOut}{installErr}");

        var backup = Path.Combine(game, "www", "js", "plugins.js.gala11y.bak");
        Assert.True(File.Exists(backup), "安装后应有 plugins.js 备份。");
        File.AppendAllText(backup, "// 被改过的备份" + Environment.NewLine, new UTF8Encoding(false));

        var (againExit, _, againOut, againErr) = await RunAsync(
            "install", "--game", game, "--workspace", Workspace, "--json");
        Assert.True(againExit == ExitCodes.Success, $"重复 install 退出码 {againExit}：{againOut}{againErr}");
        Assert.Contains("已被修改", againOut + againErr);

        var (rollbackExit, _, rollbackOut, rollbackErr) = await RunAsync(
            "verify", "--game", game, "--workspace", Workspace, "--rollback", "--json");
        Assert.True(rollbackExit == ExitCodes.Success, $"回滚退出码 {rollbackExit}：{rollbackOut}{rollbackErr}");
        Assert.True(File.Exists(backup), "被改过的备份不能悄悄删除。");
        Assert.Contains("已被修改", rollbackOut + rollbackErr);
    }
}

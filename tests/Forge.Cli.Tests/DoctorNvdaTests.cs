using GalA11yForge.Cli;

namespace GalA11yForge.Cli.Tests;

/// <summary>
/// doctor 的 NVDA 三态（SiliconHeart 实机反馈 B6）：
/// 进程没跑 / 进程在跑但 nvdaControllerClient DLL 不可用 / DLL 已就位。
/// 旧输出只写「NVDA：没有」，把“进程在跑、只是缺客户端 DLL”误读成 NVDA 没运行；
/// 这三态必须分开，且缺 DLL 那态要直接给补齐路径。
/// </summary>
public sealed class DoctorNvdaTests
{
    private const string GameDirectory = @"D:\Games\SomeGame";

    [Fact]
    public void Classify_NoProcessNoDll_IsProcessNotRunning()
    {
        var state = NvdaDoctor.Classify(processRunning: false, clientDllPath: null);

        Assert.Equal(NvdaClientState.ProcessNotRunning, state);
        var check = NvdaDoctor.BuildCheck(processRunning: false, clientDllPath: null, GameDirectory);
        Assert.True(check.Passed);
        Assert.True(check.Optional);
        Assert.Equal("nvda-client", check.Name);
        Assert.Contains("未检测到 nvda.exe 进程", check.Detail);
        Assert.Contains("只用 SAPI 朗读则不需要 NVDA", check.Detail);
        Assert.DoesNotContain("NVDA 未运行", check.Detail);
    }

    [Fact]
    public void Classify_ProcessRunningWithoutDll_IsClientMissingWithWarningAndRemediation()
    {
        var state = NvdaDoctor.Classify(processRunning: true, clientDllPath: null);

        Assert.Equal(NvdaClientState.ProcessRunningClientMissing, state);
        var check = NvdaDoctor.BuildCheck(processRunning: true, clientDllPath: null, GameDirectory);
        Assert.False(check.Passed);
        Assert.True(check.Optional, "NVDA 客户端缺失不应让 doctor 整体失败（还有 SAPI 兜底）。");
        Assert.StartsWith("⚠ 警告", check.Detail);
        Assert.Contains("nvda.exe 进程在运行", check.Detail);
        Assert.Contains("nvdaControllerClient*.dll 客户端不可用", check.Detail);
        Assert.Contains("缺客户端 DLL，不是没启动 NVDA", check.Detail);
        Assert.Contains("补齐路径", check.Detail);
        Assert.Contains("游戏目录（" + GameDirectory + "）", check.Detail);
        Assert.Contains("--speech-runtime", check.Detail);
        // 关键：不能出现“进程没跑”的措辞，也不能笼统写「NVDA 未运行」。
        Assert.DoesNotContain("未检测到 nvda.exe 进程", check.Detail);
        Assert.DoesNotContain("NVDA 未运行", check.Detail);
    }

    [Fact]
    public void Classify_DllPresent_IsClientPresent()
    {
        const string dll = @"C:\Program Files\NVDA\nvdaControllerClient64.dll";

        var state = NvdaDoctor.Classify(processRunning: true, clientDllPath: dll);

        Assert.Equal(NvdaClientState.ClientPresent, state);
        var check = NvdaDoctor.BuildCheck(processRunning: true, clientDllPath: dll, GameDirectory);
        Assert.True(check.Passed);
        Assert.Contains(dll, check.Detail);
        Assert.Contains("NVDA 进程运行中", check.Detail);
        Assert.DoesNotContain("警告", check.Detail);
    }

    [Fact]
    public void DllPresentButProcessNotRunning_StillPassesAndRemindsToStartNvda()
    {
        const string dll = @"C:\Program Files\NVDA\nvdaControllerClient64.dll";

        var state = NvdaDoctor.Classify(processRunning: false, clientDllPath: dll);

        Assert.Equal(NvdaClientState.ClientPresent, state);
        var check = NvdaDoctor.BuildCheck(processRunning: false, clientDllPath: dll, GameDirectory);
        Assert.True(check.Passed);
        Assert.Contains("当前没在跑，使用时先启动 NVDA", check.Detail);
    }

    [Fact]
    public void ProbeFailure_IsUnknownNotProcessNotRunning()
    {
        var state = NvdaDoctor.Classify(processRunning: null, clientDllPath: null);

        Assert.Equal(NvdaClientState.Unknown, state);
        var check = NvdaDoctor.BuildCheck(processRunning: null, clientDllPath: null, GameDirectory);
        Assert.False(check.Passed);
        Assert.True(check.Optional);
        Assert.Contains("无法只读判断 NVDA 状态", check.Detail);
        Assert.DoesNotContain("未检测到 nvda.exe 进程", check.Detail);
    }

    [Fact]
    public async Task Doctor_IncludesNvdaClientCheck()
    {
        var root = Path.Combine(Path.GetTempPath(), "forge-cli-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var stdout = new StringWriter();
            var stderr = new StringWriter();

            await CliApplication.RunAsync(["doctor", "--workspace", root], stdout, stderr);

            var output = stdout.ToString();
            Assert.Contains("nvda-client", output);
            Assert.Contains("speech-backend", output);
            // 三态文案只由 nvda-client 这一项负责，不允许再出现笼统的「NVDA 未运行」。
            Assert.DoesNotContain("NVDA 未运行", output);
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 清理失败不影响断言。
            }
        }
    }
}

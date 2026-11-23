namespace GalA11yForge.Cli.Tests;

/// <summary>
/// R6-04：修复简报里的命令前缀要指向真实 exe。改名/带空格/中文名的 exe 也要认；
/// 只有 dotnet.exe/pwsh.exe 等宿主进程才回退到 AppContext.BaseDirectory 下的 forge.exe。
/// </summary>
public sealed class ForgeExecutablePathTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "forge-cli-tests", Guid.NewGuid().ToString("N"));

    public ForgeExecutablePathTests()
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

    [Fact]
    public void ResolveForgeExecutablePath_RenamedExe_UsesProcessPathWhenFileExists()
    {
        var process = CreateFile("renamed/forge2.exe");
        var baseDirectory = CreateDirectory("base-renamed");

        var resolved = DiagnoseCommand.ResolveForgeExecutablePath(process, baseDirectory);

        Assert.Equal(process, resolved);
    }

    [Fact]
    public void ResolveForgeExecutablePath_ExeWithSpacesAndChinese_UsesProcessPath()
    {
        var process = CreateFile("我的 工具/forge 副本.exe");
        var baseDirectory = CreateDirectory("base-chinese");

        var resolved = DiagnoseCommand.ResolveForgeExecutablePath(process, baseDirectory);

        Assert.Equal(process, resolved);
    }

    [Theory]
    [InlineData("dotnet.exe")]
    [InlineData("pwsh.exe")]
    [InlineData("powershell.exe")]
    public void ResolveForgeExecutablePath_HostProcess_FallsBackToBaseDirectoryForgeExe(string hostName)
    {
        var host = CreateFile("host/" + hostName);
        var baseDirectory = CreateDirectory("base-" + hostName.Replace('.', '-'));
        var fallback = Path.Combine(baseDirectory, "forge.exe");
        File.WriteAllText(fallback, "stub");

        var resolved = DiagnoseCommand.ResolveForgeExecutablePath(host, baseDirectory);

        Assert.Equal(fallback, resolved);
    }

    [Fact]
    public void ResolveForgeExecutablePath_HostProcessWithoutFallback_ReturnsNull()
    {
        var host = CreateFile("host/dotnet.exe");
        var baseDirectory = CreateDirectory("base-empty-host");

        Assert.Null(DiagnoseCommand.ResolveForgeExecutablePath(host, baseDirectory));
    }

    [Fact]
    public void ResolveForgeExecutablePath_NoProcessPath_FallsBackToBaseDirectoryForgeExe()
    {
        var baseDirectory = CreateDirectory("base-no-process");
        var fallback = Path.Combine(baseDirectory, "forge.exe");
        File.WriteAllText(fallback, "stub");

        Assert.Equal(fallback, DiagnoseCommand.ResolveForgeExecutablePath(null, baseDirectory));
    }

    [Fact]
    public void ResolveForgeExecutablePath_NonExeFile_IsIgnored()
    {
        var process = CreateFile("renamed/forge2");
        var baseDirectory = CreateDirectory("base-non-exe");

        Assert.Null(DiagnoseCommand.ResolveForgeExecutablePath(process, baseDirectory));
    }

    private string CreateFile(string relativePath)
    {
        var path = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "stub");
        return path;
    }

    private string CreateDirectory(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }
}

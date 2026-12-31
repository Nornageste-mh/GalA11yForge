using System.Diagnostics;
using GalA11yForge.Core.Results;

namespace GalA11yForge.Adapters.KiriKiriZ.Build;

/// <summary>
/// 基于本机 Visual Studio MSVC x86（vcvars32.bat + cl.exe /MACHINE:X86）的真实 32 位 .tpm 构建器。
/// 找不到 MSVC x86 工具链时返回 <see cref="ForgeErrorCodes.DependencyMissing"/>，不假装成功。
/// </summary>
public static class MsvcX86NativeCompiler
{
    public static string? LocateVcVars32()
    {
        var envPath = Environment.GetEnvironmentVariable("GALA11Y_VCVARS32");
        if (!string.IsNullOrWhiteSpace(envPath) && File.Exists(envPath))
        {
            return envPath;
        }

        var vswhere = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (File.Exists(vswhere))
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = vswhere,
                    Arguments = "-latest -products * -property installationPath",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                if (p is not null)
                {
                    var install = p.StandardOutput.ReadToEnd().Trim();
                    p.WaitForExit(5000);
                    if (!string.IsNullOrWhiteSpace(install))
                    {
                        var candidate = Path.Combine(install, "VC", "Auxiliary", "Build", "vcvars32.bat");
                        if (File.Exists(candidate))
                        {
                            return candidate;
                        }
                    }
                }
            }
            catch
            {
                // 回退到常见路径探测
            }
        }

        foreach (var candidate in new[]
        {
            @"D:\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvars32.bat",
            @"C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars32.bat",
            @"C:\Program Files\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars32.bat",
        })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static async Task<ForgeResult<string>> CompileAsync(
        string projectDirectory,
        string outputTpmPath,
        CancellationToken cancellationToken = default)
    {
        var vcvars = LocateVcVars32();
        if (string.IsNullOrWhiteSpace(vcvars))
        {
            return ForgeResult<string>.Failure(ForgeError.Create(
                ForgeErrorCodes.DependencyMissing,
                "未找到 Visual Studio MSVC x86 工具链（vcvars32.bat），无法编译 32 位 .tpm 插件。",
                "安装 Visual Studio Desktop C++ 工具链，或设置环境变量 GALA11Y_VCVARS32 指向 vcvars32.bat。"));
        }

        var cppPath = Path.Combine(projectDirectory, "src", "gala11y_kkz_tpm.cpp");
        var defPath = Path.Combine(projectDirectory, "src", "gala11y_kkz_tpm.def");
        if (!File.Exists(cppPath) || !File.Exists(defPath))
        {
            return ForgeResult<string>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArtifactMissing,
                $"缺少 .tpm 源码或导出定义文件：{cppPath}",
                "先运行 forge generate 重新生成 KiriKiri Z 工程。"));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outputTpmPath)!);
        var objDir = Path.Combine(projectDirectory, "build-x86", "obj");
        Directory.CreateDirectory(objDir);

        var cmdArgs = $"/c \"call \"{vcvars}\" >nul && cl /nologo /LD /O2 /MT /Fo:\"{objDir}\\\\\" \"{cppPath}\" /Fe:\"{outputTpmPath}\" /link /DEF:\"{defPath}\" /MACHINE:X86\"";
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = cmdArgs,
                WorkingDirectory = objDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };

        proc.Start();
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = proc.StandardError.ReadToEndAsync(cancellationToken);
        await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (proc.ExitCode != 0 || !File.Exists(outputTpmPath))
        {
            var detail = (stderr + "\n" + stdout).Trim();
            return ForgeResult<string>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArtifactInvalid,
                $"MSVC x86 编译失败（exit={proc.ExitCode}）：{detail}",
                "检查 Visual Studio C++ x86 工具链是否完整安装。"));
        }

        return ForgeResult<string>.Success(outputTpmPath);
    }
}

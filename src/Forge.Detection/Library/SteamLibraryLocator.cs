using System.Diagnostics;
using System.Text.RegularExpressions;

namespace GalA11yForge.Detection.Library;

/// <summary>
/// 只读发现本机 Steam 游戏库目录。
/// 优先读 Windows 注册表里的 SteamPath + steamapps/libraryfolders.vdf，
/// 再补扫常见盘符下的 Steam/SteamLibrary 目录（只枚举目录，不修改任何文件）。
/// </summary>
public static class SteamLibraryLocator
{
    private static readonly Regex VdfKeyValueRegex = new(
        "\"(?<key>[^\"]+)\"\\s+\"(?<val>(?:\\\\.|[^\"])*)\"",
        RegexOptions.Compiled);

    /// <summary>Steam common 目录里不是游戏的常见工具/运行库子目录。</summary>
    private static readonly HashSet<string> NonGameFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Steamworks Shared",
        "Steam Controller Configs",
        "SteamVR",
        "SteamLinuxRuntime",
        "SteamLinuxRuntime_soldier",
        "SteamLinuxRuntime_sniper",
        "DirectX",
        "_CommonRedist",
        "Wallpaper_engine",
        "Lossless Scaling",
        "Soundpad",
        "VTube Studio",
    };

    private static readonly string[] NonGamePrefixes =
    [
        "Proton ",
        "Proton-",
        "SteamLinuxRuntime",
    ];

    /// <summary>解析 Steam 的 libraryfolders.vdf 文本，抽出所有库根目录路径（规范化、去重、顺序稳定）。</summary>
    public static IReadOnlyList<string> ParseLibraryFoldersVdf(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return Array.Empty<string>();
        }

        var roots = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in VdfKeyValueRegex.Matches(content))
        {
            var key = match.Groups["key"].Value;
            var rawVal = UnescapeVdf(match.Groups["val"].Value).Trim();
            if (rawVal.Length == 0)
            {
                continue;
            }

            // 新版 VDF 用 "path" "F:\\Steam"；旧版直接用数字键 "1" "D:\\SteamLibrary"
            var isPathKey = string.Equals(key, "path", StringComparison.OrdinalIgnoreCase);
            var isLegacyNumericKey = !isPathKey && int.TryParse(key, out _) && LooksLikeDirectoryPath(rawVal);
            if (!isPathKey && !isLegacyNumericKey)
            {
                continue;
            }

            string normalized;
            try
            {
                normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawVal));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (seen.Add(normalized))
            {
                roots.Add(normalized);
            }
        }

        return roots;
    }

    /// <summary>发现本机所有存在的 Steam steamapps\common 目录（只读）。</summary>
    public static IReadOnlyList<string> DiscoverSteamCommonDirectories()
    {
        var steamRoots = new List<string>();
        var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddSteamRoot(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return;
            }

            try
            {
                var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate.Trim()));
                if (Directory.Exists(full) && seenRoots.Add(full))
                {
                    steamRoots.Add(full);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
            {
                // 忽略不可访问路径。
            }
        }

        // 1) 从 Windows 注册表找 Steam 主安装路径
        if (OperatingSystem.IsWindows())
        {
            foreach (var path in ReadSteamPathsFromRegistry())
            {
                AddSteamRoot(path);
            }
        }

        // 2) 扫描本机各逻辑盘的常见 Steam 目录（如 F:\Steam、D:\Steam、C:\Program Files (x86)\Steam）
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable))
                {
                    continue;
                }

                string root;
                try
                {
                    if (!drive.IsReady)
                    {
                        continue;
                    }

                    root = drive.RootDirectory.FullName;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                AddSteamRoot(Path.Combine(root, "Steam"));
                AddSteamRoot(Path.Combine(root, "SteamLibrary"));
                AddSteamRoot(Path.Combine(root, "Games", "Steam"));
                AddSteamRoot(Path.Combine(root, "Games", "SteamLibrary"));
                AddSteamRoot(Path.Combine(root, "Program Files (x86)", "Steam"));
                AddSteamRoot(Path.Combine(root, "Program Files", "Steam"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 驱动器枚举失败不影响已找到的目录。
        }

        // 3) 读取每个已知 Steam 根目录下的 libraryfolders.vdf，补全其他库盘
        for (var i = 0; i < steamRoots.Count; i++)
        {
            var vdfPath = Path.Combine(steamRoots[i], "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdfPath))
            {
                continue;
            }

            try
            {
                var text = File.ReadAllText(vdfPath);
                foreach (var parsed in ParseLibraryFoldersVdf(text))
                {
                    AddSteamRoot(parsed);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // VDF 读取失败忽略。
            }
        }

        // 4) 转为 steamapps\common
        var commons = new List<string>();
        var seenCommons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in steamRoots)
        {
            var common = Path.Combine(root, "steamapps", "common");
            if (Directory.Exists(common) && seenCommons.Add(common))
            {
                commons.Add(common);
            }
        }

        return commons;
    }

    /// <summary>枚举一个库根目录下的候选游戏目录（过滤非游戏工具目录与重解析点）。</summary>
    public static IReadOnlyList<string> EnumerateCandidateGameDirectories(string libraryRoot)
    {
        if (string.IsNullOrWhiteSpace(libraryRoot) || !Directory.Exists(libraryRoot))
        {
            return Array.Empty<string>();
        }

        var result = new List<string>();
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden,
            };

            foreach (var dir in Directory.EnumerateDirectories(libraryRoot, "*", options)
                         .OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(dir);
                if (IsNonGameDirectory(name))
                {
                    continue;
                }

                result.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 跳过无权限目录。
        }

        return result;
    }

    public static bool IsNonGameDirectory(string folderName)
    {
        if (string.IsNullOrWhiteSpace(folderName))
        {
            return true;
        }

        if (NonGameFolderNames.Contains(folderName))
        {
            return true;
        }

        foreach (var prefix in NonGamePrefixes)
        {
            if (folderName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> ReadSteamPathsFromRegistry()
    {
        var results = new List<string>();
        if (!OperatingSystem.IsWindows())
        {
            return results;
        }

        TryReadRegistryValue(@"HKCU\Software\Valve\Steam", "SteamPath", results);
        TryReadRegistryValue(@"HKCU\Software\Valve\Steam", "SteamExe", results, parentDirectory: true);
        TryReadRegistryValue(@"HKLM\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", results);
        TryReadRegistryValue(@"HKLM\SOFTWARE\Valve\Steam", "InstallPath", results);
        return results;
    }

    private static void TryReadRegistryValue(
        string keyPath,
        string valueName,
        List<string> target,
        bool parentDirectory = false)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "reg.exe",
                Arguments = $"query \"{keyPath}\" /v \"{valueName}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using var process = Process.Start(psi);
            if (process is null)
            {
                return;
            }

            var output = process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            if (!process.WaitForExit(3000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                    // 忽略超时清理异常。
                }

                return;
            }

            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
            {
                return;
            }

            foreach (var line in output.Split('\n'))
            {
                var trimmed = line.Trim();
                if (!trimmed.StartsWith(valueName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // reg query 输出形如：SteamPath    REG_SZ    f:/steam
                var regIndex = trimmed.IndexOf("REG_", StringComparison.OrdinalIgnoreCase);
                if (regIndex < 0)
                {
                    continue;
                }

                var afterType = trimmed[regIndex..];
                var firstSpace = afterType.IndexOfAny([' ', '\t']);
                if (firstSpace < 0)
                {
                    continue;
                }

                var raw = afterType[firstSpace..].Trim();
                if (raw.Length == 0)
                {
                    continue;
                }

                var normalized = raw.Replace('/', Path.DirectorySeparatorChar);
                var path = parentDirectory ? Path.GetDirectoryName(normalized) : normalized;
                if (!string.IsNullOrWhiteSpace(path))
                {
                    target.Add(path);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // 注册表查询失败时不阻塞。
        }
    }

    private static string UnescapeVdf(string value)
        => value.Replace("\\\\", "\\", StringComparison.Ordinal)
            .Replace("\\\"", "\"", StringComparison.Ordinal);

    private static bool LooksLikeDirectoryPath(string value)
        => value.Length >= 3 && (value[1] == ':' || value.StartsWith("\\\\", StringComparison.Ordinal) || value.StartsWith('/'));
}

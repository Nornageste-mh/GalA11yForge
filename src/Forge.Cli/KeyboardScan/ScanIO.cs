using System.Text;

namespace GalA11yForge.Cli.KeyboardScan;

/// <summary>
/// 静态扫描的只读文件 IO 辅助：前缀读取（防大文件）、有限枚举、相对路径、编码粗判。
/// 全部异常吞掉并返回“读不到”，由调用方如实写进 Unscannable/Notes，不猜内容。
/// </summary>
internal static class ScanIO
{
    /// <summary>单个脚本默认最多读 512KB 前缀（分析只做启发式，不追求全文）。</summary>
    public const int DefaultMaxBytes = 512 * 1024;

    /// <summary>读 UTF-8 文本前缀；文件不存在或读失败返回 null。truncated=文件大于实际读取量。</summary>
    public static string? TryReadPrefix(string path, int maxBytes, out bool truncated)
    {
        truncated = false;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return null;
            }

            var take = (int)Math.Min(Math.Max(0L, maxBytes), info.Length);
            if (take == 0)
            {
                return string.Empty;
            }

            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                64 * 1024,
                FileOptions.SequentialScan);
            var buffer = new byte[take];
            var total = 0;
            while (total < take)
            {
                var read = stream.Read(buffer, total, take - total);
                if (read <= 0)
                {
                    break;
                }

                total += read;
            }

            truncated = info.Length > total;
            return Encoding.UTF8.GetString(buffer, 0, total).TrimStart('\uFEFF');
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>列出文件（排序保证确定性）；目录不存在或读失败返回空列表。</summary>
    public static List<string> EnumerateFiles(string directory, string pattern, int limit, bool recursive = false)
    {
        var results = new List<string>();
        if (limit <= 0 || !Directory.Exists(directory))
        {
            return results;
        }

        try
        {
            var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            foreach (var file in Directory.EnumerateFiles(directory, pattern, option))
            {
                results.Add(file);
                if (results.Count >= limit)
                {
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        results.Sort(StringComparer.Ordinal);
        return results;
    }

    /// <summary>相对路径统一用 /（避免 JSON/简报里出现反斜杠）。</summary>
    public static string Relative(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative.Replace('\\', '/');
    }

    /// <summary>粗判 UTF-8 解码是否已产生替换字符（非 UTF-8 脚本会乱码）。</summary>
    public static bool LooksGarbled(string text) => text.Contains('\uFFFD');
}

/// <summary>RPG Maker MV/MZ 只读目录布局：MV 在 www/js，MZ 在 js（与现有适配器一致）。</summary>
internal static class RpgMakerScanLayout
{
    public static string JsRoot(string gameDirectory, bool isMz)
        => Path.Combine(gameDirectory, isMz ? "js" : Path.Combine("www", "js"));

    public static string CoreFileName(bool isMz) => isMz ? "rmmz_core.js" : "rpg_core.js";

    public static string CoreRelativePath(bool isMz) => isMz ? "js/rmmz_core.js" : "www/js/rpg_core.js";
}

/// <summary>
/// TyranoScript 的只读根目录解析：普通 NW.js 版在游戏根，Electron 打包版（v5+）
/// 在 resources/app；两处都可能是“数据根”，扫描时按顺序合并、按绝对路径去重。
/// </summary>
internal sealed class TyranoScanLayout
{
    private TyranoScanLayout(string gameRoot, IReadOnlyList<string> roots)
    {
        GameRoot = gameRoot;
        Roots = roots;
    }

    /// <summary>用户传入的 --game 目录（简报里的相对路径基准）。</summary>
    public string GameRoot { get; }

    public IReadOnlyList<string> Roots { get; }

    public static TyranoScanLayout For(string gameDirectory)
    {
        var roots = new List<string>();

        void Add(string candidate)
        {
            if (!Directory.Exists(candidate))
            {
                return;
            }

            if (roots.Any(existing => string.Equals(existing, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            roots.Add(candidate);
        }

        Add(gameDirectory);
        Add(Path.Combine(gameDirectory, "resources", "app"));
        if (roots.Count == 0)
        {
            roots.Add(gameDirectory);
        }

        return new TyranoScanLayout(gameDirectory, roots);
    }

    /// <summary>所有存在 data/scenario 的数据根（Electron 打包版在 resources/app 下）。</summary>
    public IEnumerable<string> ScenarioDirectories()
    {
        foreach (var root in Roots)
        {
            var directory = Path.Combine(root, "data", "scenario");
            if (Directory.Exists(directory))
            {
                yield return directory;
            }
        }
    }

    /// <summary>按相对路径在全部数据根里找文件（返回绝对路径 + 相对 --game 的展示路径）。</summary>
    public IEnumerable<(string Absolute, string Relative)> FindFiles(IReadOnlyList<string> relativePaths)
    {
        foreach (var root in Roots)
        {
            foreach (var relativePath in relativePaths)
            {
                var absolute = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(absolute))
                {
                    yield return (absolute, ScanIO.Relative(GameRoot, absolute));
                }
            }
        }
    }
}

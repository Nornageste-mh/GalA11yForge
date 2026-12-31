using GalA11yForge.Core.Keyboard;

namespace GalA11yForge.Adapters.Tyrano;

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

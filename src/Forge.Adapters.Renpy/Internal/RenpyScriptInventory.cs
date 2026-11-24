using System.Text;
using GalA11yForge.Core.Archives;
using GalA11yForge.Core.Renpy;

namespace GalA11yForge.Adapters.Renpy.Internal;

/// <summary>
/// 一次分析里从 game/ 能静态读到的脚本清单：松散 .rpy 文本、松散 / 归档 .rpyc 里能提取出的
/// 菜单文本，以及读不到的部分（失败原因交给上层写进 Unscannable / Notes）。
///
/// <para>只做只读访问；所有数量/字节上限都为了遇到超大游戏时分析时间与内存可控，
/// 被上限截断的事实会记录在 <see cref="TruncatedSources"/> 里，避免把“没扫完”说成“扫完了”。</para>
/// </summary>
internal sealed class RenpyScriptInventory
{
    /// <summary>单个松散脚本文件的读取上限（32 MiB）；超过则不读，记录失败原因。</summary>
    public const long MaxScriptBytes = 32L * 1024 * 1024;

    /// <summary>松散 .rpyc 最多解析多少个（防止 1000+ 脚本的游戏拖慢 analyze）。</summary>
    public const int MaxLooseRpycRead = 128;

    /// <summary>归档内脚本最多解析多少个。</summary>
    public const int MaxArchivedScriptsRead = 128;

    /// <summary>归档内脚本解压后累计最多读多少字节。</summary>
    public const long MaxArchivedScriptBytes = 16L * 1024 * 1024;

    /// <summary>可读文本脚本（.rpy）；<see cref="RenpyTextScriptSource.DisplayPath"/> 形如 game/script.rpy 或 game/scripts.rpa!script-ch1.rpy。</summary>
    public List<RenpyTextScriptSource> TextScripts { get; } = new();

    /// <summary>从 .rpyc 字节码里提取出的菜单文本（只有菜单文本，没有 screen 结构）。</summary>
    public List<RenpyMenuScriptSource> MenuScripts { get; } = new();

    /// <summary>已尝试打开的 RPA 归档统计。</summary>
    public List<RenpyArchiveScan> Archives { get; } = new();

    /// <summary>读不到 / 解析失败的具体来源。</summary>
    public List<RenpyScriptFailure> Failures { get; } = new();

    /// <summary>因上限被截断的来源说明，例如“松散 .rpyc 只解析了前 128 个”。</summary>
    public List<string> TruncatedSources { get; } = new();

    /// <summary>game/ 下枚举到的松散 .rpyc 总数（含未解析/被同名 .rpy 替代的）。</summary>
    public int LooseRpycTotal { get; private set; }

    /// <summary>是否跳过了 game/a11y_* 覆盖层目录。</summary>
    public bool SkippedOverlayDirectories { get; private set; }

    /// <summary>扫描范围排除的覆盖层目录名（相对 game/）。</summary>
    public List<string> OverlayDirectories { get; } = new();

    public static RenpyScriptInventory Scan(RenpyGameFacts facts)
    {
        var inventory = new RenpyScriptInventory();
        var gameDirectory = facts.GameDirectory;

        var overlays = new HashSet<string>(facts.OverlayDirectories, StringComparer.OrdinalIgnoreCase);
        inventory.OverlayDirectories.AddRange(facts.OverlayDirectories);
        inventory.SkippedOverlayDirectories = overlays.Count > 0;

        var (looseRpy, looseRpyc) = EnumerateLooseScripts(gameDirectory, overlays);
        inventory.LooseRpycTotal = looseRpyc.Count;

        foreach (var relative in looseRpy)
        {
            inventory.ReadLooseTextScript(gameDirectory, relative);
        }

        // .rpy 与同名 .rpyc 同时存在时，以 .rpy 源码为准（字节码里只有菜单文本，重复提取只会带来噪声）。
        var rpyStems = new HashSet<string>(looseRpy.Select(ScriptStem), StringComparer.OrdinalIgnoreCase);
        var looseRpycRead = 0;
        var looseRpycSkipped = 0;
        foreach (var relative in looseRpyc)
        {
            if (rpyStems.Contains(ScriptStem(relative)))
            {
                continue;
            }

            if (looseRpycRead >= MaxLooseRpycRead)
            {
                looseRpycSkipped++;
                continue;
            }

            looseRpycRead++;
            inventory.ReadLooseMenuScript(gameDirectory, relative);
        }

        if (looseRpycSkipped > 0)
        {
            inventory.TruncatedSources.Add(
                $"game/ 下松散 .rpyc 共 {looseRpyc.Count} 个，只解析了前 {MaxLooseRpycRead} 个；其余 {looseRpycSkipped} 个未展开。");
        }

        var archiveBudget = MaxArchivedScriptBytes;
        foreach (var archive in facts.RpaFiles.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase))
        {
            inventory.ReadArchive(gameDirectory, archive, ref archiveBudget);
        }

        return inventory;
    }

    /// <summary>按相对路径读取一个松散 .rpy 文本脚本。</summary>
    private void ReadLooseTextScript(string gameDirectory, string relative)
    {
        var displayPath = "game/" + relative;
        var fullPath = Path.Combine(gameDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
        byte[] bytes;
        try
        {
            var length = new FileInfo(fullPath).Length;
            if (length > MaxScriptBytes)
            {
                Failures.Add(new RenpyScriptFailure
                {
                    Source = displayPath,
                    Reason = $"脚本体积 {length} B 超过静态扫描上限 {MaxScriptBytes} B，未读取。",
                });
                return;
            }

            bytes = File.ReadAllBytes(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Failures.Add(new RenpyScriptFailure { Source = displayPath, Reason = "读取 .rpy 失败：" + RenpySupport.OneLine(ex.Message) });
            return;
        }

        var text = DecodeText(bytes);
        if (string.IsNullOrWhiteSpace(text))
        {
            Failures.Add(new RenpyScriptFailure { Source = displayPath, Reason = "文件为空或不是可解码文本，未扫描。" });
            return;
        }

        TextScripts.Add(new RenpyTextScriptSource { DisplayPath = displayPath, Text = text });
    }

    /// <summary>读取并解析一个松散 .rpyc（只保留菜单文本）。</summary>
    private void ReadLooseMenuScript(string gameDirectory, string relative)
    {
        var displayPath = "game/" + relative;
        var fullPath = Path.Combine(gameDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
        byte[] bytes;
        try
        {
            var length = new FileInfo(fullPath).Length;
            if (length > MaxScriptBytes)
            {
                Failures.Add(new RenpyScriptFailure
                {
                    Source = displayPath,
                    Reason = $"编译脚本体积 {length} B 超过静态扫描上限 {MaxScriptBytes} B，未解析。",
                });
                return;
            }

            bytes = File.ReadAllBytes(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Failures.Add(new RenpyScriptFailure { Source = displayPath, Reason = "读取 .rpyc 失败：" + RenpySupport.OneLine(ex.Message) });
            return;
        }

        AddMenuScript(displayPath, bytes);
    }

    /// <summary>打开一个 RPA 归档，读取其中的 .rpy 文本与 .rpyc 菜单文本（键位/screen 定义在字节码里，读不到）。</summary>
    private void ReadArchive(string gameDirectory, RenpyRpaInfo info, ref long budget)
    {
        var displayPath = "game/" + info.Name;
        var fullPath = Path.Combine(gameDirectory, info.Name.Replace('/', Path.DirectorySeparatorChar));

        RpaArchive archive;
        try
        {
            archive = RpaArchive.Open(fullPath);
        }
        catch (Exception ex) when (ex is RpaArchiveException or IOException or UnauthorizedAccessException)
        {
            Failures.Add(new RenpyScriptFailure
            {
                Source = displayPath,
                Reason = "无法解析 RPA 归档索引：" + RenpySupport.OneLine(ex.Message),
            });
            return;
        }

        try
        {
            var scan = new RenpyArchiveScan
            {
                DisplayPath = displayPath,
                Version = archive.Version,
                EntryCount = archive.Files.Count,
            };

            var textEntries = new List<RpaFileEntry>();
            var menuEntries = new List<RpaFileEntry>();
            foreach (var entry in archive.Files)
            {
                if (entry.Name.EndsWith(".rpy", StringComparison.OrdinalIgnoreCase))
                {
                    textEntries.Add(entry);
                }
                else if (entry.Name.EndsWith(".rpyc", StringComparison.OrdinalIgnoreCase))
                {
                    menuEntries.Add(entry);
                }
            }

            scan.RpycCount = menuEntries.Count;

            foreach (var entry in textEntries)
            {
                if (budget <= 0 || scan.ScriptsRead >= MaxArchivedScriptsRead)
                {
                    scan.Truncated = true;
                    break;
                }

                if (!TryReadArchiveEntry(archive, entry, displayPath, out var bytes))
                {
                    continue;
                }

                budget -= bytes.Length;
                scan.ScriptsRead++;
                TextScripts.Add(new RenpyTextScriptSource
                {
                    DisplayPath = displayPath + "!" + entry.Name,
                    Text = DecodeText(bytes),
                });
            }

            foreach (var entry in menuEntries)
            {
                if (budget <= 0 || scan.ScriptsRead >= MaxArchivedScriptsRead)
                {
                    scan.Truncated = true;
                    break;
                }

                if (!TryReadArchiveEntry(archive, entry, displayPath, out var bytes))
                {
                    continue;
                }

                budget -= bytes.Length;
                scan.ScriptsRead++;
                scan.RpycRead++;

                scan.ExtractedMenuItems += AddMenuScript(displayPath + "!" + entry.Name, bytes);
            }

            Archives.Add(scan);
        }
        finally
        {
            archive.Dispose();
        }
    }

    private bool TryReadArchiveEntry(RpaArchive archive, RpaFileEntry entry, string archiveDisplayPath, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (entry.Length > MaxScriptBytes)
        {
            Failures.Add(new RenpyScriptFailure
            {
                Source = archiveDisplayPath + "!" + entry.Name,
                Reason = $"归档条目体积 {entry.Length} B 超过静态扫描上限 {MaxScriptBytes} B，未读取。",
            });
            return false;
        }

        try
        {
            bytes = archive.ReadFile(entry);
            return true;
        }
        catch (RpaArchiveException ex)
        {
            Failures.Add(new RenpyScriptFailure
            {
                Source = archiveDisplayPath + "!" + entry.Name,
                Reason = "读取归档条目失败：" + RenpySupport.OneLine(ex.Message),
            });
            return false;
        }
    }

    /// <summary>解析 .rpyc 字节码；成功时把菜单文本加入清单并返回条目数，失败时记录失败原因并返回 0。</summary>
    private int AddMenuScript(string displayPath, byte[] bytes)
    {
        RenpyScriptText text;
        try
        {
            text = RenpyTextExtractor.Extract(bytes);
        }
        catch (RenpyExtractionException ex)
        {
            Failures.Add(new RenpyScriptFailure
            {
                Source = displayPath,
                Reason = "解析 .rpyc 失败：" + RenpySupport.OneLine(ex.Message),
            });
            return 0;
        }

        if (text.Menus.Count > 0)
        {
            MenuScripts.Add(new RenpyMenuScriptSource
            {
                DisplayPath = displayPath,
                Menus = text.Menus,
                SayCount = text.SayCount,
            });
        }

        return text.Menus.Count;
    }

    private static string DecodeText(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    private static string ScriptStem(string relative)
    {
        var extension = Path.GetExtension(relative);
        return extension.Length == 0 ? relative : relative[..^extension.Length];
    }

    /// <summary>
    /// 枚举 game/ 下的松散 .rpy / .rpyc（相对路径，'/' 分隔）。目录深度与排除规则与
    /// <see cref="RenpyInspector"/> 保持一致（cache/saves/.git 跳过，另外跳过 a11y 覆盖层）。
    /// </summary>
    private static (List<string> Rpy, List<string> Rpyc) EnumerateLooseScripts(
        string gameDirectory,
        HashSet<string> overlays)
    {
        var rpy = new List<string>();
        var rpyc = new List<string>();
        if (!Directory.Exists(gameDirectory))
        {
            return (rpy, rpyc);
        }

        Walk(gameDirectory, string.Empty, 0);
        rpy.Sort(StringComparer.OrdinalIgnoreCase);
        rpyc.Sort(StringComparer.OrdinalIgnoreCase);
        return (rpy, rpyc);

        void Walk(string directory, string relative, int depth)
        {
            if (depth > 3)
            {
                return;
            }

            IEnumerable<string> files;
            IEnumerable<string> directories;
            try
            {
                files = Directory.EnumerateFiles(directory).ToList();
                directories = Directory.EnumerateDirectories(directory).ToList();
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }
            catch (IOException)
            {
                return;
            }

            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                var path = relative.Length == 0 ? name : relative + "/" + name;
                if (name.EndsWith(".rpy", StringComparison.OrdinalIgnoreCase))
                {
                    rpy.Add(path);
                }
                else if (name.EndsWith(".rpyc", StringComparison.OrdinalIgnoreCase))
                {
                    rpyc.Add(path);
                }
            }

            foreach (var child in directories)
            {
                var name = Path.GetFileName(child);
                if (name.Equals("cache", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("saves", StringComparison.OrdinalIgnoreCase)
                    || name.Equals(".git", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // 覆盖层只出现在 game/ 顶层（facts.OverlayDirectories 的语义）；顶层之外不会误排除。
                if (relative.Length == 0 && overlays.Contains(name))
                {
                    continue;
                }

                Walk(child, relative.Length == 0 ? name : relative + "/" + name, depth + 1);
            }
        }
    }
}

/// <summary>一份可读的 .rpy 文本脚本。</summary>
internal sealed class RenpyTextScriptSource
{
    public string DisplayPath { get; init; } = string.Empty;

    public string Text { get; init; } = string.Empty;
}

/// <summary>从 .rpyc 字节码里提取出的菜单文本（只保留菜单项，不含 screen 结构）。</summary>
internal sealed class RenpyMenuScriptSource
{
    public string DisplayPath { get; init; } = string.Empty;

    public IReadOnlyList<string> Menus { get; init; } = Array.Empty<string>();

    public int SayCount { get; init; }
}

/// <summary>一个已打开 RPA 归档的只读统计。</summary>
internal sealed class RenpyArchiveScan
{
    public string DisplayPath { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public int EntryCount { get; init; }

    /// <summary>归档内 .rpyc 条目总数（不一定全部解析，见 <see cref="RpycRead"/>）。</summary>
    public int RpycCount { get; set; }

    /// <summary>实际解析的 .rpyc 条目数。</summary>
    public int RpycRead { get; set; }

    /// <summary>实际读取的脚本条目数（.rpy + .rpyc）。</summary>
    public int ScriptsRead { get; set; }

    /// <summary>从 .rpyc 提取出的菜单项文本条数。</summary>
    public int ExtractedMenuItems { get; set; }

    /// <summary>是否因上限提前停止读取。</summary>
    public bool Truncated { get; set; }
}

/// <summary>一个读不到的脚本来源及原因。</summary>
internal sealed class RenpyScriptFailure
{
    public string Source { get; init; } = string.Empty;

    public string Reason { get; init; } = string.Empty;
}

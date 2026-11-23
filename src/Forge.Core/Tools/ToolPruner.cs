namespace GalA11yForge.Core.Tools;

public enum ToolPruneAction
{
    Keep = 0,
    Delete = 1,
}

public sealed record ToolPruneItem(ToolCacheEntry Entry, ToolPruneAction Action, string Reason);

/// <summary>prune 的调研结果：默认只报告，不删。</summary>
public sealed record ToolPrunePlan(
    IReadOnlyList<ToolPruneItem> Items,
    IReadOnlyList<string> TempDirectories,
    long TempBytes,
    IReadOnlyList<string> Warnings)
{
    public long DeletableBytes => Items
        .Where(static item => item.Action == ToolPruneAction.Delete)
        .Sum(static item => item.Entry.Intact ? item.Entry.SizeBytes : 0);

    public int DeleteCount => Items.Count(static item => item.Action == ToolPruneAction.Delete);
}

public sealed record ToolPruneResult(
    int DeletedEntries,
    long DeletedBytes,
    int DeletedTempDirectories,
    long DeletedTempBytes,
    IReadOnlyList<string> Failures,
    IReadOnlyList<string> Warnings);

/// <summary>
/// 清理由工作区引用决定的缓存垃圾：
/// 只删“没有任何 tools.json 引用”的缓存版本；随包工具永远不删；临时目录只在 --apply 时清。
/// </summary>
public static class ToolPruner
{
    public static ToolPrunePlan Plan(ToolCache cache, ToolReferenceIndex references)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(references);
        var items = new List<ToolPruneItem>();
        foreach (var entry in cache.List())
        {
            if (entry.Kind == ToolKind.Bundled)
            {
                items.Add(new ToolPruneItem(entry, ToolPruneAction.Keep, "随包工具不走缓存，保留"));
                continue;
            }

            if (!entry.Intact)
            {
                items.Add(new ToolPruneItem(entry, ToolPruneAction.Delete, "工具本体已丢失（只剩元数据）"));
                continue;
            }

            if (references.IsReferenced(entry))
            {
                items.Add(new ToolPruneItem(entry, ToolPruneAction.Keep, "被工作区 tools.json 引用"));
                continue;
            }

            items.Add(new ToolPruneItem(entry, ToolPruneAction.Delete, "没有被任何工作区 tools.json 引用"));
        }

        var tempDirectories = cache.ListTempDirectories();
        var tempBytes = tempDirectories.Sum(static directory => ToolHashing.ComputeSize(directory));

        var warnings = new List<string>(cache.Warnings);
        warnings.AddRange(references.Warnings);
        return new ToolPrunePlan(items, tempDirectories, tempBytes, warnings);
    }

    /// <summary>真正删除。删除前重新确认条目仍在缓存根内，防止元数据把路径带偏。</summary>
    public static ToolPruneResult Apply(ToolCache cache, ToolPrunePlan plan)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(plan);
        var failures = new List<string>();
        var deletedEntries = 0;
        var deletedBytes = 0L;

        foreach (var item in plan.Items)
        {
            if (item.Action != ToolPruneAction.Delete)
            {
                continue;
            }

            var entryDirectory = Path.GetFullPath(item.Entry.EntryDirectory);
            if (!IsUnder(cache.Root, entryDirectory))
            {
                failures.Add($"拒绝删除缓存根之外的目录：{entryDirectory}");
                continue;
            }

            try
            {
                var bytes = item.Entry.Intact ? ToolHashing.ComputeSize(entryDirectory) : 0;
                Directory.Delete(entryDirectory, recursive: true);
                RemoveEmptyParents(entryDirectory, Path.GetFullPath(cache.Root));
                deletedEntries++;
                deletedBytes += bytes;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add($"删不掉：{entryDirectory}（{ex.Message}）");
            }
        }

        var tempBytesBefore = plan.TempDirectories.Sum(static directory => ToolHashing.ComputeSize(directory));
        var (deletedTemp, _) = cache.CleanTemp();
        if (deletedTemp < plan.TempDirectories.Count)
        {
            foreach (var warning in cache.Warnings)
            {
                failures.Add(warning);
            }
        }

        return new ToolPruneResult(
            deletedEntries,
            deletedBytes,
            deletedTemp,
            tempBytesBefore,
            failures,
            plan.Warnings);
    }

    private static void RemoveEmptyParents(string directory, string root)
    {
        var current = Path.GetDirectoryName(directory);
        while (current is not null && IsUnder(root, current) && !PathsEqual(current, root))
        {
            try
            {
                if (Directory.EnumerateFileSystemEntries(current).Any())
                {
                    return;
                }

                Directory.Delete(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            current = Path.GetDirectoryName(current);
        }
    }

    private static bool PathsEqual(string left, string right)
        => string.Equals(
            Path.TrimEndingDirectorySeparator(left),
            Path.TrimEndingDirectorySeparator(right),
            StringComparison.OrdinalIgnoreCase);

    private static bool IsUnder(string root, string path)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var normalizedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return string.Equals(normalizedRoot, normalizedPath, StringComparison.OrdinalIgnoreCase)
            || normalizedPath.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}

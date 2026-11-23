using System.Text.Json;
using GalA11yForge.Core.Tools;

namespace GalA11yForge.Core.Tests;

/// <summary>
/// 缓存与清理：同一 sha256 只存一份；prune 默认只报告，--apply 才删；
/// 删之前必须确认目录在缓存根之内（不能误删工作区或随包文件）。
/// </summary>
public sealed class ToolCachePruneTests
{
    [Fact]
    public void WriteEntry_RoundTripsAndDedupesBySha256()
    {
        using var temp = new TempFolder();
        var cache = new ToolCache(Path.Combine(temp.Root, "cache"));
        var sha = new string('a', 64);
        var payload = Path.Combine(cache.EntryDirectory("tool", "1.0.0", sha), ToolCache.PayloadDirectoryName);
        Directory.CreateDirectory(payload);
        File.WriteAllText(Path.Combine(payload, "tool.bin"), "payload");

        var entry = cache.WriteEntry("tool", "1.0.0", sha, 7, 9, ToolKind.AutoDownload, "payload", "https://example.invalid/tool.zip", extracted: true);

        Assert.True(entry.Intact);
        Assert.Equal(Path.GetFullPath(cache.EntryDirectory("tool", "1.0.0", sha)), entry.EntryDirectory);
        Assert.True(File.Exists(Path.Combine(entry.ToolPath, "tool.bin")));
        Assert.Equal(sha, Assert.Single(cache.List()).Sha256);
        Assert.Equal(entry.EntryDirectory, cache.FindBest("tool", "1.0.0")!.EntryDirectory);
        Assert.Equal(entry.EntryDirectory, cache.FindBySha256(sha)!.EntryDirectory);
        Assert.True(File.Exists(Path.Combine(entry.EntryDirectory, ToolCache.MetadataFileName)));
    }

    [Fact]
    public void Prune_KeepsReferencedAndBundled_DeletesOnlyUnreferenced()
    {
        using var temp = new TempFolder();
        var cache = new ToolCache(Path.Combine(temp.Root, "cache"));
        var referenced = CreateEntry(cache, "referenced", "1.0.0", 'a', ToolKind.AutoDownload);
        var unreferenced = CreateEntry(cache, "unreferenced", "2.0.0", 'b', ToolKind.AutoDownload);
        var bundled = CreateEntry(cache, "bundled", "3.0.0", 'c', ToolKind.Bundled);
        var workspaceRoot = Path.Combine(temp.Root, "workspace");
        var gameRoot = Path.Combine(workspaceRoot, "games", "game1");
        ToolReferenceWriter.Record(gameRoot, "referenced", referenced.Sha256, referenced.ToolPath, "1.0.0");
        var references = ToolReferenceIndex.Load(workspaceRoot);

        var plan = ToolPruner.Plan(cache, references);

        Assert.Contains(plan.Items, item => item.Entry.Id == "referenced" && item.Action == ToolPruneAction.Keep);
        Assert.Contains(plan.Items, item => item.Entry.Id == "bundled" && item.Action == ToolPruneAction.Keep);
        Assert.Contains(plan.Items, item => item.Entry.Id == "unreferenced" && item.Action == ToolPruneAction.Delete);
        Assert.Equal(1, plan.DeleteCount);
        Assert.True(plan.DeletableBytes > 0);

        var result = ToolPruner.Apply(cache, plan);

        Assert.Equal(1, result.DeletedEntries);
        Assert.True(result.DeletedBytes > 0);
        Assert.Empty(result.Failures);
        Assert.False(Directory.Exists(unreferenced.EntryDirectory));
        Assert.True(Directory.Exists(referenced.EntryDirectory));
        Assert.True(Directory.Exists(bundled.EntryDirectory));
    }

    [Fact]
    public void Prune_TempDirectories_AreReportedAndCleaned()
    {
        using var temp = new TempFolder();
        var cache = new ToolCache(Path.Combine(temp.Root, "cache"));
        var tempDirectory = cache.CreateTempDirectory("download");
        var payload = Path.Combine(tempDirectory, "payload");
        Directory.CreateDirectory(payload);
        File.WriteAllText(Path.Combine(payload, "leftover.bin"), new string('x', 100));
        var references = ToolReferenceIndex.Load(Path.Combine(temp.Root, "empty-workspace"));

        var plan = ToolPruner.Plan(cache, references);

        Assert.Contains(tempDirectory, plan.TempDirectories);
        Assert.True(plan.TempBytes > 0);

        var result = ToolPruner.Apply(cache, plan);

        Assert.False(Directory.Exists(tempDirectory));
        Assert.Equal(1, result.DeletedTempDirectories);
        Assert.True(result.DeletedTempBytes > 0);
    }

    [Fact]
    public void Prune_MarksBrokenEntriesForDeletion()
    {
        using var temp = new TempFolder();
        var cache = new ToolCache(Path.Combine(temp.Root, "cache"));
        var broken = CreateEntry(cache, "broken", "1.0.0", 'd', ToolKind.AutoDownload);
        Directory.Delete(Path.Combine(broken.EntryDirectory, ToolCache.PayloadDirectoryName), recursive: true);

        var plan = ToolPruner.Plan(cache, ToolReferenceIndex.Load(Path.Combine(temp.Root, "ws")));

        var item = Assert.Single(plan.Items);
        Assert.Equal(ToolPruneAction.Delete, item.Action);
        Assert.Equal(1, plan.DeleteCount);
    }

    [Fact]
    public void ReferenceIndex_ToleratesBrokenWorkspaceJson()
    {
        using var temp = new TempFolder();
        var games = Path.Combine(temp.Root, "games");
        Directory.CreateDirectory(Path.Combine(games, "broken"));
        File.WriteAllText(Path.Combine(games, "broken", "tools.json"), "{ not json");
        Directory.CreateDirectory(Path.Combine(games, "ok"));
        File.WriteAllText(
            Path.Combine(games, "ok", "tools.json"),
            """{"schemaVersion":1,"tools":[{"id":"tool","sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","cachePath":"C:\\cache\\tool"}]}""");

        var index = ToolReferenceIndex.Load(temp.Root);

        Assert.Single(index.References);
        Assert.NotEmpty(index.Warnings);
        Assert.Contains(index.Warnings, warning => warning.Contains("tools.json", StringComparison.Ordinal));
    }

    [Fact]
    public void ReferenceWriter_MergesById_AndRefusesToOverwriteBrokenFile()
    {
        using var temp = new TempFolder();
        var workspaceRoot = Path.Combine(temp.Root, "ws");
        var first = ToolReferenceWriter.Record(workspaceRoot, "alpha", new string('a', 64), "C:\\cache\\alpha", "1.0.0");
        ToolReferenceWriter.Record(workspaceRoot, "beta", new string('b', 64), "C:\\cache\\beta", "2.0.0");
        ToolReferenceWriter.Record(workspaceRoot, "alpha", new string('c', 64), "C:\\cache\\alpha2", "1.1.0");

        using var document = JsonDocument.Parse(File.ReadAllText(first));
        var tools = document.RootElement.GetProperty("tools");
        Assert.Equal(2, tools.GetArrayLength());
        var alpha = tools.EnumerateArray().Single(item => item.GetProperty("id").GetString() == "alpha");
        Assert.Equal(new string('c', 64), alpha.GetProperty("sha256").GetString());

        var brokenRoot = Path.Combine(temp.Root, "broken-ws");
        Directory.CreateDirectory(brokenRoot);
        var brokenPath = Path.Combine(brokenRoot, "tools.json");
        File.WriteAllText(brokenPath, "{ not json");

        Assert.Throws<InvalidOperationException>(() => ToolReferenceWriter.Record(brokenRoot, "alpha", null, null, null));
        Assert.Equal("{ not json", File.ReadAllText(brokenPath));
    }

    private static ToolCacheEntry CreateEntry(ToolCache cache, string id, string version, char shaCharacter, ToolKind kind)
    {
        var sha = new string(shaCharacter, 64);
        var payload = Path.Combine(cache.EntryDirectory(id, version, sha), ToolCache.PayloadDirectoryName);
        Directory.CreateDirectory(payload);
        File.WriteAllText(Path.Combine(payload, "tool.bin"), new string(shaCharacter, 16));
        return cache.WriteEntry(id, version, sha, 16, 16, kind, "payload", "https://example.invalid/tool.zip", extracted: true);
    }
}

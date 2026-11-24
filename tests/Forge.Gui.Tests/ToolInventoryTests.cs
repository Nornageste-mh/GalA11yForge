using GalA11yForge.Gui.Core;

namespace Forge.Gui.Tests;

/// <summary>
/// 0.2.90：工具清单解析（<c>forge tools list --json</c> → 工具表格）。
/// 真实 CLI 0.2.89 把 tools 放在顶层；需求方描述的信封形状是 data.tools；两种都要认。
/// </summary>
public sealed class ToolInventoryTests
{
    // 真实 CLI 输出是单行 JSON（一条 stdout 行一条信封）；这里保持单行，避免测到多行解析。
    private const string RealCliShapeJson = """{"ok":true,"command":"tools","subcommand":"list","manifest":"C:\\repo\\tools\\tools-manifest.json","cacheRoot":"C:\\Users\\user\\AppData\\Local\\GalA11yForge\\cache\\tools","workspace":"C:\\Users\\user\\AppData\\Local\\GalA11yForge","total":3,"found":3,"tools":[{"id":"bepinex5","displayName":"BepInEx 5","kind":"bundled","status":"ready","statusText":"已就绪","version":"5.4.23.5","path":"C:\\repo\\tools\\bepinex\\BepInEx_win_x64_5.4.23.5.zip","source":"随包 app/tools","sizeBytes":639118,"sizeLabel":"624.1 KB","license":"LGPL-2.1","purpose":"BepInEx 5 加载器","installCommand":null,"detail":"校验通过","probes":[]},{"id":"ghidra","displayName":"Ghidra","kind":"auto-download","status":"needs-download","statusText":"需下载","version":"12.0.4","path":null,"source":null,"sizeBytes":0,"sizeLabel":"0 B","license":"Apache-2.0","purpose":"反编译分析","installCommand":"forge tools install ghidra --yes","detail":null,"probes":[]},{"id":"jdk","displayName":"JDK","kind":"discover-only","status":"missing","statusText":"缺失","version":null,"path":null,"source":null,"sizeBytes":0,"sizeLabel":"0 B","license":null,"purpose":"运行 Ghidra","installCommand":null,"detail":"只在系统里查","probes":["java","JAVA_HOME"]}]}""";

    [Fact]
    public void Parse_ReadsTopLevelTools_FromRealCliShape()
    {
        var parsed = ToolInventoryParser.Parse(RealCliShapeJson);

        Assert.True(parsed.Succeeded);
        var inventory = parsed.Inventory!;
        Assert.True(inventory.Ok);
        Assert.Equal(3, inventory.Tools.Count);
        Assert.Equal("C:\\repo\\tools\\tools-manifest.json", inventory.ManifestPath);
        Assert.Equal(3, inventory.Total);
        Assert.Equal(3, inventory.Found);

        var bepinex = inventory.Tools[0];
        Assert.Equal("bepinex5", bepinex.Id);
        Assert.Equal("BepInEx 5", bepinex.DisplayName);
        Assert.Equal(ToolKind.Bundled, bepinex.Kind);
        Assert.Equal(ToolReadiness.Ready, bepinex.Readiness);
        Assert.Equal("5.4.23.5", bepinex.Version);
        Assert.Equal("624.1 KB", bepinex.DisplaySize);
        Assert.Equal("随包", bepinex.KindLabel);

        var ghidra = inventory.Tools[1];
        Assert.Equal(ToolKind.AutoDownload, ghidra.Kind);
        Assert.Equal(ToolReadiness.NeedsDownload, ghidra.Readiness);
        Assert.Equal("可下载", ghidra.KindLabel);
        Assert.Equal("需下载", ghidra.StatusText);
        Assert.Equal("forge tools install ghidra --yes", ghidra.InstallCommand);

        var jdk = inventory.Tools[2];
        Assert.Equal(ToolKind.DiscoverOnly, jdk.Kind);
        Assert.Equal(ToolReadiness.Missing, jdk.Readiness);
        Assert.False(jdk.CanInstall);
        Assert.Equal(2, jdk.Probes.Count);
    }

    [Fact]
    public void Parse_ReadsDataToolsEnvelope()
    {
        const string json = """
            {"ok":true,"data":{"tools":[{"id":"dotnet","displayName":".NET","kind":"discover-only","status":"ready","statusText":"已就绪","version":"8.0.404","path":"D:\\dotnet","sizeBytes":0,"sizeLabel":"0 B"}]}}
            """;

        var parsed = ToolInventoryParser.Parse(json);

        Assert.True(parsed.Succeeded);
        var inventory = parsed.Inventory!;
        Assert.Single(inventory.Tools);
        Assert.Equal("dotnet", inventory.Tools[0].Id);
        Assert.Equal(ToolReadiness.Ready, inventory.Tools[0].Readiness);
        Assert.Equal(1, inventory.ReadyCount);
    }

    [Fact]
    public void Parse_CountsReadinessAndBuildsSummary()
    {
        var inventory = ToolInventoryParser.Parse(RealCliShapeJson).Inventory!;

        Assert.Equal(1, inventory.ReadyCount);
        Assert.Equal(1, inventory.NeedsDownloadCount);
        Assert.Equal(1, inventory.MissingCount);
        Assert.Equal(0, inventory.VersionMismatchCount);
        Assert.Equal(2, inventory.NotReadyCount);
        Assert.True(inventory.HasTools);

        var summary = inventory.SummaryText;
        Assert.Contains("共 3 个工具", summary);
        Assert.Contains("1 个就绪", summary);
        Assert.Contains("1 个需下载", summary);
        Assert.Contains("1 个缺失", summary);
        Assert.Contains("缓存目录", summary);
    }

    [Fact]
    public void Parse_EmptyOrGarbageOutput_ReturnsReadableError()
    {
        var empty = ToolInventoryParser.Parse(string.Empty);
        Assert.False(empty.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(empty.Error));

        var garbage = ToolInventoryParser.Parse("这不是 JSON");
        Assert.False(garbage.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(garbage.Error));

        var noTools = ToolInventoryParser.Parse("""{"ok":true,"command":"tools"}""");
        Assert.False(noTools.Succeeded);
        Assert.Contains("tools", noTools.Error);

        var failed = ToolInventoryParser.Parse("""{"ok":false,"command":"tools","code":"E_TOOL_INSTALL","message":"清单读取失败","suggestion":"检查 tools 目录"}""");
        Assert.False(failed.Succeeded);
        Assert.Contains("清单读取失败", failed.Error);
        Assert.Contains("检查 tools 目录", failed.Error);
    }

    [Fact]
    public void Parse_SkipsRowsWithoutId_AndFallsBackToUnknownStatus()
    {
        const string json = """
            {"ok":true,"tools":[{"displayName":"没有 id 的行","status":"ready"},{"id":"weird","kind":"mystery","status":"some-new-state"}]}
            """;

        var parsed = ToolInventoryParser.Parse(json);

        Assert.True(parsed.Succeeded);
        var inventory = parsed.Inventory!;
        Assert.Single(inventory.Tools);
        Assert.Equal("weird", inventory.Tools[0].Id);
        Assert.Equal(ToolKind.Unknown, inventory.Tools[0].Kind);
        Assert.Equal(ToolReadiness.Unknown, inventory.Tools[0].Readiness);
        Assert.Equal("未知", inventory.Tools[0].StatusText);
    }

    [Fact]
    public void ReadinessFrom_OldCliReportsVersionMismatchOnlyInDetail()
    {
        Assert.Equal(ToolReadiness.VersionMismatch, ToolVocabulary.ReadinessFrom("missing", "已安装版本 1.0，版本不符"));
        Assert.Equal(ToolReadiness.VersionMismatch, ToolVocabulary.ReadinessFrom("version-mismatch", null));
        Assert.Equal(ToolReadiness.NeedsDownload, ToolVocabulary.ReadinessFrom("需要下载", null));
        Assert.Equal(ToolReadiness.Ready, ToolVocabulary.ReadinessFrom("OK", null));
    }

    [Fact]
    public void SizeFormatter_IsScreenReaderFriendly()
    {
        Assert.Equal("0 B", ToolSizeFormatter.Format(0));
        Assert.Equal("512 B", ToolSizeFormatter.Format(512));
        Assert.Equal("1 KB", ToolSizeFormatter.Format(1024));
        Assert.Equal("624.1 KB", ToolSizeFormatter.Format(639118));
        Assert.Equal("32.7 MB", ToolSizeFormatter.Format(34_300_000));
    }
}

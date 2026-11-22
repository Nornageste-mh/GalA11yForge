using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Tuning;

namespace GalA11yForge.Core.Tests;

public sealed class TuningStoreTests
{
    private const string FullTuningJson = """
        {
          "schemaVersion": 1,
          "mainHook": { "target": "DialogueManager::ShowText" },
          "dropPoints": ["pp-002"],
          "addHooks": [
            {
              "target": "Game.Text:SetText",
              "signature": "System.Void Game.Text:SetText(System.String text)",
              "description": "读对话"
            }
          ]
        }
        """;

    [Fact]
    public void Load_ReturnsNull_WhenFileMissing()
    {
        using var folder = new TempFolder();
        var path = Path.Combine(folder.Root, "games", "sample-game", "tuning.json");

        var result = TuningStore.Load(path);

        Assert.True(result.Ok);
        Assert.Null(result.Value);
    }

    [Fact]
    public void LoadForSlug_ReadsGamesSlugPath()
    {
        using var folder = new TempFolder();
        folder.File(Path.Combine("games", "sample-game", "tuning.json"), FullTuningJson);

        var result = TuningStore.LoadForSlug(folder.Root, "sample-game");

        Assert.True(result.Ok);
        var document = Assert.IsType<TuningDocument>(result.Value);
        Assert.Equal(1, document.SchemaVersion);
        Assert.Equal("DialogueManager::ShowText", document.MainHook!.Target);
        Assert.Equal(new[] { "pp-002" }, document.DropPoints);
        var hook = Assert.Single(document.AddHooks);
        Assert.Equal("Game.Text:SetText", hook.Target);
        Assert.Equal("System.Void Game.Text:SetText(System.String text)", hook.Signature);
        Assert.Equal("读对话", hook.Description);
    }

    [Fact]
    public void LoadForSlug_UsesFileNameConstant()
    {
        Assert.Equal("tuning.json", TuningStore.FileName);
        Assert.Equal(
            Path.Combine(@"C:\workspace", "games", "sample-game", "tuning.json"),
            TuningStore.DescribePath(@"C:\workspace", "sample-game"));
    }

    [Fact]
    public void LoadForSlug_RejectsInvalidSlug()
    {
        using var folder = new TempFolder();

        var result = TuningStore.LoadForSlug(folder.Root, "../escape");

        Assert.False(result.Ok);
        Assert.Equal("E_ARG_INVALID", result.Error!.Code);
        Assert.Contains("slug", result.Error.Message);
        Assert.NotNull(result.Error.Suggestion);
    }

    [Fact]
    public void LoadForSlug_RejectsBlankWorkspaceRoot()
    {
        var result = TuningStore.LoadForSlug("   ", "sample-game");

        Assert.False(result.Ok);
        Assert.Equal("E_ARG_INVALID", result.Error!.Code);
        Assert.Contains("工作区", result.Error.Message);
    }

    [Fact]
    public void Load_RejectsBlankPath()
    {
        var result = TuningStore.Load(" ");

        Assert.False(result.Ok);
        Assert.Equal("E_ARG_INVALID", result.Error!.Code);
    }

    [Fact]
    public void Load_RejectsEmptyFile()
    {
        using var folder = new TempFolder();
        var path = folder.File("tuning.json", string.Empty);

        var result = TuningStore.Load(path);

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("空文件", result.Error.Message);
        Assert.Contains(path, result.Error.Message);
    }

    [Fact]
    public void Load_RejectsInvalidJson()
    {
        using var folder = new TempFolder();
        var path = folder.File("tuning.json", "{ \"schemaVersion\": 1,");

        var result = TuningStore.Load(path);

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("不是合法 JSON", result.Error.Message);
    }

    [Fact]
    public void Load_RejectsNullJsonDocument()
    {
        using var folder = new TempFolder();
        var path = folder.File("tuning.json", "null");

        var result = TuningStore.Load(path);

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("不是 JSON 对象", result.Error.Message);
    }

    [Fact]
    public void Load_RejectsUnsupportedSchemaVersion()
    {
        using var folder = new TempFolder();
        var path = folder.File("tuning.json", "{\"schemaVersion\":2}");

        var result = TuningStore.Load(path);

        Assert.False(result.Ok);
        Assert.Equal("E_PROFILE_INVALID", result.Error!.Code);
        Assert.Contains("schemaVersion", result.Error.Message);
        Assert.Contains("2", result.Error.Message);
        Assert.Contains(path, result.Error.Message);
        Assert.NotNull(result.Error.Suggestion);
    }

    [Fact]
    public void Load_NormalizesExplicitNullLists()
    {
        using var folder = new TempFolder();
        var path = folder.File(
            "tuning.json",
            "{\"schemaVersion\":1,\"mainHook\":null,\"dropPoints\":null,\"addHooks\":null}");

        var result = TuningStore.Load(path);

        Assert.True(result.Ok);
        var document = result.Value!;
        Assert.Null(document.MainHook);
        Assert.Empty(document.DropPoints);
        Assert.Empty(document.AddHooks);
    }

    [Fact]
    public void Load_SerializesDocumentsWithCamelCaseKeys()
    {
        using var folder = new TempFolder();
        var path = folder.File("tuning.json", FullTuningJson);
        var result = TuningStore.Load(path);
        Assert.True(result.Ok);

        var json = ForgeJson.Serialize(result.Value!);

        Assert.Contains("\"schemaVersion\"", json);
        Assert.Contains("\"mainHook\"", json);
        Assert.Contains("\"dropPoints\"", json);
        Assert.Contains("\"addHooks\"", json);
        Assert.Contains("\"target\"", json);
        Assert.Contains("\"signature\"", json);
        Assert.DoesNotContain("\"SchemaVersion\"", json);
    }
}

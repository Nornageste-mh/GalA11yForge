namespace GalA11yForge.Core.Tools;

/// <summary>
/// 用户配置 tools.json 的读取结果。<see cref="Warning"/> 非空时调用方必须显示出来
/// （配置坏了要让人知道，不能悄悄当没配）。
/// </summary>
public sealed record ToolUserConfigResult(
    IReadOnlyDictionary<string, string?> Paths,
    string ConfigPath,
    string? Warning);

/// <summary>
/// 用户手工指定的工具位置：%LOCALAPPDATA%\GalA11yForge\tools.json。
/// 格式：{"schemaVersion":1,"tools":{"ghidra":"D:\\ghidra_12.1.4_PUBLIC"}}。
/// 只读；不存在就是“没配”，不算错误。
/// </summary>
public static class ToolUserConfig
{
    public const string FileName = "tools.json";

    public const string EnvironmentVariable = "FORGE_TOOLS_CONFIG";

    public static string DefaultPath
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GalA11yForge",
            FileName);

    public static string DefaultConfigPath()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
        return string.IsNullOrWhiteSpace(fromEnvironment)
            ? DefaultPath
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(fromEnvironment));
    }

    public static ToolUserConfigResult Load(string? path = null)
    {
        var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(
            string.IsNullOrWhiteSpace(path) ? DefaultConfigPath() : path!));
        var empty = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(full))
        {
            return new ToolUserConfigResult(empty, full, null);
        }

        try
        {
            var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
            {
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            };
            var document = System.Text.Json.JsonSerializer.Deserialize<Document>(File.ReadAllText(full), options);
            if (document?.Tools is null)
            {
                return new ToolUserConfigResult(empty, full, $"用户配置 {full} 里没有 tools 字段，已忽略。");
            }

            var paths = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in document.Tools)
            {
                paths[pair.Key] = string.IsNullOrWhiteSpace(pair.Value)
                    ? null
                    : Environment.ExpandEnvironmentVariables(pair.Value);
            }

            return new ToolUserConfigResult(paths, full, null);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            return new ToolUserConfigResult(empty, full, $"用户配置读取失败（已忽略）：{full}（{ex.Message}）");
        }
    }

    private sealed class Document
    {
        public int SchemaVersion { get; set; } = 1;

        public Dictionary<string, string?>? Tools { get; set; }
    }
}

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace GalA11yForge.Cli.Mcp;

/// <summary>MCP 层统一的 JSON 序列化设置：camelCase、中文不转义、null 字段省略。</summary>
internal static class McpJson
{
    public static readonly JsonSerializerOptions Compact = Create(indented: false);

    public static readonly JsonSerializerOptions Indented = Create(indented: true);

    private static JsonSerializerOptions Create(bool indented) => new(JsonSerializerDefaults.Web)
    {
        WriteIndented = indented,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        // 显式给反射 resolver：JsonNode.ToJsonString(options) 在 options 被标记只读后需要它。
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    public static string Serialize(JsonNode? node, bool indented = false) =>
        node is null ? "null" : node.ToJsonString(indented ? Indented : Compact);

    public static JsonNode? Parse(string text) => JsonNode.Parse(text);

    public static JsonObject? TryParseObject(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static JsonNode? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>安全读取字符串属性：类型不对时返回 null，而不是抛异常。</summary>
    public static string? String(JsonNode? node, string property)
    {
        var value = node?[property];
        return value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var text) ? text : null;
    }

    public static bool? Bool(JsonNode? node, string property)
    {
        var value = node?[property];
        return value is JsonValue jsonValue && jsonValue.TryGetValue<bool>(out var flag) ? flag : null;
    }

    public static double? Double(JsonNode? node, string property)
    {
        var value = node?[property];
        if (value is not JsonValue jsonValue)
        {
            return null;
        }

        if (jsonValue.TryGetValue<double>(out var number))
        {
            return number;
        }

        return jsonValue.TryGetValue<int>(out var integer) ? integer : null;
    }

    public static int? Int(JsonNode? node, string property)
    {
        var value = node?[property];
        return value is JsonValue jsonValue && jsonValue.TryGetValue<int>(out var number) ? number : null;
    }
}

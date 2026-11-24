using System.Text.Json.Nodes;

namespace GalA11yForge.Cli.Mcp;

/// <summary>拼 MCP inputSchema（JSON Schema 子集）的小工具。</summary>
internal static class McpSchema
{
    public static JsonObject String(string description, params string[] allowedValues)
    {
        var schema = new JsonObject
        {
            ["type"] = "string",
            ["description"] = description,
        };
        if (allowedValues.Length > 0)
        {
            schema["enum"] = ArrayOf(allowedValues);
        }

        return schema;
    }

    public static JsonObject Integer(string description, int? minimum = null, int? maximum = null)
    {
        var schema = new JsonObject
        {
            ["type"] = "integer",
            ["description"] = description,
        };
        if (minimum is not null)
        {
            schema["minimum"] = minimum.Value;
        }

        if (maximum is not null)
        {
            schema["maximum"] = maximum.Value;
        }

        return schema;
    }

    public static JsonObject Number(string description, double? minimum = null, double? maximum = null)
    {
        var schema = new JsonObject
        {
            ["type"] = "number",
            ["description"] = description,
        };
        if (minimum is not null)
        {
            schema["minimum"] = minimum.Value;
        }

        if (maximum is not null)
        {
            schema["maximum"] = maximum.Value;
        }

        return schema;
    }

    public static JsonObject Boolean(string description, bool? defaultValue = null)
    {
        var schema = new JsonObject
        {
            ["type"] = "boolean",
            ["description"] = description,
        };
        if (defaultValue is not null)
        {
            schema["default"] = defaultValue.Value;
        }

        return schema;
    }

    public static JsonObject StringArray(string description, int? minItems = null, int? maxItems = null)
    {
        var schema = new JsonObject
        {
            ["type"] = "array",
            ["description"] = description,
            ["items"] = new JsonObject { ["type"] = "string" },
        };
        if (minItems is not null)
        {
            schema["minItems"] = minItems.Value;
        }

        if (maxItems is not null)
        {
            schema["maxItems"] = maxItems.Value;
        }

        return schema;
    }

    public static JsonObject ObjectArray(string description, int? minItems = null, int? maxItems = null, JsonObject? items = null)
    {
        var schema = new JsonObject
        {
            ["type"] = "array",
            ["description"] = description,
            ["items"] = items?.DeepClone() ?? new JsonObject { ["type"] = "object" },
        };
        if (minItems is not null)
        {
            schema["minItems"] = minItems.Value;
        }

        if (maxItems is not null)
        {
            schema["maxItems"] = maxItems.Value;
        }

        return schema;
    }

    public static JsonObject Object(string description, JsonObject? properties = null)
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["description"] = description,
        };
        if (properties is not null)
        {
            schema["properties"] = properties;
        }

        return schema;
    }

    /// <summary>多个可接受形状（例如 mainHook 既可以是字符串也可以是对象）。</summary>
    public static JsonObject Any(string description, params JsonObject[] options)
    {
        var list = new JsonArray();
        foreach (var option in options)
        {
            list.Add(option.DeepClone());
        }

        return new JsonObject
        {
            ["description"] = description,
            ["anyOf"] = list,
        };
    }

    public static JsonArray ArrayOf(params string[] values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add(value);
        }

        return array;
    }
}

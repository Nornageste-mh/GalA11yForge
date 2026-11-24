using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GalA11yForge.Core.Results;

namespace GalA11yForge.Cli.Mcp;

/// <summary>
/// tools/call 的 arguments 校验与取值。未知参数直接报错，
/// 避免模型传了参数却被静默忽略（“自由但可预期”）。
/// </summary>
internal sealed class McpToolArguments
{
    private static readonly HashSet<string> ForbiddenExtraArgs = new(StringComparer.OrdinalIgnoreCase)
    {
        "--game", "--workspace", "--out", "--json", "--port", "--token", "--help", "--version", "-h", "-v",
    };

    private readonly McpToolDefinition _definition;

    public McpToolArguments(McpToolDefinition definition, JsonObject? arguments)
    {
        _definition = definition;
        Raw = arguments ?? new JsonObject();
        EnsureKnownKeys();
    }

    public JsonObject Raw { get; }

    public string ToolName => _definition.Name;

    public bool Has(string name) => Raw.ContainsKey(name) && Raw[name] is not null;

    public JsonNode? Node(string name) => Raw.TryGetPropertyValue(name, out var node) ? node : null;

    public string? OptionalString(string name)
    {
        var node = Node(name);
        if (node is null)
        {
            return null;
        }

        if (node is not JsonValue value || !value.TryGetValue<string>(out var text))
        {
            throw Invalid(name, "字符串");
        }

        return text;
    }

    public string RequiredString(string name, string suggestion)
    {
        var text = OptionalString(name);
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new McpToolException(ForgeErrorCodes.ArgumentInvalid, $"参数 {name} 是必填的。", suggestion);
        }

        return text.Trim();
    }

    public bool? OptionalBool(string name)
    {
        var node = Node(name);
        if (node is null)
        {
            return null;
        }

        if (node is not JsonValue value || !value.TryGetValue<bool>(out var flag))
        {
            throw Invalid(name, "布尔值（true/false）");
        }

        return flag;
    }

    public int? OptionalInt(string name, int? minimum = null, int? maximum = null)
    {
        var node = Node(name);
        if (node is null)
        {
            return null;
        }

        if (node is not JsonValue value || !value.TryGetValue<int>(out var number))
        {
            throw Invalid(name, "整数");
        }

        if ((minimum is not null && number < minimum) || (maximum is not null && number > maximum))
        {
            throw OutOfRange(name, minimum, maximum);
        }

        return number;
    }

    public double? OptionalDouble(string name, double? minimum = null, double? maximum = null)
    {
        var node = Node(name);
        if (node is null)
        {
            return null;
        }

        if (node is not JsonValue value)
        {
            throw Invalid(name, "数字");
        }

        double number;
        if (!value.TryGetValue<double>(out var asDouble))
        {
            if (!value.TryGetValue<int>(out var asInt))
            {
                throw Invalid(name, "数字");
            }

            number = asInt;
        }
        else
        {
            number = asDouble;
        }

        if ((minimum is not null && number < minimum) || (maximum is not null && number > maximum))
        {
            throw OutOfRange(name, minimum, maximum);
        }

        return number;
    }

    public List<string>? OptionalStringArray(string name, int? maxItems = null)
    {
        var node = Node(name);
        if (node is null)
        {
            return null;
        }

        if (node is not JsonArray array)
        {
            throw Invalid(name, "字符串数组");
        }

        if (maxItems is not null && array.Count > maxItems)
        {
            throw new McpToolException(
                ForgeErrorCodes.ArgumentInvalid,
                $"参数 {name} 最多 {maxItems} 项（实际 {array.Count} 项）。",
                "拆成多次调用，或减少条目。");
        }

        var result = new List<string>(array.Count);
        foreach (var item in array)
        {
            if (item is not JsonValue value || !value.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
            {
                throw Invalid(name, "非空字符串组成的数组");
            }

            result.Add(text.Trim());
        }

        return result;
    }

    public List<JsonObject>? OptionalObjectArray(string name, int? maxItems = null)
    {
        var node = Node(name);
        if (node is null)
        {
            return null;
        }

        if (node is not JsonArray array)
        {
            throw Invalid(name, "对象数组");
        }

        if (maxItems is not null && array.Count > maxItems)
        {
            throw new McpToolException(
                ForgeErrorCodes.ArgumentInvalid,
                $"参数 {name} 最多 {maxItems} 项（实际 {array.Count} 项）。",
                "拆成多次调用，或减少条目。");
        }

        var result = new List<JsonObject>(array.Count);
        foreach (var item in array)
        {
            if (item is not JsonObject obj)
            {
                throw Invalid(name, "对象数组（每一项都是 JSON 对象）");
            }

            result.Add(obj);
        }

        return result;
    }

    public JsonObject? OptionalObject(string name)
    {
        var node = Node(name);
        if (node is null)
        {
            return null;
        }

        if (node is not JsonObject obj)
        {
            throw Invalid(name, "JSON 对象");
        }

        return obj;
    }

    /// <summary>extraArgs：只允许以 - 开头的额外 CLI 开关；不允许覆盖 MCP 统一管理的参数。</summary>
    public IReadOnlyList<string> BuildExtraArgs()
    {
        var extra = OptionalStringArray("extraArgs", maxItems: 32) ?? new List<string>();
        foreach (var arg in extra)
        {
            if (!arg.StartsWith('-'))
            {
                throw new McpToolException(
                    ForgeErrorCodes.ArgumentInvalid,
                    $"extraArgs 里只接受命令行开关（以 - 开头）：{arg}",
                    "例如 \"--advanced\"，或成对的 [\"--option\", \"il2cpp.dumpPath=D:\\\\dump.cs\"]。");
            }

            var equals = arg.IndexOf('=');
            var name = equals > 0 ? arg[..equals] : arg;
            if (ForbiddenExtraArgs.Contains(name))
            {
                throw new McpToolException(
                    ForgeErrorCodes.ArgumentInvalid,
                    $"extraArgs 不允许覆盖 {name}：workspace/game/--json 由 MCP 统一管理。",
                    "把 workspace、game 直接填在工具参数里；凭据不要放 extraArgs。");
            }
        }

        return extra;
    }

    private void EnsureKnownKeys()
    {
        if (_definition.InputSchema["properties"] is not JsonObject properties)
        {
            return;
        }

        foreach (var (key, _) in Raw)
        {
            if (!properties.ContainsKey(key))
            {
                throw new McpToolException(
                    ForgeErrorCodes.ArgumentInvalid,
                    $"工具 {_definition.Name} 不认识参数 {key}。",
                    $"可用参数：{string.Join("、", properties.Select(p => p.Key))}。");
            }
        }
    }

    private McpToolException Invalid(string name, string expected) =>
        new(ForgeErrorCodes.ArgumentInvalid, $"参数 {name} 必须是{expected}。", $"查看 tools/list 里 {_definition.Name} 的 inputSchema。");

    private McpToolException OutOfRange(string name, int? minimum, int? maximum) =>
        new(
            ForgeErrorCodes.ArgumentInvalid,
            $"参数 {name} 超出范围（允许 {minimum?.ToString() ?? "-∞"}～{maximum?.ToString() ?? "+∞"}）。",
            $"查看 tools/list 里 {_definition.Name} 的 inputSchema。");

    private McpToolException OutOfRange(string name, double? minimum, double? maximum) =>
        new(
            ForgeErrorCodes.ArgumentInvalid,
            $"参数 {name} 超出范围（允许 {minimum?.ToString(CultureInfo.InvariantCulture) ?? "-∞"}～{maximum?.ToString(CultureInfo.InvariantCulture) ?? "+∞"}）。",
            $"查看 tools/list 里 {_definition.Name} 的 inputSchema。");
}

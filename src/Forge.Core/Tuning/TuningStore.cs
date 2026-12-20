using System.Text.Json;
using System.Text.Json.Nodes;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Core.Tuning;

/// <summary>
/// tuning.json 的读取（v1）。路径约定：&lt;workspace&gt;/games/&lt;slug&gt;/tuning.json。
/// 文件不存在时返回 Ok(null)，表示“不需要微调”，调用方照常使用默认方案。
/// </summary>
public static class TuningStore
{
    public const string FileName = "tuning.json";

    private const string MinimalExample =
        "{\"schemaVersion\":1,\"mainHook\":{\"pointId\":\"hook-001\"}}"
        + "（hook-001 要换成 plan.json 的 patchPoints[].id 里真实存在的 id；"
        + "需要增删钩子时再加 dropPoints/addHooks，完整写法见 docs/18 使用指南）";

    /// <summary>读取 &lt;workspaceRoot&gt;/games/&lt;slug&gt;/tuning.json；不存在返回 Ok(null)。</summary>
    public static ForgeResult<TuningDocument?> LoadForSlug(string workspaceRoot, string slug)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot))
        {
            return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                "工作区根目录不能为空，无法定位 tuning.json。",
                "用 --workspace 指定工作区，或去掉该参数使用默认工作区。"));
        }

        if (!PathSafety.IsValidSlug(slug))
        {
            return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                $"非法的游戏 slug “{slug}”，无法定位 tuning.json。",
                "slug 只允许小写字母、数字、点、下划线和连字符（例如 sample-game）。"));
        }

        return Load(Path.Combine(workspaceRoot, "games", slug, FileName));
    }

    /// <summary>读取指定路径的 tuning.json；不存在返回 Ok(null)。</summary>
    public static ForgeResult<TuningDocument?> Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                "tuning.json 路径不能为空。",
                "传入 <workspace>/games/<slug>/tuning.json 的完整路径。"));
        }

        try
        {
            if (!File.Exists(path))
            {
                return ForgeResult<TuningDocument?>.Success(null);
            }

            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
            {
                return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                    ForgeErrorCodes.ProfileInvalid,
                    $"tuning.json 是空文件：{path}。",
                    $"删除该文件使用默认方案，或写入最小示例：{MinimalExample}"));
            }

            // 先按 JSON 节点校验形状：这样“JSON 合法但字段类型错”不会被误报成“JSON 语法错误”，
            // 也能把错误定位到具体字段、给出中文说明。
            JsonNode? parsed;
            try
            {
                parsed = JsonNode.Parse(json);
            }
            catch (JsonException ex)
            {
                var location = ex.LineNumber is long line
                    ? $"（第 {line + 1} 行，第 {(ex.BytePositionInLine ?? 0) + 1} 列）"
                    : string.Empty;
                return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                    ForgeErrorCodes.ProfileInvalid,
                    $"tuning.json 不是合法 JSON：{path}{location}。",
                    $"检查括号、逗号、引号是否配对；最小示例：{MinimalExample}"));
            }

            if (parsed is not JsonObject root)
            {
                return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                    ForgeErrorCodes.ProfileInvalid,
                    $"tuning.json 不是 JSON 对象：{path}（顶层必须是 JSON 对象）。",
                    $"最小示例：{MinimalExample}"));
            }

            // mainHook 允许两种写法：对象 {"pointId":"hook-001"}，或字符串 "hook-001"（等价 pointId）。
            if (root.TryGetPropertyValue("mainHook", out var mainHookNode) && mainHookNode is not null)
            {
                switch (mainHookNode.GetValueKind())
                {
                    case JsonValueKind.Object:
                        break;
                    case JsonValueKind.String when mainHookNode is JsonValue value
                        && value.TryGetValue<string>(out var pointId):
                        root["mainHook"] = new JsonObject { ["pointId"] = pointId };
                        break;
                    default:
                        return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                            ForgeErrorCodes.ProfileInvalid,
                            $"tuning.json 的 mainHook 类型不正确（{path}）：必须是对象或字符串，实际是 {mainHookNode.GetValueKind()}。",
                            "写成 {\"mainHook\":{\"pointId\":\"hook-001\"}} 或 {\"mainHook\":\"hook-001\"}；"
                            + "hook-001 要换成 plan.json 里真实存在的补丁点 id（patchPoints[].id），不要写分析里不存在的占位 id。"));
                }
            }

            // A2/A4：顶层 maxHooks / allowMissingHook 必须是正确类型；JSON 合法但类型错也要定位到字段，
            // 而不是等反序列化抛一句看不懂的 "字段类型不正确"。
            if (root.TryGetPropertyValue("maxHooks", out var maxHooksNode) && maxHooksNode is not null)
            {
                if (maxHooksNode is not JsonValue maxHooksValue
                    || !maxHooksValue.TryGetValue<int>(out var maxHooks))
                {
                    return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                        ForgeErrorCodes.ProfileInvalid,
                        $"tuning.json 的 maxHooks 必须是整数（1..32）：{path}，实际是 {maxHooksNode.GetValueKind()}。",
                        "写成 {\"maxHooks\":8}；它决定最多生成多少个朗读钩子，默认 6。"));
                }

                if (maxHooks < PlanGenerationSettings.MinMaxHooks || maxHooks > PlanGenerationSettings.MaxMaxHooks)
                {
                    return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                        ForgeErrorCodes.ProfileInvalid,
                        $"tuning.json 的 maxHooks 超出范围：{path}（当前 {maxHooks}，只允许 1..32）。",
                        "写成 1..32 之间的整数（例如 {\"maxHooks\":8}）；默认 6。"));
                }
            }

            if (root.TryGetPropertyValue("allowMissingHook", out var allowMissingNode) && allowMissingNode is not null)
            {
                if (allowMissingNode is not JsonValue allowMissingValue
                    || !allowMissingValue.TryGetValue<bool>(out _))
                {
                    return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                        ForgeErrorCodes.ProfileInvalid,
                        $"tuning.json 的 allowMissingHook 必须是布尔值：{path}，实际是 {allowMissingNode.GetValueKind()}。",
                        "写成 {\"allowMissingHook\":true}（等价于每个子命令都传 --allow-missing-hook）。"));
                }
            }

            if (root.TryGetPropertyValue("extraReferences", out var extraReferencesNode) && extraReferencesNode is not null)
            {
                if (extraReferencesNode is not JsonArray extraReferencesArray)
                {
                    return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                        ForgeErrorCodes.ProfileInvalid,
                        $"tuning.json 的 extraReferences 必须是字符串数组：{path}，实际是 {extraReferencesNode.GetValueKind()}。",
                        "写成 {\"extraReferences\":[\"Unity.TextMeshPro.dll\",\"UnityEngine.UI.dll\"]}；"
                        + "这些 DLL 从游戏的 BepInEx/interop 目录解析，只在生成工程 csproj 里加 Reference。"));
                }

                for (var i = 0; i < extraReferencesArray.Count; i++)
                {
                    if (extraReferencesArray[i] is not JsonValue referenceValue
                        || !referenceValue.TryGetValue<string>(out var reference)
                        || string.IsNullOrWhiteSpace(reference))
                    {
                        return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                            ForgeErrorCodes.ProfileInvalid,
                            $"tuning.json 的 extraReferences[{i}] 必须是非空字符串：{path}。",
                            "写成 {\"extraReferences\":[\"Unity.TextMeshPro.dll\"]}；不要写空串或 null。"));
                    }
                }
            }

            if (root.TryGetPropertyValue("dropPoints", out var dropNode) && dropNode is not null)
            {
                if (dropNode is not JsonArray dropArray)
                {
                    return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                        ForgeErrorCodes.ProfileInvalid,
                        $"tuning.json 的 dropPoints 必须是字符串数组：{path}。",
                        "写成 {\"dropPoints\":[\"hook-002\"]}；id 从 plan.json 的 patchPoints[].id 里取。"));
                }

                for (var i = 0; i < dropArray.Count; i++)
                {
                    if (dropArray[i] is not JsonValue dropValue
                        || !dropValue.TryGetValue<string>(out _))
                    {
                        return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                            ForgeErrorCodes.ProfileInvalid,
                            $"tuning.json 的 dropPoints[{i}] 必须是字符串：{path}。",
                            "写成 {\"dropPoints\":[\"hook-002\"]}；如果只是想关掉某个补丁点，把它的 id 写进数组。"));
                    }
                }
            }

            if (root.TryGetPropertyValue("addHooks", out var addNode) && addNode is not null)
            {
                if (addNode is not JsonArray addArray)
                {
                    return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                        ForgeErrorCodes.ProfileInvalid,
                        $"tuning.json 的 addHooks 必须是数组：{path}。",
                        "写成 {\"addHooks\":[{\"target\":\"Type:Method\",\"signature\":\"System.Void Type:Method(...)\"}]}；"
                        + "target/signature 从 plan.json 的补丁点或 analyze 证据里照抄。"));
                }

                for (var i = 0; i < addArray.Count; i++)
                {
                    if (addArray[i] is not JsonObject hookObject)
                    {
                        return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                            ForgeErrorCodes.ProfileInvalid,
                            $"tuning.json 的 addHooks[{i}] 必须是对象：{path}。",
                            "写成 {\"target\":\"Type:Method\",\"signature\":\"System.Void Type:Method(...)\"}。"));
                    }

                    foreach (var required in new[] { "target", "signature" })
                    {
                        if (hookObject.TryGetPropertyValue(required, out var fieldNode)
                            && fieldNode is not null
                            && (fieldNode is not JsonValue fieldValue
                                || !fieldValue.TryGetValue<string>(out _)))
                        {
                            return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                                ForgeErrorCodes.ProfileInvalid,
                                $"tuning.json 的 addHooks[{i}].{required} 必须是字符串：{path}。",
                                $"写成 {{\"addHooks\":[{{\"target\":\"Type:Method\",\"signature\":\"System.Void Type:Method(...)\"}}]}}；"
                                + "target 和 signature 都要从 plan.json/analyze 证据照抄。"));
                        }
                    }
                }
            }

            TuningDocument? document;
            try
            {
                document = ForgeJson.Deserialize<TuningDocument>(root.ToJsonString());
            }
            catch (JsonException ex)
            {
                var field = string.IsNullOrWhiteSpace(ex.Path) ? "（未知字段）" : ex.Path;
                return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                    ForgeErrorCodes.ProfileInvalid,
                    $"tuning.json 字段类型不正确（{path}）：字段 {field} 的值类型不对。",
                    $"对照 docs/18 的 tuning 示例检查该字段；最小示例：{MinimalExample}"));
            }

            if (document is null)
            {
                return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                    ForgeErrorCodes.ProfileInvalid,
                    $"tuning.json 不是 JSON 对象：{path}。",
                    $"删除该文件使用默认方案，或写入最小示例：{MinimalExample}"));
            }

            // JSON 里显式写 null 时反序列化会覆盖初始化器，这里归一化，后续校验只看内容。
            if (document.DropPoints is null)
            {
                document.DropPoints = new List<string>();
            }

            if (document.AddHooks is null)
            {
                document.AddHooks = new List<TuningHook>();
            }

            if (document.ExtraReferences is null)
            {
                document.ExtraReferences = new List<string>();
            }
            else
            {
                document.ExtraReferences = document.ExtraReferences
                    .Where(reference => !string.IsNullOrWhiteSpace(reference))
                    .Select(reference => reference.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            if (document.SchemaVersion != 1)
            {
                return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                    ForgeErrorCodes.ProfileInvalid,
                    $"不支持的 tuning.json schemaVersion：{document.SchemaVersion}（文件：{path}）。",
                    $"当前只支持 schemaVersion=1；例如 {{\"schemaVersion\":1}}。"));
            }

            return ForgeResult<TuningDocument?>.Success(document);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                ForgeErrorCodes.Io,
                $"读取 tuning.json 失败：{path}：{ex.Message}",
                "检查文件权限后重试。"));
        }
        catch (JsonException ex)
        {
            return ForgeResult<TuningDocument?>.Failure(ForgeError.Create(
                ForgeErrorCodes.ProfileInvalid,
                $"tuning.json 不是合法 JSON：{path}：{ex.Message}",
                $"修正 JSON 语法（检查括号、逗号、引号）；最小示例：{MinimalExample}"));
        }
    }

    /// <summary>原子写入 &lt;workspaceRoot&gt;/games/&lt;slug&gt;/tuning.json，写入前先校验格式与范围。</summary>
    public static ForgeResult<string> SaveForSlug(string workspaceRoot, string slug, TuningDocument document)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot))
        {
            return ForgeResult<string>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                "工作区根目录不能为空，无法保存 tuning.json。",
                "用 --workspace 指定工作区，或去掉该参数使用默认工作区。"));
        }

        if (!PathSafety.IsValidSlug(slug))
        {
            return ForgeResult<string>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                $"非法的游戏 slug “{slug}”，无法保存 tuning.json。",
                "slug 只允许小写字母、数字、点、下划线和连字符。"));
        }

        var path = Path.Combine(workspaceRoot, "games", slug, FileName);
        return Save(path, document);
    }

    /// <summary>原子写入指定路径的 tuning.json，并立即用 Load 复核，确保不会写出损坏配置。</summary>
    public static ForgeResult<string> Save(string path, TuningDocument document)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return ForgeResult<string>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                "tuning.json 路径不能为空。",
                "传入 <workspace>/games/<slug>/tuning.json 的完整路径。"));
        }

        if (document is null)
        {
            return ForgeResult<string>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                "微调配置对象为空。",
                "提供有效的 TuningDocument（schemaVersion=1）。"));
        }

        if (document.SchemaVersion != 1)
        {
            return ForgeResult<string>.Failure(ForgeError.Create(
                ForgeErrorCodes.ProfileInvalid,
                $"不支持的 tuning.json schemaVersion：{document.SchemaVersion}。",
                "当前只支持 schemaVersion=1。"));
        }

        if (document.MaxHooks is int maxHooks
            && (maxHooks < PlanGenerationSettings.MinMaxHooks || maxHooks > PlanGenerationSettings.MaxMaxHooks))
        {
            return ForgeResult<string>.Failure(ForgeError.Create(
                ForgeErrorCodes.ProfileInvalid,
                $"maxHooks 超出范围：{maxHooks}（只允许 {PlanGenerationSettings.MinMaxHooks}..{PlanGenerationSettings.MaxMaxHooks}）。",
                "改成 1..32 之间的整数，或留空使用默认值 6。"));
        }

        try
        {
            var fullPath = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = ForgeJson.Serialize(document);
            var tmp = fullPath + ".tmp";
            File.WriteAllText(tmp, json);

            // 落盘前先走一遍完整 Load 校验，保证不会把无效文件覆盖到正式路径。
            var check = Load(tmp);
            if (!check.Ok)
            {
                try
                {
                    File.Delete(tmp);
                }
                catch (IOException)
                {
                    // 清理临时文件失败不影响返回校验错误。
                }

                return ForgeResult<string>.Failure(check.Error!);
            }

            File.Move(tmp, fullPath, overwrite: true);
            return ForgeResult<string>.Success(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ForgeResult<string>.Failure(ForgeError.Create(
                ForgeErrorCodes.Io,
                $"保存 tuning.json 失败：{ex.Message}",
                "检查工作区路径与目录权限后重试。"));
        }
    }

    /// <summary>删除 &lt;workspaceRoot&gt;/games/&lt;slug&gt;/tuning.json（恢复默认方案）；不存在时视为成功。</summary>
    public static ForgeResult<bool> DeleteForSlug(string workspaceRoot, string slug)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) || !PathSafety.IsValidSlug(slug))
        {
            return ForgeResult<bool>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                "工作区或 slug 无效，无法重置 tuning.json。",
                "检查 --workspace 与 --game。"));
        }

        var path = Path.Combine(workspaceRoot, "games", slug, FileName);
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                return ForgeResult<bool>.Success(true);
            }

            return ForgeResult<bool>.Success(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ForgeResult<bool>.Failure(ForgeError.Create(
                ForgeErrorCodes.Io,
                $"删除 tuning.json 失败：{ex.Message}",
                "检查文件是否被其他程序占用后重试。"));
        }
    }

    /// <summary>绝对路径格式的来源路径，仅用于错误消息与日志展示。</summary>
    public static string DescribePath(string workspaceRoot, string slug)
        => string.IsNullOrWhiteSpace(workspaceRoot)
            ? $"{FileName}"
            : Path.Combine(workspaceRoot, "games", slug ?? string.Empty, FileName);
}

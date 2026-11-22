using System.Text.Json;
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
        "{\"schemaVersion\":1,\"mainHook\":{\"pointId\":\"pp-001\"},"
        + "\"dropPoints\":[\"pp-002\"],"
        + "\"addHooks\":[{\"target\":\"Game.Text:SetText\","
        + "\"signature\":\"System.Void Game.Text:SetText(System.String text)\"}]}";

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

            var document = ForgeJson.Deserialize<TuningDocument>(json);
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

    /// <summary>绝对路径格式的来源路径，仅用于错误消息与日志展示。</summary>
    public static string DescribePath(string workspaceRoot, string slug)
        => string.IsNullOrWhiteSpace(workspaceRoot)
            ? $"{FileName}"
            : Path.Combine(workspaceRoot, "games", slug ?? string.Empty, FileName);
}

using GalA11yForge.Core.Results;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Cli.Mcp;

/// <summary>
/// 路径安全闸门：workspace/game 必须是绝对路径且不含 <c>..</c> 段；
/// 写盘只能落在工作区 <c>games/&lt;slug&gt;/</c> 内，绝不写游戏目录。
/// </summary>
internal static class McpPathGuard
{
    public static string ResolveAbsolute(string? raw, string label)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new McpToolException(
                ForgeErrorCodes.ArgumentInvalid,
                $"{label} 不能为空。",
                $"传绝对路径，例如 {Example(label)}。");
        }

        var value = raw.Trim();
        if (HasParentSegment(value))
        {
            throw new McpToolException(
                ForgeErrorCodes.ArgumentInvalid,
                $"{label} 不允许包含 .. 路径段：{value}",
                "请传规范化的绝对路径（不能借 .. 跳出工作区/游戏目录）。");
        }

        if (!Path.IsPathFullyQualified(value))
        {
            throw new McpToolException(
                ForgeErrorCodes.ArgumentInvalid,
                $"{label} 必须是绝对路径：{value}",
                $"例如 {Example(label)}。");
        }

        return Path.GetFullPath(value);
    }

    public static string ResolveWorkspace(string? raw) => ResolveAbsolute(raw, "workspace");

    public static string ResolveGame(string? raw) => ResolveAbsolute(raw, "game");

    public static bool IsUnder(string root, string path) => PathSafety.IsUnder(root, path);

    /// <summary>校验 slug 并返回 <c>&lt;workspace&gt;/games/&lt;slug&gt;</c>（保证在工作区内）。</summary>
    public static string GameRoot(string workspace, string slug)
    {
        if (!PathSafety.IsValidSlug(slug))
        {
            throw new McpToolException(
                ForgeErrorCodes.ArgumentInvalid,
                $"非法的 slug：{slug}",
                "slug 只允许小写字母、数字、点、下划线、短横线，例如 my-game。");
        }

        var gameRoot = Path.GetFullPath(Path.Combine(workspace, "games", slug));
        EnsureWritable(workspace, gameRoot, "games/<slug>");
        if (!IsUnder(workspace, gameRoot))
        {
            throw new McpToolException(
                ForgeErrorCodes.PathUnsafe,
                "拒绝写工作区之外的路径。",
                "tuning.json 只能写在工作区 games/<slug>/ 内。");
        }

        return gameRoot;
    }

    /// <summary>把 Core 的 PathSafety 异常翻译成工具层错误；返回规范化后的路径。</summary>
    public static string EnsureWritable(string workspace, string path, string label)
    {
        try
        {
            PathSafety.EnsureWriteAllowed(workspace, path);
        }
        catch (ForgePathException ex)
        {
            throw new McpToolException(
                ex.Error.Code,
                $"{label} 不在允许写入的范围内：{ex.Error.Message}",
                ex.Error.Suggestion ?? "只能写工作区内的路径。");
        }

        return path;
    }

    private static bool HasParentSegment(string path) =>
        path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => segment == "..");

    private static string Example(string label) => label switch
    {
        "game" => @"D:\Games\MyGame",
        "workspace" => @"C:\Users\Public\GalA11yForge",
        _ => @"C:\Users\Public\GalA11yForge",
    };
}

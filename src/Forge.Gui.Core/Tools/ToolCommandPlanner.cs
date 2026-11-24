namespace GalA11yForge.Gui.Core;

/// <summary>一条要交给 <c>forge.exe</c> 的工具相关命令（参数已拆好，便于测试与排错）。</summary>
public sealed record ToolCommand
{
    public required string CommandLine { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();

    /// <summary>给人看的完整命令，例如 <c>forge tools install ghidra --yes</c>。</summary>
    public string Describe => Arguments.Count == 0
        ? CommandLine
        : CommandLine + " " + string.Join(' ', Arguments);
}

/// <summary>
/// 工具页按钮 → 命令行 的纯逻辑拼装。参数顺序与 CLI 的用法保持一致：
/// <c>tools list --json</c>、<c>tools install &lt;id&gt; --yes</c>、<c>tools prune --json --apply</c>、
/// <c>tools selfcheck [&lt;id&gt;] --json</c>。
/// </summary>
public static class ToolCommandPlanner
{
    public const string ForgeFileName = "forge";

    /// <summary>刷新工具表格：<c>forge tools list --json</c>。</summary>
    public static ToolCommand List() => new()
    {
        CommandLine = ForgeFileName,
        Arguments = new[] { "tools", "list", "--json" },
    };

    /// <summary>
    /// 安装/下载：<c>forge tools install &lt;id&gt; --yes</c>。
    /// 「仅探测」类工具（JDK、.NET 运行时等）不能由 forge 下载，返回 null 让界面提示原因。
    /// </summary>
    public static ToolCommand? Install(ToolEntry? tool)
    {
        if (tool is null || !tool.CanInstall || string.IsNullOrWhiteSpace(tool.Id))
        {
            return null;
        }

        return Install(tool.Id);
    }

    public static ToolCommand Install(string? toolId)
    {
        if (string.IsNullOrWhiteSpace(toolId))
        {
            throw new ArgumentException("安装工具必须给出工具 id。", nameof(toolId));
        }

        return new ToolCommand
        {
            CommandLine = ForgeFileName,
            Arguments = new[] { "tools", "install", toolId!.Trim(), "--yes" },
        };
    }

    /// <summary>缓存只读检查：<c>forge tools prune --json</c>（不删任何东西，用于确认对话框里报预期可删除量）。</summary>
    public static ToolCommand Prune() => new()
    {
        CommandLine = ForgeFileName,
        Arguments = new[] { "tools", "prune", "--json" },
    };

    /// <summary>清理缓存：<c>forge tools prune --json --apply</c>。</summary>
    public static ToolCommand PruneApply() => new()
    {
        CommandLine = ForgeFileName,
        Arguments = new[] { "tools", "prune", "--json", "--apply" },
    };

    /// <summary>自检选中工具：<c>forge tools selfcheck &lt;id&gt; --json</c>。</summary>
    public static ToolCommand? Selfcheck(ToolEntry? tool)
    {
        if (tool is null || string.IsNullOrWhiteSpace(tool.Id))
        {
            return null;
        }

        return Selfcheck(tool.Id);
    }

    public static ToolCommand Selfcheck(string? toolId)
    {
        if (string.IsNullOrWhiteSpace(toolId))
        {
            throw new ArgumentException("自检必须给出工具 id。", nameof(toolId));
        }

        return new ToolCommand
        {
            CommandLine = ForgeFileName,
            Arguments = new[] { "tools", "selfcheck", toolId!.Trim(), "--json" },
        };
    }

    /// <summary>自检全部工具：<c>forge tools selfcheck --json</c>（不指定 id 时 CLI 检查整张清单）。</summary>
    public static ToolCommand SelfcheckAll() => new()
    {
        CommandLine = ForgeFileName,
        Arguments = new[] { "tools", "selfcheck", "--json" },
    };
}

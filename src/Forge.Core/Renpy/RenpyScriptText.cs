namespace GalA11yForge.Core.Renpy;

/// <summary>
/// 解析 Ren'Py .rpyc 脚本文件失败时抛出的错误。消息包含失败位置与原因。
/// </summary>
public sealed class RenpyExtractionException : Exception
{
    public RenpyExtractionException(string message)
        : base(message)
    {
    }

    public RenpyExtractionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// 一次 Ren'Py 静态文本提取的结果：对话文本、菜单项文本与解析告警。
/// 只保存文本本身，不包含脚本结构，便于后续朗读/导出。
/// </summary>
public sealed class RenpyScriptText
{
    internal RenpyScriptText(
        IReadOnlyList<string> says,
        IReadOnlyList<string> menus,
        IReadOnlyList<string> warnings,
        int protocol,
        bool legacy,
        IReadOnlyList<int> slots,
        int menuNodeCount)
    {
        Says = says;
        Menus = menus;
        Warnings = warnings;
        Protocol = protocol;
        Legacy = legacy;
        Slots = slots;
        MenuNodeCount = menuNodeCount;
    }

    /// <summary>按脚本顺序提取到的对话文本（Say 节点的 <c>what</c> 字段）。</summary>
    public IReadOnlyList<string> Says { get; }

    /// <summary>菜单项文本（Menu 节点 items 中第一项为文本的标签）。</summary>
    public IReadOnlyList<string> Menus { get; }

    /// <summary>解析过程中的非致命告警（如尾部多余字节、跳过的非文本节点）。</summary>
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>slot 1 的 pickle 协议版本；未声明时为 0。</summary>
    public int Protocol { get; }

    /// <summary>该 .rpyc 是否为无 RPC2 容器的旧格式（整个文件即为 zlib+pickle）。</summary>
    public bool Legacy { get; }

    /// <summary>RPC2 容器中包含的 slot 编号（升序）；旧格式固定为 [1]。</summary>
    public IReadOnlyList<int> Slots { get; }

    /// <summary>发现的 Menu 节点数（菜单节点可能包含多个菜单项）。</summary>
    public int MenuNodeCount { get; }

    /// <summary>对话文本条数。</summary>
    public int SayCount => Says.Count;

    /// <summary>菜单项文本条数。</summary>
    public int MenuItemCount => Menus.Count;
}

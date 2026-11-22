using System.Text;

namespace GalA11yForge.Gui.Core;

/// <summary>
/// 状态行/播报文案的纯函数集合：不依赖 UI，方便单测，也保证「开始、完成、失败、被禁用原因、已取消」
/// 这些关键时刻都有固定说法——盲人用户只靠耳朵判断刚才那一下到底发生了什么。
/// 文案要求：一句中文口语，先说结论再给下一步，不放 JSON、不堆函数名。
/// </summary>
public static class NarrationMessages
{
    /// <summary>界面就绪：forge.exe 有没有找到、游戏目录要不要先填、启动参数有什么问题。</summary>
    public static string Ready(bool forgeExeFound, bool hasGamePath, IReadOnlyList<string>? problems = null)
    {
        var builder = new StringBuilder("界面已就绪。");
        builder.Append(forgeExeFound
            ? "命令工具已找到。"
            : "没找到 forge.exe，请用 Alt+4 指定路径。");

        if (!hasGamePath)
        {
            builder.Append("先按 Alt+1 填写游戏目录。");
        }

        if (problems is { Count: > 0 })
        {
            foreach (var problem in problems)
            {
                if (!string.IsNullOrWhiteSpace(problem))
                {
                    builder.Append(problem);
                }
            }
        }

        return builder.ToString();
    }

    /// <summary>开始执行：单步念「开始：识别引擎。」，多步念「开始第 2 步（共 4 步）：分析文本。」。</summary>
    public static string CommandStarted(string title, int step, int total)
        => total > 1
            ? $"开始第 {step} 步（共 {total} 步）：{title}。"
            : $"开始：{title}。";

    /// <summary>命令被拦下（没选目录、没找到 forge.exe、目录不存在……）。原因必须念出来，不能静默。</summary>
    public static string CommandBlocked(string title, string reason)
        => $"{title}现在不能执行：{reason}";

    /// <summary>忙时又按了别的命令。</summary>
    public static string BusyRejected() => "正在执行其他操作，请等它完成或按 Esc 停止。";

    /// <summary>安装/回滚的确认框被选了「否」（或一键里取消了安装）。</summary>
    public static string Canceled(string title) => $"{title}：已取消，没有执行。";

    /// <summary>用户按了停止，正在结束子进程。</summary>
    public static string StopRequested() => "正在停止。";

    /// <summary>没有正在执行的操作却按了停止 / Alt+X。</summary>
    public static string StopIdle() => "当前没有正在执行的操作。";

    /// <summary>清空结果区（执行记录仍保留）。</summary>
    public static string Cleared() => "结果区已清空，执行记录还在。";

    /// <summary>从执行记录里调回一次结果。</summary>
    public static string HistoryRecalled(string label) => $"已调出记录：{label}。";

    /// <summary>执行记录列表里没选中任何一条。</summary>
    public static string NoHistorySelected() => "没有选中执行记录。";

    /// <summary>界面层异常（不是 CLI 报错）。</summary>
    public static string InterfaceError() => "界面错误，执行中断。请到结果区查看错误信息。";

    /// <summary>把一段可能很长的结论压成一句状态行：去掉换行、超过 <paramref name="maxLength"/> 字截断。</summary>
    public static string Condense(string? text, int maxLength = 160)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var single = text.Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();
        while (single.Contains("  ", StringComparison.Ordinal))
        {
            single = single.Replace("  ", " ", StringComparison.Ordinal);
        }

        return single.Length <= maxLength ? single : single[..maxLength] + "……";
    }
}

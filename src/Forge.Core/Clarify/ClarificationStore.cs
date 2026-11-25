using System.Text;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Core.Models;

/// <summary>
/// clarify.json 的读写。文件放在 games/&lt;slug&gt;/clarify.json（与 tuning.json 同级），
/// 写前把旧文件备份为 clarify.json.bak-&lt;时间戳&gt;，写入用临时文件+移动，避免半截 JSON。
/// 本类只做存储与结构校验，不涉及问题目录的生成逻辑。
/// </summary>
public static class ClarificationStore
{
    public const string FileName = "clarify.json";

    public static string PathFor(ForgeWorkspace workspace, string slug)
        => Path.Combine(workspace.GamesRoot, slug, FileName);

    public static ClarificationSheet? TryLoad(ForgeWorkspace workspace, string slug, out string? warning)
    {
        warning = null;
        var path = PathFor(workspace, slug);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            var sheet = ForgeJson.Deserialize<ClarificationSheet>(json);
            if (sheet is null)
            {
                warning = $"澄清表 {path} 为空或不是合法 JSON，已忽略。";
                return null;
            }

            sheet.Answers ??= new Dictionary<string, ClarificationAnswer>(StringComparer.OrdinalIgnoreCase);
            if (sheet.Answers.Comparer != StringComparer.OrdinalIgnoreCase)
            {
                sheet.Answers = new Dictionary<string, ClarificationAnswer>(
                    sheet.Answers, StringComparer.OrdinalIgnoreCase);
            }

            if (sheet.SchemaVersion > ClarificationSheet.CurrentSchemaVersion)
            {
                warning = $"澄清表 {path} 的 schemaVersion={sheet.SchemaVersion} 高于本工具支持的 {ClarificationSheet.CurrentSchemaVersion}，已按只读处理。";
                return sheet;
            }

            return sheet;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            warning = $"澄清表 {path} 读取失败：{ex.Message}";
            return null;
        }
    }

    public static ForgeResult<ClarificationSheet> Save(ForgeWorkspace workspace, string slug, ClarificationSheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        if (string.IsNullOrWhiteSpace(slug))
        {
            return ForgeResult<ClarificationSheet>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid, "slug 不能为空。", null));
        }

        sheet.SchemaVersion = ClarificationSheet.CurrentSchemaVersion;
        sheet.GameSlug = slug;
        sheet.UpdatedAt = DateTimeOffset.UtcNow;
        var path = PathFor(workspace, slug);
        try
        {
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            if (File.Exists(path))
            {
                var stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
                File.Copy(path, path + ".bak-" + stamp, overwrite: false);
            }

            var temp = path + ".tmp";
            File.WriteAllText(temp, ForgeJson.Serialize(sheet), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
            return ForgeResult<ClarificationSheet>.Success(sheet);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ForgeResult<ClarificationSheet>.Failure(ForgeError.Create(
                ForgeErrorCodes.Io,
                $"无法写入澄清表 {path}：{ex.Message}",
                "检查工作区权限与磁盘空间，然后用相同参数重试。"));
        }
    }

    /// <summary>把用户输入的答案写回 sheet；未知问题 id 返回错误（避免静默丢弃）。</summary>
    public static ForgeResult<bool> ApplyAnswer(ClarificationSheet sheet, string questionId, string value, string source = "user", string? note = null)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        var question = sheet.Questions.FirstOrDefault(
            q => string.Equals(q.Id, questionId, StringComparison.OrdinalIgnoreCase));
        if (question is null)
        {
            return ForgeResult<bool>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                $"澄清表里没有 id 为 {questionId} 的问题。可用问题：{string.Join(", ", sheet.Questions.Select(q => q.Id))}",
                "先运行 forge clarify --json 查看问题列表，再用 --answer id=值 记录答案。"));
        }

        var normalized = NormalizeOption(question, value);
        sheet.Answers[question.Id] = new ClarificationAnswer
        {
            Value = normalized,
            Source = source,
            Confirmed = true,
            Note = note,
            AnsweredAt = DateTimeOffset.UtcNow,
        };
        return ForgeResult<bool>.Success(true);
    }

    /// <summary>把值匹配到 options 的某个写法；自由文本问题原样 Trim。</summary>
    public static string NormalizeOption(ClarificationQuestion question, string value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0 || question.Options.Count == 0)
        {
            return trimmed;
        }

        foreach (var option in question.Options)
        {
            if (string.Equals(option, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return option;
            }
        }

        // 允许用户只写选项里的关键前缀，例如“不”命中“不是/不确定”的第一个。
        var prefixed = question.Options
            .Where(o => o.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return prefixed.Count == 1 ? prefixed[0] : trimmed;
    }
}

using System.Globalization;
using System.Text.RegularExpressions;
using GalA11yForge.Cli.KeyboardScan;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Cli.ControlScan;

/// <summary>
/// TyranoScript 控件面静态扫描：扫 <c>data/scenario/*.ks</c> 的
/// <c>[link]</c>/<c>[glink]</c>/<c>[button]</c>/<c>[cm]</c> 标签，
/// 取 <c>text=</c> 参数或 <c>[link]…[endlink]</c> 之间的内联文本作为标签候选，
/// 取 <c>target=</c>/<c>storage=</c> 作为跳转目标，产出控件/绑定/导航候选。
/// 静态启发式：动态文字（变量、[if] 分支、[eval] 生成链接）未展开，需人工复核。
/// </summary>
internal static class TyranoControlScan
{
    private const int ScriptMaxBytes = 1024 * 1024;
    private const int MaxScenarioFiles = 400;
    private const int MaxControls = 400;
    private const int MaxNavigation = 100;

    private static readonly Regex TagPattern = new(
        @"\[(?<tag>link|glink|button|cm)\b(?<attrs>[^\]]*)\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex AttrPattern = new(
        @"(?<name>[A-Za-z_][A-Za-z0-9_.-]*)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value2>[^']*)'|(?<value3>[^\s\]]+))",
        RegexOptions.CultureInvariant);

    /// <summary>扫描一个 TyranoScript 游戏目录（含 resources/app 打包布局），返回控件面。</summary>
    public static ControlSurfaceReport Scan(string gameDirectory)
    {
        var report = new ControlSurfaceReport();
        var layout = TyranoScanLayout.For(gameDirectory);
        var scenarioFiles = new List<(string Absolute, string Relative)>();
        foreach (var directory in layout.ScenarioDirectories())
        {
            foreach (var file in ScanIO.EnumerateFiles(directory, "*.ks", MaxScenarioFiles, recursive: true))
            {
                scenarioFiles.Add((file, ScanIO.Relative(gameDirectory, file)));
            }
        }

        if (scenarioFiles.Count == 0)
        {
            report.Notes.Add("没有找到 data/scenario/*.ks（可能资源打包/加密）：Tyrano 的 [link]/[glink]/[button] 都在 .ks 里，本次控件面为空，不代表游戏没有按钮/选项。");
            report.Notes.Add("静态启发式：动态生成的链接（[if] 分支、变量文本、[eval]）需要运行期探测，本规则不展开。");
            return report;
        }

        var controls = new List<(ControlFact Fact, string File, int Index)>();
        var sequence = 0;
        var garbled = false;
        foreach (var (absolute, relative) in scenarioFiles)
        {
            var text = ScanIO.TryReadPrefix(absolute, ScriptMaxBytes, out _);
            if (text is null)
            {
                continue;
            }

            if (ScanIO.LooksGarbled(text))
            {
                garbled = true;
            }

            foreach (Match match in TagPattern.Matches(text))
            {
                var tag = match.Groups["tag"].Value.ToLowerInvariant();
                var attrs = match.Groups["attrs"].Value;
                var label = AttrValue(attrs, "text");
                if (label is null && !string.Equals(tag, "cm", StringComparison.Ordinal))
                {
                    var inline = InlineText(text, match.Index + match.Length);
                    if (inline is not null)
                    {
                        label = inline;
                    }
                }

                var target = AttrValue(attrs, "target");
                var storage = AttrValue(attrs, "storage");
                var kind = tag switch
                {
                    "button" => "button",
                    "cm" => "choice",
                    _ => "link",
                };
                var labelField = string.IsNullOrWhiteSpace(label) ? null : label!.Trim();
                var fact = new ControlFact
                {
                    OwnerType = relative,
                    Member = "[" + tag + "]",
                    Kind = kind,
                    LabelField = labelField,
                    LabelSource = labelField is null ? "none" : "ks-tag",
                    Confidence = ConfidenceFor(tag, labelField),
                    SuggestedAction = SuggestedActionFor(tag),
                    Evidence = new List<string>
                    {
                        $"[文件] {relative}:{LineNumber(text, match.Index)}",
                        $"[标签] {Compact(match.Value)}",
                    },
                };
                var controlIndex = sequence++;
                controls.Add((fact, relative, controlIndex));
                if (controls.Count >= MaxControls)
                {
                    report.Notes.Add($"控件识别达到上限（{MaxControls} 条），其余 .ks 未继续展开。");
                    break;
                }

                if (target is not null || storage is not null)
                {
                    var to = storage is not null && target is not null ? storage + "#" + target : target ?? storage;
                    fact.Evidence.Add($"[跳转] {(storage is null ? "target" : "storage")}={to}");
                }
            }

            if (controls.Count >= MaxControls)
            {
                break;
            }
        }

        // 稳定 Id（ctl-001…）按文件顺序分配。
        for (var index = 0; index < controls.Count; index++)
        {
            controls[index].Fact.Id = "ctl-" + (index + 1).ToString("000", CultureInfo.InvariantCulture);
        }

        foreach (var (fact, _, _) in controls)
        {
            report.Controls.Add(fact);
        }

        // 绑定：选项/按钮 → 跳转目标（[jump]/label 参数）。
        var bindingSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (fact, _, _) in controls)
        {
            var jumpEvidence = fact.Evidence.FirstOrDefault(line => line.StartsWith("[跳转] ", StringComparison.Ordinal));
            if (jumpEvidence is null)
            {
                continue;
            }

            var to = jumpEvidence["[跳转] ".Length..].Split('=', 2).Last();
            var key = fact.Id + "|" + to;
            if (!bindingSeen.Add(key))
            {
                continue;
            }

            report.Bindings.Add(new ControlBinding
            {
                From = fact.Id,
                To = to,
                Kind = "jump",
                Confidence = fact.Confidence,
                Note = $"{fact.Member} → 跳转目标 {to}（静态解析 .ks 标签参数）",
            });
        }

        // 导航：link/button 进 include；[cm] 是按点击等待标签，真实样本里不是选项，先 review。
        foreach (var (fact, _, _) in controls)
        {
            report.Navigation.Add(new NavigationCandidate
            {
                ControlId = fact.Id,
                Suggest = fact.SuggestedAction,
                Confidence = fact.Confidence,
                Reason = fact.LabelField is null
                    ? $"{fact.Kind} 控件无文本标签（{fact.Member}，标签可能来自图片/变量），需人工补标签评估"
                    : $"{fact.Kind} 控件：{fact.LabelField}（静态解析 .ks 标签）",
            });
        }

        report.Navigation.Sort((left, right) =>
        {
            var byConfidence = right.Confidence.CompareTo(left.Confidence);
            return byConfidence != 0 ? byConfidence : string.CompareOrdinal(left.ControlId, right.ControlId);
        });
        if (report.Navigation.Count > MaxNavigation)
        {
            report.Notes.Add($"导航候选截断为前 {MaxNavigation} 条（按置信度排序）。");
            report.Navigation.RemoveRange(MaxNavigation, report.Navigation.Count - MaxNavigation);
        }

        if (garbled)
        {
            report.Notes.Add("部分 .ks 不是 UTF-8 编码（解码出现替换字符）：标签参数可能乱码，本工具不做转码。");
        }

        report.Notes.Add("静态启发式：只扫 .ks 标签与参数；动态文字（变量、[if] 分支、[eval] 生成链接）不展开，标签可能来自运行时变量，需人工复核。");
        report.Notes.Add("控件 Kind=choice 目前把 [cm] 按任务定义归为选项，但真实样本里 [cm] 常是“点击等待/翻页”标记（不是选项），因此 [cm] 仅给 review 建议，不直接纳入导航。");
        report.Notes.Add("本报告只给候选与置信度，不修改游戏；导航是否真的可读需生成补丁后真机验证。");
        return report;
    }

    private static double ConfidenceFor(string tag, string? label)
    {
        var baseConfidence = tag switch
        {
            "glink" or "link" => 0.85,
            "button" => 0.8,
            _ => 0.55,
        };
        if (label is null && tag != "cm")
        {
            baseConfidence -= 0.05;
        }

        return Math.Round(baseConfidence, 2);
    }

    private static string SuggestedActionFor(string tag) => tag switch
    {
        "cm" => "review",
        _ => "include",
    };

    private static string? InlineText(string text, int start)
    {
        if (start >= text.Length)
        {
            return null;
        }

        var limit = Math.Min(240, text.Length - start);
        var window = text.Substring(start, limit);
        var stop = window.IndexOf('[');
        var inline = stop >= 0 ? window[..stop] : window;
        var newline = inline.IndexOf('\n');
        if (newline >= 0)
        {
            inline = inline[..newline];
        }

        var trimmed = inline.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static string? AttrValue(string attrs, string name)
    {
        foreach (Match match in AttrPattern.Matches(attrs))
        {
            if (!string.Equals(match.Groups["name"].Value, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (match.Groups["value"].Success)
            {
                return match.Groups["value"].Value;
            }

            if (match.Groups["value2"].Success)
            {
                return match.Groups["value2"].Value;
            }

            return match.Groups["value3"].Value;
        }

        return null;
    }

    private static int LineNumber(string text, int index)
    {
        var line = 1;
        var limit = Math.Min(index, text.Length);
        for (var position = 0; position < limit; position++)
        {
            if (text[position] == '\n')
            {
                line++;
            }
        }

        return line;
    }

    private static string Compact(string raw)
    {
        var value = raw.Replace("\r", " ").Replace("\n", " ").Trim();
        return value.Length <= 120 ? value : value[..120] + "…";
    }
}

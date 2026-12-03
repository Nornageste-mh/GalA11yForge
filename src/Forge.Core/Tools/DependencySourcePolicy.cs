using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace GalA11yForge.Core.Tools;

/// <summary>依赖下载来源定义。只描述“从哪里、什么版本、什么哈希、什么许可”。</summary>
public sealed class DependencySourceDefinition
{
    public string Id { get; init; } = string.Empty;

    public string? Version { get; init; }

    public string? SourceUrl { get; init; }

    public string? Sha256 { get; init; }

    public string? License { get; init; }
}

/// <summary>下载授权/可信度判定结果。Allowed=false 时 Remediation 必须能直接照做。</summary>
public sealed class DependencyDownloadDecision
{
    public bool Allowed { get; init; }

    public string Summary { get; init; } = string.Empty;

    public string? Remediation { get; init; }

    public List<string> Reasons { get; init; } = new();
}

/// <summary>
/// 自动依赖下载的边界（不是下载器）：只有同时满足“用户显式授权联网、版本固定、sha256 固定、
/// 许可已知、来源为受信任官方域名”才允许自动下载。否则退回人工待办，绝不隐式联网。
/// </summary>
public static class DependencySourcePolicy
{
    /// <summary>允许自动下载的官方域名（精确匹配或子域）。新增来源必须在这里显式登记并写测试。</summary>
    public static readonly IReadOnlyList<string> TrustedHosts = new[]
    {
        "github.com",
        "objects.githubusercontent.com",
        "releases.bepinex.dev",
        "dotnet.microsoft.com",
        "aka.ms",
        "nvaccess.org",
        "www.nvaccess.org",
    };

    private static readonly Regex PinnedVersionPattern = new(
        @"^v?\d+(\.\d+){1,3}([-+][A-Za-z0-9\.\-]+)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static DependencyDownloadDecision Evaluate(
        DependencySourceDefinition definition,
        bool allowNetwork,
        bool userAuthorized,
        bool offlineMode)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var reasons = new List<string>();

        if (offlineMode)
        {
            return Blocked(definition, "离线模式：不联网", "先手动下载官方文件，再用 --from <本地 zip> 安装。", reasons);
        }

        if (!allowNetwork)
        {
            return Blocked(definition, "未允许联网", "需要联网时显式加 --yes；否则用 --from 离线安装。", reasons);
        }

        if (!userAuthorized)
        {
            return Blocked(definition, "缺少用户授权", "确认来源与许可证后加 --yes 表示授权本次下载。", reasons);
        }

        if (string.IsNullOrWhiteSpace(definition.Version) || !PinnedVersionPattern.IsMatch(definition.Version.Trim()))
        {
            reasons.Add($"版本未固定：{definition.Version ?? "(空)"}");
        }

        if (!LooksLikeSha256(definition.Sha256))
        {
            reasons.Add("缺少固定 sha256");
        }

        if (string.IsNullOrWhiteSpace(definition.License))
        {
            reasons.Add("许可证未知");
        }

        if (!Uri.TryCreate(definition.SourceUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            reasons.Add("来源不是 http(s) 绝对地址");
        }
        else
        {
            if (uri.Scheme == Uri.UriSchemeHttp)
            {
                reasons.Add("来源不是 https");
            }

            if (!IsTrustedHost(uri.Host))
            {
                reasons.Add($"来源域名不在受信任清单：{uri.Host}");
            }
        }

        return reasons.Count > 0
            ? Blocked(definition, "来源未满足自动下载条件", "按人工待办补齐版本/sha256/许可，或手动下载后 --from。", reasons)
            : new DependencyDownloadDecision
            {
                Allowed = true,
                Summary = $"{definition.Id} {definition.Version}：来源受信任、版本与 sha256 固定、许可 {definition.License}。",
            };
    }

    public static bool IsTrustedHost(string host)
    {
        var normalized = (host ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
        foreach (var trusted in TrustedHosts)
        {
            if (string.Equals(normalized, trusted, StringComparison.Ordinal)
                || normalized.EndsWith("." + trusted, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static DependencyDownloadDecision Blocked(
        DependencySourceDefinition definition,
        string summary,
        string remediation,
        List<string> reasons)
    {
        var text = string.IsNullOrWhiteSpace(definition.Id) ? summary : $"{definition.Id}：{summary}";
        if (reasons.Count > 0)
        {
            text += "（" + string.Join("；", reasons) + "）";
        }

        return new DependencyDownloadDecision
        {
            Allowed = false,
            Summary = text,
            Remediation = remediation,
            Reasons = reasons,
        };
    }

    private static bool LooksLikeSha256(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length != 64)
        {
            return false;
        }

        foreach (var ch in value.Trim())
        {
            if (!Uri.IsHexDigit(ch))
            {
                return false;
            }
        }

        return true;
    }
}

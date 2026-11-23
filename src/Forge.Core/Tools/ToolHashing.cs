using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace GalA11yForge.Core.Tools;

/// <summary>
/// 哈希与大小工具。两条口径都必须稳定，写进清单后就不能随便改：
/// <list type="bullet">
/// <item>单文件 sha256：小写十六进制。</item>
/// <item>目录 sha256：把“相对路径\t字节数\t文件 sha256\n”按路径序数排序后拼接，整串 UTF-8 再求 sha256。</item>
/// </list>
/// 目录口径用在下发前整包核对（Framework 这种目录型随包资产）。
/// </summary>
public static class ToolHashing
{
    public const int Sha256HexLength = 64;

    /// <summary>是否是 64 位十六进制的 sha256。</summary>
    public static bool LooksLikeSha256(string? value)
    {
        if (value is null || value.Length != Sha256HexLength)
        {
            return false;
        }

        foreach (var character in value)
        {
            if (!Uri.IsHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>规范化 sha256：小写十六进制；空值返回 null；格式不对抛 <see cref="ToolManifestException"/>。</summary>
    public static string? NormalizeSha256(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (!LooksLikeSha256(trimmed))
        {
            throw new ToolManifestException(
                $"sha256 格式不对：{trimmed}",
                "sha256 必须是 64 位十六进制（0-9a-f）。");
        }

        return trimmed.ToLowerInvariant();
    }

    public static string ComputeFileSha256(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = File.OpenRead(path);
        return ComputeStreamSha256(stream);
    }

    public static async Task<string> ComputeFileSha256Async(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 128, useAsync: true);
        using var sha = SHA256.Create();
        var hash = await sha.ComputeHashAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string ComputeStreamSha256(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    /// <summary>
    /// 目录的规范化 sha256。包含隐藏文件（Framework 的 .gitignore/.gitattributes 也算），
    /// 跳过 reparse point（避免符号链接成环），路径一律用 '/' 分隔。
    /// </summary>
    public static string ComputeTreeSha256(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var root = Path.GetFullPath(directory);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"目录不存在，无法计算目录哈希：{root}");
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            ReturnSpecialDirectories = false,
        };

        var files = new List<(string RelativePath, long Size, string Sha256)>();
        foreach (var file in Directory.EnumerateFiles(root, "*", options))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            var size = new FileInfo(file).Length;
            files.Add((relative, size, ComputeFileSha256(file)));
        }

        files.Sort(static (left, right) => string.CompareOrdinal(left.RelativePath, right.RelativePath));
        var builder = new StringBuilder();
        foreach (var file in files)
        {
            builder.Append(file.RelativePath).Append('\t')
                .Append(file.Size.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(file.Sha256).Append('\n');
        }

        using var sha = SHA256.Create();
        var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>文件或目录占用的字节数（目录递归求和；不存在返回 0）。</summary>
    public static long ComputeSize(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return 0;
        }

        if (File.Exists(path))
        {
            return new FileInfo(path).Length;
        }

        if (!Directory.Exists(path))
        {
            return 0;
        }

        var total = 0L;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        foreach (var file in Directory.EnumerateFiles(path, "*", options))
        {
            total += new FileInfo(file).Length;
        }

        return total;
    }

    /// <summary>给人看的大小：B / KB / MB / GB，保留一位小数；0 显示“未知”。</summary>
    public static string FormatSize(long bytes)
    {
        if (bytes == 0)
        {
            return "0 B";
        }

        if (bytes < 0)
        {
            return "未知";
        }

        const double kilo = 1024d;
        const double mega = kilo * 1024d;
        const double giga = mega * 1024d;
        return bytes switch
        {
            < 1024 => bytes.ToString(CultureInfo.InvariantCulture) + " B",
            < (long)mega => (bytes / kilo).ToString("0.#", CultureInfo.InvariantCulture) + " KB",
            < (long)giga => (bytes / mega).ToString("0.#", CultureInfo.InvariantCulture) + " MB",
            _ => (bytes / giga).ToString("0.##", CultureInfo.InvariantCulture) + " GB",
        };
    }
}

using System.IO.Compression;
using System.Text;

namespace GalA11yForge.Core.Tools;

/// <summary>安装/校验请求。默认不联网：只有显式 <see cref="AllowDownload"/>（--yes）且来源是 http(s) 才会下载。</summary>
public sealed record ToolInstallRequest
{
    public required ToolManifestDocument Manifest { get; init; }

    public required string Id { get; init; }

    public required ToolCache Cache { get; init; }

    /// <summary>--from：本地 zip（文件路径、file://）或 http(s) 直链。</summary>
    public string? Source { get; init; }

    /// <summary>--yes：允许联网下载。false 时宁可报错也不偷偷联网。</summary>
    public bool AllowDownload { get; init; }

    /// <summary>即使缓存里已有同版本也重新安装。</summary>
    public bool Force { get; init; }

    /// <summary>--dry-run：只说明会做什么，不下载、不解压、不写盘。</summary>
    public bool DryRun { get; init; }

    /// <summary>测试注入（mock handler / 假客户端）；为空时用默认 HttpClient。</summary>
    public Func<HttpClient>? HttpClientFactory { get; init; }

    /// <summary>
    /// 调用方额外知道的 bundled 候选路径（例如发布包里 app/bepinex 下的官方 zip）。
    /// 清单里的 path 相对清单目录；发布包若把清单放在 tools/ 而资产放在 app/，只靠清单会找不到。
    /// 这里按顺序尝试，先命中者胜，避免 list（有额外候选）与 install（无）口径不一致。
    /// </summary>
    public IReadOnlyList<string> ExtraCandidates { get; init; } = Array.Empty<string>();
}

public sealed record ToolInstallResult
{
    public required string Id { get; init; }

    public required string DisplayName { get; init; }

    public ToolStatus Status { get; init; }

    public required string Message { get; init; }

    /// <summary>安装/校验后的可用路径：bundled 是随包路径，auto-download 是缓存里的工具根。</summary>
    public string? Path { get; init; }

    public string Source { get; init; } = string.Empty;

    public string? Version { get; init; }

    public string? Sha256 { get; init; }

    public long SizeBytes { get; init; }

    /// <summary>是否真的改动了磁盘/缓存。</summary>
    public bool Changed { get; init; }

    public IReadOnlyList<string> Steps { get; init; } = Array.Empty<string>();

    /// <summary>必须显示给用户的警告（例如清单没固定 sha256）。</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>
/// 工具安装失败（下载不可达、校验不符、随包缺失、不允许联网……）。
/// CLI 转成 E_TOOL_INSTALL + 退出码 3，并原样显示 Suggestion。
/// </summary>
public sealed class ToolInstallException : Exception
{
    public const string DefaultCode = "E_TOOL_INSTALL";

    public const string DiscoverOnlyCode = "E_TOOL_DISCOVER_ONLY";

    public ToolInstallException(string message, string? suggestion = null, string code = DefaultCode, Exception? inner = null)
        : base(message, inner)
    {
        Suggestion = suggestion;
        Code = code;
    }

    public string Code { get; }

    public string? Suggestion { get; }
}

/// <summary>
/// 工具安装器。规则：
/// <list type="bullet">
/// <item>随包工具只校验（sha256/size），绝不复制进缓存。</item>
/// <item>自动下载工具必须显式 --yes 才联网；--from 可完全离线。</item>
/// <item>下载/解压先落 &lt;cacheRoot&gt;/.tmp，校验通过才进内容寻址目录，失败一律清临时文件。</item>
/// <item>同一 sha256 只存一份；不同 id 同内容也会复用已缓存那份。</item>
/// </list>
/// </summary>
public static class ToolInstaller
{
    public static async Task<ToolInstallResult> InstallAsync(
        ToolInstallRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var entry = request.Manifest.Get(request.Id);
        if (entry.Kind == ToolKind.DiscoverOnly)
        {
            var hint = string.IsNullOrWhiteSpace(entry.InstallHint) ? "请自行安装。" : entry.InstallHint!;
            throw new ToolInstallException(
                $"{entry.DisplayName} 只发现、不代装（discover-only）：本工具不会替你下载或安装它。",
                hint,
                ToolInstallException.DiscoverOnlyCode);
        }

        return entry.Kind == ToolKind.Bundled
            ? VerifyBundled(request, entry)
            : await InstallAutoDownloadAsync(request, entry, cancellationToken).ConfigureAwait(false);
    }

    private static ToolInstallResult VerifyBundled(ToolInstallRequest request, ToolManifestEntry entry)
    {
        var manifestPath = request.Manifest.ResolvePath(entry);
        var path = manifestPath;
        var tried = new List<string> { manifestPath };

        // 发布包的工具清单在 tools/，而 BepInEx 等资产在 app/bepinex/；清单 path 只相对清单目录写，
        // 所以这里再用调用方知道的候选位置兜底。顺序固定：清单路径 → 额外候选，先命中者胜。
        if (!BundledExists(entry, path))
        {
            foreach (var candidate in request.ExtraCandidates)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(candidate!));
                tried.Add(full);
                if (BundledExists(entry, full))
                {
                    path = full;
                    break;
                }
            }
        }

        if (!BundledExists(entry, path))
        {
            throw new ToolInstallException(
                $"随包工具 {entry.DisplayName} 不存在：{manifestPath}",
                "已尝试：" + string.Join("；", tried.Distinct(StringComparer.OrdinalIgnoreCase))
                + "。重新解压官方发布包，或把资产放到清单 path 指的位置后再运行 forge tools install。",
                ToolInstallException.DefaultCode);
        }

        var steps = new List<string>();
        long actualSize;
        if (entry.HashKind == ToolHashKind.Tree)
        {
            if (!Directory.Exists(path))
            {
                throw new ToolInstallException(
                    $"随包工具 {entry.DisplayName} 应是目录：{path}",
                    "清单 hashKind 是 tree 时 path 必须指向目录；检查 tools/tools-manifest.json。");
            }

            steps.Add($"校验目录树 sha256：{path}");
            var actualTreeHash = ToolHashing.ComputeTreeSha256(path);
            EnsureSha(entry, actualTreeHash, steps);
            actualSize = ToolHashing.ComputeSize(path);
            EnsureSize(entry, actualSize, steps);
        }
        else
        {
            if (!File.Exists(path))
            {
                throw new ToolInstallException(
                    $"随包工具 {entry.DisplayName} 应是文件：{path}",
                    "清单 hashKind 是 file 时 path 必须指向文件；检查 tools/tools-manifest.json。");
            }

            steps.Add($"校验文件 sha256：{path}");
            var actualHash = ToolHashing.ComputeFileSha256(path);
            EnsureSha(entry, actualHash, steps);
            actualSize = new FileInfo(path).Length;
            EnsureSize(entry, actualSize, steps);
        }

        var warnings = new List<string>();
        if (entry.HashKind == ToolHashKind.Tree)
        {
            warnings.Add("随包目录只校验内容哈希；目录里被删掉的文件会让校验失败，这是有意的。");
        }

        return new ToolInstallResult
        {
            Id = entry.Id,
            DisplayName = entry.DisplayName,
            Status = ToolStatus.Ready,
            Message = $"随包工具 {entry.DisplayName} 校验通过（{path}）；随包工具不进缓存、不复制。",
            Path = path,
            Source = "随包 app/tools",
            Version = entry.Version,
            Sha256 = entry.Sha256,
            SizeBytes = actualSize,
            Changed = false,
            Steps = steps,
            Warnings = warnings,
        };
    }

    /// <summary>bundled 资产是否存在：tree 哈希要求目录，file 哈希要求文件。</summary>
    private static bool BundledExists(ToolManifestEntry entry, string path)
        => entry.HashKind == ToolHashKind.Tree ? Directory.Exists(path) : File.Exists(path);

    private static async Task<ToolInstallResult> InstallAutoDownloadAsync(
        ToolInstallRequest request,
        ToolManifestEntry entry,
        CancellationToken cancellationToken)
    {
        var cache = request.Cache;
        var existing = cache.FindBest(entry.Id, entry.Version, entry.Sha256);
        if (existing is { Intact: true } && !request.Force)
        {
            return new ToolInstallResult
            {
                Id = entry.Id,
                DisplayName = entry.DisplayName,
                Status = ToolStatus.Ready,
                Message = $"缓存里已有 {entry.DisplayName} {existing.Version}（{existing.ToolPath}），未联网、未改动。"
                    + "如需重装加 --force。",
                Path = existing.ToolPath,
                Source = "缓存",
                Version = existing.Version,
                Sha256 = existing.Sha256,
                SizeBytes = existing.SizeBytes,
                Changed = false,
                Steps = new[] { $"命中缓存：{existing.EntryDirectory}" },
            };
        }

        var source = ResolveSource(request, entry, out var sourceDescription);
        var steps = new List<string> { $"来源：{sourceDescription}" };
        var warnings = new List<string>();

        if (request.DryRun)
        {
            steps.Add($"将下载/复制到临时目录并校验 sha256，再落到 {cache.EntryDirectory(entry.Id, entry.Version, entry.Sha256 ?? new string('0', 64))}");
            steps.Add("--dry-run：没有下载、没有解压、没有写盘。");
            return new ToolInstallResult
            {
                Id = entry.Id,
                DisplayName = entry.DisplayName,
                Status = existing is null ? ToolStatus.NeedsDownload : ToolStatus.Ready,
                Message = $"计划安装 {entry.DisplayName} {entry.Version}（{entry.DisplaySizeBytes.ToString()} 字节，约 {ToolHashing.FormatSize(entry.DisplaySizeBytes)}）；未联网、未写盘。",
                Path = existing?.ToolPath,
                Source = sourceDescription,
                Version = entry.Version,
                Sha256 = entry.Sha256,
                SizeBytes = entry.DisplaySizeBytes,
                Changed = false,
                Steps = steps,
                Warnings = warnings,
            };
        }

        var tempDirectory = cache.CreateTempDirectory(entry.Id);
        try
        {
            steps.Add($"临时目录：{tempDirectory}");
            var isZip = string.Equals(entry.Archive, "zip", StringComparison.OrdinalIgnoreCase);
            var archivePath = Path.Combine(tempDirectory, isZip ? "archive.zip" : "payload");
            var fetched = await FetchAsync(source, archivePath, request, steps, cancellationToken).ConfigureAwait(false);
            if (entry.SizeBytes is { } expectedSize && fetched != expectedSize)
            {
                throw new ToolInstallException(
                    $"大小不符：清单写 {expectedSize} 字节，实际 {fetched} 字节。",
                    "可能下载被代理改写或来源不对；用 --from 指定官方 zip 重试。",
                    ToolInstallException.DefaultCode);
            }

            var actualSha = ToolHashing.ComputeFileSha256(archivePath);
            if (entry.Sha256 is not null)
            {
                var expectedSha = entry.Sha256.Trim().ToLowerInvariant();
                if (!string.Equals(actualSha, expectedSha, StringComparison.Ordinal))
                {
                    throw new ToolInstallException(
                        $"sha256 校验失败：期望 {expectedSha}，实际 {actualSha}。",
                        "文件不完整或来源被替换；已删除临时文件。请从官方地址重新获取，或用 --from 指定官方 zip。",
                        ToolInstallException.DefaultCode);
                }

                steps.Add($"sha256 校验通过：{actualSha}");
            }
            else
            {
                warnings.Add($"清单未固定 sha256，本次记录实际值 {actualSha}；建议把该值写回 tools/tools-manifest.json。");
            }

            var deduped = cache.FindBySha256(actualSha);
            if (deduped is { Intact: true } && !request.Force)
            {
                steps.Add($"同 sha256 已在缓存：{deduped.EntryDirectory}");
                return new ToolInstallResult
                {
                    Id = entry.Id,
                    DisplayName = entry.DisplayName,
                    Status = ToolStatus.Ready,
                    Message = $"同 sha256 的缓存已存在（{deduped.ToolPath}），未重复存一份。",
                    Path = deduped.ToolPath,
                    Source = sourceDescription,
                    Version = deduped.Version,
                    Sha256 = actualSha,
                    SizeBytes = deduped.SizeBytes,
                    Changed = false,
                    Steps = steps,
                    Warnings = warnings,
                };
            }

            string payloadRelative;
            string toolRoot;
            if (isZip)
            {
                var extractedDirectory = Path.Combine(tempDirectory, "payload");
                steps.Add($"解压：{archivePath}");
                ExtractZip(archivePath, extractedDirectory, entry.StripSingleRoot, steps);
                EnsureMarker(entry, extractedDirectory);
                payloadRelative = "payload";
                toolRoot = extractedDirectory;
            }
            else
            {
                payloadRelative = "payload";
                toolRoot = archivePath;
            }

            var finalDirectory = cache.EntryDirectory(entry.Id, entry.Version, actualSha);
            var existingEntry = cache.ReadEntry(finalDirectory);
            if (existingEntry is { Intact: true } && !request.Force)
            {
                steps.Add($"目标缓存目录已存在：{finalDirectory}");
                return new ToolInstallResult
                {
                    Id = entry.Id,
                    DisplayName = entry.DisplayName,
                    Status = ToolStatus.Ready,
                    Message = $"缓存里已有同内容条目（{existingEntry.ToolPath}），未重复存一份。",
                    Path = existingEntry.ToolPath,
                    Source = sourceDescription,
                    Version = existingEntry.Version,
                    Sha256 = actualSha,
                    SizeBytes = existingEntry.SizeBytes,
                    Changed = false,
                    Steps = steps,
                    Warnings = warnings,
                };
            }

            if (Directory.Exists(finalDirectory))
            {
                steps.Add($"清理目标目录里的旧内容：{finalDirectory}");
                Directory.Delete(finalDirectory, recursive: true);
            }

            Directory.CreateDirectory(finalDirectory);
            var finalPayload = Path.Combine(finalDirectory, ToolCache.PayloadDirectoryName);
            if (isZip)
            {
                Directory.Move(toolRoot, finalPayload);
            }
            else
            {
                File.Move(toolRoot, finalPayload);
            }

            steps.Add($"落到缓存：{finalDirectory}");
            var payloadSize = ToolHashing.ComputeSize(finalPayload);
            var cacheEntry = cache.WriteEntry(
                entry.Id,
                entry.Version,
                actualSha,
                payloadSize,
                isZip ? fetched : 0,
                entry.Kind,
                payloadRelative,
                sourceDescription,
                extracted: isZip);

            return new ToolInstallResult
            {
                Id = entry.Id,
                DisplayName = entry.DisplayName,
                Status = ToolStatus.Ready,
                Message = $"{entry.DisplayName} {entry.Version} 已安装到缓存：{cacheEntry.ToolPath}",
                Path = cacheEntry.ToolPath,
                Source = sourceDescription,
                Version = cacheEntry.Version,
                Sha256 = actualSha,
                SizeBytes = payloadSize,
                Changed = true,
                Steps = steps,
                Warnings = warnings,
            };
        }
        catch (ToolInstallException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException or TaskCanceledException)
        {
            throw new ToolInstallException(
                $"安装 {entry.DisplayName} 失败：{ex.Message}",
                "已清理临时文件。检查网络/磁盘空间/权限后重试，或改用 --from 指定本地官方 zip。",
                ToolInstallException.DefaultCode,
                ex);
        }
        finally
        {
            DeleteQuietly(tempDirectory, request.Cache);
        }
    }

    private static void DeleteQuietly(string directory, ToolCache cache)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清不掉就留给 prune 的 .tmp 清理；这里吞掉不能再掩盖原始失败。
        }
    }

    private static string ResolveSource(ToolInstallRequest request, ToolManifestEntry entry, out string description)
    {
        var raw = request.Source;
        if (!string.IsNullOrWhiteSpace(raw))
        {
            var trimmed = raw.Trim().Trim('"');
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && uri.IsFile)
            {
                description = $"本地文件 {uri.LocalPath}";
                return uri.LocalPath;
            }

            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var remote)
                && (remote.Scheme == Uri.UriSchemeHttp || remote.Scheme == Uri.UriSchemeHttps))
            {
                if (!request.AllowDownload)
                {
                    throw new ToolInstallException(
                        $"--from 是网络地址（{trimmed}），需要加 --yes 明确允许联网。",
                        "离线安装请先把官方 zip 下载到本地，再用 --from <zip 路径>。",
                        ToolInstallException.DefaultCode);
                }

                description = $"网络 {trimmed}";
                return remote.ToString();
            }

            var local = Path.GetFullPath(Environment.ExpandEnvironmentVariables(trimmed));
            description = $"本地文件 {local}";
            return local;
        }

        if (!string.IsNullOrWhiteSpace(entry.DownloadUrl))
        {
            var configured = entry.DownloadUrl!.Trim();
            if (Uri.TryCreate(configured, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                if (!request.AllowDownload)
                {
                    throw new ToolInstallException(
                        $"安装 {entry.DisplayName} 需要联网，但没有 --yes：本工具绝不偷偷下载。",
                        $"懂的情况下运行：forge tools install {entry.Id} --yes"
                            + $"（只会下载 {entry.DisplayName} {entry.Version}，约 {ToolHashing.FormatSize(entry.DisplaySizeBytes)}，"
                            + $"许可 {entry.License}，来源 {entry.Source}）。离线：forge tools install {entry.Id} --from <zip>。",
                        ToolInstallException.DefaultCode);
                }

                description = $"网络 {uri}";
                return uri.ToString();
            }

            var local = request.Manifest.ResolvePath(configured);
            description = $"本地文件 {local}";
            return local;
        }

        throw new ToolInstallException(
            $"清单没有给 {entry.DisplayName} 固定的下载地址，也没有 --from。",
            $"forge tools install {entry.Id} --from <官方 zip 路径>（清单来源页：{entry.Source}）。",
            ToolInstallException.DefaultCode);
    }

    private static async Task<long> FetchAsync(
        string source,
        string destination,
        ToolInstallRequest request,
        List<string> steps,
        CancellationToken cancellationToken)
    {
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            if (!File.Exists(uri.LocalPath))
            {
                throw new ToolInstallException(
                    $"离线来源不存在：{uri.LocalPath}",
                    "把官方 zip 下载到本地，再把路径传给 --from。");
            }

            steps.Add($"复制本地文件：{uri.LocalPath}");
            File.Copy(uri.LocalPath, destination, overwrite: true);
            return new FileInfo(destination).Length;
        }

        if (Uri.TryCreate(source, UriKind.Absolute, out var remote)
            && (remote.Scheme == Uri.UriSchemeHttp || remote.Scheme == Uri.UriSchemeHttps))
        {
            if (!request.AllowDownload)
            {
                throw new ToolInstallException("未允许联网：需要 --yes 才能下载。", "离线安装用 --from <zip>。");
            }

            steps.Add($"下载：{remote}");
            using var http = request.HttpClientFactory?.Invoke() ?? new HttpClient();
            HttpResponseMessage response;
            try
            {
                response = await http
                    .GetAsync(remote, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                throw new ToolInstallException(
                    $"下载失败：{remote} 不可达（{ex.Message}）。",
                    "检查网络/代理/DNS（也可先手动下载官方 zip），或改用 --from <zip 路径> 离线安装；本工具不会重试联网。",
                    ToolInstallException.DefaultCode,
                    ex);
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    throw new ToolInstallException(
                        $"下载失败：HTTP {(int)response.StatusCode} {response.ReasonPhrase}（{remote}）",
                        "检查网络/代理，或改用 --from 指定已下载的官方 zip。",
                        ToolInstallException.DefaultCode);
                }

                await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var output = File.Create(destination);
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                return output.Length;
            }
        }

        if (!File.Exists(source))
        {
            throw new ToolInstallException(
                $"离线来源不存在：{source}",
                "把官方 zip 下载到本地，再把路径传给 --from。");
        }

        steps.Add($"复制本地文件：{source}");
        File.Copy(source, destination, overwrite: true);
        return new FileInfo(destination).Length;
    }

    private static void ExtractZip(string archivePath, string destinationDirectory, bool stripSingleRoot, List<string> steps)
    {
        Directory.CreateDirectory(destinationDirectory);
        var payloadRoot = Path.GetFullPath(destinationDirectory);
        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count == 0)
        {
            throw new ToolInstallException($"zip 是空的：{archivePath}", "来源文件可能不完整；重新获取官方 zip。");
        }

        var prefix = stripSingleRoot ? DetectSingleRoot(archive) : null;
        if (prefix is not null)
        {
            steps.Add($"剥掉 zip 的唯一顶层目录：{prefix}/");
        }

        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/'))
            {
                continue;
            }

            if (prefix is not null)
            {
                if (!name.StartsWith(prefix + "/", StringComparison.Ordinal))
                {
                    continue;
                }

                name = name[(prefix.Length + 1)..];
            }

            if (name.Length == 0)
            {
                continue;
            }

            ValidateEntryName(name, archivePath);
            var target = Path.GetFullPath(Path.Combine(payloadRoot, name));
            if (!target.StartsWith(payloadRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new ToolInstallException(
                    $"zip 条目越界：{entry.FullName}",
                    "压缩包内容不合法（可能被篡改）；丢弃该文件。");
            }

            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            entry.ExtractToFile(target, overwrite: true);
        }
    }

    private static void ValidateEntryName(string name, string archivePath)
    {
        if (Path.IsPathRooted(name))
        {
            throw new ToolInstallException(
                $"zip 里有绝对路径条目：{name}",
                $"{archivePath} 内容不合法（可能被篡改）；丢弃该文件，从官方来源重新获取。");
        }

        var segments = name.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(static segment => segment is ".." or "."))
        {
            throw new ToolInstallException(
                $"zip 里有越界条目：{name}",
                $"{archivePath} 内容不合法（可能被篡改）；丢弃该文件，从官方来源重新获取。");
        }
    }

    private static string? DetectSingleRoot(ZipArchive archive)
    {
        var roots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/').Trim('/');
            if (name.Length == 0)
            {
                continue;
            }

            var separator = name.IndexOf('/');
            if (separator <= 0)
            {
                return null;
            }

            roots.Add(name[..separator]);
            if (roots.Count > 1)
            {
                return null;
            }
        }

        return roots.Count == 1 ? roots.First() : null;
    }

    private static void EnsureMarker(ToolManifestEntry entry, string toolRoot)
    {
        if (string.IsNullOrWhiteSpace(entry.Marker))
        {
            return;
        }

        var markerPath = Path.Combine(toolRoot, entry.Marker);
        if (!File.Exists(markerPath))
        {
            throw new ToolInstallException(
                $"解压后找不到标记文件：{Path.Combine(toolRoot, entry.Marker)}",
                $"压缩包可能不是 {entry.DisplayName} 或结构变了；检查清单 marker 或改用正确的官方 zip。");
        }
    }

    private static void EnsureSha(ToolManifestEntry entry, string actual, List<string> steps)
    {
        if (entry.Sha256 is null)
        {
            steps.Add("清单没有 sha256，跳过哈希校验（不建议）。");
            return;
        }

        var expected = entry.Sha256.Trim().ToLowerInvariant();
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
        {
            throw new ToolInstallException(
                $"sha256 校验失败：期望 {expected}，实际 {actual}。",
                "资产被改动或包不完整。重新获取官方发布包；若刚更新过资产，请同步更新清单的 sha256。");
        }

        steps.Add($"sha256 校验通过：{actual}");
    }

    private static void EnsureSize(ToolManifestEntry entry, long actual, List<string> steps)
    {
        if (entry.SizeBytes is not { } expected)
        {
            steps.Add("清单没有 sizeBytes，跳过大小校验。");
            return;
        }

        if (expected != actual)
        {
            throw new ToolInstallException(
                $"大小校验失败：期望 {expected} 字节，实际 {actual} 字节。",
                "资产被改动或包不完整。重新获取官方发布包；若刚更新过资产，请同步更新清单的 sizeBytes。");
        }

        steps.Add($"大小校验通过：{actual} 字节");
    }
}

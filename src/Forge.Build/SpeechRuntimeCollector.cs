using GalA11yForge.Core.Results;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Build;

/// <summary>收集到的单个语音运行期 DLL（用户自备，不随产品分发）。</summary>
public sealed record CollectedSpeechFile(
    string FileName,
    byte[] Bytes,
    int Bitness,
    string SourcePath);

/// <summary>
/// 统一收集用户自备的语音运行期 DLL（nvdaControllerClient*.dll / Tolk.dll / ZDSRAPI*.dll 等）。
///
/// <para>安全与合规边界：</para>
/// <list type="bullet">
/// <item>产品本身不随包分发任何闭源/专有语音库；只从用户显式指定的 <c>--speech-runtime</c> 或环境变量 <c>GALA11Y_SPEECH_RUNTIME</c> 复制。</item>
/// <item>白名单过滤：只复制已知语音运行期 DLL，绝不把目录里的无关文件塞进游戏目录。</item>
/// <item>架构检查：读取 PE 头（0x8664 = 64 位，0x014c = 32 位），优先匹配目标游戏位数；位数冲突时给出明确中文警告。</item>
/// <item>文件名对齐：Framework（Unity）查找 <c>nvdaControllerClient.dll</c>，Ren'Py 查找 <c>nvdaControllerClient64/32.dll</c>；按目标引擎自动补齐同字节别名并全部记入 WAL 账本以便回滚清除。</item>
/// </list>
/// </summary>
public static class SpeechRuntimeCollector
{
    public const string EnvironmentVariable = "GALA11Y_SPEECH_RUNTIME";

    private static readonly HashSet<string> AllowedDllNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "prism.dll",
        "nvdaControllerClient.dll",
        "nvdaControllerClient64.dll",
        "nvdaControllerClient32.dll",
        "Tolk.dll",
        "ZDSRAPI.dll",
        "ZDSRAPI_x64.dll",
        "SAAPI64.dll",
        "SAAPI32.dll",
        "dolapi32.dll",
    };

    /// <summary>解析有效来源路径：显式参数优先，其次环境变量 GALA11Y_SPEECH_RUNTIME。</summary>
    public static string? ResolveConfiguredPath(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return explicitPath.Trim();
        }

        var fromEnv = Environment.GetEnvironmentVariable(EnvironmentVariable);
        return string.IsNullOrWhiteSpace(fromEnv) ? null : fromEnv.Trim();
    }

    /// <summary>
    /// 为 Unity Mono 或 Ren'Py 收集语音运行期文件。
    /// <paramref name="targetBitness"/> 为 64 / 32 / 0（未知）。
    /// <paramref name="forRenpy"/> 为 true 时生成 Ren'Py 所需的 nvdaControllerClient64/32.dll 别名；否则生成 Unity 所需的 nvdaControllerClient.dll 别名。
    /// </summary>
    public static ForgeResult<List<CollectedSpeechFile>> Collect(
        string? directoryOrFile,
        int targetBitness,
        bool forRenpy,
        List<string> warnings)
    {
        var result = new List<CollectedSpeechFile>();
        var configured = ResolveConfiguredPath(directoryOrFile);
        if (string.IsNullOrWhiteSpace(configured))
        {
            return ForgeResult<List<CollectedSpeechFile>>.Success(result);
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(configured);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ForgeResult<List<CollectedSpeechFile>>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArgumentInvalid,
                $"语音运行期路径不合法：{ex.Message}",
                "用 --speech-runtime 指向包含 nvdaControllerClient*.dll 或 Tolk.dll 的目录或文件。"));
        }

        var sourcePaths = new List<string>();
        if (File.Exists(fullPath))
        {
            var fileName = Path.GetFileName(fullPath);
            if (!fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"语音运行期路径不是 DLL 文件（已忽略）：{fullPath}");
                return ForgeResult<List<CollectedSpeechFile>>.Success(result);
            }

            sourcePaths.Add(fullPath);
        }
        else if (Directory.Exists(fullPath))
        {
            try
            {
                foreach (var path in Directory.EnumerateFiles(fullPath, "*.dll", SearchOption.TopDirectoryOnly)
                             .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    var name = Path.GetFileName(path);
                    if (AllowedDllNames.Contains(name))
                    {
                        sourcePaths.Add(path);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return ForgeResult<List<CollectedSpeechFile>>.Failure(ForgeError.Create(
                    ForgeErrorCodes.Io,
                    $"读取语音运行期目录失败：{ex.Message}",
                    "检查目录权限后重试。"));
            }
        }
        else
        {
            warnings.Add($"语音运行期路径不存在：{fullPath}；本次未部署 NVDA/Tolk 运行库（将退回系统 SAPI 语音）。");
            return ForgeResult<List<CollectedSpeechFile>>.Success(result);
        }

        if (sourcePaths.Count == 0)
        {
            warnings.Add($"语音运行期目录中没有可识别的语音 DLL（nvdaControllerClient*.dll / Tolk.dll / ZDSRAPI*.dll）：{fullPath}。");
            return ForgeResult<List<CollectedSpeechFile>>.Success(result);
        }

        var rawCollected = new List<CollectedSpeechFile>();
        foreach (var path in sourcePaths)
        {
            var name = Path.GetFileName(path);
            try
            {
                PathSafety.ValidateRelative(name);
            }
            catch (ForgePathException ex)
            {
                return ForgeResult<List<CollectedSpeechFile>>.Failure(ex.Error);
            }

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return ForgeResult<List<CollectedSpeechFile>>.Failure(ForgeError.Create(
                    ForgeErrorCodes.Io,
                    $"读取语音 DLL 失败（{path}）：{ex.Message}",
                    "确认文件未被占用并具备读权限。"));
            }

            var bitness = ReadPeBitness(bytes);
            if (targetBitness is 32 or 64 && bitness is 32 or 64 && bitness != targetBitness)
            {
                // 如果同目录里还有正确位数的文件，安静跳过不匹配位数的；如果全是错位数，后面统一告警。
                continue;
            }

            rawCollected.Add(new CollectedSpeechFile(name, bytes, bitness, path));
        }

        if (rawCollected.Count == 0 && targetBitness is 32 or 64)
        {
            warnings.Add(
                $"语音运行期路径 {fullPath} 中的 DLL 位数与目标游戏（{targetBitness} 位）不匹配，已跳过复制以避免加载报错（错误码 193）。");
            return ForgeResult<List<CollectedSpeechFile>>.Success(result);
        }

        var byName = new Dictionary<string, CollectedSpeechFile>(StringComparer.OrdinalIgnoreCase);
        var prismFile = rawCollected.FirstOrDefault(f =>
            string.Equals(f.FileName, "prism.dll", StringComparison.OrdinalIgnoreCase));
        if (prismFile is not null)
        {
            // 统一语音出口（附录 B2/B7）：存在匹配位数的 prism.dll 时，只部署单一 prism.dll，不再复制旧厂商直连 DLL。
            byName[prismFile.FileName] = prismFile;
            result.Add(prismFile);
            return ForgeResult<List<CollectedSpeechFile>>.Success(result);
        }

        foreach (var file in rawCollected)
        {
            // 旧路径兼容：无 prism.dll 时按原规则收集。
            if (forRenpy && !file.FileName.StartsWith("nvdaControllerClient", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            byName[file.FileName] = file;
        }

        // 文件名对齐：确保 Unity 找到 nvdaControllerClient.dll，Ren'Py 找到 nvdaControllerClient64/32.dll。
        var nvdaSource = byName.Values.FirstOrDefault(f =>
            f.FileName.StartsWith("nvdaControllerClient", StringComparison.OrdinalIgnoreCase));
        if (nvdaSource is not null)
        {
            if (forRenpy)
            {
                var bits = targetBitness is 32 or 64 ? targetBitness : nvdaSource.Bitness;
                if (bits is 32 or 64)
                {
                    var expected = $"nvdaControllerClient{bits}.dll";
                    if (!byName.ContainsKey(expected))
                    {
                        byName[expected] = nvdaSource with { FileName = expected };
                    }
                }
            }
            else
            {
                // Unity Framework Nvda.cs 固定 DllImport("nvdaControllerClient.dll")
                if (!byName.ContainsKey("nvdaControllerClient.dll"))
                {
                    byName["nvdaControllerClient.dll"] = nvdaSource with { FileName = "nvdaControllerClient.dll" };
                }
            }
        }

        result.AddRange(byName.Values.OrderBy(f => f.FileName, StringComparer.OrdinalIgnoreCase));
        return ForgeResult<List<CollectedSpeechFile>>.Success(result);
    }

    /// <summary>只读扫描游戏根目录主 exe 的 PE 头判断游戏位数（64 / 32 / 0）。</summary>
    public static int DetectGameBitness(string? gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return 0;
        }

        try
        {
            var candidates = Directory.EnumerateFiles(gameDirectory, "*.exe", SearchOption.TopDirectoryOnly)
                .OrderByDescending(p =>
                {
                    var name = Path.GetFileName(p);
                    if (name.Contains("UnityCrashHandler", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith("unins", StringComparison.OrdinalIgnoreCase))
                    {
                        return -1L;
                    }

                    try
                    {
                        return new FileInfo(p).Length;
                    }
                    catch (IOException)
                    {
                        return 0L;
                    }
                })
                .ToList();

            foreach (var exe in candidates)
            {
                try
                {
                    using var stream = File.OpenRead(exe);
                    var header = new byte[Math.Min(4096, stream.Length)];
                    var read = stream.Read(header, 0, header.Length);
                    var bits = ReadPeBitness(header.AsSpan(0, read));
                    if (bits is 32 or 64)
                    {
                        return bits;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 跳过打不开的 exe。
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 忽略目录枚举异常。
        }

        return 0;
    }

    /// <summary>读取 PE 头机器码判断位数：64 / 32 / 0（非 PE 或损坏）。</summary>
    public static int ReadPeBitness(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 64 || bytes[0] != (byte)'M' || bytes[1] != (byte)'Z')
        {
            return 0;
        }

        var peOffset = BitConverter.ToInt32(bytes.Slice(60, 4));
        if (peOffset < 0 || peOffset + 6 > bytes.Length)
        {
            return 0;
        }

        if (bytes[peOffset] != (byte)'P' || bytes[peOffset + 1] != (byte)'E'
            || bytes[peOffset + 2] != 0 || bytes[peOffset + 3] != 0)
        {
            return 0;
        }

        var machine = BitConverter.ToUInt16(bytes.Slice(peOffset + 4, 2));
        return machine switch
        {
            0x8664 or 0xAA64 => 64, // AMD64 / ARM64
            0x014C => 32,           // x86
            _ => 0,
        };
    }
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Verify.Models;

namespace GalA11yForge.Verify;

/// <summary>
/// TyranoScript 安装账本（<c>&lt;game&gt;/.gala11y/install-manifest.json</c>）的只读视图。
/// 字段与 Build 部署器写出的账本对齐，多出的字段忽略；缺失字段按“没有记录”处理。
/// </summary>
public sealed class TyranoInstallManifest
{
    public int SchemaVersion { get; set; } = 1;

    public string? Kind { get; set; }

    public string? Family { get; set; }

    public string? GamePath { get; set; }

    public string? CreatedAt { get; set; }

    /// <summary>插件在游戏目录里的相对路径（默认 <c>data/others/gala11y/GalA11y_Tyrano.js</c>）。</summary>
    public string? PluginRelativePath { get; set; }

    /// <summary>账本标记已回滚时，安装类自检失去意义。</summary>
    public bool RolledBack { get; set; }

    public string? RolledBackAt { get; set; }

    // ---- 真实格式（TyranoDeployer 写出的 gala11y.tyrano-deploy/1 账本）----

    public string? DeploymentId { get; set; }

    public string? WorkspacePath { get; set; }

    public string? PluginName { get; set; }

    public string? PluginVersion { get; set; }

    public string IndexHtmlRelativePath { get; set; } = TyranoSpeechChecks.IndexHtmlRelativePath;

    /// <summary>安装前 index.html 的 SHA-256（与 <see cref="BackupSha256"/> 相等，除非 --force 沿用了最初基线）。</summary>
    public string? IndexHtmlShaBefore { get; set; }

    /// <summary>注入后 index.html 的 SHA-256；verify 用它确认页面没有被手改。</summary>
    public string? IndexHtmlShaAfter { get; set; }

    public string? InjectedLine { get; set; }

    public string BackupRelativePath { get; set; } = TyranoSpeechChecks.IndexHtmlBackupRelativePath;

    /// <summary>备份文件的 SHA-256（正常等于 <see cref="IndexHtmlShaBefore"/>）。</summary>
    public string? BackupSha256 { get; set; }

    /// <summary>部署新增的文件列表（真实格式）；插件条目按相对路径匹配。</summary>
    public List<TyranoInstallManifestNewFile> NewFiles { get; set; } = new();

    /// <summary>旧格式的 files[]（兼容用；新账本为空）。</summary>
    public List<TyranoInstallManifestFile> Files { get; set; } = new();
}

/// <summary>真实格式账本里的新增文件条目（TyranoDeployer.TyranoManifestFile）。</summary>
public sealed class TyranoInstallManifestNewFile
{
    public string RelativePath { get; set; } = string.Empty;

    public string Sha256 { get; set; } = string.Empty;

    public long Size { get; set; }
}

/// <summary>Tyrano 安装账本里的单个文件条目。</summary>
public sealed class TyranoInstallManifestFile
{
    public string RelativePath { get; set; } = string.Empty;

    /// <summary>add / replace / remove（账本里以字符串写出）。</summary>
    public string? Action { get; set; }

    public bool ExistedBefore { get; set; }

    /// <summary>备份相对路径（相对游戏目录）。</summary>
    public string? BackupPath { get; set; }

    public string? Sha256Before { get; set; }

    public string? Sha256After { get; set; }

    public long? SizeBefore { get; set; }

    public long? SizeAfter { get; set; }
}

/// <summary>
/// 一次 Tyrano 自检的结果：4 条检查组成了 <see cref="Checks"/>（与报告里是同一批对象）。
/// </summary>
public sealed class TyranoVerifyResult
{
    public List<VerifyCheck> Checks { get; } = new();

    public bool HasFail => Checks.Exists(check => check.Status == VerifyCheckStatus.Fail);

    public bool HasUnverified => Checks.Exists(check => check.Status == VerifyCheckStatus.Skip);

    public VerifyCheck? Find(string id)
        => Checks.Find(check => string.Equals(check.Id, id, StringComparison.Ordinal));
}

/// <summary>
/// TyranoScript（NW.js）自检：ts-installed / ts-registered / ts-backup / ts-speech。
/// <para>
/// 证据只允许出现相对文件名、计数与 SHA 前缀；不会写出台词原文或绝对路径。
/// 未提供日志、缺账本、文件不在预期位置等“判断不了”的情况一律记为 Unverified（skip），不算通过。
/// </para>
/// 与 RPG Maker 检查器隔离：日志时间字段是数字毫秒，账本布局也不同，不能混用。
/// </summary>
public static class TyranoSpeechChecks
{
    public const string CheckInstalledId = "ts-installed";

    public const string CheckRegisteredId = "ts-registered";

    public const string CheckBackupId = "ts-backup";

    public const string CheckSpeechId = "ts-speech";

    /// <summary>插件在游戏目录里的默认相对路径（设计契约 §5/§6）。</summary>
    public const string DefaultPluginRelativePath = "data/others/gala11y/GalA11y_Tyrano.js";

    /// <summary>真实部署账本的 Kind（TyranoDeployer.ManifestKind）。</summary>
    public const string DeployManifestKind = "gala11y.tyrano-deploy/1";

    /// <summary>旧版（RPG Maker 形状）账本的 Kind，只做容错识别。</summary>
    public const string LegacyManifestKind = "gala11y.tyrano.js-plugin/1";

    /// <summary>注入标签必须包含的脚本文件名（用于判断 index.html 是否含注入）。</summary>
    public const string InjectionMarker = "GalA11y_Tyrano.js";

    public const string ManifestDirectoryName = ".gala11y";

    public const string ManifestFileName = "install-manifest.json";

    public const string IndexHtmlRelativePath = "index.html";

    public const string IndexHtmlBackupRelativePath = "index.html.gala11y.bak";

    private const long MaxIndexHtmlBytes = 4 * 1024 * 1024;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// 跑 Tyrano 的 4 项自检，把结果并入 <paramref name="report"/>
    /// （Checks/Metrics/Unverified），返回各项结果。
    /// </summary>
    public static async Task<TyranoVerifyResult> RunAsync(
        VerifyReport report,
        VerifyOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(options);

        var result = new TyranoVerifyResult();
        var context = CheckContext.Create(options.GameDirectory);

        AddInstalled(report, result, context);
        AddRegistered(report, result, context);
        AddBackup(report, result, context);
        await AddSpeechAsync(report, result, options, context, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>ts-installed：插件存在且 SHA 与账本一致。</summary>
    private static void AddInstalled(VerifyReport report, TyranoVerifyResult result, CheckContext context)
    {
        const string id = CheckInstalledId;
        const string name = "Tyrano 插件安装";
        const string priority = VerifyPriority.P0;

        if (context.GameDirectory is null)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                "没有提供游戏目录，无法检查 Tyrano 插件安装。");
            return;
        }

        if (context.RolledBack)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                "安装账本标记已回滚（rolledBack=true）：安装自检不适用，重新 install 后再 verify。");
            return;
        }

        var pluginRelative = context.PluginRelative;
        var pluginFull = context.Resolve(pluginRelative);
        if (pluginFull is null)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                $"插件相对路径不安全（{pluginRelative}），无法检查。");
            return;
        }

        if (!File.Exists(pluginFull))
        {
            if (context.ManifestExists)
            {
                Add(report, result, id, name, priority, VerifyCheckStatus.Fail,
                    $"账本显示已安装，但插件文件不存在：{pluginRelative}。",
                    new[] { $"缺失文件：{pluginRelative}", "重新 install（或先 rollback 再 install）。" });
            }
            else
            {
                Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                    $"找不到插件 {pluginRelative}，也没有安装账本：未安装，不判通过。");
            }

            return;
        }

        var actualSha = Sha256File(pluginFull);
        if (actualSha is null)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                $"插件文件读不出来：{pluginRelative}；未验证，不判通过。");
            return;
        }

        var expected = context.PluginShaFromManifest();
        if (context.ManifestError is not null)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                $"安装账本读不出来（{context.ManifestError}）：插件 SHA 未验证，不判通过。");
            return;
        }

        if (!context.ManifestExists || expected is null)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                "没有安装账本（或账本里没有插件 SHA）：插件安装未验证，不判通过。",
                new[] { $"插件存在：{pluginRelative}（SHA {Short(actualSha)}）" });
            return;
        }

        if (!IsSha256(expected))
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                "账本里的插件 SHA 字段无效：安装未验证，不判通过。");
            return;
        }

        if (ShaEquals(expected, actualSha))
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Pass,
                $"插件已安装，SHA 与账本一致（{Short(actualSha)}）。",
                new[] { $"文件：{pluginRelative}" });
            return;
        }

        Add(report, result, id, name, priority, VerifyCheckStatus.Fail,
            $"插件 SHA 与账本不一致：账本 {Short(expected)}，实际 {Short(actualSha)}。",
            new[]
            {
                $"文件：{pluginRelative}",
                "插件可能被手改或安装不完整；重装前先 rollback，避免覆盖来源不明文件。",
            });
    }

    /// <summary>ts-registered：index.html 含注入 script 标签且备份存在。</summary>
    private static void AddRegistered(VerifyReport report, TyranoVerifyResult result, CheckContext context)
    {
        const string id = CheckRegisteredId;
        const string name = "Tyrano 页面注入";
        const string priority = VerifyPriority.P0;

        if (context.GameDirectory is null)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                "没有提供游戏目录，无法检查 index.html 注入。");
            return;
        }

        if (context.RolledBack)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                "安装账本标记已回滚：页面注入自检不适用。");
            return;
        }

        var indexFull = context.Resolve(IndexHtmlRelativePath);
        if (indexFull is null || !File.Exists(indexFull))
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                "找不到 index.html：无法判断页面注入，不判通过。");
            return;
        }

        string? indexText;
        try
        {
            var length = new FileInfo(indexFull).Length;
            if (length > MaxIndexHtmlBytes)
            {
                Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                    $"index.html 过大（{length} 字节）：跳过注入检查，不判通过。");
                return;
            }

            indexText = File.ReadAllText(indexFull, Utf8NoBom);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                $"index.html 读不出来（{ex.GetType().Name}）：注入未验证，不判通过。");
            return;
        }

        var tagPresent = indexText.Contains(InjectionMarker, StringComparison.OrdinalIgnoreCase);
        var backupExists = File.Exists(context.BackupFull);
        var expectedIndexSha = context.IndexShaAfterFromManifest();

        // 真实格式账本带 IndexHtmlShaAfter：注入标签 + 当前 SHA 必须都对上（防手改 index.html）。
        if (tagPresent && expectedIndexSha is not null)
        {
            var actualIndexSha = Sha256File(indexFull);
            if (actualIndexSha is null)
            {
                Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                    "index.html 读不出 SHA：注入未验证，不判通过。");
                return;
            }

            if (!ShaEquals(expectedIndexSha, actualIndexSha))
            {
                Add(report, result, id, name, priority, VerifyCheckStatus.Fail,
                    $"index.html SHA 与账本不一致：账本 {Short(expectedIndexSha)}，实际 {Short(actualIndexSha)}。",
                    new[]
                    {
                        $"文件：{IndexHtmlRelativePath}",
                        "index.html 可能被手改或注入不完整；先 rollback 再 install，避免覆盖不明改动。",
                    });
                return;
            }

            if (!backupExists)
            {
                Add(report, result, id, name, priority, VerifyCheckStatus.Fail,
                    "index.html 含注入标签且 SHA 与账本一致，但备份 index.html.gala11y.bak 不存在：无法回滚。",
                    new[] { "重新 install（先归档现状）可补齐备份；不要手动删标签。" });
                return;
            }

            Add(report, result, id, name, priority, VerifyCheckStatus.Pass,
                $"index.html 含注入标签，SHA 与账本一致（{Short(actualIndexSha)}），且备份存在。",
                new[]
                {
                    $"注入标记：{InjectionMarker}",
                    $"备份：{IndexHtmlBackupRelativePath}",
                });
            return;
        }

        if (tagPresent && backupExists)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Pass,
                "index.html 含注入标签，且备份 index.html.gala11y.bak 存在。",
                new[]
                {
                    $"注入标记：{InjectionMarker}",
                    $"备份：{IndexHtmlBackupRelativePath}",
                });
            return;
        }

        if (tagPresent)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Fail,
                "index.html 含注入标签，但备份 index.html.gala11y.bak 不存在：无法回滚。",
                new[] { "重新 install（先归档现状）可补齐备份；不要手动删标签。" });
            return;
        }

        if (backupExists)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Fail,
                "index.html 没有注入标签，但备份还在：补丁未生效，需要重新 install。",
                new[] { $"备份：{IndexHtmlBackupRelativePath}" });
            return;
        }

        if (context.ManifestExists)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Fail,
                "账本显示已安装，但 index.html 既没有注入标签，也没有备份：安装可能被破坏。",
                new[] { "先 rollback（若还能回滚），再 install。" });
            return;
        }

        Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
            "index.html 没有注入痕迹，也没有安装账本：未安装或已回滚，不判通过。");
    }

    /// <summary>ts-backup：index.html.gala11y.bak 存在且 SHA 与账本一致。</summary>
    private static void AddBackup(VerifyReport report, TyranoVerifyResult result, CheckContext context)
    {
        const string id = CheckBackupId;
        const string name = "Tyrano 备份核对";
        const string priority = VerifyPriority.P1;

        if (context.GameDirectory is null)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                "没有提供游戏目录，无法检查备份。");
            return;
        }

        if (context.RolledBack)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                "安装账本标记已回滚：备份核对不适用。");
            return;
        }

        var backupExists = File.Exists(context.BackupFull);
        if (!backupExists)
        {
            if (context.ManifestExists)
            {
                Add(report, result, id, name, priority, VerifyCheckStatus.Fail,
                    "账本显示已备份 index.html，但备份文件 index.html.gala11y.bak 不存在。",
                    new[] { "备份丢失后无法安全回滚；重新 install 会重建备份（旧账本归档）。" });
            }
            else
            {
                Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                    "没有备份文件 index.html.gala11y.bak，也没有安装账本：备份未验证，不判通过。");
            }

            return;
        }

        var actualSha = Sha256File(context.BackupFull);
        if (actualSha is null)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                "备份文件读不出来：备份未验证，不判通过。");
            return;
        }

        if (context.ManifestShaConflict)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Fail,
                "账本自身不一致：IndexHtmlShaBefore 与 BackupSha256 不同，无法判断备份基线。",
                new[] { "账本可能被手改或写入不完整；重新 install（会归档旧账本）后再 verify。" });
            return;
        }

        var expected = context.IndexShaBeforeFromManifest();
        if (context.ManifestError is not null)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                $"安装账本读不出来（{context.ManifestError}）：备份 SHA 未验证，不判通过。");
            return;
        }

        if (!context.ManifestExists || expected is null)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                "账本里没有 index.html 的原 SHA：备份未验证，不判通过。",
                new[] { $"备份存在：{IndexHtmlBackupRelativePath}（SHA {Short(actualSha)}）" });
            return;
        }

        if (!IsSha256(expected))
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                "账本里的 index.html 原 SHA 字段无效：备份未验证，不判通过。");
            return;
        }

        if (ShaEquals(expected, actualSha))
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Pass,
                $"备份 SHA 与账本一致（{Short(actualSha)}）。",
                new[] { $"备份：{IndexHtmlBackupRelativePath}" });
            return;
        }

        Add(report, result, id, name, priority, VerifyCheckStatus.Fail,
            $"备份 SHA 与账本不一致：账本 {Short(expected)}，实际 {Short(actualSha)}。",
            new[]
            {
                $"备份：{IndexHtmlBackupRelativePath}",
                "备份可能被手改；回滚前先人工确认，必要时用原始安装包恢复 index.html。",
            });
    }

    /// <summary>ts-speech：解析朗读日志并给出通过/失败/未验证。</summary>
    private static async Task AddSpeechAsync(
        VerifyReport report,
        TyranoVerifyResult result,
        VerifyOptions options,
        CheckContext context,
        CancellationToken cancellationToken)
    {
        const string id = CheckSpeechId;
        const string name = "Tyrano 朗读日志";
        const string priority = VerifyPriority.P1;

        if (context.RolledBack)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                "安装账本标记已回滚：朗读日志自检不适用。");
            return;
        }

        var speechLogPath = ResolveSpeechLogPath(options, context);
        if (speechLogPath is null)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                "未提供语音日志（--speech-log），游戏目录也没有 gala11y-speech.log：朗读未验证，不判通过。",
                new[] { $"默认路径：游戏目录/{TyranoSpeechLogInspector.LogFileName}" });
            return;
        }

        var logName = SafeFileName(speechLogPath);

        TyranoSpeechLogSummary summary;
        try
        {
            summary = await TyranoSpeechLogInspector
                .InspectAsync(speechLogPath, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                $"语音日志不存在：{logName}；朗读未验证，不判通过。");
            return;
        }
        catch (DirectoryNotFoundException)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                $"语音日志所在目录不存在：{logName}；朗读未验证，不判通过。");
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                $"语音日志读不出来（{ex.GetType().Name}）：朗读未验证，不判通过。");
            return;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                $"语音日志路径无效（{ex.GetType().Name}）：朗读未验证，不判通过。");
            return;
        }

        var metrics = SpeechMetrics(summary);

        if (summary.TotalLines == 0)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                "语音日志为空（0 行）：Tyrano 朗读未验证，不判通过。", null, metrics);
            return;
        }

        if (summary.A11ySpeechLines == 0)
        {
            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                $"日志里没有 [A11ySpeech] 行（共 {summary.TotalLines} 行其它内容）：朗读未验证，不判通过。",
                new[] { $"日志：{logName}" }, metrics);
            return;
        }

        if (summary.ValidLines == 0)
        {
            if (summary.ZeroLengthLines > 0 && summary.BadLines == 0)
            {
                Add(report, result, id, name, priority, VerifyCheckStatus.Fail,
                    $"有 {summary.ZeroLengthLines} 行 [A11ySpeech]，但 len 全是 0：公告层没有读到任何文本。",
                    new[]
                    {
                        $"日志：{logName}",
                        $"len=0 行：{summary.ZeroLengthLines}",
                        "检查 Tyrano 钩子是否拿到 message/名字/选项文本。",
                    },
                    metrics);
                return;
            }

            Add(report, result, id, name, priority, VerifyCheckStatus.Skip,
                $"有 {summary.A11ySpeechLines} 行 [A11ySpeech]，但有效行 0（其中格式不符 {summary.BadLines} 行）：朗读未验证，不判通过。",
                new[] { $"日志：{logName}" }, metrics);
            return;
        }

        var evidence = new List<string>
        {
            $"日志：{logName}",
            "只解析字段：[A11ySpeech] t=<ms> len=<n> hash=<8hex> seq=<n>；不读取台词原文。",
        };
        if (summary.Truncated)
        {
            evidence.Add($"日志较大（{summary.FileSize} 字节），只读取尾部，统计仅覆盖最后一段。");
        }

        if (summary.BadLines > 0)
        {
            evidence.Add($"另有 {summary.BadLines} 行 [A11ySpeech] 不符合约定格式（插件版本可能不一致）。");
        }

        if (summary.ZeroLengthLines > 0)
        {
            evidence.Add($"len=0 行：{summary.ZeroLengthLines}（公告层收到空文本，未计入有效朗读）。");
        }

        if (summary.ConsecutiveRepeats > 0)
        {
            evidence.Add($"连续重复：{summary.ConsecutiveRepeats} 行（相邻有效行 hash 相同），可能是重复朗读，需人耳确认。");
        }

        Add(report, result, id, name, priority, VerifyCheckStatus.Pass,
            $"解析 {summary.ValidLines} 行有效朗读记录：唯一 hash {summary.UniqueHashes}，连续重复 {summary.ConsecutiveRepeats} 行，len=0 行 {summary.ZeroLengthLines}。",
            evidence,
            metrics);
    }

    private static void Add(
        VerifyReport report,
        TyranoVerifyResult result,
        string id,
        string name,
        string priority,
        VerifyCheckStatus status,
        string detail,
        IEnumerable<string>? evidence = null,
        Dictionary<string, double>? metrics = null)
    {
        var check = new VerifyCheck
        {
            Id = id,
            Name = name,
            Priority = priority,
            Status = status,
            Detail = detail,
        };

        if (evidence is not null)
        {
            foreach (var item in evidence)
            {
                if (!string.IsNullOrWhiteSpace(item) && !check.Evidence.Contains(item))
                {
                    check.Evidence.Add(item);
                }
            }
        }

        if (metrics is not null)
        {
            foreach (var pair in metrics)
            {
                check.Metrics[pair.Key] = pair.Value;
                report.Metrics[pair.Key] = pair.Value;
            }
        }

        report.Checks.Add(check);
        result.Checks.Add(check);

        if (status == VerifyCheckStatus.Skip)
        {
            var text = $"{id}：{detail}";
            if (!report.Unverified.Contains(text))
            {
                report.Unverified.Add(text);
            }
        }
    }

    private static Dictionary<string, double> SpeechMetrics(TyranoSpeechLogSummary summary) => new(StringComparer.Ordinal)
    {
        ["tsSpeechTotalLines"] = summary.TotalLines,
        ["tsSpeechA11yLines"] = summary.A11ySpeechLines,
        ["tsSpeechValidLines"] = summary.ValidLines,
        ["tsSpeechZeroLengthLines"] = summary.ZeroLengthLines,
        ["tsSpeechUniqueHashes"] = summary.UniqueHashes,
        ["tsSpeechConsecutiveRepeats"] = summary.ConsecutiveRepeats,
        ["tsSpeechBadLines"] = summary.BadLines,
        ["tsSpeechOtherLines"] = summary.OtherLines,
    };

    private static string? ResolveSpeechLogPath(VerifyOptions options, CheckContext context)
    {
        if (!string.IsNullOrWhiteSpace(options.SpeechLogPath))
        {
            return options.SpeechLogPath;
        }

        var defaultPath = context.DefaultSpeechLogFull;
        return defaultPath is not null && File.Exists(defaultPath) ? defaultPath : null;
    }

    private static string SafeFileName(string path)
    {
        try
        {
            var name = Path.GetFileName(path);
            return string.IsNullOrWhiteSpace(name) ? TyranoSpeechLogInspector.LogFileName : name;
        }
        catch (ArgumentException)
        {
            return TyranoSpeechLogInspector.LogFileName;
        }
    }

    private static bool IsSha256(string? value)
    {
        if (value is null || value.Length != 64)
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (!Uri.IsHexDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ShaEquals(string expected, string actual)
        => string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);

    private static string Short(string sha) => sha.Length <= 8 ? sha : sha[..8];

    private static string? Sha256File(string path)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 81920,
                FileOptions.SequentialScan);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed class CheckContext
    {
        public string? GameDirectory { get; private init; }

        public string ManifestRelativePath { get; private init; } = string.Empty;

        public bool ManifestExists { get; private init; }

        public string? ManifestError { get; private init; }

        public TyranoInstallManifest? Manifest { get; private init; }

        public bool RolledBack { get; private init; }

        public string PluginRelative { get; private init; } = DefaultPluginRelativePath;

        public string IndexFull { get; private init; } = string.Empty;

        public string BackupFull { get; private init; } = string.Empty;

        public string? DefaultSpeechLogFull { get; private init; }

        public static CheckContext Create(string? gameDirectory)
        {
            if (string.IsNullOrWhiteSpace(gameDirectory))
            {
                return new CheckContext();
            }

            var root = gameDirectory!;
            var manifestRelative = $"{ManifestDirectoryName}/{ManifestFileName}";
            var manifestFull = TryResolve(root, manifestRelative);
            var manifestExists = manifestFull is not null && File.Exists(manifestFull);

            TyranoInstallManifest? manifest = null;
            string? manifestError = null;
            if (manifestExists)
            {
                try
                {
                    var json = File.ReadAllText(manifestFull!, Utf8NoBom);
                    manifest = ForgeJson.Deserialize<TyranoInstallManifest>(json);
                    if (manifest is null)
                    {
                        manifestError = "内容为空";
                    }
                    else if (!string.IsNullOrWhiteSpace(manifest.Kind)
                             && !string.Equals(manifest.Kind, DeployManifestKind, StringComparison.OrdinalIgnoreCase)
                             && !string.Equals(manifest.Kind, LegacyManifestKind, StringComparison.OrdinalIgnoreCase))
                    {
                        manifestError = $"账本 kind 无法识别（{manifest.Kind}）";
                        manifest = null;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
                {
                    manifestError = ex.GetType().Name;
                }
            }

            var pluginRelative = string.IsNullOrWhiteSpace(manifest?.PluginRelativePath)
                ? DefaultPluginRelativePath
                : NormalizeRelative(manifest!.PluginRelativePath!);

            return new CheckContext
            {
                GameDirectory = root,
                ManifestRelativePath = manifestRelative,
                ManifestExists = manifestExists,
                ManifestError = manifestError,
                Manifest = manifest,
                RolledBack = manifest is not null && manifest.RolledBack,
                PluginRelative = pluginRelative,
                IndexFull = TryResolve(root, IndexHtmlRelativePath) ?? string.Empty,
                BackupFull = TryResolve(root, IndexHtmlBackupRelativePath) ?? string.Empty,
                DefaultSpeechLogFull = TryResolve(root, TyranoSpeechLogInspector.LogFileName),
            };
        }

        public string? Resolve(string relativePath) =>
            GameDirectory is null ? null : TryResolve(GameDirectory, relativePath);

        public TyranoInstallManifestFile? FindFileEntry(string relativePath)
        {
            if (Manifest is null)
            {
                return null;
            }

            var wanted = NormalizeRelative(relativePath);
            foreach (var file in Manifest.Files)
            {
                if (file is null || string.IsNullOrWhiteSpace(file.RelativePath))
                {
                    continue;
                }

                if (string.Equals(NormalizeRelative(file.RelativePath), wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return file;
                }
            }

            return null;
        }

        /// <summary>真实格式账本：按相对路径找 NewFiles 条目。</summary>
        public TyranoInstallManifestNewFile? FindNewFileEntry(string relativePath)
        {
            if (Manifest?.NewFiles is null)
            {
                return null;
            }

            var wanted = NormalizeRelative(relativePath);
            foreach (var file in Manifest.NewFiles)
            {
                if (file is null || string.IsNullOrWhiteSpace(file.RelativePath))
                {
                    continue;
                }

                if (string.Equals(NormalizeRelative(file.RelativePath), wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return file;
                }
            }

            return null;
        }

        /// <summary>插件 SHA：真实格式 NewFiles 优先，旧格式 files[] 容错。</summary>
        public string? PluginShaFromManifest()
        {
            var entry = FindNewFileEntry(PluginRelative);
            if (entry is not null && IsSha256(entry.Sha256))
            {
                return entry.Sha256;
            }

            var legacy = FindFileEntry(PluginRelative);
            return legacy is not null && IsSha256(legacy.Sha256After) ? legacy.Sha256After : null;
        }

        /// <summary>注入后 index.html 的 SHA：真实格式 IndexHtmlShaAfter 优先，旧格式容错。</summary>
        public string? IndexShaAfterFromManifest()
        {
            if (Manifest is not null && IsSha256(Manifest.IndexHtmlShaAfter))
            {
                return Manifest.IndexHtmlShaAfter;
            }

            var legacy = FindFileEntry(IndexHtmlRelativePath);
            return legacy is not null && IsSha256(legacy.Sha256After) ? legacy.Sha256After : null;
        }

        /// <summary>安装前 index.html 的 SHA：IndexHtmlShaBefore 优先，其次 BackupSha256，最后旧格式。</summary>
        public string? IndexShaBeforeFromManifest()
        {
            if (Manifest is not null)
            {
                if (IsSha256(Manifest.IndexHtmlShaBefore))
                {
                    return Manifest.IndexHtmlShaBefore;
                }

                if (IsSha256(Manifest.BackupSha256))
                {
                    return Manifest.BackupSha256;
                }
            }

            var legacy = FindFileEntry(IndexHtmlRelativePath);
            return legacy is not null && IsSha256(legacy.Sha256Before) ? legacy.Sha256Before : null;
        }

        /// <summary>账本自身不一致：IndexHtmlShaBefore 与 BackupSha256 都有效但不相等。</summary>
        public bool ManifestShaConflict => Manifest is not null
            && IsSha256(Manifest.IndexHtmlShaBefore)
            && IsSha256(Manifest.BackupSha256)
            && !ShaEquals(Manifest.IndexHtmlShaBefore!, Manifest.BackupSha256!);
    }

    private static string NormalizeRelative(string path)
        => path.Replace('\\', '/').TrimStart('/');

    private static string? TryResolve(string root, string relativePath)
    {
        try
        {
            var normalized = NormalizeRelative(relativePath);
            if (normalized.Length == 0
                || normalized.Contains("..", StringComparison.Ordinal)
                || Path.IsPathRooted(normalized))
            {
                return null;
            }

            var rootFull = Path.GetFullPath(root);
            var full = Path.GetFullPath(
                Path.Combine(rootFull, normalized.Replace('/', Path.DirectorySeparatorChar)));

            var prefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
                ? rootFull
                : rootFull + Path.DirectorySeparatorChar;
            return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return null;
        }
    }
}

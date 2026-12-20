using GalA11yForge.Core.Results;

namespace GalA11yForge.Cli;

/// <summary>CLI 退出码。0 成功、2 参数错误、3 依赖/能力缺失、4 引擎不支持、5 部分成功；1 用于未预期内部错误。</summary>
public static class ExitCodes
{
    public const int Success = 0;
    public const int InternalError = 1;
    public const int ArgumentError = 2;
    public const int DependencyMissing = 3;
    public const int EngineUnsupported = 4;
    public const int PartialSuccess = 5;

    public static int FromError(ForgeError? error)
    {
        if (error is null)
        {
            return Success;
        }

        return error.Code switch
        {
            ForgeErrorCodes.ArgumentInvalid or ForgeErrorCodes.PathUnsafe or ForgeErrorCodes.ProfileInvalid
                => ArgumentError,
            ForgeErrorCodes.DependencyMissing or ForgeErrorCodes.NotImplemented or ForgeErrorCodes.AdapterNotFound
                or ForgeErrorCodes.AdapterInvalid or ForgeErrorCodes.Io or ForgeErrorCodes.TransactionOpen
                => DependencyMissing,
            ForgeErrorCodes.EngineUnsupported => EngineUnsupported,
            CliErrorCodes.NotInstalled => DependencyMissing,
            ForgeErrorCodes.Partial or ForgeErrorCodes.ArtifactMissing or ForgeErrorCodes.ArtifactInvalid
                or ForgeErrorCodes.GenerateEdits or ForgeErrorCodes.GenerateStale
                or ForgeErrorCodes.RollbackConflict
                => PartialSuccess,
            ForgeErrorCodes.GameWriteDenied => ArgumentError,
            _ => InternalError,
        };
    }
}

/// <summary>CLI 层自己的错误码（不属于 Core 契约，但需要在 --json 里给出稳定代码）。</summary>
public static class CliErrorCodes
{
    /// <summary>verify 时没有检测到已安装的补丁：先 install，不能当成功/跳过。</summary>
    public const string NotInstalled = "E_NOT_INSTALLED";
}

public enum CliCommand
{
    None = 0,
    Detect,
    Analyze,
    Plan,
    Generate,
    Build,
    Install,
    Verify,
    Report,
    Clarify,
    Doctor,
    Diagnose,
    Tools,
    Serve,
    Auto,
    Scan,
    Tuning,
    Help,
    Version,
}

/// <summary>解析后的命令行。路径保留用户原样，由 CliApplication 做存在性与安全校验。</summary>
public sealed class CliOptions
{
    public CliCommand Command { get; init; }

    public string? GamePath { get; init; }

    public string? OutputPath { get; init; }

    public string? WorkspacePath { get; init; }

    public bool Json { get; init; }

    public bool DryRun { get; init; }

    public bool Verbose { get; init; }

    public bool Advanced { get; init; }

    /// <summary>install/build 使用的 BepInEx 离线包路径；为空时在工作区缓存里找。</summary>
    public string? BepInExPath { get; init; }

    /// <summary>
    /// 语音运行期 DLL 目录（Tolk.dll、nvdaControllerClient64.dll 等，用户自备、不随产品分发）。
    /// 为空时 IL2CPP 安装仍会继续，但会警告“很可能无法朗读”。
    /// </summary>
    public string? SpeechRuntimePath { get; init; }

    /// <summary>
    /// verify 用的语音日志路径：给“安装后到底有没有发声”检查用。
    /// 为空时自动找 BepInEx/LogOutput.log 或 Ren'Py 的 a11y_speech.log。
    /// </summary>
    public string? SpeechLogPath { get; init; }

    /// <summary>verify --rollback：先按安装清单回滚，再跑回滚后检查。</summary>
    public bool Rollback { get; init; }

    /// <summary>install --force：允许覆盖已存在的部署（默认拒绝二次部署）。</summary>
    public bool Force { get; init; }

    /// <summary>
    /// build/install --reuse：不重新生成，复用 03-generate 里已改过代码的工程。
    /// 只会校验计划指纹；计划（tuning/profile）变了会报 E_GENERATE_STALE。
    /// </summary>
    public bool Reuse { get; init; }

    /// <summary>
    /// install --reuse-build（别名 --no-regenerate）：跳过 analyze/plan/generate/build，
    /// 直接拿 04-build/build.json（缺失时退到 work/build-*）里的已有产物安装。
    /// 和 --reuse 互斥：--reuse 复用生成工程但仍会构建，--reuse-build 连构建都跳过。
    /// </summary>
    public bool ReuseBuild { get; init; }

    /// <summary>
    /// --allow-missing-hook：显式允许 addHooks 指向分析没发现的方法。
    /// 默认拒绝（E_PROFILE_INVALID）；放行时该补丁点会标成“存在性未校验”并写 tuning 警告。
    /// </summary>
    public bool AllowMissingHook { get; init; }

    /// <summary>--option key=value：覆盖 profile.options 的运行时选项（可重复）。</summary>
    public Dictionary<string, string> OptionOverrides { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>tools 的子命令：list / install / prune；为空或 re 时沿用旧的 RE 工具检查。</summary>
    public string? Subcommand { get; init; }

    /// <summary>tools install 的工具 id（清单里的 id）。</summary>
    public string? ToolId { get; init; }

    /// <summary>--manifest：换一份 tools-manifest.json（发布包/测试自带清单时用）。</summary>
    public string? ToolsManifestPath { get; init; }

    /// <summary>--cache-root：工具缓存根；为空时用 %LOCALAPPDATA%\GalA11yForge\cache\tools。</summary>
    public string? ToolsCacheRoot { get; init; }

    /// <summary>--from：离线安装的本地 zip（也接受 file:// 或 http(s)，网络需同时 --yes）。</summary>
    public string? ToolSourcePath { get; init; }

    /// <summary>--yes：明确允许 forge tools install 联网下载（默认一律不联网）。</summary>
    public bool Yes { get; init; }

    /// <summary>--apply：prune 真正删除（默认只报告，不删）。</summary>
    public bool Apply { get; init; }

    /// <summary>serve 监听端口（默认 30705）；只监听 127.0.0.1，不对外网开放。</summary>
    public int? ServePort { get; init; }

    /// <summary>serve 的 Bearer 令牌；为空时不鉴权（仅本机使用）。</summary>
    public string? ServeToken { get; init; }

    /// <summary>clarify 的答案：--answer id=值（可重复）。</summary>
    public List<string> ClarificationAnswers { get; init; } = new();

    /// <summary>clarify --interactive：在终端里逐题询问（可跳过）。</summary>
    public bool Interactive { get; init; }

    /// <summary>auto --resume：从 games/&lt;slug&gt;/auto/state.json 的断点继续。</summary>
    public bool Resume { get; init; }

    /// <summary>auto --confirm：安装前必须显式确认；未同时给 --yes 时停在等待人工。</summary>
    public bool Confirm { get; init; }

    /// <summary>auto --launch：验证阶段自动启动游戏并等待语音日志（试验性）。</summary>
    public bool Launch { get; init; }

    /// <summary>auto --no-rollback：失败后不自动回滚（默认自动回滚）。</summary>
    public bool NoRollback { get; init; }

    /// <summary>scan --root / --roots：额外扫描的游戏库根目录列表（可重复或用分号分隔）。</summary>
    public List<string> ScanRoots { get; init; } = new();

    /// <summary>scan --no-steam：跳过自动发现本机 Steam 库目录。</summary>
    public bool NoSteam { get; init; }
}

public sealed class CliParseResult
{
    public CliOptions? Options { get; init; }

    public ForgeError? Error { get; init; }

    public bool HelpRequested { get; init; }

    public bool VersionRequested { get; init; }
}

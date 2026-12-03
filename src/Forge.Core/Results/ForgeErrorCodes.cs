namespace GalA11yForge.Core.Results;

/// <summary>
/// 稳定错误码。适配器作者只应依赖这些字符串，不要依赖异常文本。
/// 与 CLI 退出码的映射见 docs/06-接口契约-v1.md。
/// </summary>
public static class ForgeErrorCodes
{
    public const string ArgumentInvalid = "E_ARG_INVALID";
    public const string PathUnsafe = "E_PATH_UNSAFE";
    public const string GameWriteDenied = "E_GAME_WRITE_DENIED";
    public const string DependencyMissing = "E_DEPENDENCY_MISSING";
    public const string EngineUnsupported = "E_ENGINE_UNSUPPORTED";
    public const string NotImplemented = "E_NOT_IMPLEMENTED";
    public const string Partial = "E_PARTIAL";
    public const string Io = "E_IO";
    public const string AdapterNotFound = "E_ADAPTER_NOT_FOUND";
    public const string AdapterInvalid = "E_ADAPTER_INVALID";
    public const string ProfileInvalid = "E_PROFILE_INVALID";
    public const string ArtifactMissing = "E_ARTIFACT_MISSING";
    public const string ArtifactInvalid = "E_ARTIFACT_INVALID";

    /// <summary>生成工程里有被改过的文件；不静默覆盖，给 --reuse / --force 两条路。</summary>
    public const string GenerateEdits = "E_GENERATE_EDITS";

    /// <summary>--reuse 时 plan 指纹与生成工程记录的不一致（或旧工程没有指纹）。</summary>
    public const string GenerateStale = "E_GENERATE_STALE";

    /// <summary>同一游戏存在未完成的安装事务（上次安装中断）：先恢复/回滚，禁止叠加写入。</summary>
    public const string TransactionOpen = "E_TRANSACTION_OPEN";

    /// <summary>回滚/恢复遇到冲突：目标文件在安装后被修改，拒绝覆盖。</summary>
    public const string RollbackConflict = "E_ROLLBACK_CONFLICT";

    public const string Internal = "E_INTERNAL";
}

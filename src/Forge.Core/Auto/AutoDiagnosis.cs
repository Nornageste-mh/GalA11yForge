using GalA11yForge.Core.Results;

namespace GalA11yForge.Core.Auto;

/// <summary>可执行的安全修复动作。只允许不改游戏资源、不覆盖用户改动、不绕过授权。</summary>
public enum AutoRepairKind
{
    None = 0,

    /// <summary>重新执行当前阶段（重新探测依赖/重新读取状态）。</summary>
    RetryStage = 1,

    /// <summary>重新解析依赖（可能刚把离线包放进缓存）。</summary>
    RefreshDependencies = 2,

    /// <summary>允许时启动游戏并等待语音日志后重跑验证。</summary>
    RelaunchGame = 3,

    /// <summary>只回滚，不继续。</summary>
    Rollback = 4,
}

public sealed class AutoRepairAction
{
    public string Id { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public AutoRepairKind Kind { get; set; }

    /// <summary>是否属于安全自动修复（不碰游戏资源与用户文件）。</summary>
    public bool Safe { get; set; }
}

/// <summary>失败诊断：说清“最可能的原因 + 能安全自动做什么 + 必须人工做什么”。</summary>
public sealed class AutoDiagnosis
{
    public string Summary { get; set; } = string.Empty;

    public string LikelyCause { get; set; } = string.Empty;

    public AutoStage Stage { get; set; }

    public string? ErrorCode { get; set; }

    public bool CanAutoRepair { get; set; }

    public List<AutoRepairAction> SafeRepairs { get; set; } = new();

    public List<AutoTodo> HumanTodos { get; set; } = new();

    public List<string> Evidence { get; set; } = new();
}

/// <summary>
/// 规则式诊断器。只做“解释 + 安全动作建议”，不做代码级自动改写：
/// 自动修复的边界是重试、重新探测依赖、按用户允许重启游戏后复验、以及回滚。
/// </summary>
public static class AutoDiagnosisEngine
{
    public static AutoDiagnosis Diagnose(AutoStage stage, ForgeError? error, AutoRunState? state = null)
    {
        var code = error?.Code;
        var message = error?.Message ?? string.Empty;
        var diagnosis = new AutoDiagnosis
        {
            Stage = stage,
            ErrorCode = code,
            Summary = $"{stage.DisplayName()}失败" + (code is null ? "。" : $"（{code}）。"),
        };

        if (state is not null)
        {
            diagnosis.Evidence.AddRange(state.Stages
                .Where(s => s.Status is AutoStageStatus.Failed or AutoStageStatus.WaitingForHuman)
                .Select(s => $"{s.Stage.WireName()}: {s.Summary}"));
        }

        if (stage == AutoStage.Dependencies || code == ForgeErrorCodes.DependencyMissing)
        {
            diagnosis.LikelyCause = "缺少构建/安装/分析必需的依赖，或依赖路径未被发现。";
            diagnosis.CanAutoRepair = true;
            diagnosis.SafeRepairs.Add(new AutoRepairAction
            {
                Id = "refresh-deps",
                Description = "重新探测依赖（缓存/随包目录/显式路径），不改游戏目录。",
                Kind = AutoRepairKind.RefreshDependencies,
                Safe = true,
            });
            diagnosis.HumanTodos.Add(AutoTodo.Create(
                "X-DEP",
                "补齐缺失依赖后重跑",
                error?.Suggestion ?? "按错误提示放置离线包或安装 SDK，然后 forge auto --resume。",
                AutoTodoCategory.Dependency,
                blocking: true,
                suggestedCommand: "forge tools list"));
            return diagnosis;
        }

        if (stage is AutoStage.Generate or AutoStage.Build
            && code is ForgeErrorCodes.Io or ForgeErrorCodes.Internal)
        {
            diagnosis.LikelyCause = "构建/生成过程中出现瞬时 IO 或子进程问题（文件占用、超时、磁盘）。";
            diagnosis.CanAutoRepair = true;
            diagnosis.SafeRepairs.Add(new AutoRepairAction
            {
                Id = "retry-stage",
                Description = "关闭占用后重试当前阶段；不覆盖用户改动。",
                Kind = AutoRepairKind.RetryStage,
                Safe = true,
            });
            diagnosis.HumanTodos.Add(AutoTodo.Create(
                "X-IO",
                "检查磁盘空间、杀软隔离与文件占用",
                "确认游戏/编辑器未占用 03-generate、04-build 目录后重试。",
                AutoTodoCategory.Environment,
                blocking: false));
            return diagnosis;
        }

        if (code == ForgeErrorCodes.GenerateEdits)
        {
            diagnosis.LikelyCause = "生成工程里有手工修改，工具拒绝静默覆盖。";
            diagnosis.HumanTodos.Add(AutoTodo.Create(
                "X-EDITS",
                "手工改动需要你决定：保留还是备份后重生成",
                error?.Suggestion ?? "用 forge build --reuse 保留改动，或用 forge generate --force 先备份再重生成。",
                AutoTodoCategory.Manual,
                blocking: true,
                suggestedCommand: "forge auto --game <游戏目录> --resume"));
            return diagnosis;
        }

        if (code == ForgeErrorCodes.EngineUnsupported
            && (message.Contains("覆盖层", StringComparison.Ordinal) || message.Contains("旧补丁", StringComparison.Ordinal)))
        {
            diagnosis.LikelyCause = "游戏目录里已有一套旧的无障碍覆盖层，两套混装会冲突。";
            diagnosis.HumanTodos.Add(AutoTodo.Create(
                "X-LEGACY",
                "先卸载旧覆盖层再安装",
                error?.Suggestion ?? "运行旧补丁的卸载脚本或手工删除 game/a11y_* 覆盖层，然后 --resume。",
                AutoTodoCategory.GameSpecific,
                blocking: true,
                suggestedCommand: "forge auto --game <游戏目录> --resume"));
            return diagnosis;
        }

        if (code == ForgeErrorCodes.EngineUnsupported)
        {
            diagnosis.LikelyCause = "引擎/运行库不在可自动处理范围内（未知引擎、加载器被裁剪或适配器缺失）。";
            diagnosis.HumanTodos.Add(AutoTodo.Create(
                "X-UNSUPPORTED",
                "该游戏当前无法一键自动处理",
                error?.Suggestion ?? "查看 auto 报告里的能力评估与人工处理路径；不要绕过 DRM/反作弊。",
                AutoTodoCategory.Capability,
                blocking: true));
            return diagnosis;
        }

        if (stage is AutoStage.Verify)
        {
            diagnosis.LikelyCause = "静态自检通过但运行期证据不足（未启动游戏 / 语音日志没有新行 / 钩子未被调用）。";
            diagnosis.CanAutoRepair = true;
            diagnosis.SafeRepairs.Add(new AutoRepairAction
            {
                Id = "relaunch-verify",
                Description = "在允许时启动游戏、等待语音日志增长后重新验证（不会修改游戏文件）。",
                Kind = AutoRepairKind.RelaunchGame,
                Safe = true,
            });
            diagnosis.HumanTodos.Add(AutoTodo.Create(
                "X-VERIFY",
                "人工体验验收：启动游戏听 3 句正文与 1 个选项",
                "自动验证只能证明插件加载与日志证据；是否真的听到必须人耳确认。",
                AutoTodoCategory.Verification,
                blocking: true,
                suggestedCommand: "forge auto --game <游戏目录> --resume"));
            return diagnosis;
        }

        if (stage is AutoStage.Install or AutoStage.Backup)
        {
            diagnosis.LikelyCause = "写游戏目录失败或备份/账本校验不通过。";
            diagnosis.CanAutoRepair = true;
            diagnosis.SafeRepairs.Add(new AutoRepairAction
            {
                Id = "retry-install",
                Description = "确认游戏未运行后重试安装；部署器会先备份并按账本回滚。",
                Kind = AutoRepairKind.RetryStage,
                Safe = true,
            });
            diagnosis.SafeRepairs.Add(new AutoRepairAction
            {
                Id = "rollback",
                Description = "按安装账本回滚已写入的文件。",
                Kind = AutoRepairKind.Rollback,
                Safe = true,
            });
            diagnosis.HumanTodos.Add(AutoTodo.Create(
                "X-INSTALL",
                "确认游戏已退出、目录可写、磁盘有余量",
                error?.Suggestion ?? "关闭游戏/杀软占用后重试；必要时先回滚。",
                AutoTodoCategory.Install,
                blocking: true,
                suggestedCommand: "forge verify --rollback --force --game <游戏目录>"));
            return diagnosis;
        }

        diagnosis.LikelyCause = "未归类的失败；保留原始错误与阶段产物供人工定位。";
        diagnosis.HumanTodos.Add(AutoTodo.Create(
            "X-UNKNOWN",
            "按错误详情与阶段产物人工定位",
            error?.Message,
            AutoTodoCategory.Manual,
            blocking: true));
        return diagnosis;
    }
}

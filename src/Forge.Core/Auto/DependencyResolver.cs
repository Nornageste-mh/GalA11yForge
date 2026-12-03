using GalA11yForge.Core.Results;
using GalA11yForge.Core.Tools;

namespace GalA11yForge.Core.Auto;

/// <summary>依赖类别。决定“缺了能否自动补、补之前要不要用户同意”。</summary>
public enum DependencyKind
{
    GameArtifact = 0,
    LoaderPackage = 1,
    Framework = 2,
    Tool = 3,
    DotNetRuntime = 4,
    Interop = 5,
    SpeechRuntime = 6,
}

public enum DependencyStatus
{
    Unknown = 0,
    Present = 1,
    Missing = 2,

    /// <summary>可由流水线自动补齐（随包/离线缓存/已明确允许联网）。</summary>
    AutoInstallable = 3,

    /// <summary>必须人工提供（下载受许可限制、需要登录、或不允许自动联网）。</summary>
    ManualRequired = 4,
}

/// <summary>某个策略需要的一项依赖。</summary>
public sealed class DependencyRequirement
{
    public string Id { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public DependencyKind Kind { get; set; }

    public bool Required { get; set; } = true;

    /// <summary>是否可由流水线在本地/随包自动补齐（不联网）。</summary>
    public bool AutoInstallable { get; set; }

    /// <summary>是否允许在 --yes 下联网下载补齐。</summary>
    public bool Downloadable { get; set; }

    /// <summary>下载来源（https）。只有同时固定版本与 sha256 才允许自动下载。</summary>
    public string? SourceUrl { get; set; }

    /// <summary>固定版本号（不接受 latest/范围）。</summary>
    public string? PinnedVersion { get; set; }

    /// <summary>固定 sha256（自动下载必须提供）。</summary>
    public string? Sha256 { get; set; }

    public string? License { get; set; }

    public string? SourceHint { get; set; }

    public string? Remediation { get; set; }
}

/// <summary>环境探测结果（由 CLI 用现有 ToolResolver/BepInExLocator/interop 探针填充）。</summary>
public sealed class DependencyProbeResult
{
    public string Id { get; set; } = string.Empty;

    public bool Present { get; set; }

    public string? Path { get; set; }

    public string? Version { get; set; }

    public string? Source { get; set; }

    public string? Detail { get; set; }
}

public sealed class DependencyItem
{
    public string Id { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public DependencyKind Kind { get; set; }

    public bool Required { get; set; }

    public DependencyStatus Status { get; set; } = DependencyStatus.Unknown;

    public string? Path { get; set; }

    public string? Version { get; set; }

    public string? Source { get; set; }

    public string? License { get; set; }

    public string? SourceHint { get; set; }

    public string? Remediation { get; set; }

    public bool Blocking { get; set; }

    /// <summary>若通过联网自动补齐：策略判定摘要（来源/版本/sha/许可）；未尝试下载时为空。</summary>
    public string? DownloadDecision { get; set; }

    public string? Detail { get; set; }
}

public sealed class DependencyResolutionReport
{
    public int SchemaVersion { get; set; } = 1;

    public List<DependencyItem> Items { get; set; } = new();

    /// <summary>必需依赖都已就绪或可自动补齐。</summary>
    public bool Ready { get; set; }

    public List<string> BlockingMissing { get; set; } = new();

    public List<string> AutoInstallable { get; set; } = new();

    public List<string> ManualRequired { get; set; } = new();

    public List<string> Notes { get; set; } = new();

    public List<AutoTodo> Todos { get; set; } = new();
}

/// <summary>
/// 统一依赖解析：把“策略需要什么”变成“现在缺什么、缺的能不能自动补、补不了要用户做什么”。
/// 不做任何网络访问；网络下载只由上层在显式 --yes 后调用 ToolInstaller。
/// </summary>
public static class DependencyResolver
{
    public static DependencyResolutionReport Resolve(
        IEnumerable<DependencyRequirement> requirements,
        IReadOnlyDictionary<string, DependencyProbeResult> probes,
        bool allowAutoInstall = true,
        bool allowNetwork = false)
    {
        ArgumentNullException.ThrowIfNull(requirements);
        ArgumentNullException.ThrowIfNull(probes);

        var report = new DependencyResolutionReport();
        foreach (var requirement in requirements)
        {
            probes.TryGetValue(requirement.Id, out var probe);
            var item = new DependencyItem
            {
                Id = requirement.Id,
                DisplayName = requirement.DisplayName,
                Kind = requirement.Kind,
                Required = requirement.Required,
                License = requirement.License,
                SourceHint = requirement.SourceHint,
                Remediation = requirement.Remediation,
                Version = probe?.Version,
                Path = probe?.Path,
                Source = probe?.Source,
                Detail = probe?.Detail,
            };

            if (probe?.Present == true)
            {
                item.Status = DependencyStatus.Present;
            }
            else if (requirement.AutoInstallable && allowAutoInstall)
            {
                item.Status = DependencyStatus.AutoInstallable;
            }
            else if (requirement.Downloadable && allowNetwork)
            {
                // 联网自动补齐前先过来源策略：版本固定、sha256 固定、许可已知、官方域名、用户已授权。
                var decision = DependencySourcePolicy.Evaluate(
                    new DependencySourceDefinition
                    {
                        Id = requirement.Id,
                        Version = requirement.PinnedVersion,
                        SourceUrl = requirement.SourceUrl,
                        Sha256 = requirement.Sha256,
                        License = requirement.License,
                    },
                    allowNetwork: true,
                    userAuthorized: true,
                    offlineMode: false);
                item.DownloadDecision = decision.Summary;
                if (decision.Allowed)
                {
                    item.Status = DependencyStatus.AutoInstallable;
                }
                else
                {
                    item.Status = DependencyStatus.ManualRequired;
                    item.Remediation = decision.Summary + " " + (decision.Remediation ?? string.Empty);
                }
            }
            else
            {
                item.Status = DependencyStatus.ManualRequired;
            }

            item.Blocking = requirement.Required
                && item.Status is DependencyStatus.Missing or DependencyStatus.ManualRequired or DependencyStatus.Unknown;

            if (item.Blocking)
            {
                report.BlockingMissing.Add(requirement.Id);
                report.ManualRequired.Add(requirement.Id);
                report.Todos.Add(AutoTodo.Create(
                    "D-" + requirement.Id,
                    $"缺少必需依赖：{requirement.DisplayName}",
                    requirement.Remediation ?? "按来源提示手动准备后重试；流水线不会假装依赖存在。",
                    AutoTodoCategory.Dependency,
                    blocking: true,
                    suggestedAction: requirement.SourceHint));
            }
            else if (item.Status == DependencyStatus.AutoInstallable)
            {
                report.AutoInstallable.Add(requirement.Id);
            }
            else if (requirement.Required && item.Status == DependencyStatus.Present)
            {
                // 已就绪，无需记录。
            }
            else if (item.Status == DependencyStatus.ManualRequired)
            {
                report.ManualRequired.Add(requirement.Id);
            }

            report.Items.Add(item);
        }

        report.Ready = report.Items.Where(i => i.Required).All(i => !i.Blocking);
        if (!report.Ready)
        {
            report.Notes.Add("存在阻塞依赖：流水线停在依赖阶段（WaitingForHuman），不会生成或写游戏目录。");
        }

        return report;
    }

    /// <summary>按策略与能力给出依赖清单。只列真正需要的，不把所有工具都算进来。</summary>
    public static IReadOnlyList<DependencyRequirement> RequirementsFor(AutoStrategy strategy, CapabilityProfile capability)
    {
        ArgumentNullException.ThrowIfNull(strategy);
        ArgumentNullException.ThrowIfNull(capability);
        var list = new List<DependencyRequirement>
        {
            new()
            {
                Id = "game-exe",
                DisplayName = "游戏可执行文件",
                Kind = DependencyKind.GameArtifact,
                Required = true,
                Remediation = "确认 --game 指向游戏根目录（含 .exe）；工具只读该目录。",
                SourceHint = "游戏安装目录",
            },
        };

        if (capability.RequiresFramework)
        {
            list.Add(new DependencyRequirement
            {
                Id = "framework",
                DisplayName = "Framework 平台层（语音/对话无障碍代码）",
                Kind = DependencyKind.Framework,
                Required = true,
                AutoInstallable = true,
                License = "MIT",
                SourceHint = "随发布包 app/../Framework，或设置 GALA11Y_FRAMEWORK_DIR",
                Remediation = "把 Framework/ 放到 forge.exe 同级目录，或用 --option framework.dir=<路径> 指定。",
            });
        }

        switch (strategy.Injection)
        {
            case InjectionKind.BepInEx5:
                list.Add(new DependencyRequirement
                {
                    Id = "bepinex5",
                    DisplayName = "BepInEx 5.4.23.5 离线包",
                    Kind = DependencyKind.LoaderPackage,
                    Required = true,
                    AutoInstallable = true,
                    Downloadable = true,
                    License = "LGPL-2.1",
                    // 来源/版本/sha256 的权威值在 Forge.Build 的 BepInExPackage / tools-manifest 里；
                    // Core 不复制这些常量，避免两处事实漂移。未接线前策略会因“缺少固定 sha256”拒绝自动下载。
                    PinnedVersion = "5.4.23.5",
                    SourceHint = "工作区缓存或 forge.exe 旁 bepinex/，或用 --bepinex <zip> 指定",
                    Remediation = "把 BepInEx_win_x64_5.4.23.5.zip 放进工作区缓存或 forge.exe 旁 bepinex\\ 目录。",
                });
                list.Add(new DependencyRequirement
                {
                    Id = "dotnet",
                    DisplayName = ".NET SDK（构建补丁工程）",
                    Kind = DependencyKind.DotNetRuntime,
                    Required = true,
                    Remediation = "安装 .NET 8 SDK，或设置 --option dotnet.path=<dotnet.exe>。",
                    SourceHint = "https://dotnet.microsoft.com/download",
                });
                break;
            case InjectionKind.BepInEx6:
                list.Add(new DependencyRequirement
                {
                    Id = "bepinex6",
                    DisplayName = "BepInEx 6.0.0-be.788 离线包",
                    Kind = DependencyKind.LoaderPackage,
                    Required = true,
                    AutoInstallable = true,
                    Downloadable = true,
                    License = "LGPL-2.1",
                    SourceHint = "工作区缓存或 forge.exe 旁 bepinex6/，或用 --bepinex <zip> 指定",
                    Remediation = "把 BepInEx6 离线包放进工作区缓存或 forge.exe 旁 bepinex6\\ 目录。",
                });
                list.Add(new DependencyRequirement
                {
                    Id = "dotnet",
                    DisplayName = ".NET SDK（构建补丁工程）",
                    Kind = DependencyKind.DotNetRuntime,
                    Required = true,
                    Remediation = "安装 .NET 8 SDK，或设置 --option dotnet.path=<dotnet.exe>。",
                    SourceHint = "https://dotnet.microsoft.com/download",
                });
                break;
        }

        if (capability.RequiresInterop)
        {
            list.Add(new DependencyRequirement
            {
                Id = "il2cpp-interop",
                DisplayName = "IL2CPP interop（BepInEx/interop/*.dll）",
                Kind = DependencyKind.Interop,
                Required = true,
                SourceHint = "先让游戏用 BepInEx 6 启动一次，生成 BepInEx/interop",
                Remediation = "用 BepInEx 6 启动一次游戏，确认游戏目录出现 BepInEx\\interop\\*.dll 后重试。",
            });
        }

        if (strategy.Route == AutoStrategyRoute.HumanRequired
            && string.Equals(strategy.Id, "ghidra-fallback", StringComparison.Ordinal))
        {
            list.Add(new DependencyRequirement
            {
                Id = "ghidra",
                DisplayName = "Ghidra（headless 原生分析）",
                Kind = DependencyKind.Tool,
                Required = true,
                Remediation = "运行 forge tools install ghidra --yes，或设置 --option ghidra.dir=<安装目录>。",
                SourceHint = "forge tools list",
            });
        }

        list.Add(new DependencyRequirement
        {
            Id = "speech-runtime",
            DisplayName = "语音运行期组件（Tolk / nvdaControllerClient / SAPI）",
            Kind = DependencyKind.SpeechRuntime,
            Required = false,
            Remediation = "安装 NVDA 并把 Tolk/nvdaControllerClient 放到游戏插件目录；缺失时退回 SAPI 或可见文本。",
            SourceHint = "NVDA / Tolk（用户自备，不随产品分发）",
        });

        return list;
    }
}

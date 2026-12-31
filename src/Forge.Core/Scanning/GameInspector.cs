using GalA11yForge.Core.Auto;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Core.Scanning;

/// <summary>状态判定的优先级：未提交事务 → 安装账本 → 运行库限制 → 外部补丁 → 自动化前置条件。</summary>
internal sealed class GameInspector(
    IGameLibrarySource source,
    IGameInstallProbe probe,
    Func<string, AdapterFact?> findAdapter)
{
    public ScannedGame Inspect(string gameDirectory, string origin, ForgeWorkspace? workspace,
        int openTransactions, CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(gameDirectory);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = gameDirectory;
        }

        var slug = PathSafety.SlugFromGameDirectory(gameDirectory);
        var entry = new ScannedGame
        {
            Name = name,
            Slug = slug,
            GamePath = gameDirectory,
            Source = origin,
        };

        EngineDetection detection;
        try
        {
            detection = source.Detect(gameDirectory, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            detection = new EngineDetection
            {
                Family = "unknown",
                Confidence = 0,
                Evidence = { "扫描失败：" + ex.Message },
            };
        }

        entry.Engine = detection.Family;
        entry.EngineDisplay = EngineDisplayName(detection.Family);
        entry.EngineVersion = detection.Version;
        entry.Bitness = detection.Bitness;
        entry.Confidence = Math.Round(detection.Confidence, 3);
        entry.Evidence.AddRange(detection.Evidence.Take(6));

        var adapter = findAdapter(detection.Family);
        entry.AdapterAvailable = adapter is not null;
        entry.AdapterEvidence = adapter?.Evidence.ToString().ToLowerInvariant() ?? "none";
        ScanHistory.Populate(workspace, entry);

        var loader = detection.Family is "unity_mono" or "unity_il2cpp"
            ? probe.CheckLoader(gameDirectory)
            : new LoaderCheck(LoaderCompatibility.NotApplicable);
        entry.LoaderVerdict = loader.Verdict == LoaderCompatibility.NotApplicable
            ? "not_applicable" : loader.Verdict.ToString().ToLowerInvariant();
        entry.LoaderReason = loader.Reason;

        if (openTransactions > 0)
        {
            entry.Status = ScanStatus.DirtyTransaction;
            entry.StatusLabel = "未完成事务";
            entry.RecommendedAction = "rollback_or_recover";
            entry.Summary = $"检测到 {openTransactions} 个上次中断的安装事务，请先恢复或回滚再继续。";
            return entry;
        }

        var install = probe.CheckInstall(gameDirectory, detection.Family, workspace, slug);
        if (install is not null)
        {
            entry.PatchVersion = install.Version;
            entry.DeploymentId = install.DeploymentId;
            entry.InstalledFileCount = install.FileCount;
            entry.Status = install.Complete ? ScanStatus.Patched : ScanStatus.PartialInstall;
            entry.StatusLabel = install.Complete ? "已安装补丁" : "半装/已改动";
            entry.RecommendedAction = install.Complete ? "verify_or_rollback" : "rollback_or_recover";
            entry.Summary = install.Complete
                ? $"已安装无障碍补丁（{install.FileCount} 个文件"
                  + (string.IsNullOrWhiteSpace(install.Version) ? string.Empty : $"，版本 {install.Version}")
                  + "）；可自检、微调或一键还原。"
                : "安装账本无法核实或补丁文件缺失；请先核对备份和账本，不要直接叠加安装。";
            return entry;
        }

        // 加载器硬拦阻（运行库被裁剪、BepInEx 必崩）
        if (loader.Verdict == LoaderCompatibility.Unsupported)
        {
            entry.Status = ScanStatus.Blocked;
            entry.StatusLabel = "运行库受限";
            entry.RecommendedAction = "none";
            entry.Summary = "运行库裁剪与加载器不兼容，已提前拦截（不盲目安装）：" + (entry.LoaderReason ?? "详见检测证据");
            return entry;
        }

        // 检查是否存在外部/旧版无障碍补丁（无本工具账本但已有插件痕迹）
        var externalMarker = DetectExternalA11yPatch(gameDirectory, detection.Family);
        if (externalMarker is not null)
        {
            entry.Status = ScanStatus.PatchedExternal;
            entry.StatusLabel = "已有外部补丁";
            entry.RecommendedAction = "diagnose";
            entry.Summary = $"检测到已有无障碍补丁（{externalMarker}），非本工作区安装；避免直接叠加，建议先备份或副本测试。";
            entry.Evidence.Add("external-patch: " + externalMarker);
            return entry;
        }

        // 引擎支持评估
        if (adapter is null)
        {
            entry.Status = ScanStatus.ManualAnalysis;
            entry.StatusLabel = "需人工分析";
            entry.RecommendedAction = "manual";
            entry.Summary = detection.Family == "unknown"
                ? "未识别出已知引擎；可尝试高级分析（Ghidra）或人工分析。"
                : $"已识别为 {entry.EngineDisplay}，当前版本暂无内置自动适配器，可走人工分析路径。";
            return entry;
        }

        // 冲突引擎（MV/MZ 双命中）或 IL2CPP 缺 interop
        if (string.Equals(detection.Family, "rpgmaker_mv_mz", StringComparison.OrdinalIgnoreCase))
        {
            entry.Status = ScanStatus.NeedsDependency;
            entry.StatusLabel = "需确认版本";
            entry.RecommendedAction = "prepare_deps";
            entry.Summary = "同时命中 RPG Maker MV 与 MZ 指纹；需确认具体版本后再生成。";
            return entry;
        }

        if (adapter.RequiresIl2CppInterop && !probe.IsInteropReady(gameDirectory))
        {
            entry.Status = ScanStatus.NeedsDependency;
            entry.StatusLabel = "需准备前置";
            entry.RecommendedAction = "prepare_deps";
            entry.Summary = "Unity IL2CPP：需先用 BepInEx 6 启动一次游戏生成 interop 后即可一键构建安装。";
            return entry;
        }

        if (string.Equals(detection.Family, "kirikiriz", StringComparison.OrdinalIgnoreCase)
            || string.Equals(detection.Family, "kirikiri_z", StringComparison.OrdinalIgnoreCase))
        {
            var pluginDir = Path.Combine(gameDirectory, "plugin");
            if (detection.Bitness == 64 || !Directory.Exists(pluginDir))
            {
                entry.Status = ScanStatus.Blocked;
                entry.StatusLabel = "不符合首批条件";
                entry.RecommendedAction = "none";
                entry.Summary = detection.Bitness == 64
                    ? "KiriKiri Z 64 位进程不在首批独立插件支持范围（仅支持 32 位 x86）；保留只读识别。"
                    : "KiriKiri Z 目录缺少既有 plugin/ 目录，首批不支持新建或改写归档；保留只读识别。";
                return entry;
            }

            if (adapter.Evidence != EngineEvidenceLevel.RealGameVerified)
            {
                entry.Status = ScanStatus.ManualAnalysis;
                entry.StatusLabel = "待样本确认";
                entry.RecommendedAction = "plan";
                entry.Summary = "KiriKiri Z 独立插件路线尚未完成授权真机与 NVDA 验收，不进入一键安装列表；仅支持只读分析与方案预览。";
                return entry;
            }
        }

        entry.Status = ScanStatus.ReadyForAuto;
        entry.StatusLabel = "可一键无障碍";
        entry.RecommendedAction = entry.CanResume ? "resume" : "auto";
        entry.Summary = entry.CanResume
            ? $"支持一键流水线（{entry.EngineDisplay}）；上次运行未完成，可直接续跑。"
            : $"支持一键无障碍化（{entry.EngineDisplay}）：自动分析、生成、安装、验证，并支持一键还原。";
        return entry;
    }

    private static string? DetectExternalA11yPatch(string gameDirectory, string engineFamily)
    {
        try
        {
            if (string.Equals(engineFamily, "renpy", StringComparison.OrdinalIgnoreCase))
            {
                var platformDir = Path.Combine(gameDirectory, "game", "a11y_platform");
                if (Directory.Exists(platformDir))
                {
                    return "game/a11y_platform";
                }
            }

            var pluginsDir = Path.Combine(gameDirectory, "BepInEx", "plugins");
            if (Directory.Exists(pluginsDir))
            {
                var a11yDll = Directory.EnumerateFiles(pluginsDir, "*.dll", new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true,
                        AttributesToSkip = FileAttributes.ReparsePoint,
                    })
                    .FirstOrDefault(p =>
                    {
                        var name = Path.GetFileName(p);
                        return name.Contains("a11y", StringComparison.OrdinalIgnoreCase)
                               || name.Contains("accessibility", StringComparison.OrdinalIgnoreCase);
                    });
                if (a11yDll is not null)
                {
                    return Path.GetRelativePath(gameDirectory, a11yDll);
                }
            }

            var krkrPlugin = Path.Combine(gameDirectory, "plugin", "a11y.dll");
            if (File.Exists(krkrPlugin))
            {
                return "plugin/a11y.dll";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 忽略无权限子目录。
        }

        return null;
    }

    internal static string EngineDisplayName(string engineId) => engineId.ToLowerInvariant() switch
    {
        "unity_mono" => "Unity (Mono)",
        "unity_il2cpp" => "Unity (IL2CPP)",
        "renpy" => "Ren'Py",
        "rpgmaker_mv" => "RPG Maker MV",
        "rpgmaker_mz" => "RPG Maker MZ",
        "rpgmaker_mv_mz" => "RPG Maker MV/MZ（冲突）",
        "tyranoscript" => "TyranoScript",
        "gamecreator" => "GameCreator",
        "webgal" => "WebGAL",
        "kirikiri_z" or "kirikiriz" => "KiriKiri Z",
        "kirikiri2" => "KiriKiri 2",
        "unreal" => "Unreal Engine",
        "godot" => "Godot",
        "bgi" => "BGI / Ethornell",
        "artemis" => "Artemis Engine",
        "catsystem2" => "CatSystem2",
        "unknown" => "未知引擎",
        _ => engineId,
    };
}

using System.Globalization;
using System.Text.Json;
using GalA11yForge.Build;
using GalA11yForge.Core.Auto;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Transactions;
using GalA11yForge.Core.Tuning;
using GalA11yForge.Core.Workspaces;
using GalA11yForge.Detection;
using GalA11yForge.Detection.GameCreator;
using GalA11yForge.Detection.Library;
using GalA11yForge.Detection.RpgMaker;
using GalA11yForge.Detection.Tyrano;
using GalA11yForge.Detection.WebGal;

namespace GalA11yForge.Cli;

/// <summary>
/// 「幸运破解器」式只读游戏库扫描（forge scan）：
/// 自动发现 Steam 库、自定义目录与工作区记录中的全部游戏，
/// 逐一做只读引擎识别、加载器兼容性预检、安装/事务/外部补丁状态评估，
/// 按可操作性分级排序输出，绝不写入任何游戏目录。
/// </summary>
internal static class ScanCommand
{
    public const string StatusPatched = "patched";
    public const string StatusPartialInstall = "partial_install";
    public const string StatusDirtyTransaction = "dirty_transaction";
    public const string StatusReadyForAuto = "ready_for_auto";
    public const string StatusNeedsDependency = "needs_dependency";
    public const string StatusPatchedExternal = "patched_external";
    public const string StatusManualAnalysis = "manual_analysis";
    public const string StatusBlocked = "blocked";

    public sealed class ScannedGame
    {
        public string Name { get; set; } = string.Empty;

        public string Slug { get; set; } = string.Empty;

        public string GamePath { get; set; } = string.Empty;

        public string Source { get; set; } = string.Empty;

        public string Engine { get; set; } = "unknown";

        public string EngineDisplay { get; set; } = "未知引擎";

        public string? EngineVersion { get; set; }

        public int Bitness { get; set; }

        public double Confidence { get; set; }

        public string Status { get; set; } = StatusManualAnalysis;

        public string StatusLabel { get; set; } = "需人工分析";

        public bool AdapterAvailable { get; set; }

        public string AdapterEvidence { get; set; } = "unknown";

        public string LoaderVerdict { get; set; } = "not_applicable";

        public string? LoaderReason { get; set; }

        public string? PatchVersion { get; set; }

        public string? DeploymentId { get; set; }

        public int InstalledFileCount { get; set; }

        public bool HasTuning { get; set; }

        public bool HasPlan { get; set; }

        public bool HasAnalysis { get; set; }

        public string? LastAutoStatus { get; set; }

        public string? LastAutoRunId { get; set; }

        public bool CanResume { get; set; }

        public int BlockingTodos { get; set; }

        public string RecommendedAction { get; set; } = "manual";

        public string Summary { get; set; } = string.Empty;

        public List<string> Evidence { get; set; } = new();
    }

    public static async Task<int> RunAsync(
        CliOptions options,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var workspaceRoot = string.IsNullOrWhiteSpace(options.WorkspacePath)
            ? ForgeWorkspace.DefaultRootPath
            : Path.GetFullPath(options.WorkspacePath);

        ForgeWorkspace? workspace = null;
        try
        {
            if (Directory.Exists(workspaceRoot))
            {
                workspace = new ForgeWorkspace(workspaceRoot);
            }
        }
        catch (ForgePathException)
        {
            // 工作区不合法时仍允许只读扫描游戏库。
        }

        var rootsScanned = new List<string>();
        var candidates = new Dictionary<string, (string Path, string Source)>(StringComparer.OrdinalIgnoreCase);

        void AddGame(string gameDir, string source)
        {
            if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            {
                return;
            }

            try
            {
                var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDir));
                candidates.TryAdd(full, (full, source));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // 跳过非法路径。
            }
        }

        // 1) 显式 --game（单个目录）
        if (!string.IsNullOrWhiteSpace(options.GamePath))
        {
            AddGame(options.GamePath, "explicit");
        }

        // 2) 显式 --root / --roots（库根目录列表）
        foreach (var rawRoot in options.ScanRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(rawRoot))
            {
                continue;
            }

            foreach (var part in rawRoot.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!Directory.Exists(part))
                {
                    continue;
                }

                var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(part));
                if (!rootsScanned.Contains(fullRoot, StringComparer.OrdinalIgnoreCase))
                {
                    rootsScanned.Add(fullRoot);
                }

                foreach (var dir in SteamLibraryLocator.EnumerateCandidateGameDirectories(fullRoot))
                {
                    AddGame(dir, "custom");
                }
            }
        }

        // 3) Steam 自动发现（除非 --no-steam）
        if (!options.NoSteam)
        {
            foreach (var common in SteamLibraryLocator.DiscoverSteamCommonDirectories())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!rootsScanned.Contains(common, StringComparer.OrdinalIgnoreCase))
                {
                    rootsScanned.Add(common);
                }

                foreach (var dir in SteamLibraryLocator.EnumerateCandidateGameDirectories(common))
                {
                    AddGame(dir, "steam");
                }
            }
        }

        // 4) 工作区中已记录过的游戏（从 games/<slug>/profile.json 或 auto/state.json 找回）
        if (workspace is not null && Directory.Exists(workspace.GamesRoot))
        {
            foreach (var path in DiscoverWorkspaceGamePaths(workspace))
            {
                AddGame(path, "workspace");
            }
        }

        var detector = new EngineDetector();
        var games = new List<ScannedGame>(candidates.Count);
        foreach (var (_, entry) in candidates.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var scanned = InspectGame(entry.Path, entry.Source, detector, workspace, workspaceRoot);
            games.Add(scanned);
        }

        games.Sort(CompareGames);

        var counts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            [StatusPatched] = games.Count(g => g.Status == StatusPatched),
            [StatusReadyForAuto] = games.Count(g => g.Status == StatusReadyForAuto),
            [StatusNeedsDependency] = games.Count(g => g.Status == StatusNeedsDependency),
            [StatusPatchedExternal] = games.Count(g => g.Status == StatusPatchedExternal),
            [StatusPartialInstall] = games.Count(g => g.Status == StatusPartialInstall),
            [StatusDirtyTransaction] = games.Count(g => g.Status == StatusDirtyTransaction),
            [StatusManualAnalysis] = games.Count(g => g.Status == StatusManualAnalysis),
            [StatusBlocked] = games.Count(g => g.Status == StatusBlocked),
        };

        var summaryMessage = games.Count == 0
            ? "未发现游戏目录（可用 --root 指定游戏库目录，或直接填入单个游戏目录）。"
            : $"扫描完成：共 {games.Count} 个游戏——已装补丁 {counts[StatusPatched]}，可一键无障碍 {counts[StatusReadyForAuto]}，"
              + $"需准备依赖 {counts[StatusNeedsDependency]}，已有外部补丁 {counts[StatusPatchedExternal]}，"
              + $"需人工分析 {counts[StatusManualAnalysis]}，运行库受限 {counts[StatusBlocked]}。";

        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["workspace"] = workspaceRoot,
            ["rootsScanned"] = rootsScanned,
            ["total"] = games.Count,
            ["counts"] = counts,
            ["games"] = games,
        };

        if (options.Json)
        {
            var payload = new CliResponse
            {
                Ok = true,
                Command = "scan",
                Message = summaryMessage,
                Data = data,
            };
            await stdout.WriteLineAsync(JsonSerializer.Serialize(payload, ForgeJson.Compact)).ConfigureAwait(false);
            return ExitCodes.Success;
        }

        await stdout.WriteLineAsync(summaryMessage).ConfigureAwait(false);
        if (rootsScanned.Count > 0)
        {
            await stdout.WriteLineAsync($"  扫描库目录：{string.Join("；", rootsScanned)}").ConfigureAwait(false);
        }

        if (games.Count > 0)
        {
            await stdout.WriteLineAsync(string.Empty).ConfigureAwait(false);
            foreach (var g in games)
            {
                var bitText = g.Bitness is 32 or 64 ? $"{g.Bitness}位" : "位数未知";
                var verText = string.IsNullOrWhiteSpace(g.EngineVersion) ? string.Empty : " " + g.EngineVersion;
                await stdout.WriteLineAsync(
                    $"  [{g.StatusLabel}] {g.Name} | {g.EngineDisplay}{verText} ({bitText}, {g.Confidence:P0}) | {g.Summary}").ConfigureAwait(false);
                if (options.Verbose)
                {
                    await stdout.WriteLineAsync($"      路径：{g.GamePath}").ConfigureAwait(false);
                }
            }
        }

        return ExitCodes.Success;
    }

    internal static ScannedGame InspectGame(
        string gameDirectory,
        string source,
        EngineDetector detector,
        ForgeWorkspace? workspace,
        string workspaceRoot)
    {
        var name = Path.GetFileName(gameDirectory);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = gameDirectory;
        }

        var slug = PipelineCommands.SlugFrom(gameDirectory);
        var entry = new ScannedGame
        {
            Name = name,
            Slug = slug,
            GamePath = gameDirectory,
            Source = source,
        };

        EngineDetection detection;
        try
        {
            detection = detector.Detect(gameDirectory).Primary;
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

        var adapter = BuiltInAdapters.Find(detection.Family);
        entry.AdapterAvailable = adapter is not null;
        entry.AdapterEvidence = adapter?.Evidence.ToString().ToLowerInvariant() ?? "none";

        // 工作区历史信息（纯只读）
        var gameWsDir = Path.Combine(workspaceRoot, "games", slug);
        entry.HasTuning = File.Exists(Path.Combine(gameWsDir, TuningStore.FileName));
        entry.HasPlan = File.Exists(Path.Combine(gameWsDir, PipelineStage.Plan.DirectoryName(), "plan.json"));
        entry.HasAnalysis = File.Exists(Path.Combine(gameWsDir, PipelineStage.Analyze.DirectoryName(), "analysis.json"));

        var autoStatePath = Path.Combine(gameWsDir, "auto", "state.json");
        if (File.Exists(autoStatePath))
        {
            TryPopulateAutoState(autoStatePath, entry);
        }

        // 加载器兼容性预检（仅 Unity Mono / IL2CPP 有意义）
        if (detection.Family is "unity_mono" or "unity_il2cpp")
        {
            var probe = LoaderCompatProbe.Probe(gameDirectory);
            entry.LoaderVerdict = probe.Verdict;
            if (!probe.IsSupported && probe.Verdict != LoaderCompatProbe.VerdictUnknown)
            {
                entry.LoaderReason = probe.ManualTodos.FirstOrDefault() ?? probe.VerdictText;
            }
        }

        // 1) 未提交 WAL 事务（最高优先级：防止叠加写入）
        if (workspace is not null)
        {
            try
            {
                var openTxns = InstallTransaction.FindOpenForGame(workspace, gameDirectory);
                if (openTxns.Count > 0)
                {
                    entry.Status = StatusDirtyTransaction;
                    entry.StatusLabel = "未完成事务";
                    entry.RecommendedAction = "rollback_or_recover";
                    entry.Summary = $"检测到 {openTxns.Count} 个上次中断的安装事务，请先恢复或回滚再继续。";
                    return entry;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 忽略只读事务探测异常。
            }
        }

        // 2) 检查是否已安装本工具补丁（工作区账本 / RPG Maker / Tyrano 账本）
        var installCheck = CheckForgeInstallState(gameDirectory, detection.Family, workspace, workspaceRoot, slug);
        if (installCheck.State == InstallCheckKind.Installed)
        {
            entry.Status = StatusPatched;
            entry.StatusLabel = "已安装补丁";
            entry.PatchVersion = installCheck.Version;
            entry.DeploymentId = installCheck.DeploymentId;
            entry.InstalledFileCount = installCheck.FileCount;
            entry.RecommendedAction = "verify_or_rollback";
            entry.Summary = $"已安装无障碍补丁（{installCheck.FileCount} 个文件"
                + (string.IsNullOrWhiteSpace(installCheck.Version) ? string.Empty : $"，版本 {installCheck.Version}")
                + "）；可自检、微调或一键还原。";
            return entry;
        }

        if (installCheck.State == InstallCheckKind.Partial)
        {
            entry.Status = StatusPartialInstall;
            entry.StatusLabel = "半装/已改动";
            entry.PatchVersion = installCheck.Version;
            entry.DeploymentId = installCheck.DeploymentId;
            entry.InstalledFileCount = installCheck.FileCount;
            entry.RecommendedAction = "rollback_or_recover";
            entry.Summary = "存在安装账本但部分补丁文件缺失或已变动；建议先一键还原，再重新安装。";
            return entry;
        }

        // 3) 加载器硬拦阻（运行库被裁剪、BepInEx 必崩）
        if (string.Equals(entry.LoaderVerdict, LoaderCompatProbe.VerdictUnsupported, StringComparison.OrdinalIgnoreCase))
        {
            entry.Status = StatusBlocked;
            entry.StatusLabel = "运行库受限";
            entry.RecommendedAction = "none";
            entry.Summary = "运行库裁剪与加载器不兼容，已提前拦截（不盲目安装）：" + (entry.LoaderReason ?? "详见检测证据");
            return entry;
        }

        // 4) 检查是否存在外部/旧版无障碍补丁（无本工具账本但已有插件痕迹）
        var externalMarker = DetectExternalA11yPatch(gameDirectory, detection.Family);
        if (externalMarker is not null)
        {
            entry.Status = StatusPatchedExternal;
            entry.StatusLabel = "已有外部补丁";
            entry.RecommendedAction = "diagnose";
            entry.Summary = $"检测到已有无障碍补丁（{externalMarker}），非本工作区安装；避免直接叠加，建议先备份或副本测试。";
            entry.Evidence.Add("external-patch: " + externalMarker);
            return entry;
        }

        // 5) 引擎支持评估
        if (adapter is null)
        {
            entry.Status = StatusManualAnalysis;
            entry.StatusLabel = "需人工分析";
            entry.RecommendedAction = "manual";
            entry.Summary = detection.Family == "unknown"
                ? "未识别出已知引擎；可尝试高级分析（Ghidra）或人工分析。"
                : $"已识别为 {entry.EngineDisplay}，当前版本暂无内置自动适配器，可走人工分析路径。";
            return entry;
        }

        // 冲突引擎（MV/MZ 双命中）或 IL2CPP 缺 interop
        if (string.Equals(detection.Family, RpgMakerHookCatalog.ConflictEngine, StringComparison.OrdinalIgnoreCase))
        {
            entry.Status = StatusNeedsDependency;
            entry.StatusLabel = "需确认版本";
            entry.RecommendedAction = "prepare_deps";
            entry.Summary = "同时命中 RPG Maker MV 与 MZ 指纹；需确认具体版本后再生成。";
            return entry;
        }

        if (string.Equals(detection.Family, "unity_il2cpp", StringComparison.OrdinalIgnoreCase))
        {
            var interop = Il2CppInteropProbe.RequireForBuild(gameDirectory);
            if (!interop.Ok || interop.Value?.ReadyForBuild != true)
            {
                entry.Status = StatusNeedsDependency;
                entry.StatusLabel = "需准备前置";
                entry.RecommendedAction = "prepare_deps";
                entry.Summary = "Unity IL2CPP：需先用 BepInEx 6 启动一次游戏生成 interop 后即可一键构建安装。";
                return entry;
            }
        }

        entry.Status = StatusReadyForAuto;
        entry.StatusLabel = "可一键无障碍";
        entry.RecommendedAction = entry.CanResume ? "resume" : "auto";
        entry.Summary = entry.CanResume
            ? $"支持一键流水线（{entry.EngineDisplay}）；上次停在人工待办，可直接续跑。"
            : $"支持一键无障碍化（{entry.EngineDisplay}）：自动分析、生成、安装、验证，并支持一键还原。";
        return entry;
    }

    private enum InstallCheckKind
    {
        NotInstalled,
        Installed,
        Partial,
    }

    private sealed record InstallCheckResult(
        InstallCheckKind State,
        string? Version = null,
        string? DeploymentId = null,
        int FileCount = 0);

    private static InstallCheckResult CheckForgeInstallState(
        string gameDirectory,
        string engineFamily,
        ForgeWorkspace? workspace,
        string workspaceRoot,
        string slug)
    {
        try
        {
            if (engineFamily is RpgMakerHookCatalog.MvEngine or RpgMakerHookCatalog.MzEngine or RpgMakerHookCatalog.ConflictEngine)
            {
                var path = RpgMakerDeployer.DefaultManifestPath(gameDirectory);
                if (File.Exists(path))
                {
                    var manifest = ForgeJson.Deserialize<RpgMakerManifest>(File.ReadAllText(path));
                    if (manifest is not null && !manifest.RolledBack && manifest.Files.Count > 0)
                    {
                        var allPresent = manifest.Files.All(f => File.Exists(Path.Combine(gameDirectory, f.RelativePath)));
                        return new InstallCheckResult(
                            allPresent ? InstallCheckKind.Installed : InstallCheckKind.Partial,
                            manifest.PluginVersion,
                            Path.GetFileName(path),
                            manifest.Files.Count);
                    }
                }
            }

            if (string.Equals(engineFamily, TyranoHookCatalog.EngineId, StringComparison.OrdinalIgnoreCase))
            {
                var path = TyranoDeployer.DefaultManifestPath(gameDirectory);
                if (File.Exists(path))
                {
                    var manifest = ForgeJson.Deserialize<TyranoManifest>(File.ReadAllText(path));
                    if (manifest is not null && !manifest.RolledBack && manifest.NewFiles.Count > 0)
                    {
                        var allPresent = manifest.NewFiles.All(f => File.Exists(Path.Combine(gameDirectory, f.RelativePath)));
                        return new InstallCheckResult(
                            allPresent ? InstallCheckKind.Installed : InstallCheckKind.Partial,
                            manifest.PluginVersion,
                            Path.GetFileName(path),
                            manifest.NewFiles.Count + 1);
                    }
                }
            }

            if (string.Equals(engineFamily, GameCreatorHookCatalog.EngineId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(engineFamily, WebGalHookCatalog.EngineId, StringComparison.OrdinalIgnoreCase))
            {
                var path = HtmlScriptDeployer.GetManifestPath(gameDirectory);
                if (File.Exists(path))
                {
                    var manifest = ForgeJson.Deserialize<HtmlScriptManifest>(File.ReadAllText(path));
                    if (manifest is not null && !manifest.RolledBack && !string.IsNullOrEmpty(manifest.PluginRelativePath))
                    {
                        var pluginExists = File.Exists(Path.Combine(gameDirectory, manifest.PluginRelativePath.Replace('/', Path.DirectorySeparatorChar)));
                        return new InstallCheckResult(
                            pluginExists ? InstallCheckKind.Installed : InstallCheckKind.Partial,
                            manifest.PluginVersion,
                            manifest.DeploymentId,
                            2);
                    }
                }
            }

            if (workspace is not null)
            {
                var manifestPath = InstallManifestStore.DefaultPath(workspace, slug);
                if (File.Exists(manifestPath))
                {
                    var loaded = InstallManifestStore.Load(workspace, manifestPath);
                    if (loaded.Ok && loaded.Value is { RolledBack: false, DryRun: false, Files.Count: > 0 } manifest)
                    {
                        var sameGame = string.Equals(
                            Path.TrimEndingDirectorySeparator(Path.GetFullPath(manifest.GamePath)),
                            Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory)),
                            StringComparison.OrdinalIgnoreCase);
                        if (sameGame)
                        {
                            var allPresent = manifest.Files
                                .Where(f => f.Action != DeployFileAction.Remove)
                                .All(f => File.Exists(Path.Combine(gameDirectory, f.RelativePath)));
                            return new InstallCheckResult(
                                allPresent ? InstallCheckKind.Installed : InstallCheckKind.Partial,
                                manifest.PluginVersion,
                                manifest.DeploymentId,
                                manifest.Files.Count);
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ForgePathException)
        {
            // 账本读取失败不中断整个扫描。
        }

        return new InstallCheckResult(InstallCheckKind.NotInstalled);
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
                var a11yDll = Directory.EnumerateFiles(pluginsDir, "*.dll", SearchOption.AllDirectories)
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

    private static void TryPopulateAutoState(string statePath, ScannedGame entry)
    {
        try
        {
            var state = ForgeJson.Deserialize<AutoRunState>(File.ReadAllText(statePath));
            if (state is null)
            {
                return;
            }

            if (!string.Equals(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(state.GamePath)),
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(entry.GamePath)),
                    StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            entry.LastAutoStatus = AutoReportWriter.StatusText(state.Status);
            entry.LastAutoRunId = state.RunId;
            entry.BlockingTodos = state.Todos.Count(t => t.Blocking);
            entry.CanResume = state.Status is AutoRunStatus.NeedsHuman or AutoRunStatus.Failed or AutoRunStatus.Cancelled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // 历史状态损坏不影响扫描。
        }
    }

    private static IEnumerable<string> DiscoverWorkspaceGamePaths(ForgeWorkspace workspace)
    {
        var results = new List<string>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(workspace.GamesRoot))
            {
                var profilePath = Path.Combine(dir, "profile.json");
                if (File.Exists(profilePath))
                {
                    try
                    {
                        var profile = ForgeJson.Deserialize<ProfileDocument>(File.ReadAllText(profilePath));
                        if (!string.IsNullOrWhiteSpace(profile?.GamePath) && Directory.Exists(profile.GamePath))
                        {
                            results.Add(profile.GamePath);
                            continue;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                    {
                        // 尝试回退到 auto/state.json。
                    }
                }

                var autoPath = Path.Combine(dir, "auto", "state.json");
                if (File.Exists(autoPath))
                {
                    try
                    {
                        var state = ForgeJson.Deserialize<AutoRunState>(File.ReadAllText(autoPath));
                        if (!string.IsNullOrWhiteSpace(state?.GamePath) && Directory.Exists(state.GamePath))
                        {
                            results.Add(state.GamePath);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                    {
                        // 忽略损坏状态文件。
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 忽略工作区枚举异常。
        }

        return results;
    }

    private static int StatusRank(string status) => status switch
    {
        StatusPatched => 0,
        StatusPartialInstall => 1,
        StatusDirtyTransaction => 2,
        StatusReadyForAuto => 3,
        StatusNeedsDependency => 4,
        StatusPatchedExternal => 5,
        StatusManualAnalysis => 6,
        StatusBlocked => 7,
        _ => 9,
    };

    private static int CompareGames(ScannedGame left, ScannedGame right)
    {
        var rank = StatusRank(left.Status).CompareTo(StatusRank(right.Status));
        if (rank != 0)
        {
            return rank;
        }

        return string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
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
        "kirikiri_z" => "KiriKiri Z",
        "kirikiri2" => "KiriKiri 2",
        "unreal" => "Unreal Engine",
        "godot" => "Godot",
        "bgi" => "BGI / Ethornell",
        "artemis" => "Artemis Engine",
        "catSystem2" or "catsystem2" => "CatSystem2",
        "unknown" => "未知引擎",
        _ => engineId,
    };
}

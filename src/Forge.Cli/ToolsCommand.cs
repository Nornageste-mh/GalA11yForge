using System.Text.Json;
using GalA11yForge.Build;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Tools;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Cli;

/// <summary>
/// <c>forge tools</c> 的清单驱动部分：list / install / prune。
/// 不带子命令（或 <c>re</c>）时仍由 CliApplication 执行旧的 RE 工具检查，行为不变。
/// 所有操作默认离线：只有 install 且显式 --yes 才会联网。
/// </summary>
internal static class ToolsCommand
{
    public const string CommandName = "tools";

    public static async Task<int> RunAsync(
        CliOptions options,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken = default)
    {
        var subcommand = (options.Subcommand ?? string.Empty).Trim().ToLowerInvariant();
        return subcommand switch
        {
            "list" => RunList(options, stdout, stderr),
            "install" => await RunInstallAsync(options, stdout, stderr, cancellationToken).ConfigureAwait(false),
            "selfcheck" => RunSelfCheck(options, stdout, stderr),
            "prune" => RunPrune(options, stdout, stderr),
            _ => Fail(
                "E_ARG_INVALID",
                $"未知的 tools 子命令：{options.Subcommand}。",
                "可用子命令：list、install <id>、selfcheck [id]、prune。",
                options.Json,
                stdout,
                stderr,
                ExitCodes.ArgumentError),
        };
    }

    private static int RunList(CliOptions options, TextWriter stdout, TextWriter stderr)
    {
        ToolManifestDocument manifest;
        try
        {
            manifest = LoadManifest(options);
        }
        catch (ToolManifestException ex)
        {
            return Fail(ToolManifestException.DefaultCode, ex.Message, ex.Suggestion, options.Json, stdout, stderr, ExitCodes.ArgumentError);
        }

        var cacheRoot = ResolveCacheRoot(options);
        var workspaceRoot = ResolveWorkspace(options);
        var context = BuildContext(options, manifest, workspaceRoot, cacheRoot);
        var locations = ToolResolver.ResolveAll(context);

        if (options.Json)
        {
            var rows = locations.Select(static location => new Dictionary<string, object?>
            {
                ["id"] = location.Id,
                ["displayName"] = location.DisplayName,
                ["kind"] = KindText(location.Kind),
                ["status"] = StatusKey(location.Status),
                ["statusText"] = location.StatusText,
                ["version"] = location.Version,
                ["path"] = location.Path,
                ["source"] = location.Source,
                ["sizeBytes"] = location.SizeBytes,
                ["sizeLabel"] = location.SizeLabel,
                ["license"] = location.License,
                ["purpose"] = location.Purpose,
                ["installCommand"] = location.InstallCommand,
                ["detail"] = location.Detail,
                ["probes"] = location.Probes,
            }).ToArray();

            WriteJson(stdout, new Dictionary<string, object?>
            {
                ["ok"] = true,
                ["command"] = CommandName,
                ["subcommand"] = "list",
                ["manifest"] = manifest.SourcePath,
                ["cacheRoot"] = cacheRoot,
                ["workspace"] = workspaceRoot,
                ["total"] = locations.Count,
                ["found"] = locations.Count(static location => location.Found),
                ["tools"] = rows,
            });
            return ExitCodes.Success;
        }

        stdout.WriteLine($"[工具] 清单：{manifest.SourcePath}");
        stdout.WriteLine($"[工具] 缓存：{cacheRoot}");
        stdout.WriteLine($"[工具] 工作区：{workspaceRoot}");
        foreach (var location in locations)
        {
            var target = location.Found
                ? location.Path
                : location.InstallCommand is { Length: > 0 } command
                    ? $"安装：{command}"
                    : location.Status == ToolStatus.NeedsDownload ? "需下载（见下方来源）" : "缺失";
            stdout.WriteLine($"  {location.Id}｜{location.StatusText}｜{location.Version ?? "版本未知"}｜{location.SizeLabel}｜{target}");
            stdout.WriteLine($"      用途：{location.Purpose}");
            stdout.WriteLine($"      许可：{location.License}");
            if (location.Found)
            {
                stdout.WriteLine($"      来源：{location.Source}");
            }
            else if (location.Kind == ToolKind.AutoDownload && location.Source.Length > 0)
            {
                stdout.WriteLine($"      来源：{location.Source}");
            }
        }

        var missing = locations.Count(static location => !location.Found);
        stdout.WriteLine(missing == 0
            ? "[工具] 清单里的工具都已就绪。"
            : $"[工具] 还有 {missing} 个工具未就绪；缺失不影响已有引擎的补丁流程，安装命令见上。");
        return ExitCodes.Success;
    }

    private static async Task<int> RunInstallAsync(
        CliOptions options,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        ToolManifestDocument manifest;
        try
        {
            manifest = LoadManifest(options);
        }
        catch (ToolManifestException ex)
        {
            return Fail(ToolManifestException.DefaultCode, ex.Message, ex.Suggestion, options.Json, stdout, stderr, ExitCodes.ArgumentError);
        }

        string? toolId = options.ToolId;
        if (string.IsNullOrWhiteSpace(toolId))
        {
            return Fail(
                "E_ARG_INVALID",
                "tools install 缺少工具 id。",
                "运行 forge tools list 查看清单里的 id，例如 forge tools install ghidra。",
                options.Json,
                stdout,
                stderr,
                ExitCodes.ArgumentError);
        }

        var cacheRoot = ResolveCacheRoot(options);
        var workspaceRoot = ResolveWorkspace(options);
        var cache = new ToolCache(cacheRoot);

        var entry = manifest.Find(toolId);
        if (entry is null)
        {
            return Fail(
                ToolManifestException.DefaultCode,
                $"工具清单里没有 id 为 {toolId} 的工具。",
                "运行 forge tools list 查看可用 id。",
                options.Json,
                stdout,
                stderr,
                ExitCodes.ArgumentError);
        }

        if (entry.Kind == ToolKind.Bundled && !string.IsNullOrWhiteSpace(options.ToolSourcePath))
        {
            return Fail(
                "E_ARG_INVALID",
                $"随包工具 {entry.Id} 不需要 --from：它直接从发布包里校验，不下载也不复制。",
                "--from 只用于需要下载/外部来源的工具（例如 ghidra）。随包资产请使用发布包内的文件；要替换请替换发布包中的对应文件。",
                options.Json,
                stdout,
                stderr,
                ExitCodes.ArgumentError);
        }

        var extraCandidates = BuildExtraCandidates(manifest, workspaceRoot, ghidraHome: null, bepInExArchive: null, bepInEx6Archive: null);
        var toolCandidates = extraCandidates.TryGetValue(toolId!, out var known) ? known : Array.Empty<string>();

        ToolInstallResult result;
        try
        {
            result = await ToolInstaller.InstallAsync(
                new ToolInstallRequest
                {
                    Manifest = manifest,
                    Id = toolId!,
                    Cache = cache,
                    Source = string.IsNullOrWhiteSpace(options.ToolSourcePath) ? null : options.ToolSourcePath,
                    AllowDownload = options.Yes,
                    Force = options.Force,
                    DryRun = options.DryRun,
                    ExtraCandidates = toolCandidates,
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (ToolManifestException ex)
        {
            // 清单里没有这个 id 属于用户参数错误（E_ARG_INVALID / 退出码 2），不是内部错误。
            return Fail(ToolManifestException.DefaultCode, ex.Message, ex.Suggestion, options.Json, stdout, stderr, ExitCodes.ArgumentError);
        }
        catch (ToolInstallException ex)
        {
            var failureExitCode = ex.Code == ToolInstallException.DiscoverOnlyCode
                ? ExitCodes.ArgumentError
                : ExitCodes.DependencyMissing;
            var details = TryBuildInstallFailureSelfCheck(
                options,
                manifest,
                workspaceRoot,
                cacheRoot,
                toolId!,
                entry);
            var suggestion = AppendSelfCheckHint(ex.Suggestion, toolId!);
            return Fail(ex.Code, ex.Message, suggestion, options.Json, stdout, stderr, failureExitCode, details);
        }

        string? referencePath = null;
        var messages = new List<string>();
        if (result.Status == ToolStatus.Ready && !string.IsNullOrWhiteSpace(result.Path))
        {
            try
            {
                referencePath = ToolReferenceWriter.Record(
                    workspaceRoot,
                    result.Id,
                    result.Sha256,
                    result.Path,
                    result.Version);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                messages.Add($"工具已就绪，但写工作区引用失败：{ex.Message}");
            }
        }

        if (options.Json)
        {
            WriteJson(stdout, new Dictionary<string, object?>
            {
                ["ok"] = true,
                ["command"] = CommandName,
                ["subcommand"] = "install",
                ["manifest"] = manifest.SourcePath,
                ["cacheRoot"] = cacheRoot,
                ["workspace"] = workspaceRoot,
                ["referencePath"] = referencePath,
                ["messages"] = messages,
                ["tool"] = new Dictionary<string, object?>
                {
                    ["id"] = result.Id,
                    ["displayName"] = result.DisplayName,
                    ["status"] = StatusKey(result.Status),
                    ["statusText"] = result.Status switch
                    {
                        ToolStatus.Ready => "已就绪",
                        ToolStatus.NeedsDownload => "需下载",
                        _ => "缺失",
                    },
                    ["message"] = result.Message,
                    ["path"] = result.Path,
                    ["source"] = result.Source,
                    ["version"] = result.Version,
                    ["sha256"] = result.Sha256,
                    ["sizeBytes"] = result.SizeBytes,
                    ["changed"] = result.Changed,
                    ["steps"] = result.Steps,
                    ["warnings"] = result.Warnings,
                },
            });
        }
        else
        {
            stdout.WriteLine($"[完成] {result.Message}");
            stdout.WriteLine($"  状态：{(result.Status == ToolStatus.Ready ? "已就绪" : result.Status == ToolStatus.NeedsDownload ? "需下载" : "缺失")}");
            stdout.WriteLine($"  版本：{result.Version ?? "未知"}");
            stdout.WriteLine($"  大小：{ToolHashing.FormatSize(result.SizeBytes)}");
            stdout.WriteLine($"  路径：{result.Path ?? "无"}");
            stdout.WriteLine($"  来源：{result.Source}");
            if (!string.IsNullOrWhiteSpace(result.Sha256))
            {
                stdout.WriteLine($"  sha256：{result.Sha256}");
            }

            if (referencePath is not null)
            {
                stdout.WriteLine($"  已登记工作区引用：{referencePath}");
            }

            foreach (var step in result.Steps)
            {
                stdout.WriteLine($"  步骤：{step}");
            }

            foreach (var warning in result.Warnings)
            {
                stderr.WriteLine($"警告：{warning}");
            }

            foreach (var message in messages)
            {
                stderr.WriteLine($"警告：{message}");
            }
        }

        var exitCode = messages.Count == 0 ? ExitCodes.Success : ExitCodes.PartialSuccess;
        return exitCode;
    }

    private static int RunPrune(CliOptions options, TextWriter stdout, TextWriter stderr)
    {
        var cacheRoot = ResolveCacheRoot(options);
        var workspaceRoot = ResolveWorkspace(options);
        var cache = new ToolCache(cacheRoot);

        ToolPrunePlan plan;
        ToolReferenceIndex references;
        try
        {
            references = ToolReferenceIndex.Load(workspaceRoot);
            plan = ToolPruner.Plan(cache, references);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Fail(
                "E_TOOL_PRUNE",
                $"读取工具缓存/工作区引用失败：{ex.Message}",
                "检查 --cache-root 与 --workspace 指向的目录是否可读。",
                options.Json,
                stdout,
                stderr,
                ExitCodes.DependencyMissing);
        }

        var apply = options.Apply;
        ToolPruneResult? result = null;
        if (apply)
        {
            // 即使没有可删的版本，也要真正执行 Apply —— 否则 --apply 不会清理 .tmp 临时目录。
            result = ToolPruner.Apply(cache, plan);
        }

        if (options.Json)
        {
            WriteJson(stdout, new Dictionary<string, object?>
            {
                ["ok"] = true,
                ["command"] = CommandName,
                ["subcommand"] = "prune",
                ["applied"] = apply,
                ["cacheRoot"] = cacheRoot,
                ["workspace"] = workspaceRoot,
                ["deleteCount"] = plan.DeleteCount,
                ["deletableBytes"] = plan.DeletableBytes,
                ["tempDirectories"] = plan.TempDirectories,
                ["tempBytes"] = plan.TempBytes,
                ["warnings"] = plan.Warnings,
                ["items"] = plan.Items.Select(static item => new Dictionary<string, object?>
                {
                    ["id"] = item.Entry.Id,
                    ["version"] = item.Entry.Version,
                    ["sha256"] = item.Entry.Sha256,
                    ["kind"] = KindText(item.Entry.Kind),
                    ["sizeBytes"] = item.Entry.SizeBytes,
                    ["status"] = item.Entry.Intact ? "intact" : "broken",
                    ["action"] = item.Action == ToolPruneAction.Delete ? "delete" : "keep",
                    ["reason"] = item.Reason,
                    ["cachePath"] = item.Entry.EntryDirectory,
                }).ToArray(),
                ["result"] = result is null
                    ? null
                    : new Dictionary<string, object?>
                    {
                        ["deletedEntries"] = result.DeletedEntries,
                        ["deletedBytes"] = result.DeletedBytes,
                        ["deletedTempDirectories"] = result.DeletedTempDirectories,
                        ["deletedTempBytes"] = result.DeletedTempBytes,
                        ["failures"] = result.Failures,
                    },
            });
        }
        else
        {
            stdout.WriteLine($"[工具] 缓存：{cacheRoot}");
            stdout.WriteLine($"[工具] 工作区：{workspaceRoot}");
            foreach (var item in plan.Items)
            {
                var mark = item.Action == ToolPruneAction.Delete ? "删除" : "保留";
                stdout.WriteLine($"  {mark} {item.Entry.Id} {item.Entry.Version} {ToolCache.ShaPrefix(item.Entry.Sha256)} {ToolHashing.FormatSize(item.Entry.SizeBytes)}：{item.Reason}");
            }

            stdout.WriteLine($"  临时目录（{ToolCache.TempDirectoryName}）：{plan.TempDirectories.Count} 个，共 {ToolHashing.FormatSize(plan.TempBytes)}");
            stdout.WriteLine(apply
                ? $"[工具] 已删除 {result!.DeletedEntries} 个版本（{ToolHashing.FormatSize(result.DeletedBytes)}）、{result.DeletedTempDirectories} 个临时目录（{ToolHashing.FormatSize(result.DeletedTempBytes)}）。"
                : $"[工具] 可删 {plan.DeleteCount} 个版本（{ToolHashing.FormatSize(plan.DeletableBytes)}）。默认只报告，不删；加 --apply 才真正删除。");

            foreach (var warning in plan.Warnings)
            {
                stderr.WriteLine($"警告：{warning}");
            }

            if (result is not null)
            {
                foreach (var failure in result.Failures)
                {
                    stderr.WriteLine($"警告：{failure}");
                }
            }
        }

        if (apply)
        {
            var failures = result?.Failures ?? Array.Empty<string>();
            return failures.Count > 0 ? ExitCodes.PartialSuccess : ExitCodes.Success;
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// <c>forge tools selfcheck [id]</c>：对已发现/缺失的工具做只读自检，回答“装了/跑了为什么没产出”。
    /// 无 id 时检查清单里的全部工具；有 error 返回 3（依赖缺失），只有 warning/全部通过返回 0。
    /// </summary>
    private static int RunSelfCheck(CliOptions options, TextWriter stdout, TextWriter stderr)
    {
        ToolManifestDocument manifest;
        try
        {
            manifest = LoadManifest(options);
        }
        catch (ToolManifestException ex)
        {
            return Fail(ToolManifestException.DefaultCode, ex.Message, ex.Suggestion, options.Json, stdout, stderr, ExitCodes.ArgumentError);
        }

        var cacheRoot = ResolveCacheRoot(options);
        var workspaceRoot = ResolveWorkspace(options);
        var context = BuildContext(options, manifest, workspaceRoot, cacheRoot);
        var selfCheckOptions = new ToolSelfCheckOptions
        {
            WorkspaceRoot = workspaceRoot,
            CacheRoot = cacheRoot,
            GamePath = string.IsNullOrWhiteSpace(options.GamePath) ? null : options.GamePath,
            OutputDirectory = string.IsNullOrWhiteSpace(options.OutputPath) ? null : options.OutputPath,
            Environment = context.Environment,
            PathDirectories = context.PathDirectories,
            ExplicitPaths = context.ExplicitPaths,
            ExtraCandidates = context.ExtraCandidates,
        };

        IReadOnlyList<ToolSelfCheckReport> reports;
        var toolId = options.ToolId;
        try
        {
            if (string.IsNullOrWhiteSpace(toolId))
            {
                reports = ToolSelfCheck.CheckAll(manifest, context, selfCheckOptions);
            }
            else
            {
                if (manifest.Find(toolId) is null)
                {
                    return Fail(
                        ToolManifestException.DefaultCode,
                        $"工具清单里没有 id 为 {toolId} 的工具。",
                        "运行 forge tools list 查看可用 id。",
                        options.Json,
                        stdout,
                        stderr,
                        ExitCodes.ArgumentError);
                }

                reports = new[] { ToolSelfCheck.CheckTool(toolId, manifest, context, selfCheckOptions) };
            }
        }
        catch (ToolManifestException ex)
        {
            return Fail(ToolManifestException.DefaultCode, ex.Message, ex.Suggestion, options.Json, stdout, stderr, ExitCodes.ArgumentError);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return Fail(
                "E_TOOL_SELFCHECK",
                $"工具自检失败：{ex.Message}",
                "检查 --manifest / --cache-root / --workspace 指向的路径是否可读。",
                options.Json,
                stdout,
                stderr,
                ExitCodes.InternalError);
        }

        var passed = reports.Sum(static report => report.PassedCount);
        var warnings = reports.Sum(static report => report.WarningCount);
        var errors = reports.Sum(static report => report.ErrorCount);
        var checks = reports
            .SelectMany(static report => report.Items.Select(item => new Dictionary<string, object?>
            {
                ["toolId"] = report.ToolId,
                ["id"] = item.Id,
                ["title"] = item.Title,
                ["ok"] = item.Ok,
                ["severity"] = SeverityKey(item.Severity),
                ["message"] = item.Message,
                ["suggestion"] = item.Suggestion,
                ["details"] = item.Details,
            }))
            .ToArray();
        var reportRows = reports.Select(static report => new Dictionary<string, object?>
        {
            ["toolId"] = report.ToolId,
            ["displayName"] = report.DisplayName,
            ["kind"] = report.Kind,
            ["found"] = report.Found,
            ["path"] = report.Path,
            ["version"] = report.Version,
            ["passed"] = report.PassedCount,
            ["warnings"] = report.WarningCount,
            ["errors"] = report.ErrorCount,
            ["ok"] = report.Ok,
        }).ToArray();
        var data = new Dictionary<string, object?>
        {
            ["manifest"] = manifest.SourcePath,
            ["cacheRoot"] = cacheRoot,
            ["workspace"] = workspaceRoot,
            ["toolId"] = string.IsNullOrWhiteSpace(toolId) ? null : toolId,
            ["total"] = reports.Count,
            ["passed"] = passed,
            ["warnings"] = warnings,
            ["errors"] = errors,
            ["checks"] = checks,
            ["reports"] = reportRows,
        };

        if (options.Json)
        {
            WriteJson(stdout, new Dictionary<string, object?>
            {
                ["ok"] = errors == 0,
                ["command"] = CommandName,
                ["subcommand"] = "selfcheck",
                ["data"] = data,
            });
        }
        else
        {
            stdout.WriteLine($"[自检] 清单：{manifest.SourcePath}");
            stdout.WriteLine($"[自检] 缓存：{cacheRoot}");
            stdout.WriteLine($"[自检] 工作区：{workspaceRoot}");
            if (!string.IsNullOrWhiteSpace(options.GamePath))
            {
                stdout.WriteLine($"[自检] 游戏目录：{options.GamePath}");
            }

            foreach (var report in reports)
            {
                var state = report.Ok
                    ? report.WarningCount == 0 ? "通过" : "有警告"
                    : "未通过";
                stdout.WriteLine($"  {report.ToolId}｜{state}｜{report.Summary}");
                foreach (var item in report.Items.Where(static item => !item.Ok))
                {
                    stdout.WriteLine($"    [{item.SeverityText}] {item.Title}：{item.Message}");
                    if (!string.IsNullOrWhiteSpace(item.Suggestion))
                    {
                        stdout.WriteLine($"      建议：{item.Suggestion}");
                    }
                }
            }

            stdout.WriteLine(errors > 0
                ? $"[自检] 发现 {errors} 个错误；按上面的建议处理后重跑 forge tools selfcheck。"
                : warnings > 0
                    ? $"[自检] 没有错误，有 {warnings} 条警告；必要时按建议处理。"
                    : "[自检] 全部通过。");
        }

        return errors > 0 ? ExitCodes.DependencyMissing : ExitCodes.Success;
    }

    /// <summary>install 失败时顺带做一次自检，把摘要写进错误 details（不给模型/用户留“只报错没线索”的坑）。</summary>
    private static IReadOnlyDictionary<string, string>? TryBuildInstallFailureSelfCheck(
        CliOptions options,
        ToolManifestDocument manifest,
        string workspaceRoot,
        string cacheRoot,
        string toolId,
        ToolManifestEntry? entry)
    {
        if (entry is null)
        {
            return null;
        }

        try
        {
            var context = BuildContext(options, manifest, workspaceRoot, cacheRoot);
            var location = ToolResolver.Resolve(context, entry);
            var report = ToolSelfCheck.Check(entry, location, new ToolSelfCheckOptions
            {
                WorkspaceRoot = workspaceRoot,
                CacheRoot = cacheRoot,
                GamePath = string.IsNullOrWhiteSpace(options.GamePath) ? null : options.GamePath,
                OutputDirectory = string.IsNullOrWhiteSpace(options.OutputPath) ? null : options.OutputPath,
                Environment = context.Environment,
                PathDirectories = context.PathDirectories,
                ExplicitPaths = context.ExplicitPaths,
                ExtraCandidates = context.ExtraCandidates,
                ProbeHash = false,
                ProbeGameInputs = false,
            });
            var details = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in report.ToDetails())
            {
                details[key] = value;
            }

            details["selfCheckCommand"] = $"forge tools selfcheck {toolId} --json";
            return details;
        }
        catch (Exception ex) when (ex is IOException
                                       or UnauthorizedAccessException
                                       or InvalidOperationException
                                       or ArgumentException
                                       or ToolManifestException)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["selfCheck"] = $"自动自检未能完成：{ex.Message}；运行 forge tools selfcheck {toolId} --json 查看详情。",
            };
        }
    }

    private static string AppendSelfCheckHint(string? suggestion, string toolId)
    {
        var hint = $"运行 forge tools selfcheck {toolId} --json 查看自检详情。";
        return string.IsNullOrWhiteSpace(suggestion) ? hint : suggestion.TrimEnd() + " " + hint;
    }

    private static string SeverityKey(ToolSelfCheckSeverity severity) => severity switch
    {
        ToolSelfCheckSeverity.Error => "error",
        ToolSelfCheckSeverity.Warning => "warning",
        _ => "info",
    };

    /// <summary>
    /// doctor 的「工具自检」段：快速模式（不哈希、不启动进程、不扫游戏目录）汇总工具自检结果。
    /// </summary>
    internal static DoctorCheck BuildSelfCheckDoctorCheck(CliOptions options, string workspaceRoot)
    {
        ToolManifestDocument manifest;
        try
        {
            manifest = LoadManifest(options);
        }
        catch (ToolManifestException ex)
        {
            return new DoctorCheck
            {
                Name = "工具自检",
                Passed = false,
                Optional = true,
                Detail = $"工具清单不可用，无法自检：{ex.Message}",
            };
        }

        IReadOnlyList<ToolSelfCheckReport> reports;
        try
        {
            var cacheRoot = ResolveCacheRoot(options);
            var context = BuildContext(options, manifest, workspaceRoot, cacheRoot);
            reports = ToolSelfCheck.CheckAll(manifest, context, new ToolSelfCheckOptions
            {
                WorkspaceRoot = workspaceRoot,
                CacheRoot = cacheRoot,
                ProbeHash = false,
                ProbeExecutable = false,
                ProbeGameInputs = false,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return new DoctorCheck
            {
                Name = "工具自检",
                Passed = false,
                Optional = true,
                Detail = $"工具自检过程出错：{ex.Message}（不做任何自动修复）。",
            };
        }

        var errors = reports.Sum(static report => report.ErrorCount);
        var warnings = reports.Sum(static report => report.WarningCount);
        if (errors > 0)
        {
            var failed = reports
                .Where(static report => !report.Ok)
                .Select(static report => report.DisplayName)
                .ToArray();
            return new DoctorCheck
            {
                Name = "工具自检",
                Passed = false,
                Optional = true,
                Detail = $"发现 {errors} 个错误（{string.Join("、", failed)}）；运行 forge tools selfcheck --json 查看详情。",
            };
        }

        return new DoctorCheck
        {
            Name = "工具自检",
            Passed = true,
            Optional = true,
            Detail = warnings > 0
                ? $"没有错误，有 {warnings} 条警告；运行 forge tools selfcheck --json 查看详情。"
                : "全部通过。",
        };
    }

    /// <summary>
    /// doctor 的「工具」段：一条检查列出清单里每个工具的就绪/缺失与可复制的安装命令。
    /// 只发现、不下载、不写盘；清单缺失也只是一条未检出（Optional），不挡其他检查。
    /// </summary>
    internal static DoctorCheck BuildDoctorCheck(
        CliOptions options,
        string workspaceRoot,
        string? ghidraHome,
        string? bepInExArchive,
        string? bepInEx6Archive)
    {
        ToolManifestDocument manifest;
        try
        {
            manifest = LoadManifest(options);
        }
        catch (ToolManifestException ex)
        {
            return new DoctorCheck
            {
                Name = "工具",
                Passed = false,
                Optional = true,
                Detail = $"工具清单不可用：{ex.Message} 修好清单后才能检查工具；其他检查不受影响。",
            };
        }

        var cacheRoot = ResolveCacheRoot(options);
        var context = BuildContext(
            options,
            manifest,
            workspaceRoot,
            cacheRoot,
            ghidraHome,
            bepInExArchive,
            bepInEx6Archive);

        IReadOnlyList<ToolLocation> locations;
        try
        {
            locations = ToolResolver.ResolveAll(context);
        }
        catch (Exception ex)
        {
            return new DoctorCheck
            {
                Name = "工具",
                Passed = false,
                Optional = true,
                Detail = $"工具发现过程出错：{ex.Message}（不做任何自动修复）。",
            };
        }

        var parts = locations.Select(location =>
        {
            if (location.Found)
            {
                return $"{location.DisplayName}：已就绪（{location.Path}）";
            }

            var hint = location.InstallCommand is { Length: > 0 } command
                ? $"安装：{command}"
                : manifest.Find(location.Id)?.InstallHint is { Length: > 0 } installHint
                    ? $"安装：{installHint}"
                    : location.Kind == ToolKind.DiscoverOnly ? "需自行安装" : "缺失";
            return $"{location.DisplayName}：{location.StatusText}（{hint}）";
        }).ToArray();

        return new DoctorCheck
        {
            Name = "工具",
            Passed = locations.All(static location => location.Found),
            Optional = true,
            Detail = string.Join("；", parts),
        };
    }

    private static ToolManifestDocument LoadManifest(CliOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.ToolsManifestPath))
        {
            return ToolManifestLoader.Load(options.ToolsManifestPath!);
        }

        if (ToolManifestLoader.TryFindDefault(out var defaultPath))
        {
            return ToolManifestLoader.Load(defaultPath);
        }

        throw new ToolManifestException(
            "找不到工具清单 tools-manifest.json（程序目录/仓库根都没有）。",
            "从源码运行时可加 --manifest tools\\tools-manifest.json；发布包应自带 tools/tools-manifest.json。");
    }

    private static string ResolveCacheRoot(CliOptions options)
        => string.IsNullOrWhiteSpace(options.ToolsCacheRoot)
            ? ToolCache.DefaultRootPath
            : Path.GetFullPath(options.ToolsCacheRoot!);

    private static string ResolveWorkspace(CliOptions options)
        => string.IsNullOrWhiteSpace(options.WorkspacePath)
            ? ForgeWorkspace.DefaultRootPath
            : Path.GetFullPath(options.WorkspacePath);

    private static ToolResolutionContext BuildContext(
        CliOptions options,
        ToolManifestDocument manifest,
        string workspaceRoot,
        string cacheRoot,
        string? ghidraHome = null,
        string? bepInExArchive = null,
        string? bepInEx6Archive = null)
    {
        var explicitPaths = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in options.OptionOverrides)
        {
            if (key.StartsWith("tool.", StringComparison.OrdinalIgnoreCase)
                && key.EndsWith(".path", StringComparison.OrdinalIgnoreCase)
                && key.Length > "tool..path".Length)
            {
                explicitPaths[key[5..^5]] = value;
            }
            else if (key.StartsWith("re.", StringComparison.OrdinalIgnoreCase)
                     && key.EndsWith(".path", StringComparison.OrdinalIgnoreCase)
                     && key.Length > "re..path".Length)
            {
                // 兼容旧的 RE 工具惯例：--option re.il2cppdumper.path=<目录或 exe>。
                explicitPaths[key[3..^5]] = value;
            }

            if (string.Equals(key, "il2cpp.dumperPath", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "il2cpp.dumper", StringComparison.OrdinalIgnoreCase))
            {
                // Il2Cpp 分析实际使用的 --option il2cpp.dumperPath 直接指向 dumper exe。
                explicitPaths["il2cppdumper"] = value;
            }
        }

        var userConfig = ToolUserConfig.Load();
        var extraCandidates = BuildExtraCandidates(
            manifest,
            workspaceRoot,
            ghidraHome,
            bepInExArchive,
            bepInEx6Archive);

        return new ToolResolutionContext
        {
            Manifest = manifest,
            CacheRoot = cacheRoot,
            Environment = ToolResolutionContext.ReadProcessEnvironment(),
            ExplicitPaths = explicitPaths,
            UserConfiguredPaths = userConfig.Paths,
            ExtraCandidates = extraCandidates,
            PathDirectories = ToolResolutionContext.ReadProcessPathDirectories(),
            ProbeRegistry = true,
        };
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> BuildExtraCandidates(
        ToolManifestDocument manifest,
        string workspaceRoot,
        string? ghidraHome,
        string? bepInExArchive,
        string? bepInEx6Archive)
    {
        var candidates = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

        void Add(string id, string? path)
        {
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(path) || manifest.Find(id) is null)
            {
                return;
            }

            candidates[id] = new[] { path! };
        }

        Add("ghidra", ghidraHome);
        Add("bepinex5", bepInExArchive);
        Add("bepinex6", bepInEx6Archive);
        AddReToolCandidates(candidates, manifest, workspaceRoot, "il2cppdumper");
        AddReToolCandidates(candidates, manifest, workspaceRoot, "melonloader");

        if (manifest.Find("bepinex5") is not null && !candidates.ContainsKey("bepinex5"))
        {
            var roots = SearchRoots(workspaceRoot);
            var found = BepInExLocator.FindCandidates(roots);
            if (found.Ok && found.Value is { Count: > 0 } archives)
            {
                candidates["bepinex5"] = archives;
            }
        }

        if (manifest.Find("bepinex6") is not null && !candidates.ContainsKey("bepinex6"))
        {
            var roots = SearchRoots(workspaceRoot);
            var found = BepInEx6Locator.FindCandidates(roots);
            if (found.Ok && found.Value is { Count: > 0 } archives)
            {
                candidates["bepinex6"] = archives;
            }
        }

        return candidates;
    }

    /// <summary>
    /// RE 类工具（il2cppdumper/melonloader 等）允许手动放在工作区/程序旁的 tools/re/&lt;id&gt;，
    /// 这些相对位置不写进 probeDirectories（依赖进程 cwd），改由 ExtraCandidates 按绝对路径补上。
    /// </summary>
    private static void AddReToolCandidates(
        Dictionary<string, IReadOnlyList<string>> candidates,
        ToolManifestDocument manifest,
        string workspaceRoot,
        string id)
    {
        if (manifest.Find(id) is null || candidates.ContainsKey(id))
        {
            return;
        }

        var found = new List<string>();
        foreach (var root in SearchRoots(workspaceRoot))
        {
            foreach (var relative in new[] { Path.Combine("tools", "re", id), Path.Combine("re", id), Path.Combine("tools", id) })
            {
                try
                {
                    var candidate = Path.GetFullPath(Path.Combine(root, relative));
                    if (Directory.Exists(candidate))
                    {
                        found.Add(candidate);
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    // 路径非法/无权限时跳过，探测本身不能把命令打挂。
                }
            }
        }

        if (found.Count > 0)
        {
            candidates[id] = found;
        }
    }

    private static IReadOnlyList<string> SearchRoots(string workspaceRoot)
    {
        var roots = new List<string> { workspaceRoot, AppContext.BaseDirectory };
        var processDirectory = Path.GetDirectoryName(Environment.ProcessPath);
        if (!string.IsNullOrWhiteSpace(processDirectory))
        {
            roots.Add(processDirectory!);
        }

        return roots;
    }

    private static string KindText(ToolKind kind) => kind switch
    {
        ToolKind.Bundled => "bundled",
        ToolKind.AutoDownload => "auto-download",
        _ => "discover-only",
    };

    private static string StatusKey(ToolStatus status) => status switch
    {
        ToolStatus.Ready => "ready",
        ToolStatus.NeedsDownload => "needs-download",
        _ => "missing",
    };

    private static void WriteJson(TextWriter stdout, object payload)
        => stdout.WriteLine(JsonSerializer.Serialize(payload, ForgeJson.Compact));

    private static int Fail(
        string code,
        string message,
        string? suggestion,
        bool json,
        TextWriter stdout,
        TextWriter stderr,
        int exitCode,
        IReadOnlyDictionary<string, string>? details = null)
    {
        if (json)
        {
            var payload = new Dictionary<string, object?>
            {
                ["ok"] = false,
                ["command"] = CommandName,
                ["code"] = code,
                ["message"] = message,
                ["suggestion"] = suggestion,
            };
            if (details is { Count: > 0 })
            {
                payload["details"] = details;
            }

            WriteJson(stdout, payload);
            return exitCode;
        }

        stderr.WriteLine($"错误 [{code}]：{message}");
        if (!string.IsNullOrWhiteSpace(suggestion))
        {
            stderr.WriteLine($"建议：{suggestion}");
        }

        if (details is { Count: > 0 })
        {
            foreach (var (key, value) in details)
            {
                stderr.WriteLine($"详情 {key}：{value}");
            }
        }

        return exitCode;
    }
}

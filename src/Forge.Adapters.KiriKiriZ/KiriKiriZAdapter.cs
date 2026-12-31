using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GalA11yForge.Core.Abstractions;
using GalA11yForge.Core.Keyboard;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;
using GalA11yForge.Core.Serialization;

namespace GalA11yForge.Adapters.KiriKiriZ;

/// <summary>
/// KiriKiri Z（KKZ）独立插件适配器：
/// - 首批限定 Windows x64 主机上的 x86（32 位）离线单机副本；
/// - 仅允许在既有 <c>plugin/</c> 下新增本项目独有名称的 <c>GalA11y_KiriKiriZ.tpm</c>，
///   绝不替换原插件或改写 <c>data.xp3</c>；
/// - 主动播报统一走 x64 语音桥内的 Prism v0.18.4 单一调用入口，不在游戏目录放置任何读屏 DLL。
/// </summary>
public sealed class KiriKiriZAdapter : IEngineAnalyzer, IPlanner, ICodeGenerator, IBuilder, IVerifier
{
    private readonly Func<string, string, CancellationToken, Task<ForgeResult<string>>>? _nativeCompiler;

    /// <param name="nativeCompiler">
    /// 可选外部 x86 编译器委托（仅用于测试或已配置工具链的构建器）；
    /// 为空时 BuildAsync 如实返回 <see cref="ForgeErrorCodes.DependencyMissing"/>，不假装成功。
    /// </param>
    public KiriKiriZAdapter(Func<string, string, CancellationToken, Task<ForgeResult<string>>>? nativeCompiler = null)
    {
        _nativeCompiler = nativeCompiler;
    }

    public Task<ForgeResult<AnalysisReport>> AnalyzeAsync(
        GameContext context,
        EngineDetection detection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(detection);
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsKiriKiriZFamily(detection.Family))
        {
            return Task.FromResult(ForgeResult<AnalysisReport>.Failure(
                ForgeErrorCodes.EngineUnsupported,
                $"KiriKiriZAdapter 只支持 {KiriKiriZConstants.EngineId}，检测结果是 {detection.Family}（KiriKiri 2 等不在本期范围）。"));
        }

        var root = context.GameDirectory;
        var bitness = DetectExecutableBitness(root) ?? (detection.Bitness > 0 ? detection.Bitness : (int?)null);
        var pluginDir = Path.Combine(root, KiriKiriZConstants.PluginDirectoryName);
        var hasPluginDir = Directory.Exists(pluginDir);
        var targetTpm = Path.Combine(pluginDir, KiriKiriZConstants.PluginFileName);
        var hasNameConflict = File.Exists(targetTpm);
        var externalMarkers = KiriKiriZConstants.ExternalPatchMarkers
            .Where(rel => File.Exists(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))))
            .ToList();
        var hasXp3 = Directory.EnumerateFiles(root, "*.xp3", SearchOption.TopDirectoryOnly).Any();
        var hasXp3Sig = Directory.EnumerateFiles(root, "*.xp3.sig", SearchOption.TopDirectoryOnly).Any();

        var risks = new List<RiskItem>();
        if (bitness == 64)
        {
            risks.Add(new RiskItem
            {
                Id = "R-KKZ-BITNESS",
                Severity = RiskSeverity.High,
                Description = "目标可执行文件为 64 位（x64）：首批仅支持 Windows x86（32 位）KiriKiri Z 进程。",
                Mitigation = "保留只读识别，不执行安装。",
            });
        }
        else if (bitness is null or 0)
        {
            risks.Add(new RiskItem
            {
                Id = "R-KKZ-BITNESS-UNKNOWN",
                Severity = RiskSeverity.High,
                Description = "无法确认游戏可执行文件位数（未找到有效 PE 头）。",
                Mitigation = "先人工确认目标为 32 位 KiriKiri Z 可执行文件。",
            });
        }

        if (!hasPluginDir)
        {
            risks.Add(new RiskItem
            {
                Id = "R-KKZ-NO-PLUGIN-DIR",
                Severity = RiskSeverity.High,
                Description = "缺少既有 plugin/ 目录：首批策略不新建目录或改写归档，禁止写入。",
                Mitigation = "保留只读识别；不换目录重试、不替换原插件。",
            });
        }

        if (hasNameConflict)
        {
            risks.Add(new RiskItem
            {
                Id = "R-KKZ-NAME-CONFLICT",
                Severity = RiskSeverity.High,
                Description = $"目标路径已存在同名文件 {KiriKiriZConstants.PluginRelativePath}：拒绝覆盖。",
                Mitigation = "先核对现有文件来源或先执行回滚，不得叠加安装。",
            });
        }

        if (externalMarkers.Count > 0)
        {
            risks.Add(new RiskItem
            {
                Id = "R-KKZ-EXTERNAL-PATCH",
                Severity = RiskSeverity.High,
                Description = "检测到已有外部无障碍补丁标记：" + string.Join(", ", externalMarkers),
                Mitigation = "避免与外部补丁叠加；仅可在隔离副本上先核对并备份。",
            });
        }

        risks.Add(new RiskItem
        {
            Id = "R-KKZ-UNVERIFIED-HOST",
            Severity = RiskSeverity.Medium,
            Description = "引擎指纹不能证明该作品允许自动加载 .tpm 或存在可用前台正文来源。",
            Mitigation = "需按 M0 对照实验在授权隔离副本分别验证原生读屏、独立插件加载与前台正文来源。",
        });

        var keyboard = new KeyboardSurfaceReport
        {
            EngineDefaults = ["Enter", "Space", "Esc", "Ctrl", "R", "Tab", "Up", "Down", "Left", "Right"],
            Notes =
            [
                "KiriKiri Z / KAG3 常见默认占用键：Enter/Space（推进）、Ctrl（快进）、R（回想）、Tab/方向键（选项焦点）。",
                "真实作品按键绑定仍需在 M0 基线对照中实测确认。",
            ],
        };

        // 严格区分“识别为 KKZ”与“已验证正文来源”：静态阶段仅登记待验证的语义槽位。
        var candidates = new List<TextCandidate>
        {
            new()
            {
                Id = "kkz-foreground-dialogue",
                Kind = TextCandidateKind.Dialogue,
                Source = "kirikiriz:standalone_tpm:foreground_message(未确认)",
                Score = 50,
                Evidence =
                [
                    hasXp3 ? "file:*.xp3" : "missing:*.xp3",
                    hasXp3Sig ? "file:*.xp3.sig" : "missing:*.xp3.sig",
                    hasPluginDir ? "dir:plugin" : "missing:plugin",
                    bitness.HasValue ? $"pe-bitness:{bitness.Value}" : "pe-bitness:unknown",
                ],
            },
            new()
            {
                Id = "kkz-choice-focus",
                Kind = TextCandidateKind.Choice,
                Source = "kirikiriz:standalone_tpm:choice_focus(未确认)",
                Score = 40,
                Evidence = ["policy:observe-native-focus-first"],
            },
        };

        var report = new AnalysisReport
        {
            SchemaVersion = 1,
            GamePath = root,
            Detection = new EngineDetection
            {
                Family = KiriKiriZConstants.EngineId,
                Version = detection.Version,
                Bitness = bitness ?? detection.Bitness,
                Confidence = detection.Confidence,
                Evidence = new List<string>(detection.Evidence),
            },
            Candidates = candidates,
            Keyboard = keyboard,
            Coverage = new CoverageReport
            {
                Covered =
                [
                    "只读目录与 PE 位数预检（不写入游戏目录）",
                    "独立插件部署边界检查（既有 plugin/、同名冲突、外部补丁标记）",
                    "Prism v0.18.4 单一语音出口契约与按键冲突避让规划",
                ],
                NotCovered =
                [
                    "目标作品原生 UIA / 读屏反馈基线（需 M0 无补丁对照）",
                    "目标作品是否允许自动加载独立 .tpm 插件（未确认）",
                    "目标作品前台正文来源与翻页/读档语义（未确认）",
                    "真人 NVDA 听读体验验收（未实测）",
                ],
                ManualTodo =
                [
                    "M0：在授权隔离副本上先无补丁启动，记录标题/菜单/正文/选项的原生反馈。",
                    "M0：验证独立插件加载、退出与零差异回滚，再确认前台正文来源与显示语言一致。",
                ],
            },
            Risks = risks,
            Unverified =
            [
                "原生读屏反馈：未确认",
                "独立插件加载能力：未确认",
                "前台正文来源与语言一致性：未确认",
                "真人 NVDA 听读：未实测",
            ],
        };

        return Task.FromResult(ForgeResult<AnalysisReport>.Success(report));
    }

    public Task<ForgeResult<PatchPlan>> PlanAsync(
        GameContext context,
        AnalysisReport analysis,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(analysis);
        cancellationToken.ThrowIfCancellationRequested();

        var blockingReasons = new List<string>();
        var bitness = (analysis.Detection?.Bitness is > 0 ? analysis.Detection.Bitness : (int?)null)
            ?? DetectExecutableBitness(context.GameDirectory);
        if (bitness != 32)
        {
            blockingReasons.Add($"目标位数为 {(bitness?.ToString() ?? "未知")} 位，仅支持 32 位（x86）KiriKiri Z 进程。");
        }

        var pluginDir = Path.Combine(context.GameDirectory, KiriKiriZConstants.PluginDirectoryName);
        var hasPluginSig = Directory.Exists(pluginDir)
            && Directory.EnumerateFiles(pluginDir, "*.sig", SearchOption.TopDirectoryOnly).Any();
        var targetRelPath = hasPluginSig
            ? KiriKiriZConstants.RootPluginRelativePath
            : KiriKiriZConstants.PluginRelativePath;

        if (!Directory.Exists(pluginDir))
        {
            blockingReasons.Add("游戏目录缺少既有 plugin/ 目录，首批不支持新建目录或替换归档。");
        }
        else if (File.Exists(Path.Combine(context.GameDirectory, targetRelPath.Replace('/', Path.DirectorySeparatorChar))))
        {
            blockingReasons.Add($"已存在同名文件 {targetRelPath}，拒绝覆盖。");
        }

        foreach (var marker in KiriKiriZConstants.ExternalPatchMarkers)
        {
            if (File.Exists(Path.Combine(context.GameDirectory, marker.Replace('/', Path.DirectorySeparatorChar))))
            {
                blockingReasons.Add($"检测到已有外部补丁文件 {marker}，禁止叠加安装。");
            }
        }

        if (blockingReasons.Count > 0)
        {
            return Task.FromResult(ForgeResult<PatchPlan>.Failure(
                ForgeError.Create(
                    ForgeErrorCodes.EngineUnsupported,
                    "当前目录不符合 KiriKiri Z 首批独立插件准入条件：" + string.Join("；", blockingReasons),
                    "保持只读识别，不写入游戏目录；请换用允许独立插件的 32 位隔离副本或先清理冲突。")));
        }

        var hotkeys = HotkeyAllocator.Allocate(
            analysis.Keyboard,
            [
                new HotkeyRequest { ActionId = "repeat", DisplayName = "重读上一句", Candidates = ["Backspace", "F8", "Alt+R"] },
                new HotkeyRequest { ActionId = "stop_speech", DisplayName = "停止当前朗读", Candidates = ["F7", "Alt+S", "Pause"] },
                new HotkeyRequest { ActionId = "focus_announce", DisplayName = "播报当前焦点", Candidates = ["F6", "Alt+F"] },
            ]);

        var warnings = hotkeys
            .Where(h => h.Skipped || h.SkippedKeys.Count > 0)
            .Select(h => $"[快捷键] {h.DisplayName}：{h.Reason}")
            .ToList();
        warnings.Add($"[语音出口] 主动播报统一走 x64 语音桥内 Prism v{KiriKiriZConstants.PrismPinnedVersion}（{KiriKiriZConstants.PrismLicense}），不向游戏目录写入任何读屏 DLL。");

        var plan = new PatchPlan
        {
            SchemaVersion = 1,
            GameSlug = context.Slug ?? Path.GetFileName(context.GameDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            Route = PlanRoute.AutomaticWithConfirmation,
            Target = new PlanTarget
            {
                GamePath = context.GameDirectory,
                Engine = KiriKiriZConstants.EngineId,
                EngineVersion = analysis.Detection?.Version,
                Bitness = 32,
            },
            Confidence = analysis.Detection?.Confidence ?? 0.5,
            PatchPoints =
            [
                new PatchPoint
                {
                    Id = "kkz-dialogue-commit",
                    Kind = PatchPointKind.Injection,
                    Target = "standalone_tpm:foreground_message",
                    CandidateId = "kkz-foreground-dialogue",
                    Confidence = 0.5,
                    Description = "仅观察已验证的前台正文来源，按段号提交至 x64 Prism 单一出口（不替换游戏文件）。",
                    IsPrimary = true,
                },
                new PatchPoint
                {
                    Id = "kkz-choice-focus",
                    Kind = PatchPointKind.Hook,
                    Target = "standalone_tpm:choice_focus",
                    CandidateId = "kkz-choice-focus",
                    Confidence = 0.4,
                    Description = "优先复用游戏原生焦点移动与确认，不模拟额外按键。",
                },
            ],
            Artifacts =
            [
                new GeneratedArtifact
                {
                    Name = KiriKiriZConstants.PluginFileName,
                    RelativePath = targetRelPath,
                    Kind = ArtifactKind.Binary,
                    Description = "KiriKiri Z x86 独立插件（仅事件转发，不含厂商读屏 SDK）",
                },
            ],
            Hotkeys = hotkeys.ToList(),
            Warnings = warnings,
            ManualTodo =
            [
                new ManualTodoItem
                {
                    Id = "KKZ-M0-M4",
                    Title = "确认授权真实副本与独立插件验收",
                    Detail = "独立插件路线尚未完成授权真实副本验收；安装前必须显式确认副本授权与构建范围。",
                    Blocking = true,
                },
            ],
        };

        return Task.FromResult(ForgeResult<PatchPlan>.Success(plan));
    }

    public Task<ForgeResult<GenerationResult>> GenerateAsync(
        GameContext context,
        PatchPlan plan,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            return Task.FromResult(ForgeResult<GenerationResult>.Failure(
                ForgeErrorCodes.ArgumentInvalid, "缺少生成产物输出目录。"));
        }

        Directory.CreateDirectory(outputDirectory);
        var srcDir = Path.Combine(outputDirectory, "src");
        var docsDir = Path.Combine(outputDirectory, "docs");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(docsDir);

        var utf8NoBom = new UTF8Encoding(false);

        var cppPath = Path.Combine(srcDir, "gala11y_kkz_tpm.cpp");
        File.WriteAllText(cppPath, BuildPluginSource(), utf8NoBom);

        var defPath = Path.Combine(srcDir, "gala11y_kkz_tpm.def");
        File.WriteAllText(defPath, "EXPORTS\n    V2Link\n    V2Unlink\n", utf8NoBom);

        var cmakePath = Path.Combine(outputDirectory, "CMakeLists.txt");
        File.WriteAllText(cmakePath, BuildCMakeLists(), utf8NoBom);

        var guidePath = Path.Combine(docsDir, "操作说明.md");
        File.WriteAllText(guidePath, BuildPlayerGuide(plan), utf8NoBom);

        var targetRelPath = plan.Artifacts
            .FirstOrDefault(a => a.Kind == ArtifactKind.Binary && !string.IsNullOrWhiteSpace(a.RelativePath))
            ?.RelativePath ?? KiriKiriZConstants.PluginRelativePath;

        var manifestPath = Path.Combine(outputDirectory, "kkz-generation.json");
        var meta = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["engine"] = KiriKiriZConstants.EngineId,
            ["adapterVersion"] = KiriKiriZConstants.AdapterVersion,
            ["targetBitness"] = "32",
            ["deployKind"] = "standalone-plugin",
            ["pluginRelativePath"] = targetRelPath,
            ["speechGateway"] = "prism-single-entry",
            ["prismVersion"] = KiriKiriZConstants.PrismPinnedVersion,
            ["prismLicense"] = KiriKiriZConstants.PrismLicense,
            ["vendorDirectBackends"] = "0",
        };
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(meta, ForgeJson.Options), utf8NoBom);

        var result = new GenerationResult
        {
            ProjectDirectory = outputDirectory,
            Artifacts =
            [
                new GeneratedArtifact { RelativePath = "src/gala11y_kkz_tpm.cpp", Kind = ArtifactKind.Source, Description = "KiriKiri Z x86 独立插件源码（仅命名管道转发事件）" },
                new GeneratedArtifact { RelativePath = "src/gala11y_kkz_tpm.def", Kind = ArtifactKind.Source, Description = "V2Link / V2Unlink 导出表" },
                new GeneratedArtifact { RelativePath = "CMakeLists.txt", Kind = ArtifactKind.Config, Description = "x86 独立插件构建配置" },
                new GeneratedArtifact { Name = "操作说明.md", RelativePath = "docs/操作说明.md", Kind = ArtifactKind.Documentation, Description = "玩家按键与卸载说明" },
                new GeneratedArtifact { RelativePath = "kkz-generation.json", Kind = ArtifactKind.Config, Description = "生成元数据（Prism 固定版本与零厂商直连声明）" },
            ],
            Metadata = meta,
        };

        return Task.FromResult(ForgeResult<GenerationResult>.Success(result));
    }

    public async Task<ForgeResult<BuildResult>> BuildAsync(
        GameContext context,
        GenerationResult generation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(generation);
        cancellationToken.ThrowIfCancellationRequested();

        var outDir = Path.Combine(generation.ProjectDirectory, "build-x86");
        var pluginOutPath = Path.Combine(outDir, KiriKiriZConstants.PluginRelativePath.Replace('/', Path.DirectorySeparatorChar));

        if (_nativeCompiler is null)
        {
            return ForgeResult<BuildResult>.Failure(ForgeError.Create(
                ForgeErrorCodes.DependencyMissing,
                "缺少 32 位（x86）C++ 编译器工具链，无法构建 KiriKiri Z 独立插件（.tpm）。",
                "安装 Visual Studio x86 C++ 工具链后重新运行 build；本路线不依赖 Unity BepInEx。"));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(pluginOutPath)!);
        var compiled = await _nativeCompiler(generation.ProjectDirectory, pluginOutPath, cancellationToken).ConfigureAwait(false);
        if (!compiled.Ok || string.IsNullOrWhiteSpace(compiled.Value) || !File.Exists(compiled.Value))
        {
            return ForgeResult<BuildResult>.Failure(compiled.Error ?? ForgeError.Create(
                ForgeErrorCodes.ArtifactInvalid,
                "KiriKiri Z 独立插件构建未产出有效文件。",
                "检查 x86 编译器日志。"));
        }

        var bitness = ReadPeBitness(compiled.Value);
        if (bitness != 32)
        {
            return ForgeResult<BuildResult>.Failure(ForgeError.Create(
                ForgeErrorCodes.ArtifactInvalid,
                $"构建产物位数错误：期望 32 位（x86），实际为 {(bitness?.ToString() ?? "非 PE 文件")}。",
                "确保使用 x86 工具链（/MACHINE:X86）编译 .tpm。"));
        }

        var targetRelPath = generation.Metadata.TryGetValue("pluginRelativePath", out var metaRel)
            && KiriKiriZConstants.IsAllowedPluginRelativePath(metaRel)
            ? metaRel
            : KiriKiriZConstants.PluginRelativePath;

        var sha256 = ComputeSha256(compiled.Value);
        var build = new BuildResult
        {
            OutputDirectory = outDir,
            Artifacts = [compiled.Value],
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["engine"] = KiriKiriZConstants.EngineId,
                ["version"] = KiriKiriZConstants.AdapterVersion,
                ["targetBitness"] = "32",
                ["relativePath"] = targetRelPath,
                ["sha256"] = sha256,
                ["prismVersion"] = KiriKiriZConstants.PrismPinnedVersion,
                ["prismLicense"] = KiriKiriZConstants.PrismLicense,
            },
        };

        return ForgeResult<BuildResult>.Success(build);
    }

    public Task<ForgeResult<VerificationReport>> VerifyAsync(
        GameContext context,
        DeployResult? deployment,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var checks = new List<VerificationCheck>();
        var manifest = deployment?.Manifest;

        if (manifest is null || manifest.Files.Count == 0)
        {
            checks.Add(new VerificationCheck
            {
                Name = "deployment-manifest",
                Passed = false,
                Detail = "缺少安装账本或未安装独立插件。",
            });
            return Task.FromResult(ForgeResult<VerificationReport>.Success(new VerificationReport
            {
                Passed = false,
                Checks = checks,
                Unverified = ["未观察到运行期正文事件", "真人 NVDA 听读未实测"],
            }));
        }

        var allPresent = true;
        foreach (var entry in manifest.Files)
        {
            var full = Path.Combine(context.GameDirectory, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            var exists = File.Exists(full);
            var hashOk = exists && (string.IsNullOrWhiteSpace(entry.Sha256After)
                || string.Equals(ComputeSha256(full), entry.Sha256After, StringComparison.OrdinalIgnoreCase));
            checks.Add(new VerificationCheck
            {
                Name = "file:" + entry.RelativePath,
                Passed = hashOk,
                Detail = !exists ? "文件缺失" : (hashOk ? "文件存在且哈希一致" : "文件哈希与账本不一致"),
            });
            if (!hashOk) allPresent = false;
        }

        return Task.FromResult(ForgeResult<VerificationReport>.Success(new VerificationReport
        {
            Passed = allPresent,
            Checks = checks,
            Unverified =
            [
                "仅校验磁盘文件与账本哈希，不能证明独立插件已被宿主加载或正文已读出。",
                "真人 NVDA 听读体验未实测。",
            ],
            ManualTodo =
            [
                new ManualTodoItem
                {
                    Id = "KKZ-M4-NVDA",
                    Title = "完成授权副本 5 句对账与 NVDA 真人听读验收",
                    Detail = "需在授权隔离副本中完成连续 5 句脱敏事件对账与 NVDA 真人听读验收。",
                    Blocking = true,
                },
            ],
        }));
    }

    /// <summary>
    /// 附录 A5.3 脱敏 JSONL 对账器：
    /// 仅统计与指定 runId/epoch 匹配、且由真实后端返回 PRISM_OK (rc == 0) 的正文事件；
    /// 排除空后端/模拟后端、菜单/重读事件、跨会话回执与同段缺失分片。
    /// </summary>
    public static SpeechEvidenceSummary VerifyDesensitizedLog(
        IEnumerable<string> jsonLines,
        string expectedRunId,
        int expectedEpoch,
        int requiredDialogueCount = 5)
    {
        var committedSeqs = new HashSet<int>();
        var acceptedSeqs = new HashSet<int>();
        var acceptedRequestsBySeq = new Dictionary<int, HashSet<string>>();
        var failedSeqs = new HashSet<int>();
        var repeatCount = 0;
        var rejectedMockOrStale = 0;
        var duplicateSubmissions = 0;

        foreach (var raw in jsonLines)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            try
            {
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;
                var run = root.TryGetProperty("run", out var r) ? r.GetString() : null;
                var epoch = root.TryGetProperty("epoch", out var e) && e.TryGetInt32(out var ep) ? ep : -1;
                if (!string.Equals(run, expectedRunId, StringComparison.Ordinal) || epoch != expectedEpoch)
                {
                    rejectedMockOrStale++;
                    continue;
                }

                var kind = root.TryGetProperty("kind", out var k) ? k.GetString() : "";
                var ev = root.TryGetProperty("event", out var evEl) ? evEl.GetString() : "";
                var seq = root.TryGetProperty("seq", out var s) && s.TryGetInt32(out var sq) ? sq : -1;
                var reqId = root.TryGetProperty("request", out var rq) ? (rq.GetString() ?? "") : "";
                var backend = root.TryGetProperty("backend", out var b) ? (b.GetString() ?? "") : "";
                var rc = root.TryGetProperty("rc", out var rcEl) && rcEl.TryGetInt32(out var rcv) ? rcv : -1;

                if (string.Equals(kind, "repeat", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(ev, "speech_accepted", StringComparison.OrdinalIgnoreCase) && rc == 0)
                        repeatCount++;
                    continue;
                }

                if (!string.Equals(kind, "dialogue", StringComparison.OrdinalIgnoreCase) || seq <= 0)
                    continue;

                if (string.Equals(ev, "dialogue_committed", StringComparison.OrdinalIgnoreCase))
                {
                    committedSeqs.Add(seq);
                }
                else if (string.Equals(ev, "speech_accepted", StringComparison.OrdinalIgnoreCase))
                {
                    if (IsMockOrNullBackend(backend) || rc != 0)
                    {
                        rejectedMockOrStale++;
                        failedSeqs.Add(seq);
                    }
                    else
                    {
                        acceptedSeqs.Add(seq);
                        if (!acceptedRequestsBySeq.TryGetValue(seq, out var reqs))
                        {
                            reqs = new HashSet<string>(StringComparer.Ordinal);
                            acceptedRequestsBySeq[seq] = reqs;
                        }
                        // 同段同 request 重复回执只计一次；同段出现不同 request 实际提交则计为重复提交（A5.3）
                        if (!string.IsNullOrEmpty(reqId) && reqs.Add(reqId) && reqs.Count > 1)
                        {
                            duplicateSubmissions++;
                        }
                    }
                }
                else if (string.Equals(ev, "speech_failed", StringComparison.OrdinalIgnoreCase))
                {
                    failedSeqs.Add(seq);
                }
            }
            catch (JsonException)
            {
                rejectedMockOrStale++;
            }
        }

        // 任何一段存在失败分片或同段多次实际提交，均不得通过（A5.3）
        acceptedSeqs.ExceptWith(failedSeqs);
        var matchedAccepted = committedSeqs.Intersect(acceptedSeqs).Count();
        var passed = committedSeqs.Count >= requiredDialogueCount
            && matchedAccepted >= requiredDialogueCount
            && failedSeqs.Count == 0
            && duplicateSubmissions == 0;

        return new SpeechEvidenceSummary
        {
            RunId = expectedRunId,
            Epoch = expectedEpoch,
            CommittedDialogueCount = committedSeqs.Count,
            AcceptedDialogueCount = matchedAccepted,
            FailedDialogueCount = failedSeqs.Count,
            DuplicateSubmissionCount = duplicateSubmissions,
            RepeatCount = repeatCount,
            RejectedStaleOrMockCount = rejectedMockOrStale,
            Passed = passed,
        };
    }

    private static bool IsMockOrNullBackend(string backend)
    {
        if (string.IsNullOrWhiteSpace(backend)) return true;
        return backend.Equals("null", StringComparison.OrdinalIgnoreCase)
            || backend.Equals("mock", StringComparison.OrdinalIgnoreCase)
            || backend.Equals("stub", StringComparison.OrdinalIgnoreCase)
            || backend.Equals("none", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsKiriKiriZFamily(string? family) =>
        string.Equals(family, KiriKiriZConstants.EngineId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(family, KiriKiriZConstants.ResearchEngineId, StringComparison.OrdinalIgnoreCase);

    public static int? DetectExecutableBitness(string gameDirectory)
    {
        if (!Directory.Exists(gameDirectory)) return null;
        foreach (var exe in Directory.EnumerateFiles(gameDirectory, "*.exe", SearchOption.TopDirectoryOnly))
        {
            var b = ReadPeBitness(exe);
            if (b is 32 or 64) return b;
        }
        return null;
    }

    public static int? ReadPeBitness(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 0x40) return null;
            using var br = new BinaryReader(fs);
            if (br.ReadUInt16() != 0x5A4D) return null; // MZ
            fs.Position = 0x3C;
            var peOffset = br.ReadInt32();
            if (peOffset < 0 || peOffset + 6 > fs.Length) return null;
            fs.Position = peOffset;
            if (br.ReadUInt32() != 0x00004550) return null; // PE\0\0
            var machine = br.ReadUInt16();
            return machine switch
            {
                0x014C => 32, // IMAGE_FILE_MACHINE_I386
                0x8664 => 64, // IMAGE_FILE_MACHINE_AMD64
                _ => null,
            };
        }
        catch (IOException)
        {
            return null;
        }
    }

    internal static string ComputeSha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    private static string BuildPluginSource() => """
        // GalA11yForge KiriKiri Z standalone x86 plugin (.tpm)
        // Policy: zero vendor speech SDKs; zero dialogue written to disk;
        // forwards verified foreground KAG3 events in-memory over current-user
        // local named pipe (\\.\pipe\GalA11y_KKZ) to the x64 Prism v0.18.4 bridge.
        #define WIN32_LEAN_AND_MEAN
        #include <windows.h>
        #include <stdio.h>
        #include <string.h>

        struct iTVPFunctionExporter {
            virtual bool __cdecl QueryFunctions(const wchar_t **name, void **function, unsigned int count) = 0;
            virtual bool __cdecl QueryFunctionsByNarrowString(const char **name, void **function, unsigned int count) = 0;
        };

        struct tTVPContinuousEventCallbackIntf {
            virtual void __cdecl OnContinuousCallback(unsigned __int64 tick) = 0;
        };

        struct FakeTTstr {
            void* LongString;
        };

        // KiriKiri Z tTJSVariantString_S & tTJSVariant_S (x86, #pragma pack(push, 4))
        // Matches upstream krkrz tjsVariantString.h (TJS_VS_SHORT_LEN = 21) and tjsVariant.h.
        #pragma pack(push, 4)
        struct RawTJSVariantString {
            int RefCount;
            wchar_t* LongString;
            wchar_t ShortString[22];
            int Length;
            unsigned int HeapFlag;
            unsigned int Hint;
        };

        struct RawTJSVariant {
            union {
                struct { void* Object; void* ObjThis; } Object;
                __int64 Integer;
                double Real;
                RawTJSVariantString* String;
                void* Octet;
            };
            int vt; // tvtVoid=0, tvtObject=1, tvtString=2, tvtOctet=3, tvtInteger=4, tvtReal=5
            unsigned char pad[16];
        };
        #pragma pack(pop)

        typedef void* (__stdcall *TJSAllocVariantStringFn)(const wchar_t*);
        typedef void (__stdcall *TVPExecuteScriptFn)(const FakeTTstr&, void*);
        typedef void (__stdcall *TVPExecuteExpressionFn)(const FakeTTstr&, void*);
        typedef void (__stdcall *TVPAddContinuousEventHookFn)(tTVPContinuousEventCallbackIntf*);
        typedef void (__stdcall *TVPRemoveContinuousEventHookFn)(tTVPContinuousEventCallbackIntf*);
        typedef void (__thiscall *TJSVariantClearFn)(RawTJSVariant*);
        typedef void (__thiscall *TJSVariantStringReleaseFn)(void*);

        static TJSAllocVariantStringFn g_allocStr = NULL;
        static TVPExecuteScriptFn g_execScript = NULL;
        static TVPExecuteExpressionFn g_execExpr = NULL;
        static TVPAddContinuousEventHookFn g_addHook = NULL;
        static TVPRemoveContinuousEventHookFn g_remHook = NULL;
        static TJSVariantClearFn g_varClear = NULL;
        static TJSVariantStringReleaseFn g_vstrRelease = NULL;

        static HANDLE g_pipe = INVALID_HANDLE_VALUE;
        static unsigned __int64 g_firstTick = 0;
        static unsigned __int64 g_lastInstallTryTick = 0;
        static unsigned __int64 g_lastPollTick = 0;
        static bool g_readySent = false;
        static bool g_kagHooked = false;
        static bool g_unlinked = false;

        static const wchar_t* ExtractVariantString(const RawTJSVariant& v) {
            if (v.vt != 2 || !v.String) return NULL;
            return v.String->LongString ? v.String->LongString : v.String->ShortString;
        }

        static void ReleaseVariant(RawTJSVariant& v) {
            if (g_varClear) {
                g_varClear(&v);
            } else if (v.vt == 2 && v.String && g_vstrRelease) {
                g_vstrRelease(v.String);
                v.String = NULL;
                v.vt = 0;
            }
        }

        static void SendPipeUtf8Line(const char* utf8Line) {
            if (!utf8Line || !utf8Line[0]) return;
            if (g_pipe == INVALID_HANDLE_VALUE) {
                g_pipe = CreateFileW(
                    L"\\\\.\\pipe\\GalA11y_KKZ",
                    GENERIC_WRITE,
                    0,
                    NULL,
                    OPEN_EXISTING,
                    FILE_ATTRIBUTE_NORMAL,
                    NULL);
                if (g_pipe == INVALID_HANDLE_VALUE) return;
            }
            DWORD len = (DWORD)strlen(utf8Line);
            DWORD written = 0;
            if (!WriteFile(g_pipe, utf8Line, len, &written, NULL) ||
                !WriteFile(g_pipe, "\n", 1, &written, NULL)) {
                CloseHandle(g_pipe);
                g_pipe = INVALID_HANDLE_VALUE;
            }
        }

        static void SendPipeWideLine(const wchar_t* wideLine) {
            if (!wideLine || !wideLine[0]) return;
            int needed = WideCharToMultiByte(CP_UTF8, 0, wideLine, -1, NULL, 0, NULL, NULL);
            if (needed <= 1 || needed > 16384) return;
            char buf[16384];
            if (WideCharToMultiByte(CP_UTF8, 0, wideLine, -1, buf, needed, NULL, NULL) > 0) {
                SendPipeUtf8Line(buf);
            }
        }

        static const wchar_t* kObserverTjs =
            L"try {\n"
            L"  if (typeof global.kag == 'Object' && global.kag !== void && typeof global.__gala11y_init == 'undefined') {\n"
            L"    global.__gala11y_init = true;\n"
            L"    global.__gala11y_q = [];\n"
            L"    global.__gala11y_esc = function(s) {\n"
            L"      if (s === void || s === null) return '';\n"
            L"      s = '' + s;\n"
            L"      s = s.replace(/\\\\/g, '\\\\\\\\').replace(/\"/g, '\\\\\"').replace(/\\r/g, '').replace(/\\n/g, ' ');\n"
            L"      return s;\n"
            L"    };\n"
            L"    global.__gala11y_push = function(jsonLine) {\n"
            L"      if (global.__gala11y_q.count >= 256) global.__gala11y_q.erase(0);\n"
            L"      global.__gala11y_q.add(jsonLine);\n"
            L"    };\n"
            L"    global.__gala11y_pop = function() {\n"
            L"      if (global.__gala11y_q.count <= 0) return '';\n"
            L"      var v = global.__gala11y_q[0];\n"
            L"      global.__gala11y_q.erase(0);\n"
            L"      return v;\n"
            L"    };\n"
            L"    var k = global.kag;\n"
            L"    var th = k.tagHandlers;\n"
            L"    global.__gala11y_orig = %[];\n"
            L"    global.__gala11y_in_ch = false;\n"
            L"    if (typeof th == 'Object' && th !== void) {\n"
            L"      if (typeof th.ch == 'Object') {\n"
            L"        global.__gala11y_orig.ch = th.ch;\n"
            L"        th.ch = function(elm) {\n"
            L"          global.__gala11y_in_ch = true;\n"
            L"          try {\n"
            L"            var gk = global.kag;\n"
            L"            var isFore = (gk.currentPage === void) || (gk.currentPage == 0);\n"
            L"            if (elm !== void && elm.text !== void && isFore) {\n"
            L"              global.__gala11y_push('{\"ev\":\"ch\",\"fore\":true,\"text\":\"' + global.__gala11y_esc(elm.text) + '\"}');\n"
            L"            }\n"
            L"            return global.__gala11y_orig.ch(elm);\n"
            L"          } finally {\n"
            L"            global.__gala11y_in_ch = false;\n"
            L"          }\n"
            L"        } incontextof k;\n"
            L"      }\n"
            L"      if (typeof th.r == 'Object') {\n"
            L"        global.__gala11y_orig.r = th.r;\n"
            L"        th.r = function(elm) {\n"
            L"          try { global.__gala11y_push('{\"ev\":\"r\"}'); } catch (e) {}\n"
            L"          return global.__gala11y_orig.r(elm);\n"
            L"        } incontextof k;\n"
            L"      }\n"
            L"      if (typeof th.l == 'Object') {\n"
            L"        global.__gala11y_orig.l = th.l;\n"
            L"        th.l = function(elm) {\n"
            L"          try { global.__gala11y_push('{\"ev\":\"wait\",\"kind\":\"l\"}'); } catch (e) {}\n"
            L"          return global.__gala11y_orig.l(elm);\n"
            L"        } incontextof k;\n"
            L"      }\n"
            L"      if (typeof th.p == 'Object') {\n"
            L"        global.__gala11y_orig.p = th.p;\n"
            L"        th.p = function(elm) {\n"
            L"          try { global.__gala11y_push('{\"ev\":\"wait\",\"kind\":\"p\"}'); } catch (e) {}\n"
            L"          return global.__gala11y_orig.p(elm);\n"
            L"        } incontextof k;\n"
            L"      }\n"
            L"      if (typeof th.s == 'Object') {\n"
            L"        global.__gala11y_orig.s = th.s;\n"
            L"        th.s = function(elm) {\n"
            L"          try { global.__gala11y_push('{\"ev\":\"wait\",\"kind\":\"s\"}'); } catch (e) {}\n"
            L"          return global.__gala11y_orig.s(elm);\n"
            L"        } incontextof k;\n"
            L"      }\n"
            L"    }\n"
            L"    if (k.fore !== void && k.fore.messages !== void) {\n"
            L"      global.__gala11y_orig_pch = [];\n"
            L"      for (var mi = 0; mi < k.fore.messages.count; mi++) {\n"
            L"        var ml = k.fore.messages[mi];\n"
            L"        if (ml !== void && typeof ml.processCh == 'Object') {\n"
            L"          global.__gala11y_orig_pch[mi] = ml.processCh;\n"
            L"          ml.__gala11y_idx = mi;\n"
            L"          ml.processCh = function(ch) {\n"
            L"            try {\n"
            L"              if (!global.__gala11y_in_ch && ch !== void && ch != '') {\n"
            L"                global.__gala11y_push('{\"ev\":\"ch\",\"fore\":true,\"text\":\"' + global.__gala11y_esc(ch) + '\"}');\n"
            L"              }\n"
            L"            } catch (e) {}\n"
            L"            return global.__gala11y_orig_pch[this.__gala11y_idx](ch);\n"
            L"          } incontextof ml;\n"
            L"        }\n"
            L"      }\n"
            L"    }\n"
            L"    if (typeof k.addPlugin == 'Object' && typeof global.KAGPlugin == 'Object') {\n"
            L"      class GalA11yObserverPlugin extends KAGPlugin {\n"
            L"        function GalA11yObserverPlugin() { super.KAGPlugin(); }\n"
            L"        function onStableStateChanged(stable) {\n"
            L"          if (stable) global.__gala11y_push('{\"ev\":\"wait\",\"kind\":\"stable\"}');\n"
            L"        }\n"
            L"        function onMessageHiddenStateChanged(hidden) {\n"
            L"          global.__gala11y_push('{\"ev\":\"hidden\",\"v\":' + (hidden ? 'true' : 'false') + '}');\n"
            L"        }\n"
            L"        function onRestore(f, clear, elm) {\n"
            L"          global.__gala11y_push('{\"ev\":\"restore\"}');\n"
            L"        }\n"
            L"      }\n"
            L"      k.addPlugin(new GalA11yObserverPlugin());\n"
            L"    }\n"
            L"    global.__gala11y_push('{\"ev\":\"ready\"}');\n"
            L"  }\n"
            L"} catch (e) {}\n";

        class GalA11yContinuousHook : public tTVPContinuousEventCallbackIntf {
        public:
            virtual void __cdecl OnContinuousCallback(unsigned __int64 tick) override {
                if (g_unlinked) return;
                if (g_firstTick == 0) {
                    g_firstTick = tick;
                    return;
                }
                if (!g_readySent) {
                    if (tick - g_firstTick < 1000) return;
                    g_readySent = true;
                    char readyBuf[160];
                    sprintf_s(readyBuf, sizeof(readyBuf),
                        "{\"ev\":\"ready\",\"pid\":%lu,\"clear\":%d,\"rel\":%d}",
                        (unsigned long)GetCurrentProcessId(),
                        g_varClear ? 1 : 0,
                        g_vstrRelease ? 1 : 0);
                    SendPipeUtf8Line(readyBuf);
                }
                if (!g_kagHooked) {
                    if (tick - g_lastInstallTryTick < 800) return;
                    g_lastInstallTryTick = tick;
                    if (g_allocStr && g_execScript) {
                        FakeTTstr s;
                        s.LongString = g_allocStr(kObserverTjs);
                        g_execScript(s, NULL);
                        if (g_vstrRelease && s.LongString) g_vstrRelease(s.LongString);
                    }
                    if (g_allocStr && g_execExpr) {
                        RawTJSVariant check;
                        memset(&check, 0, sizeof(check));
                        FakeTTstr ce;
                        ce.LongString = g_allocStr(L"(typeof global.__gala11y_init != 'undefined') ? '1' : '0'");
                        g_execExpr(ce, &check);
                        if (g_vstrRelease && ce.LongString) g_vstrRelease(ce.LongString);
                        const wchar_t* flag = ExtractVariantString(check);
                        if (flag && flag[0] == L'1') {
                            g_kagHooked = true;
                        }
                        ReleaseVariant(check);
                    }
                    return;
                }
                if (tick - g_lastPollTick < 40) return;
                g_lastPollTick = tick;
                // Pop up to 16 queued events per tick (in-memory only, zero disk writes)
                if (g_allocStr && g_execExpr) {
                    for (int i = 0; i < 16; i++) {
                        RawTJSVariant res;
                        memset(&res, 0, sizeof(res));
                        FakeTTstr expr;
                        expr.LongString = g_allocStr(L"(typeof global.__gala11y_pop == 'Object') ? global.__gala11y_pop() : ''");
                        g_execExpr(expr, &res);
                        if (g_vstrRelease && expr.LongString) g_vstrRelease(expr.LongString);
                        const wchar_t* line = ExtractVariantString(res);
                        bool hasData = (line != NULL && line[0] != L'\0');
                        if (hasData) {
                            SendPipeWideLine(line);
                        }
                        ReleaseVariant(res);
                        if (!hasData) break;
                    }
                }
            }
        };

        static GalA11yContinuousHook g_hook;

        extern "C" HRESULT __stdcall V2Link(iTVPFunctionExporter* exporter) {
            if (exporter) {
                const char* n0 = "tTJSVariantString * ::TJSAllocVariantString(const tjs_char *)";
                const char* n1 = "void ::TVPExecuteScript(const ttstr &,tTJSVariant *)";
                const char* n2 = "void ::TVPExecuteExpression(const ttstr &,tTJSVariant *)";
                const char* n3 = "void ::TVPAddContinuousEventHook(tTVPContinuousEventCallbackIntf *)";
                const char* n4 = "void ::TVPRemoveContinuousEventHook(tTVPContinuousEventCallbackIntf *)";
                const char* n5 = "void ::tTJSVariant::Clear()";
                const char* n6 = "void ::tTJSVariantString::Release()";
                void *p0 = NULL, *p1 = NULL, *p2 = NULL, *p3 = NULL, *p4 = NULL, *p5 = NULL, *p6 = NULL;
                if (exporter->QueryFunctionsByNarrowString(&n0, &p0, 1)) g_allocStr = (TJSAllocVariantStringFn)p0;
                if (exporter->QueryFunctionsByNarrowString(&n1, &p1, 1)) g_execScript = (TVPExecuteScriptFn)p1;
                if (exporter->QueryFunctionsByNarrowString(&n2, &p2, 1)) g_execExpr = (TVPExecuteExpressionFn)p2;
                if (exporter->QueryFunctionsByNarrowString(&n3, &p3, 1)) g_addHook = (TVPAddContinuousEventHookFn)p3;
                if (exporter->QueryFunctionsByNarrowString(&n4, &p4, 1)) g_remHook = (TVPRemoveContinuousEventHookFn)p4;
                if (exporter->QueryFunctionsByNarrowString(&n5, &p5, 1)) g_varClear = (TJSVariantClearFn)p5;
                if (exporter->QueryFunctionsByNarrowString(&n6, &p6, 1)) g_vstrRelease = (TJSVariantStringReleaseFn)p6;
                if (g_addHook) g_addHook(&g_hook);
            }
            return S_OK;
        }

        extern "C" HRESULT __stdcall V2Unlink() {
            g_unlinked = true;
            if (g_remHook) g_remHook(&g_hook);
            if (g_pipe != INVALID_HANDLE_VALUE) {
                CloseHandle(g_pipe);
                g_pipe = INVALID_HANDLE_VALUE;
            }
            return S_OK;
        }

        BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID) {
            if (reason == DLL_PROCESS_ATTACH) DisableThreadLibraryCalls(hModule);
            return TRUE;
        }
        """;

    private static string BuildCMakeLists() => """
        cmake_minimum_required(VERSION 3.20)
        project(GalA11yKiriKiriZ LANGUAGES CXX)
        add_library(GalA11y_KiriKiriZ SHARED
            src/gala11y_kkz_tpm.cpp
            src/gala11y_kkz_tpm.def
        )
        set_target_properties(GalA11y_KiriKiriZ PROPERTIES
            PREFIX ""
            SUFFIX ".tpm"
        )
        """;

    private static string BuildPlayerGuide(PatchPlan plan)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# KiriKiri Z 无障碍独立插件操作说明");
        sb.AppendLine();
        sb.AppendLine($"- 目标引擎：`{plan.Target.Engine}`（32 位 x86 进程）");
        sb.AppendLine($"- 新增文件：`{KiriKiriZConstants.PluginRelativePath}`（不替换任何游戏原件）");
        sb.AppendLine($"- 语音出口：x64 语音桥内统一调用 Prism v{KiriKiriZConstants.PrismPinnedVersion}（不向游戏目录部署厂商读屏 DLL）");
        sb.AppendLine();
        sb.AppendLine("## 分配快捷键");
        foreach (var hk in plan.Hotkeys ?? [])
        {
            var assigned = string.IsNullOrWhiteSpace(hk.AssignedKey) ? "（已跳过）" : $"`{hk.AssignedKey}`";
            sb.AppendLine($"- **{hk.DisplayName}**：{assigned} — {hk.Reason}");
        }
        sb.AppendLine();
        sb.AppendLine("## 安全卸载");
        sb.AppendLine("退出游戏后执行 `forge verify --rollback --game <副本目录>`，按本次事务账本删除新增的 `.tpm` 并核对零差异。");
        return sb.ToString();
    }
}

/// <summary>附录 A5.3 脱敏对账结果。</summary>
public sealed class SpeechEvidenceSummary
{
    public string RunId { get; init; } = string.Empty;
    public int Epoch { get; init; }
    public int CommittedDialogueCount { get; init; }
    public int AcceptedDialogueCount { get; init; }
    public int FailedDialogueCount { get; init; }
    public int DuplicateSubmissionCount { get; init; }
    public int RepeatCount { get; init; }
    public int RejectedStaleOrMockCount { get; init; }
    public bool Passed { get; init; }
}

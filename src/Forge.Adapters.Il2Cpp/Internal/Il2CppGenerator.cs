using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GalA11yForge.Core;
using GalA11yForge.Core.Generation;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Adapters.Il2Cpp.Internal;

/// <summary>
/// 生成 BepInEx 6（IL2CPP）插件工程。
///
/// <para>
/// 生成的代码**只在编译期引用 BepInEx 6 / Il2CppInterop / 游戏 interop 程序集**，
/// 不含任何游戏原始资源、台词文本或图片（AGENTS.md 版权红线）。
/// 补丁方法只声明简单类型形参，因此即使游戏里的参数是 <c>AsyncToken</c>、<c>ChoiceState</c>
/// 这类结构体，也不需要把它们的类型写进生成代码。
/// </para>
/// </summary>
internal sealed class Il2CppGenerator
{
    internal const int MaxHooks = Il2CppPlanner.MaxHookPoints;

    /// <summary>形参名 → 台词的常见命名，按优先级排列（R18：PrintTextAsync 的三个 string 形参里只有 text 是台词）。</summary>
    private static readonly string[] TextParameterPreference =
    [
        "text", "value", "line", "message", "content", "body", "caption", "sentence", "utterance", "dialogue", "label",
    ];

    public GenerationResult Generate(
        GameContext context,
        PatchPlan plan,
        string projectDirectory,
        Il2CppLayout layout,
        Il2CppOptions options,
        IReadOnlyList<string>? unverified = null)
    {
        Directory.CreateDirectory(projectDirectory);

        var slug = Il2CppTargets.NormalizeSlug(plan.GameSlug ?? context.Slug, context.GameDirectory);
        var assemblyName = slug + ".il2cpp.a11y";
        var rootNamespace = "GalA11yForge.Generated." + ToPascal(slug);
        var guid = "gala11y.il2cpp." + slug;

        // A2：上限不再写死 6。优先用 plan 记录值（plan.json 可序列化、generate/build/install 继承），
        // 没有记录时退回 profile/CLI 传入的 options.MaxHooks，最后兜底 6。
        var maxHooks = PlanGenerationSettings.ClampMaxHooks(
            plan.Generation?.MaxHooks ?? options.MaxHooks);

        var hooks = new List<(Il2CppTarget Target, List<Il2CppParameterFact> Parameters, string TextParameterName, string Kind,
            List<Il2CppTextField>? Fields)>();
        var fieldHooks = 0;
        var assemblyFiles = new List<string>();
        var needsUnityUi = false;
        var needsTextMeshPro = false;
        var skipped = 0;

        // A2：所有被跳过的钩子都留结构化账（target/reason/message），写进 generation.json 的 skipped_hooks_json。
        // 先继承 plan 阶段（tuning 超限）的记录，再追加生成阶段自己的。
        var skippedHooks = (plan.SkippedHooks ?? new List<SkippedHook>())
            .Where(s => s is not null)
            .Select(s => new SkippedHook
            {
                PointId = s.PointId,
                Target = s.Target,
                Reason = s.Reason,
                Message = s.Message,
                Confidence = s.Confidence,
            })
            .ToList();
        var warnings = (plan.Warnings ?? new List<string>())
            .Where(w => !string.IsNullOrWhiteSpace(w))
            .ToList();

        // 没有 interop 就没有游戏程序集可引用：任何 `typeof(global::游戏类型)` 都编译不过。
        // 这种情况下只生成骨架工程（运行时 + 说明），把补丁点全部记成 skipped，绝不假装成功。
        var canEmitHooks = layout.BestSource == Il2CppSourceKind.Interop;

        var hookPoints = plan.PatchPoints
            .Where(p => p.Kind == PatchPointKind.Hook)
            .ToList();

        // A2：plan 里仍可能多于上限（例如直接构造 plan、或 tuning 没有经过应用器）。按优先级保留，
        // 其余逐条记 skipped -- 绝不 `break` 后静默丢弃（实机反馈的 A2 根因）。
        if (hookPoints.Count > maxHooks)
        {
            var ordered = hookPoints
                .Select((point, index) => (point, index))
                .OrderByDescending(x => x.point.IsPrimary)
                .ThenByDescending(x => string.Equals(x.point.Source, "tuning", StringComparison.Ordinal))
                .ThenByDescending(x => x.point.Confidence)
                .ThenBy(x => x.index)
                .ToList();
            var keep = ordered.Take(maxHooks).Select(x => x.point).ToHashSet();
            var dropped = ordered.Skip(maxHooks).Select(x => x.point).ToList();
            foreach (var point in dropped)
            {
                skippedHooks.Add(new SkippedHook
                {
                    PointId = point.Id,
                    Target = point.Target,
                    Reason = "max_hooks",
                    Confidence = point.Confidence,
                    Message = $"钩子「{point.Id}」（{point.Target}，置信度 {point.Confidence:0.##}）因 maxHooks={maxHooks} 未编译到插件里。",
                });
            }

            warnings.Add(
                $"生成阶段按 maxHooks={maxHooks} 截断了 {dropped.Count} 个钩子（见 skipped_hooks_json）；"
                + "这些钩子不会编译进 DLL，调大 maxHooks 后重新生成才会生效。");
            hookPoints = hookPoints.Where(p => keep.Contains(p)).ToList();
        }

        foreach (var point in hookPoints)
        {
            if (!canEmitHooks)
            {
                skipped++;
                skippedHooks.Add(BuildSkipped(point, "not_interop",
                    "当前只有 dump.cs（没有 interop 程序集），无法生成 typeof(游戏类型) 补丁；装好 BepInEx 6 后重跑 analyze/generate。"));
                continue;
            }

            var target = Il2CppTargets.TryParse(point.Target);
            if (target is null)
            {
                skipped++;
                skippedHooks.Add(BuildSkipped(point, "parse_failed",
                    $"无法解析补丁目标「{point.Target}」；target 必须写成 类型:方法（或 类型::方法）。"));
                continue;
            }

            if (!target.CanGenerateHook)
            {
                // 0.2.12：没有 string 形参 ≠ 无解。计划器把实例文本字段写在描述里，
                // 这里生成原生字段读取补丁（运行时读，游戏版本漂移时字段名查不到只会静默跳过）。
                var fields = Il2CppFieldFallback.ParseDescription(point.Description);
                if (!CanGenerateFieldHook(target, fields))
                {
                    skipped++;
                    skippedHooks.Add(BuildSkipped(point, "field_fallback_unavailable",
                        $"补丁点「{point.Id}」既没有可声明的 string 形参，也没有可读的实例文本字段；"
                        + "生成器不会产出朗读钩子，需要人工订阅事件或换文本出口。"));
                    continue;
                }

                foreach (var field in fields)
                {
                    if (field.Kind != Il2CppFieldKind.Component || field.CSharpType is null)
                    {
                        continue;
                    }

                    if (field.CSharpType.StartsWith("UnityEngine.UI.", StringComparison.Ordinal))
                    {
                        needsUnityUi = true;
                    }

                    if (field.CSharpType.StartsWith("TMPro.", StringComparison.Ordinal))
                    {
                        needsTextMeshPro = true;
                    }
                }

                hooks.Add((target, [], string.Empty, IsSpeakerChannel(target) ? "speaker" : "dialogue", fields));
                fieldHooks++;
                // 字段补丁的 Postfix 是强类型 __instance：实例类型常常继承 UIBehaviour（Naninovel ChatMessage 等），
                // 即使字段本身不是 UGUI 组件，也需要 UnityEngine.UI 引用才能编译。引用带 Condition，缺了不报错。
                needsUnityUi = true;
                if (!assemblyFiles.Contains(target.AssemblyFile, StringComparer.OrdinalIgnoreCase))
                {
                    assemblyFiles.Add(target.AssemblyFile);
                }

                continue;
            }

            if (target.CSharpTypeName.StartsWith("UnityEngine.UI.", StringComparison.Ordinal))
            {
                needsUnityUi = true;
            }

            if (target.CSharpTypeName.StartsWith("TMPro.", StringComparison.Ordinal))
            {
                needsTextMeshPro = true;
            }

            var parameters = new List<Il2CppParameterFact>();
            for (var i = 0; i < target.ParameterTypes.Count; i++)
            {
                if (!Il2CppTargets.IsSimpleType(target.ParameterTypes[i]))
                {
                    continue;
                }

                parameters.Add(new Il2CppParameterFact
                {
                    Name = i < target.ParameterNames.Count ? target.ParameterNames[i] : string.Empty,
                    TypeName = target.ParameterTypes[i],
                    IsString = target.ParameterTypes[i] == "System.String",
                    IsNumeric = target.ParameterTypes[i] is "System.Single" or "System.Int32" or "System.Double" or "System.Int64",
                });
            }

            var stringParameters = parameters
                .Where(p => p.IsString && !string.IsNullOrWhiteSpace(p.Name))
                .ToList();

            // 方法可能有多个 string 形参（R18：PrintTextAsync(printerId, text, authorId, speed)），
            // 必须选“内容是台词”的那个，否则会去朗读 printerId。
            var textParameter = stringParameters.FirstOrDefault(
                                    p => TextParameterPreference.Any(n => string.Equals(n, p.Name, StringComparison.OrdinalIgnoreCase)))
                                ?? stringParameters.LastOrDefault();

            if (textParameter is null || string.IsNullOrWhiteSpace(textParameter.Name))
            {
                skipped++;
                // A3 反馈：这种 skipped 以前完全不可见；现在 plan/generate 都明确说明“没有可读文本形参”。
                skippedHooks.Add(BuildSkipped(point, "no_text_parameter",
                    $"补丁点「{point.Id}」（{point.Target}）没有可读文本形参：该目标没有可读文本形参，生成器不会产出朗读钩子"
                    + "（只计数、不朗读）。如需接入请人工订阅事件或换一个带 string 参数的文本出口。"));
                continue;
            }

            var kind = IsSpeakerChannel(target) ? "speaker" : "dialogue";
            hooks.Add((target, parameters, textParameter.Name, kind, null));
            if (!assemblyFiles.Contains(target.AssemblyFile, StringComparer.OrdinalIgnoreCase))
            {
                assemblyFiles.Add(target.AssemblyFile);
            }
        }

        if (hookPoints.Count > 0 && hooks.Count == 0)
        {
            warnings.Add("本次生成没有编译任何朗读钩子（DLL 哈希不会变化），原因见 skipped_hooks_json。");
        }

        var artifacts = new List<GeneratedArtifact>();
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var manifestPath = Path.Combine(projectDirectory, Il2CppManifest.FileName);
        var previousManifest = Il2CppManifest.TryRead(manifestPath);

        void Write(string relative, ArtifactKind kind, string description, string content)
        {
            var full = Path.Combine(projectDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
            var parent = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.WriteAllText(full, content, new UTF8Encoding(false));
            hashes[relative] = Sha256Hex(content);
            artifacts.Add(new GeneratedArtifact
            {
                Name = Path.GetFileName(relative),
                Kind = kind,
                RelativePath = relative.Replace('\\', '/'),
                Description = description,
            });
        }

        Write(assemblyName + ".csproj", ArtifactKind.Project,
            "BepInEx 6 IL2CPP 插件工程（net6.0，引用 $(GameDir)\\BepInEx 下的 core 与 interop）。",
            Il2CppTemplates.ProjectFile(assemblyName, rootNamespace, context.GameDirectory, assemblyFiles,
                needsUnityUi, needsTextMeshPro, layout.HasInterop,
                plan.Generation?.ExtraReferences ?? new List<string>()));

        Write("Plugin.cs", ArtifactKind.Source, "BepInEx 6 入口：初始化运行时 + HarmonyX PatchAll。",
            Il2CppTemplates.Plugin(guid, slug + " 无障碍补丁", rootNamespace));

        Write("A11y/A11yRuntime.cs", ArtifactKind.Source,
            "朗读运行时：空串过滤、250ms 跨通道去重、富文本清洗、日志兜底。",
            Il2CppTemplates.Runtime(rootNamespace, options.EnableSpeech));

        Write("A11y/Tolk.cs", ArtifactKind.Source, "Tolk P/Invoke 桥（运行期加载 Tolk.dll，缺失即降级）。",
            Il2CppTemplates.Tolk(rootNamespace));

        if (fieldHooks > 0)
        {
            Write("A11y/A11yFieldReader.cs", ArtifactKind.Source,
                "IL2CPP 原生字段读取器：按字段名沿继承链查找，读 string 字段或 TMP/UGUI 组件的 text 属性（不写死 offset）。",
                Il2CppTemplates.FieldReader(rootNamespace));
        }

        for (var i = 0; i < hooks.Count; i++)
        {
            var hook = hooks[i];
            var name = "Hooks/Hook_" + (i + 1).ToString("000", CultureInfo.InvariantCulture) + ".cs";
            if (hook.Fields is not null)
            {
                Write(name, ArtifactKind.Source, "字段兜底补丁：" + hook.Target.Display,
                    Il2CppTemplates.FieldHook(i + 1, rootNamespace, hook.Target, hook.Fields));
            }
            else
            {
                Write(name, ArtifactKind.Source, "补丁：" + hook.Target.Display,
                    Il2CppTemplates.Hook(i + 1, rootNamespace, hook.Target, hook.Parameters, hook.TextParameterName, hook.Kind));
            }
        }

        var readmePoints = hooks.Select((h, i) => new PatchPoint
        {
            Id = "hook-" + (i + 1).ToString("000", CultureInfo.InvariantCulture),
            Kind = PatchPointKind.Hook,
            Target = h.Target.Target,
            Confidence = 1.0,
            Description = h.Fields is null
                ? h.Target.Display + "（" + h.Kind + "）"
                : h.Target.Display + "（字段兜底：" + string.Join("/", h.Fields.Where(f => f.Kind != Il2CppFieldKind.Unsupported).Select(f => f.Name)) + "）",
        }).ToList();

        Write("README.md", ArtifactKind.Documentation, "构建/安装/验证步骤与已知限制。",
            Il2CppTemplates.Readme(slug, guid, context.GameDirectory, layout.InteropAssemblyHash ?? string.Empty,
                layout.BestSource.ToString(), readmePoints, unverified ?? []));

        Write("build.ps1", ArtifactKind.Script, "一条命令构建（-GameDir 指向已装 BepInEx 6 的游戏目录）。",
            Il2CppTemplates.BuildScript());

        // 生成器写盘账本（Lead 并入 task-73 的 IL2CPP manifest 缺陷）：
        // 先清理“上次本生成器写过、这次不再输出”的旧文件（绝不碰 Hooks/User/** 与用户自己的文件），
        // 再写 manifest。GenerationGuard 依赖 planFingerprint + files[{path,sha256}] 判断生成物是否被改过。
        CleanupStaleFiles(projectDirectory, previousManifest, hashes.Keys);
        var manifest = new Il2CppManifest
        {
            GeneratorVersion = ForgeInfo.Version,
            FrameworkFingerprint = layout.InteropAssemblyHash ?? string.Empty,
            GameSlug = slug,
            Namespace = rootNamespace,
            PluginGuid = guid,
            PlanFingerprint = PlanFingerprint.Compute(plan),
            Files = hashes
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new Il2CppManifestFile
                {
                    Path = pair.Key,
                    Sha256 = pair.Value,
                    Kind = artifacts.FirstOrDefault(a =>
                        string.Equals(a.RelativePath, pair.Key, StringComparison.OrdinalIgnoreCase))?.Kind ?? ArtifactKind.Other,
                })
                .ToList(),
        };
        var manifestJson = ForgeJson.Serialize(manifest);
        File.WriteAllText(manifestPath, manifestJson, new UTF8Encoding(false));
        artifacts.Add(new GeneratedArtifact
        {
            Name = Il2CppManifest.FileName,
            Kind = ArtifactKind.Other,
            RelativePath = Il2CppManifest.FileName,
            Description = "生成器写盘账本：记录本次写了哪些文件及其 sha256，重复生成时据此清理旧文件（不碰用户文件）。",
        });

        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["engine"] = "unity_il2cpp",
            ["source_kind"] = layout.BestSource.ToString(),
            ["hook_count"] = hooks.Count.ToString(CultureInfo.InvariantCulture),
            ["field_fallback_hooks"] = fieldHooks.ToString(CultureInfo.InvariantCulture),
            ["skipped_points"] = skipped.ToString(CultureInfo.InvariantCulture),
            ["max_hooks"] = maxHooks.ToString(CultureInfo.InvariantCulture),
            ["skipped_hooks"] = skippedHooks.Count.ToString(CultureInfo.InvariantCulture),
            ["skipped_hooks_json"] = ForgeJson.SerializeCompact(skippedHooks),
            ["warnings"] = warnings.Count.ToString(CultureInfo.InvariantCulture),
            ["warnings_json"] = ForgeJson.SerializeCompact(warnings),
            ["plan_fingerprint"] = PlanFingerprint.Compute(plan),
            ["manifest"] = Il2CppManifest.FileName,
            ["interop_assembly_hash"] = layout.InteropAssemblyHash ?? string.Empty,
            ["project_name"] = assemblyName,
            ["guid"] = guid,
        };

        return new GenerationResult
        {
            ProjectDirectory = projectDirectory,
            Artifacts = artifacts,
            Metadata = metadata,
        };
    }

    /// <summary>A2：被生成阶段跳过的补丁点统一转成可读账目，写进 skipped_hooks_json。</summary>
    private static SkippedHook BuildSkipped(PatchPoint point, string reason, string message) => new()
    {
        PointId = point.Id,
        Target = point.Target,
        Reason = reason,
        Confidence = point.Confidence,
        Message = message,
    };

    /// <summary>
    /// 清理上次 manifest 记录、本次不再生成的文件。安全约束：
    /// 只删本生成器写过的文件；<c>Hooks/User/**</c> 一律跳过；路径必须落在工程目录内。
    /// </summary>
    private static void CleanupStaleFiles(
        string projectDirectory,
        Il2CppManifest? previousManifest,
        IEnumerable<string> currentRelativePaths)
    {
        if (previousManifest?.Files is null || previousManifest.Files.Count == 0)
        {
            return;
        }

        var current = new HashSet<string>(currentRelativePaths, StringComparer.OrdinalIgnoreCase);
        foreach (var file in previousManifest.Files)
        {
            if (file is null || string.IsNullOrWhiteSpace(file.Path))
            {
                continue;
            }

            var relative = file.Path.Replace('\\', '/').TrimStart('/');
            if (relative.Length == 0 || current.Contains(relative))
            {
                continue;
            }

            // 用户的补丁一律不动：脚本生成器支持 Hooks/User 下放用户自己的钩子。
            if (relative.StartsWith("Hooks/User/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string full;
            try
            {
                full = PathSafety.ResolveUnder(projectDirectory, relative);
            }
            catch (Exception)
            {
                // 越界/非法路径（旧 manifest 被手改）直接跳过，不冒险删。
                continue;
            }

            try
            {
                if (File.Exists(full))
                {
                    File.Delete(full);
                }
            }
            catch (IOException)
            {
                // 文件被占用（Unity 打开着等）：留着不影响本次生成，下次再清。
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static string Sha256Hex(string content)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

    /// <summary>字段兜底要求声明类型能写进 typeof(...)，且至少有一个当前版本能读的字段。</summary>
    private static bool CanGenerateFieldHook(Il2CppTarget target, IReadOnlyList<Il2CppTextField> fields)
    {
        var type = target.TypeFullName;
        if (type.Contains('`') || type.Contains('<') || type.Contains('/'))
        {
            return false;
        }

        return Il2CppFieldFallback.HasSupportedField(fields);
    }

    private static bool IsSpeakerChannel(Il2CppTarget target)
    {
        var name = target.MethodName;
        return name.Contains("author", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("speaker", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith("NameText", StringComparison.Ordinal);
    }

    private static string ToPascal(string slug)
    {
        var builder = new StringBuilder(slug.Length);
        var upper = true;
        foreach (var ch in slug)
        {
            if (!char.IsLetterOrDigit(ch))
            {
                upper = true;
                continue;
            }

            builder.Append(upper ? char.ToUpperInvariant(ch) : ch);
            upper = false;
        }

        return builder.Length == 0 ? "Game" : builder.ToString();
    }
}

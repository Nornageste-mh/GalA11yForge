using System.Globalization;
using System.Text;
using System.Text.Json;
using GalA11yForge.Core.Models;

namespace GalA11yForge.Adapters.UnityMono.Internal;

/// <summary>
/// Unity Mono 的静态键盘面扫描（只读，不做运行期验证）：
/// <list type="number">
/// <item>ProjectSettings/InputManager.asset 的轴键位（工程序列化数据）；</item>
/// <item>*.inputactions（Input System action 资产）里的 &lt;Keyboard&gt;/... 绑定；</item>
/// <item>程序集 IL 里 Input.GetKey*(KeyCode 常量) 的调用点（低置信度辅助证据）；</item>
/// <item>Input System / Rewired 的存在性：读不出具体键位时进 Unscannable，而不是猜。</item>
/// </list>
/// 纪律：每条绑定尽量带工程相对路径与原始写法；读不到就写进 Unscannable/Notes。
/// </summary>
internal sealed class UnityMonoKeyboardScanner
{
    public const int MaxBindings = 240;
    public const int MaxIlBindings = 80;
    public const int MaxInputManagerFiles = 4;
    public const int MaxInputActionsFiles = 8;
    public const int MaxSearchDepth = 4;
    public const int MaxDirectoriesVisited = 4000;
    public const long MaxInputActionsBytes = 4 * 1024 * 1024;

    public const double InputManagerConfidence = 0.8;
    public const double InputActionsConfidence = 0.7;
    public const double IlKeyCodeConfidence = 0.45;

    private static readonly string[] SkipDirectoryNames =
    [
        "managed",
        "monobleedingedge",
        "bepinex",
        "doorstop",
        "obj",
        "bin",
        ".git",
        ".vs",
        "node_modules",
        "cache",
        "logs",
        "crashdumps",
        "crash",
        "temp",
        "tmp",
        "backup",
        "backups",
    ];

    /// <summary>扫描一次键盘面；任何单点失败都降级为 Notes/Unscannable，不抛异常。</summary>
    public KeyboardSurfaceReport Scan(
        UnityMonoGameLayout layout,
        UnityMonoScanOutcome outcome,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var report = new KeyboardSurfaceReport();
        var collector = new BindingCollector();
        var roots = new AssetRoots();

        SearchProjectAssets(layout.GameDirectory, roots, cancellationToken);
        InspectManagedDirectories(layout, roots);

        foreach (var path in roots.InputManagerAssets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ParseInputManager(layout, path, collector, report, cancellationToken);
        }

        var parsedInputActions = 0;
        foreach (var path in roots.InputActionsFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ParseInputActionsFile(layout, path, collector, report, cancellationToken))
            {
                parsedInputActions++;
            }
        }

        AddIlBindings(layout, outcome, collector, report);
        report.Bindings = collector.Snapshot();
        AddInputSystemBoundary(roots, parsedInputActions, report);
        AddRewiredBoundary(layout, roots, report);
        AddStaticBoundaryNotes(report, roots);
        SortBindings(report);
        report.RebuildOccupiedKeys();

        if (collector.Capped)
        {
            report.Notes.Add($"键盘绑定超过展示上限 {MaxBindings} 条，已截断；静态证据仍在程序里，报告只展示前 {MaxBindings} 条。");
        }

        return report;
    }

    // ---------------------------------------------------------------- 资产发现

    private static void SearchProjectAssets(
        string gameDirectory,
        AssetRoots roots,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(gameDirectory))
        {
            return;
        }

        var queue = new Queue<(string Directory, int Depth)>();
        queue.Enqueue((gameDirectory, 0));
        var visited = 0;

        while (queue.Count > 0 && visited < MaxDirectoriesVisited)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (directory, depth) = queue.Dequeue();
            visited++;

            var name = Path.GetFileName(
                directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (name.Length > 0 && IsSkippedDirectory(name))
            {
                continue;
            }

            try
            {
                if (string.Equals(name, "ProjectSettings", StringComparison.OrdinalIgnoreCase))
                {
                    roots.AddInputManager(Path.Combine(directory, "InputManager.asset"));
                }

                if (name.Contains("rewired", StringComparison.OrdinalIgnoreCase))
                {
                    roots.AddRewiredEvidence(directory);
                }

                foreach (var file in Directory.EnumerateFiles(directory, "*.inputactions"))
                {
                    roots.AddInputActionsFile(file);
                }

                foreach (var file in Directory.EnumerateFiles(directory, "Rewired*.dll"))
                {
                    roots.AddRewiredEvidence(file);
                }

                if (Directory.EnumerateFiles(directory, "Unity.InputSystem.dll").Any())
                {
                    roots.HasInputSystem = true;
                }

                if (depth >= MaxSearchDepth)
                {
                    continue;
                }

                foreach (var child in Directory.EnumerateDirectories(directory))
                {
                    queue.Enqueue((child, depth + 1));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // 只读扫描：无权限/被占用的目录跳过，缺口由边界 Notes 说明。
            }
        }
    }

    private static bool IsSkippedDirectory(string name) =>
        SkipDirectoryNames.Contains(name, StringComparer.OrdinalIgnoreCase) ||
        name.EndsWith("_Data", StringComparison.OrdinalIgnoreCase);

    private static void InspectManagedDirectories(UnityMonoGameLayout layout, AssetRoots roots)
    {
        var directories = new List<string>();
        AddDirectory(Path.GetDirectoryName(layout.PrimaryAssemblyPath));
        foreach (var path in layout.AdditionalAssemblyPaths)
        {
            AddDirectory(Path.GetDirectoryName(path));
        }

        foreach (var directory in directories)
        {
            foreach (var candidate in new[] { directory, Path.Combine(directory, "Plugins") })
            {
                if (!Directory.Exists(candidate))
                {
                    continue;
                }

                try
                {
                    if (File.Exists(Path.Combine(candidate, "Unity.InputSystem.dll")))
                    {
                        roots.HasInputSystem = true;
                    }

                    foreach (var file in Directory.EnumerateFiles(candidate, "Rewired*.dll"))
                    {
                        roots.AddRewiredEvidence(file);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    // 读不到就只留下存在性证据，不阻断扫描。
                }
            }
        }

        void AddDirectory(string? path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            var full = Path.GetFullPath(path);
            if (!directories.Contains(full, StringComparer.OrdinalIgnoreCase) && Directory.Exists(full))
            {
                directories.Add(full);
            }
        }
    }

    // ---------------------------------------------------------------- InputManager

    private static void ParseInputManager(
        UnityMonoGameLayout layout,
        string path,
        BindingCollector collector,
        KeyboardSurfaceReport report,
        CancellationToken cancellationToken)
    {
        var evidence = RelativePath(layout, path);
        if (!File.Exists(path))
        {
            return;
        }

        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            report.Unscannable.Add(new KeyboardUnscannable
            {
                Source = "ProjectSettings/InputManager.asset",
                Reason = $"{evidence} 存在但无法读取（{Describe(ex)}），静态扫描读不到任何轴键位。",
                SuggestedAction = "runtime-probe",
            });
            return;
        }

        if (lines.Length > 60_000)
        {
            report.Notes.Add($"InputManager.asset 行数异常（{lines.Length}），只解析前 60000 行：{evidence}。");
            lines = lines.Take(60_000).ToArray();
        }

        var axisName = string.Empty;
        var axes = 0;
        var bindings = 0;
        var skippedNonKeyboard = 0;
        var unknownKeys = new List<string>();

        foreach (var rawLine in lines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = rawLine.TrimEnd();
            if (line.Length == 0)
            {
                continue;
            }

            var trimmedStart = line.TrimStart();

            // 每个轴以 "- serializedVersion:"（或旧格式 "- m_Name:"）开头；轴名在随后的 m_Name 行。
            if (trimmedStart.StartsWith("- ", StringComparison.Ordinal))
            {
                axes++;
                axisName = string.Empty;
                var inline = trimmedStart[2..].Trim();
                if (inline.StartsWith("m_Name:", StringComparison.Ordinal))
                {
                    axisName = Unquote(inline["m_Name:".Length..]);
                }

                continue;
            }

            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            var field = line[..colon].Trim();
            var value = Unquote(line[(colon + 1)..]);
            if (field == "m_Name")
            {
                axisName = value;
                continue;
            }

            if (field is not ("positiveButton" or "negativeButton" or "altPositiveButton" or "altNegativeButton") ||
                value.Length == 0)
            {
                continue;
            }

            if (UnityKeyNames.IsNonKeyboardDevice(value))
            {
                skippedNonKeyboard++;
                continue;
            }

            var known = UnityKeyNames.TryNormalizeInputManagerKey(value, out var key, out var mappingNote);
            if (!known)
            {
                if (unknownKeys.Count < 16 && !unknownKeys.Contains(value, StringComparer.OrdinalIgnoreCase))
                {
                    unknownKeys.Add(value);
                }
            }

            var note = new StringBuilder();
            note.Append("InputManager 轴 \"").Append(axisName.Length == 0 ? "(未命名轴)" : axisName)
                .Append("\" 的 ").Append(field).Append(" = \"").Append(value)
                .Append("\"（工程序列化数据；运行期是否生效需真机确认）");
            if (!string.Equals(value, key, StringComparison.OrdinalIgnoreCase))
            {
                note.Append("；原键名 \"").Append(value).Append("\" 规范化为 \"").Append(key).Append('"');
            }

            if (!string.IsNullOrEmpty(mappingNote))
            {
                note.Append('。').Append(mappingNote);
            }

            var action = axisName.Length == 0 ? "unknown" : axisName;
            if (collector.Add(
                    new KeyboardBinding
                    {
                        Key = key,
                        Action = action,
                        Source = "input-manager",
                        EvidencePath = evidence,
                        Confidence = InputManagerConfidence,
                        Note = note.ToString(),
                    },
                    discriminator: axisName))
            {
                bindings++;
            }
        }

        if (axes == 0)
        {
            report.Notes.Add($"InputManager.asset 可读，但没有解析到轴（m_Axes 为空或格式不同）：{evidence}。");
        }
        else if (bindings == 0)
        {
            report.Notes.Add($"InputManager.asset 有 {axes} 个轴，但四个 Button 字段全为空或只含非键盘设备：{evidence}。");
        }

        if (skippedNonKeyboard > 0)
        {
            report.Notes.Add($"InputManager 里另有 {skippedNonKeyboard} 个手柄/摇杆按键绑定（非键盘，未计入键盘面）：{evidence}。");
        }

        if (unknownKeys.Count > 0)
        {
            report.Notes.Add($"InputManager 含 {unknownKeys.Count} 个未识别键名（已原样保留在绑定 Note）：{string.Join("、", unknownKeys.Take(8))}。");
        }
    }

    // ---------------------------------------------------------------- Input System

    /// <summary>返回是否成功解析（失败已写入 Unscannable/Notes）。</summary>
    private static bool ParseInputActionsFile(
        UnityMonoGameLayout layout,
        string path,
        BindingCollector collector,
        KeyboardSurfaceReport report,
        CancellationToken cancellationToken)
    {
        var evidence = RelativePath(layout, path);
        string text;
        try
        {
            var length = new FileInfo(path).Length;
            if (length > MaxInputActionsBytes)
            {
                report.Notes.Add($"Input System 资产过大，已跳过（{length} B > {MaxInputActionsBytes} B）：{evidence}。");
                return false;
            }

            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            report.Unscannable.Add(new KeyboardUnscannable
            {
                Source = "Input System action 资产（*.inputactions）",
                Reason = $"找到 {evidence} 但无法读取（{Describe(ex)}），无法静态展开 action→按键映射。",
                SuggestedAction = "runtime-probe",
            });
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException ex)
        {
            report.Unscannable.Add(new KeyboardUnscannable
            {
                Source = "Input System action 资产（*.inputactions）",
                Reason = $"找到 {evidence} 但 JSON 解析失败（{ex.Message}），无法静态展开键位。",
                SuggestedAction = "runtime-probe",
            });
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                report.Notes.Add($"Input System 资产根节点不是对象，已跳过：{evidence}。");
                return false;
            }

            var count = 0;
            var wildcard = false;

            if (root.TryGetProperty("bindings", out var topBindings))
            {
                count += CollectKeyboardBindings(topBindings, mapName: null, evidence, collector, report, ref wildcard);
            }

            if (root.TryGetProperty("maps", out var maps) && maps.ValueKind == JsonValueKind.Array)
            {
                foreach (var map in maps.EnumerateArray())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (map.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var mapName = GetString(map, "name");
                    if (map.TryGetProperty("bindings", out var bindings))
                    {
                        count += CollectKeyboardBindings(
                            bindings,
                            mapName.Length == 0 ? null : mapName,
                            evidence,
                            collector,
                            report,
                            ref wildcard);
                    }
                }
            }

            if (wildcard)
            {
                report.Unscannable.Add(new KeyboardUnscannable
                {
                    Source = "Input System 通配/复合键盘路径",
                    Reason = $"{evidence} 里含 <Keyboard>/* 或 {{...}} 这类通配/复合绑定，静态无法枚举具体按键；只能运行期探测。",
                    SuggestedAction = "runtime-probe",
                });
            }

            if (count == 0)
            {
                report.Notes.Add($"Input System 资产可读，但未发现 <Keyboard>/具体键 的绑定（可能只有手柄/复合/占位路径）：{evidence}。");
            }

            return true;
        }
    }

    private static int CollectKeyboardBindings(
        JsonElement bindings,
        string? mapName,
        string evidence,
        BindingCollector collector,
        KeyboardSurfaceReport report,
        ref bool wildcard)
    {
        if (bindings.ValueKind != JsonValueKind.Array)
        {
            return 0;
        }

        var count = 0;
        foreach (var binding in bindings.EnumerateArray())
        {
            if (binding.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var path = GetString(binding, "path");
            if (path.Length == 0)
            {
                continue;
            }

            const string marker = "<Keyboard>/";
            var index = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                continue;
            }

            var control = path[(index + marker.Length)..];
            if (control.Length == 0)
            {
                continue;
            }

            if (control is "*" || control[0] is '<' or '{' or '#')
            {
                wildcard = true;
                continue;
            }

            var bracket = control.IndexOf('[');
            if (bracket > 0)
            {
                control = control[..bracket];
            }

            UnityKeyNames.TryNormalizeInputSystemControl(control, out var key, out var mappingNote);
            var action = GetString(binding, "action");
            if (action.Length == 0 && mapName is not null)
            {
                action = mapName;
            }

            var bindingName = GetString(binding, "name");
            var note = new StringBuilder();
            note.Append("Input System action \"").Append(action.Length == 0 ? "unknown" : action).Append('"');
            if (mapName is not null)
            {
                note.Append("（map=").Append(mapName).Append('）');
            }

            note.Append(" path=").Append(path);
            if (bindingName.Length > 0)
            {
                note.Append(" name=").Append(bindingName);
            }

            if (!string.IsNullOrEmpty(mappingNote))
            {
                note.Append('。').Append(mappingNote);
            }

            if (collector.Add(
                    new KeyboardBinding
                    {
                        Key = key,
                        Action = action.Length == 0 ? "unknown" : action,
                        Source = "input-actions",
                        EvidencePath = evidence,
                        Confidence = InputActionsConfidence,
                        Note = note.ToString(),
                    },
                    discriminator: path))
            {
                count++;
            }
        }

        return count;
    }

    // ---------------------------------------------------------------- IL 常量

    private static void AddIlBindings(
        UnityMonoGameLayout layout,
        UnityMonoScanOutcome outcome,
        BindingCollector collector,
        KeyboardSurfaceReport report)
    {
        var total = 0;
        foreach (var assembly in outcome.Assemblies)
        {
            if (assembly.IlKeyHits.Count == 0)
            {
                continue;
            }

            var evidence = RelativePath(layout, assembly.FilePath);
            foreach (var hit in assembly.IlKeyHits)
            {
                if (total >= MaxIlBindings)
                {
                    report.Notes.Add($"程序集 IL 键盘常量超过展示上限 {MaxIlBindings} 条，其余已省略。");
                    break;
                }

                var note =
                    $"IL 常量推断：{hit.Caller} 调用 UnityEngine.Input.{hit.Api}(KeyCode {hit.RawKeyCode})；" +
                    "只证明代码里写死了这个键，不保证该分支运行期可达。";
                if (collector.Add(
                        new KeyboardBinding
                        {
                            Key = hit.Key,
                            Action = "unknown",
                            Source = "il-keycode",
                            EvidencePath = evidence,
                            Confidence = IlKeyCodeConfidence,
                            Note = note,
                        },
                        discriminator: hit.Caller + "@" + hit.Offset.ToString(CultureInfo.InvariantCulture)))
                {
                    total++;
                }
            }
        }

        if (total > 0)
        {
            report.Notes.Add($"程序集 IL 里发现 {total} 处 Input.GetKey*(KeyCode 常量) 调用点（低置信度，仅证明代码引用该键）。");
        }
    }

    // ---------------------------------------------------------------- 不可读来源与边界

    private static void AddInputSystemBoundary(AssetRoots roots, int parsedInputActions, KeyboardSurfaceReport report)
    {
        if (!roots.HasInputSystem)
        {
            return;
        }

        if (roots.InputActionsFiles.Count == 0)
        {
            report.Unscannable.Add(new KeyboardUnscannable
            {
                Source = "Input System（Unity.InputSystem.dll 存在，工程 *.inputactions 不可读）",
                Reason = "发布版游戏通常只保留编译后的 Input System 配置；本次未找到可读的 *.inputactions，静态无法恢复 action→按键映射。",
                SuggestedAction = "runtime-probe",
            });
            return;
        }

        if (parsedInputActions == 0)
        {
            report.Unscannable.Add(new KeyboardUnscannable
            {
                Source = "Input System action 资产（*.inputactions）",
                Reason = $"找到 {roots.InputActionsFiles.Count} 个 *.inputactions，但全部无法解析（详见各文件条目），静态无法恢复键位。",
                SuggestedAction = "runtime-probe",
            });
        }
    }

    private static void AddRewiredBoundary(UnityMonoGameLayout layout, AssetRoots roots, KeyboardSurfaceReport report)
    {
        if (roots.RewiredEvidence.Count == 0)
        {
            return;
        }

        var evidence = string.Join(
            "、",
            roots.RewiredEvidence.Take(3).Select(path => RelativePath(layout, path)));
        report.Unscannable.Add(new KeyboardUnscannable
        {
            Source = "Rewired 输入系统",
            Reason = $"检测到 Rewired 证据（{evidence}）；Rewired 的键位映射是运行期 MapManager/Joystick 配置，静态读不到具体按键。",
            SuggestedAction = "runtime-probe",
        });
    }

    private static void AddStaticBoundaryNotes(KeyboardSurfaceReport report, AssetRoots roots)
    {
        report.Notes.Add("键盘面为静态推断：只读扫描 InputManager.asset、*.inputactions 与程序集 IL 常量；不证明运行期按键真的生效。");
        report.Notes.Add("Unity 没有引擎级默认键盘绑定，EngineDefaults 留空；键位来自工程 InputManager、Input System 或第三方输入系统。");
        report.Notes.Add("Input.GetKey 的字符串重载（如 GetKey(\"space\")）不按字符串恢复，静态扫描可能漏报；此边界需运行期探测补齐。");
        report.Notes.Add("KeyboardOnlyEvidence 保持 false：静态证据不足以证明“仅键盘可完成”。");

        if (roots.InputManagerAssets.Count == 0)
        {
            report.Notes.Add(
                "未找到可读的 ProjectSettings/InputManager.asset：发布版游戏通常只带编译后的输入配置；" +
                "键位可能来自 Input System、Rewired 或自定义输入，需运行期探测。");
        }
        else
        {
            report.Notes.Add("InputManager 是工程序列化数据：若发布时重写/剥离了输入配置，静态值与运行期可能不一致。");
        }

        if (report.Bindings.Count == 0)
        {
            report.Notes.Add("本次没有静态恢复出任何键盘绑定；这不等于游戏没有键盘操作，可能只是没有可读证据。");
        }
    }

    // ---------------------------------------------------------------- 工具

    private static void SortBindings(KeyboardSurfaceReport report)
    {
        report.Bindings = report.Bindings
            .OrderBy(binding => binding.Source, StringComparer.Ordinal)
            .ThenBy(binding => binding.Key, StringComparer.OrdinalIgnoreCase)
            .ThenBy(binding => binding.Action, StringComparer.Ordinal)
            .ThenBy(binding => binding.EvidencePath, StringComparer.Ordinal)
            .ToList();
    }

    private static string GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static string Unquote(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length >= 2 &&
            ((trimmed[0] == '"' && trimmed[^1] == '"') || (trimmed[0] == '\'' && trimmed[^1] == '\'')))
        {
            return trimmed[1..^1];
        }

        return trimmed;
    }

    private static string RelativePath(UnityMonoGameLayout layout, string fullPath)
    {
        try
        {
            var relative = Path.GetRelativePath(layout.GameDirectory, fullPath);
            var normalized = relative.Replace('\\', '/');
            return normalized.StartsWith("..", StringComparison.Ordinal) ||
                   Path.IsPathRooted(normalized)
                ? fullPath.Replace('\\', '/')
                : normalized;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return fullPath.Replace('\\', '/');
        }
    }

    private static string Describe(Exception exception) => $"{exception.GetType().Name}: {exception.Message}";

    // ---------------------------------------------------------------- 内部类型

    private sealed class BindingCollector
    {
        private readonly List<KeyboardBinding> _bindings = new();
        private readonly HashSet<string> _dedupe = new(StringComparer.Ordinal);

        public bool Capped { get; private set; }

        /// <summary>把已收集的绑定交给报告；调用点只在所有解析器跑完之后（随后统一排序）。</summary>
        public List<KeyboardBinding> Snapshot() => new(_bindings);

        public bool Add(KeyboardBinding binding, string discriminator)
        {
            var key = binding.Key?.Trim();
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            binding.Key = key;
            var dedupeKey = string.Join(
                '\u001F',
                binding.Key,
                binding.Action,
                binding.Source,
                binding.EvidencePath ?? string.Empty,
                discriminator);
            if (!_dedupe.Add(dedupeKey))
            {
                return false;
            }

            if (_bindings.Count >= MaxBindings)
            {
                Capped = true;
                return false;
            }

            _bindings.Add(binding);
            return true;
        }
    }

    private sealed class AssetRoots
    {
        private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);

        public List<string> InputManagerAssets { get; } = new();

        public List<string> InputActionsFiles { get; } = new();

        public List<string> RewiredEvidence { get; } = new();

        public bool HasInputSystem { get; set; }

        public void AddInputManager(string path)
        {
            if (InputManagerAssets.Count < MaxInputManagerFiles && File.Exists(path) && _seen.Add("im:" + path))
            {
                InputManagerAssets.Add(path);
            }
        }

        public void AddInputActionsFile(string path)
        {
            if (InputActionsFiles.Count < MaxInputActionsFiles && _seen.Add("ia:" + path))
            {
                InputActionsFiles.Add(path);
            }
        }

        public void AddRewiredEvidence(string path)
        {
            if (RewiredEvidence.Count < 8 && _seen.Add("rw:" + path))
            {
                RewiredEvidence.Add(path);
            }
        }
    }
}

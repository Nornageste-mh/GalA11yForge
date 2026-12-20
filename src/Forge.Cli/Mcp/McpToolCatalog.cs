using System.Text.Json.Nodes;

namespace GalA11yForge.Cli.Mcp;

/// <summary>一个 MCP 工具的定义（名字、标题、说明、inputSchema）。</summary>
internal sealed record McpToolDefinition(string Name, string Title, string Description, JsonObject InputSchema)
{
    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["title"] = Title,
        ["description"] = Description,
        ["inputSchema"] = InputSchema.DeepClone(),
    };
}

/// <summary>
/// MCP 工具表。18 个工具覆盖整条流水线（detect→analyze→plan→generate→build→install→verify）
/// 以及读取分析结果、读取/改写 tuning.json（干预生成）的辅助工具。
/// </summary>
internal static class McpToolCatalog
{
    public const int ExpectedToolCount = 22;

    /// <summary>forge_run 的 steps[].tool 允许的步骤工具（不含 forge_run 自身，避免递归）。</summary>
    internal static readonly string[] StepToolNames =
    {
        "forge_detect", "forge_analyze", "forge_plan", "forge_generate", "forge_build", "forge_install",
        "forge_verify", "forge_rollback", "forge_diagnose", "forge_brief", "forge_candidates",
        "forge_tuning_get", "forge_override", "forge_tools_list", "forge_tools_selfcheck", "forge_doctor",
        "forge_recon", "forge_auto",
    };

    public static IReadOnlyList<McpToolDefinition> Tools { get; } = Build();

    public static IReadOnlyList<string> Names => Tools.Select(tool => tool.Name).ToArray();

    public static McpToolDefinition? Find(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return Tools.FirstOrDefault(tool => string.Equals(tool.Name, name, StringComparison.Ordinal))
               ?? Tools.FirstOrDefault(tool => string.Equals(tool.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    public static JsonArray BuildListJson()
    {
        var array = new JsonArray();
        foreach (var tool in Tools)
        {
            array.Add(tool.ToJson());
        }

        return array;
    }

    private static List<McpToolDefinition> Build()
    {
        return new List<McpToolDefinition>
        {
            new(
                "forge_detect",
                "识别游戏引擎",
                "只读扫描游戏目录，识别引擎与版本（Unity Mono / IL2CPP、Ren'Py、RPG Maker MV/MZ、TyranoScript 等）。不写任何文件。",
                Schema(new JsonObject
                {
                    ["advanced"] = McpSchema.Boolean("允许调用 Ghidra 等高级后端（默认 false）。", false),
                })),
            new(
                "forge_analyze",
                "分析文本管线",
                "只读分析游戏并产出文本候选与覆盖声明，写工作区 games/<slug>/01-analyze/（analysis.json + a11y-brief.md/json）。之后用 forge_candidates 看候选、用 forge_plan 出方案。",
                Schema(new JsonObject
                {
                    ["advanced"] = McpSchema.Boolean("允许调用 Ghidra 等高级后端（默认 false）。", false),
                })),
            new(
                "forge_plan",
                "生成补丁方案",
                "把 01-analyze 的分析结果变成补丁方案（games/<slug>/02-decide/plan.json，含补丁点、风险、人工待办）。会把 tuning.json 的 mainHook/addHooks/dropPoints 应用进方案。",
                Schema(new JsonObject
                {
                    ["allowMissingHook"] = McpSchema.Boolean("允许 tuning.json 的 addHooks 指向分析没发现的方法（默认 false，直接拒绝）。", false),
                })),
            new(
                "forge_generate",
                "生成补丁工程",
                "按 plan.json 生成补丁工程到 03-generate/。默认拒绝覆盖被手改过的工程；force=true 先备份再重新生成。",
                Schema(new JsonObject
                {
                    ["allowMissingHook"] = McpSchema.Boolean("允许 addHooks 指向未发现的方法（默认 false）。", false),
                    ["force"] = McpSchema.Boolean("允许覆盖被手改的生成工程（先备份到 backup/，默认 false）。", false),
                })),
            new(
                "forge_build",
                "构建补丁",
                "构建 03-generate 里的补丁工程（Unity/Ren'Py 用 dotnet build；RPG Maker/TyranoScript 是纯 JS，会成功跳过）。",
                Schema(new JsonObject
                {
                    ["allowMissingHook"] = McpSchema.Boolean("允许 addHooks 指向未发现的方法（默认 false）。", false),
                    ["reuse"] = McpSchema.Boolean("复用 03-generate 里已改好的工程，不重新生成（默认 false）。", false),
                    ["force"] = McpSchema.Boolean("允许覆盖/重新生成（默认 false）。", false),
                    ["bepInEx"] = McpSchema.String("BepInEx 离线包或目录（绝对路径）；省略时在工作区里找。"),
                })),
            new(
                "forge_install",
                "安装补丁",
                "把构建产物安装进游戏目录（写游戏目录前逐文件备份，可回滚）。",
                Schema(new JsonObject
                {
                    ["allowMissingHook"] = McpSchema.Boolean("允许 addHooks 指向未发现的方法（默认 false）。", false),
                    ["reuse"] = McpSchema.Boolean("复用 03-generate 里已改好的工程（默认 false）。", false),
                    ["force"] = McpSchema.Boolean("允许覆盖已存在的部署（默认 false）。", false),
                    ["bepInEx"] = McpSchema.String("BepInEx 离线包或目录（绝对路径）；省略时在工作区里找。"),
                    ["speechRuntime"] = McpSchema.String("Tolk.dll 等语音运行期 DLL 目录（绝对路径，用户自备）。"),
                })),
            new(
                "forge_verify",
                "校验安装",
                "安装后初检；可选按安装清单回滚。未安装时返回 E_NOT_INSTALLED（先 forge_install）。",
                Schema(new JsonObject
                {
                    ["rollback"] = McpSchema.Boolean("先按安装清单回滚，再跑回滚后检查（默认 false）。", false),
                    ["force"] = McpSchema.Boolean("强制回滚（默认 false）。", false),
                    ["speechLog"] = McpSchema.String("要检查的运行日志路径（绝对路径）；省略时自动找 BepInEx/LogOutput.log 等。"),
                    ["speechRuntime"] = McpSchema.String("语音运行期 DLL 目录（绝对路径）。"),
                })),
            new(
                "forge_rollback",
                "回滚安装",
                "等价于 forge verify --rollback：按安装清单把游戏目录还原，再跑回滚后检查。",
                Schema(new JsonObject
                {
                    ["force"] = McpSchema.Boolean("强制回滚（默认 false）。", false),
                    ["speechLog"] = McpSchema.String("要检查的运行日志路径（绝对路径）。"),
                })),
            new(
                "forge_diagnose",
                "生成修复简报",
                "跑诊断并写 reports/<slug>/repair-brief.json + REPAIR.md；有 P0 阻断时命令失败（isError=true）。",
                Schema()),
            new(
                "forge_doctor",
                "环境自检",
                "检查运行时、工作区、适配器注册表、工具与语音后端；可不带 game 单独跑。",
                Schema(new JsonObject
                {
                    ["speechRuntime"] = McpSchema.String("语音运行期 DLL 目录（绝对路径）。"),
                })),
            new(
                "forge_run",
                "链式执行",
                "按顺序执行多个工具（例如 analyze→plan→override→generate→build→install→verify）。任一步失败时默认停止；timeoutSeconds 是整体超时（默认 1800 秒）。",
                RunSchema()),
            new(
                "forge_brief",
                "读无障碍简报",
                "读 games/<slug>/01-analyze/a11y-brief.md|json（analyze 产出的人读/机读简报），支持截断。",
                Schema(new JsonObject
                {
                    ["slug"] = SlugSchema(),
                    ["format"] = McpSchema.String("返回格式：both（默认）、markdown 或 json。", "both", "markdown", "json"),
                    ["maxChars"] = McpSchema.Integer("markdown 最多返回多少字符（默认 24000，1000–200000）。", 1000, 200000),
                }, includeExtraArgs: false)),
            new(
                "forge_candidates",
                "列出候选与补丁点",
                "读 analysis.json / a11y-brief.json 的正文候选与 plan.json 的补丁点，返回 id/target/signature/confidence/isPrimary，按置信度降序。默认生成会接置信度最高的点；想改成第二候选时，从这里选 pointId 再调 forge_override。",
                Schema(new JsonObject
                {
                    ["slug"] = SlugSchema(),
                    ["minConfidence"] = McpSchema.Number("只保留置信度 ≥ 此值的条目（0–1，默认 0）。", 0, 1),
                    ["kind"] = McpSchema.String("按类型过滤：text_candidate、patch_point，或候选 kind（dialogue/choice/menu/native_api/hook/config/script 等）。"),
                    ["limit"] = McpSchema.Integer("最多返回多少条（默认 200，1–500）。", 1, 500),
                }, includeExtraArgs: false)),
            new(
                "forge_tuning_get",
                "读 tuning.json",
                "读 games/<slug>/tuning.json 原文、校验结果、当前 mainHook，以及 plan.json 里可选的补丁点 id/主补丁点。改写前先看这个。",
                Schema(new JsonObject { ["slug"] = SlugSchema() }, includeExtraArgs: false)),
            new(
                "forge_override",
                "改写 tuning.json（干预生成）",
                "写 games/<slug>/tuning.json，完全自由地干预补丁生成：mainHook（强制主朗读出口，例如改成置信度第二的补丁点）、addHooks、dropPoints/disabledPoints、allowMissingHook、以及 extra 任意字段。写前备份为 tuning.json.bak-<时间戳>，临时文件原子替换，并返回 before/after diff。",
                OverrideSchema()),
            new(
                "forge_tools_list",
                "工具清单",
                "forge tools list：随包/可下载工具清单与就绪状态。",
                Schema(new JsonObject
                {
                    ["includeProbes"] = McpSchema.Boolean("是否包含每个工具的探测明细（默认 true）。", true),
                })),
            new(
                "forge_tools_selfcheck",
                "工具自检",
                "forge tools selfcheck [id]：校验工具是否就绪；旧版 CLI 没有该子命令时自动回退到 tools list 并标注 fallback。",
                Schema(new JsonObject
                {
                    ["id"] = McpSchema.String("只检查某个工具 id（例如 ghidra）；省略时检查全部。"),
                })),
            new(
                "forge_recon",
                "侦察工作区",
                "一次性汇总：引擎识别（有 game 时）、环境自检、工具清单、工作区里各阶段的产物与 tuning 现状。适合开始时先看清局面。",
                Schema(new JsonObject { ["slug"] = SlugSchema() })),
            new(
                "forge_clarify",
                "读澄清问题清单",
                "读 games/<slug>/clarify.json 并重新探测生成问题清单（纯 VN、完全键盘、未检测到的占用键、配音/跳过配音台词、多语言、QTE、QTE 降难度等）。每个问题带探测值、默认值、影响范围和生效方式（只记录/影响分析/影响计划/只能变成人工待办）。把问题转述给用户后，用 forge_clarify_answer 记录答案。",
                Schema(new JsonObject { ["slug"] = SlugSchema() }, includeExtraArgs: false)),
            new(
                "forge_clarify_answer",
                "回答一个澄清问题",
                "把一条用户答案写入 games/<slug>/clarify.json，并在下一次 analyze/plan 时合并生效（例如补报未检测到的占用键、说明游戏完全键盘可玩）。答案只影响工具真正能映射的字段；其它问题会变成 plan 的人工待办，不会假装已处理。",
                Schema(
                    new JsonObject
                    {
                        ["id"] = McpSchema.String("问题 id，例如 full-keyboard、occupied-keys-list、qte。"),
                        ["value"] = McpSchema.String("用户答案（可直接传选项文字，也可传补充的键名列表）。"),
                    },
                    includeExtraArgs: false,
                    "id",
                    "value")),
            new(
                "forge_auto",
                "一键流水线",
                "从游戏目录一键完成：识别→分析→能力评估→策略选择→依赖解析→方案→生成→构建→安装前检查→备份→安装→运行期验证→报告。"
                + "无法自动处理时停住并返回人工待办（不是假成功）。可用 resume 从断点继续；失败时默认自动回滚。"
                + "返回的阶段状态、策略、依赖、验证与待办都在 JSON data 里。",
                Schema(
                    new JsonObject
                    {
                        ["resume"] = McpSchema.Boolean("从 games/<slug>/auto/state.json 的断点继续（默认 false）。", false),
                        ["confirm"] = McpSchema.Boolean("安装前要求确认；未同时给 yes=true 时停在等待人工（默认 false）。", false),
                        ["yes"] = McpSchema.Boolean("对需要确认的节点视为已同意（默认 false）。", false),
                        ["launch"] = McpSchema.Boolean("验证阶段自动启动游戏并等待语音日志（试验性，默认 false）。", false),
                        ["force"] = McpSchema.Boolean("允许强制重装/覆盖（默认 false）。", false),
                        ["rollbackOnFailure"] = McpSchema.Boolean("失败后自动回滚已安装补丁（默认 true）。", true),
                        ["dryRun"] = McpSchema.Boolean("只做到方案，不生成/构建/安装（默认 false）。", false),
                        ["advanced"] = McpSchema.Boolean("允许调用 Ghidra 等高级后端（默认 false）。", false),
                        ["speechLog"] = McpSchema.String("验证用语音日志路径（可选）。"),
                        ["speechRuntime"] = McpSchema.String("Tolk.dll 等语音运行期 DLL 目录（可选）。"),
                        ["bepInEx"] = McpSchema.String("BepInEx 离线包或目录（可选）。"),
                    })),
            new(
                "forge_scan",
                "扫描本机游戏库",
                "只读扫描本机 Steam 库、自定义目录与工作区历史中的游戏，返回每个游戏的引擎、位数、安装状态、加载器兼容性与推荐动作。",
                Schema(
                    new JsonObject
                    {
                        ["roots"] = McpSchema.String("额外扫描的库目录（多个目录用分号分隔，可选）。"),
                        ["noSteam"] = McpSchema.Boolean("是否跳过自动发现 Steam 库（默认 false）。", false),
                    })),
        };
    }

    /// <summary>流水线/通用工具的参数：workspace、game、timeoutSeconds（+ extraArgs）。</summary>
    private static JsonObject Schema(JsonObject? specific = null, bool includeExtraArgs = true, params string[] required)
    {
        var properties = new JsonObject
        {
            ["workspace"] = McpSchema.String("工作区根目录（绝对路径）。省略时用 serve 启动参数 --workspace，再省略用 %LOCALAPPDATA%\\GalA11yForge。"),
            ["game"] = McpSchema.String("游戏安装目录（绝对路径；只读，install 写游戏目录前会逐文件备份）。省略时用 serve 的 --game。"),
            ["timeoutSeconds"] = McpSchema.Integer("超时秒数（1–3600）：默认 300，forge_run 默认 1800。", 1, McpServerOptions.DefaultMaxTimeoutSeconds),
        };
        if (specific is not null)
        {
            foreach (var (key, node) in specific)
            {
                if (node is not null)
                {
                    properties[key] = node.DeepClone();
                }
            }
        }

        if (includeExtraArgs)
        {
            properties["extraArgs"] = McpSchema.StringArray(
                "额外原样传给 CLI 的开关（如 \"--verbose\"；不允许 --game/--workspace/--json/--port/--token）。",
                maxItems: 32);
        }

        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["additionalProperties"] = false,
        };
        if (required.Length > 0)
        {
            var requiredArray = new JsonArray();
            foreach (var name in required)
            {
                requiredArray.Add(name);
            }

            schema["required"] = requiredArray;
        }

        return schema;
    }

    private static JsonObject RunSchema()
    {
        var stepSchema = new JsonObject
        {
            ["type"] = "object",
            ["description"] = "一个步骤：tool 是工具名，arguments 是该工具的参数；timeoutSeconds 可单独覆盖该步超时。",
            ["properties"] = new JsonObject
            {
                ["tool"] = McpSchema.String("步骤工具名（不能是 forge_run 自身）。", StepToolNames),
                ["arguments"] = McpSchema.Object("该工具的参数对象（同 tools/call 的 arguments）。"),
                ["timeoutSeconds"] = McpSchema.Integer("该步超时秒数（1–3600）。", 1, McpServerOptions.DefaultMaxTimeoutSeconds),
            },
            ["required"] = McpSchema.ArrayOf("tool"),
            ["additionalProperties"] = false,
        };

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["workspace"] = McpSchema.String("工作区根目录（绝对路径）。"),
                ["game"] = McpSchema.String("游戏安装目录（绝对路径）。步骤没写 game 时继承这里的值。"),
                ["timeoutSeconds"] = McpSchema.Integer("整体超时秒数（默认 1800，1–3600）。", 1, McpServerOptions.DefaultMaxTimeoutSeconds),
                ["steps"] = McpSchema.ObjectArray("按顺序执行的工具步骤（1–32 个）。", 1, 32, stepSchema),
                ["stopOnError"] = McpSchema.Boolean("某一步失败后是否停止（默认 true）。", true),
            },
            ["required"] = McpSchema.ArrayOf("steps"),
            ["additionalProperties"] = false,
        };
    }

    private static JsonObject OverrideSchema()
    {
        var hookSchema = new JsonObject
        {
            ["type"] = "object",
            ["description"] = "一个自定义朗读钩子：target 与 signature 都必填。",
            ["properties"] = new JsonObject
            {
                ["target"] = McpSchema.String("命名空间.类型:方法，例如 Game.Text:Show"),
                ["signature"] = McpSchema.String("Cecil 完整签名，例如 System.Void Game.Text:Show(System.String)"),
                ["description"] = McpSchema.String("可选说明"),
            },
            ["required"] = McpSchema.ArrayOf("target", "signature"),
            ["additionalProperties"] = false,
        };

        var mainHookSchema = McpSchema.Any(
            "主朗读出口：可以是 pointId 字符串（\"hook-007\"）、target 字符串（\"Game.Text:Show\"）、或对象 {\"pointId\":...} / {\"target\":...}；传 null 清除 mainHook。",
            McpSchema.String("pointId 或 target 字符串"),
            new JsonObject
            {
                ["type"] = "object",
                ["description"] = "{\"pointId\":\"hook-007\"} 或 {\"target\":\"Game.Text:Show\"}",
                ["properties"] = new JsonObject
                {
                    ["pointId"] = McpSchema.String("plan.json 里的补丁点 id"),
                    ["target"] = McpSchema.String("补丁点 target（命名空间.类型:方法）"),
                },
                ["additionalProperties"] = false,
            });

        return Schema(
            new JsonObject
            {
                ["slug"] = SlugSchema(),
                ["dryRun"] = McpSchema.Boolean("只计算 diff 不写盘（默认 false）。", false),
                ["mode"] = McpSchema.String("addHooks/dropPoints 的合并方式：merge（默认，按 target 合并、dropPoints 取并集）或 replace（用传入数组整体替换）。", "merge", "replace"),
                ["strict"] = McpSchema.Boolean("严格模式：语义告警（未知 pointId/target 等）直接报错（默认 false，仅警告）。", false),
                ["mainHook"] = mainHookSchema,
                ["addHooks"] = McpSchema.ObjectArray("追加/覆盖朗读钩子（merge 模式下同 target 覆盖，不同 target 追加）。", 0, 32, hookSchema),
                ["dropPoints"] = McpSchema.StringArray("要丢弃的补丁点 id 列表（Core 会从方案里删掉）。", maxItems: 128),
                ["disabledPoints"] = McpSchema.StringArray("要禁用的补丁点 id 列表；会和 dropPoints 合并（Core v1 只消费 dropPoints）。", maxItems: 128),
                ["allowMissingHook"] = McpSchema.Boolean("是否允许 addHooks 指向分析没发现的方法（写入 tuning.json 的 allowMissingHook；当前 Core 还不消费，真正生效要在 plan/generate/build/install 传 allowMissingHook=true）。", false),
                ["extra"] = McpSchema.Object("任意额外字段，最后整体合并进 tuning.json（完全自由；例如 {\"notes\":\"...\"}）。"),
            },
            includeExtraArgs: false);
    }

    private static JsonObject SlugSchema() =>
        McpSchema.String("游戏 slug（工作区 games/<slug>/ 的目录名）。省略时按 game 推断；工作区只有一个游戏时自动选择。");
}

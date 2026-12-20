using GalA11yForge.Core.Results;
using System.Text.RegularExpressions;

namespace GalA11yForge.Cli;

/// <summary>
/// 手写参数解析（零外部依赖）。支持 `--name value` 与 `--name=value`；
/// 未知参数、缺失值、多余位置参数都返回 E_ARG_INVALID。
/// </summary>
public static class CommandLineParser
{
    private static readonly HashSet<string> ValueOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "--game", "--out", "--workspace", "--bepinex", "--speech-runtime", "--speech-log", "--option",
        "--manifest", "--cache-root", "--from", "--port", "--token", "--answer", "--root", "--roots",
    };

    private static readonly HashSet<string> FlagOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "--json", "--dry-run", "--verbose", "--advanced", "--help", "-h", "--version", "-V", "--rollback", "--force",
        "--reuse", "--reuse-build", "--no-regenerate", "--allow-missing-hook", "--yes", "--apply", "--interactive",
        "--resume", "--confirm", "--launch", "--no-rollback", "--no-steam",
    };

    public static CliParseResult Parse(IReadOnlyList<string> args)
    {
        if (args is null || args.Count == 0)
        {
            return Error("缺少命令。", "运行 forge --help 查看可用命令。");
        }

        string? game = null;
        string? output = null;
        string? workspace = null;
        string? bepInEx = null;
        string? speechRuntime = null;
        string? speechLog = null;
        string? manifestPath = null;
        string? cacheRoot = null;
        string? toolSource = null;
        var optionOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var clarificationAnswers = new List<string>();
        var scanRoots = new List<string>();
        var json = false;
        var dryRun = false;
        var verbose = false;
        var advanced = false;
        var rollback = false;
        var force = false;
        var reuse = false;
        var reuseBuild = false;
        var allowMissingHook = false;
        var yes = false;
        var apply = false;
        var interactive = false;
        var resume = false;
        var confirm = false;
        var launch = false;
        var noRollback = false;
        var noSteam = false;
        var help = false;
        var version = false;
        int? servePort = null;
        string? serveToken = null;
        var positionals = new List<string>();

        for (var i = 0; i < args.Count; i++)
        {
            var token = args[i];
            if (string.IsNullOrWhiteSpace(token))
            {
                continue;
            }

            if (!token.StartsWith('-'))
            {
                positionals.Add(token);
                continue;
            }

            var name = token;
            string? inlineValue = null;
            var equals = token.IndexOf('=');
            if (equals > 0)
            {
                name = token[..equals];
                inlineValue = token[(equals + 1)..];
            }

            if (FlagOptions.Contains(name))
            {
                if (inlineValue is not null)
                {
                    return Error($"参数 {name} 不接受值。", "去掉 = 后面的内容。");
                }

                switch (name.ToLowerInvariant())
                {
                    case "--json":
                        json = true;
                        break;
                    case "--dry-run":
                        dryRun = true;
                        break;
                    case "--verbose":
                        verbose = true;
                        break;
                    case "--advanced":
                        advanced = true;
                        break;
                    case "--rollback":
                        rollback = true;
                        break;
                    case "--force":
                        force = true;
                        break;
                    case "--reuse":
                        reuse = true;
                        break;
                    case "--reuse-build":
                    case "--no-regenerate":
                        reuseBuild = true;
                        break;
                    case "--allow-missing-hook":
                        allowMissingHook = true;
                        break;
                    case "--yes":
                        yes = true;
                        break;
                    case "--apply":
                        apply = true;
                        break;
                    case "--interactive":
                        interactive = true;
                        break;
                    case "--resume":
                        resume = true;
                        break;
                    case "--confirm":
                        confirm = true;
                        break;
                    case "--launch":
                        launch = true;
                        break;
                    case "--no-rollback":
                        noRollback = true;
                        break;
                    case "--no-steam":
                        noSteam = true;
                        break;
                    case "--help":
                    case "-h":
                        help = true;
                        break;
                    case "--version":
                    case "-v":
                        version = true;
                        break;
                }

                continue;
            }

            if (!ValueOptions.Contains(name))
            {
                return Error($"未知参数：{name}。", "可用参数：--game --out --json --dry-run --verbose --advanced --workspace --bepinex --speech-runtime --speech-log --option --manifest --cache-root --from --port --token --answer --interactive --rollback --force --reuse --reuse-build --no-regenerate --yes --apply --allow-missing-hook --resume --confirm --launch --no-rollback --help --version。");
            }

            string value;
            if (inlineValue is not null)
            {
                value = inlineValue;
            }
            else
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--"))
                {
                    return Error($"参数 {name} 缺少值。", $"例如 {name} <路径>。");
                }

                value = args[++i];
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                return Error($"参数 {name} 的值不能为空。", $"例如 {name} <路径>。");
            }

            switch (name.ToLowerInvariant())
            {
                case "--game":
                    game = value;
                    break;
                case "--out":
                    output = value;
                    break;
                case "--workspace":
                    workspace = value;
                    break;
                case "--bepinex":
                    bepInEx = value;
                    break;
                case "--speech-runtime":
                    speechRuntime = value;
                    break;
                case "--speech-log":
                    speechLog = value;
                    break;
                case "--manifest":
                    manifestPath = value;
                    break;
                case "--cache-root":
                    cacheRoot = value;
                    break;
                case "--from":
                    toolSource = value;
                    break;
                case "--root":
                case "--roots":
                    scanRoots.Add(value);
                    break;
                case "--port":
                    if (!int.TryParse(value, out var parsedPort) || parsedPort is < 1 or > 65535)
                    {
                        return Error($"参数 --port 需要 1–65535 之间的整数：{value}。", "例如 --port 30705（只监听 127.0.0.1，不对外网开放）。");
                    }

                    servePort = parsedPort;
                    break;
                case "--token":
                    serveToken = value;
                    break;
                case "--answer":
                    var answerEq = value.IndexOf('=');
                    if (answerEq <= 0 || answerEq == value.Length - 1)
                    {
                        return Error($"参数 --answer 的值应为 id=值：{value}。", "例如 --answer full-keyboard=是 或 --answer occupied-keys-list=F5,Enter。");
                    }

                    clarificationAnswers.Add(value);
                    break;
                case "--option":
                    var eq = value.IndexOf('=');
                    if (eq <= 0)
                    {
                        return Error($"参数 --option 的值应为 key=value：{value}。", "例如 --option il2cpp.dumpPath=D:\\dump.cs。");
                    }

                    var optionKey = value[..eq].Trim();
                    var optionValue = value[(eq + 1)..].Trim();
                    if (optionKey.Length == 0)
                    {
                        return Error("参数 --option 的键不能为空。", "例如 --option il2cpp.dumpPath=D:\\dump.cs。");
                    }

                    optionOverrides[optionKey] = optionValue;
                    break;
            }
        }

        if (positionals.Count == 0)
        {
            if (help)
            {
                return new CliParseResult { HelpRequested = true, Options = new CliOptions { Command = CliCommand.Help, Json = json } };
            }

            if (version)
            {
                return new CliParseResult { VersionRequested = true, Options = new CliOptions { Command = CliCommand.Version, Json = json } };
            }

            return Error("缺少命令。", "运行 forge --help 查看可用命令。");
        }

        string? subcommand = null;
        string? toolId = null;
        var commandText = positionals[0];
        if (positionals.Count > 1)
        {
            if (string.Equals(commandText, "tuning", StringComparison.OrdinalIgnoreCase))
            {
                if (positionals.Count > 2)
                {
                    return Error($"多余的位置参数：{string.Join(' ', positionals.Skip(2))}。", "用法：forge tuning show | apply --from <json> | reset --game <游戏目录>。");
                }

                subcommand = positionals[1].ToLowerInvariant();
                if (subcommand is not ("show" or "apply" or "reset"))
                {
                    return Error($"未知的 tuning 子命令：{positionals[1]}。", "可用子命令：show、apply、reset。");
                }
            }
            else if (!string.Equals(commandText, "tools", StringComparison.OrdinalIgnoreCase))
            {
                return Error($"多余的位置参数：{string.Join(' ', positionals.Skip(1))}。", "一条命令只能有一个命令名。");
            }
            else
            {
                if (positionals.Count > 3)
                {
                    return Error($"多余的位置参数：{string.Join(' ', positionals.Skip(3))}。", "用法：forge tools list | install <id> | selfcheck [id] | prune。");
                }

                subcommand = positionals[1].ToLowerInvariant();
                if (subcommand is not ("list" or "install" or "selfcheck" or "prune" or "re"))
                {
                    return Error($"未知的 tools 子命令：{positionals[1]}。", "可用子命令：list、install <id>、selfcheck [id]、prune；不带子命令时执行旧的 RE 工具检查。");
                }

                if (positionals.Count == 3)
                {
                    if (subcommand is not ("install" or "selfcheck"))
                    {
                        return Error($"子命令 {subcommand} 不接受位置参数：{positionals[2]}。", "用法：forge tools list | install <id> | selfcheck [id] | prune。");
                    }

                    toolId = positionals[2];
                }
            }
        }

        if (string.Equals(commandText, "tools", StringComparison.OrdinalIgnoreCase)
            && string.Equals(subcommand, "install", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(toolId))
        {
            return Error("tools install 缺少工具 id。", "运行 forge tools list 查看清单里的 id，例如 forge tools install ghidra。");
        }

        var parsedCommand = ParseCommand(commandText);
        if (parsedCommand == CliCommand.None)
        {
            return Error($"未知命令：{commandText}。", "可用命令：auto detect analyze clarify plan generate build install verify report doctor diagnose tools serve。");
        }

        if (help && parsedCommand is not (CliCommand.Help or CliCommand.Version))
        {
            return new CliParseResult
            {
                Options = new CliOptions { Command = parsedCommand, Json = json },
                HelpRequested = true,
            };
        }

        var gamePath = ExpandPath(game);
        var outputPath = ExpandPath(output);
        var workspacePath = ExpandPath(workspace);
        var bepInExPath = ExpandPath(bepInEx);
        var speechRuntimePath = ExpandPath(speechRuntime);
        var speechLogPath = ExpandPath(speechLog);
        var manifestFilePath = ExpandPath(manifestPath);
        var cacheRootPath = ExpandPath(cacheRoot);
        var toolSourcePath = ExpandPath(toolSource);

        // 未定义的环境变量会被 ExpandEnvironmentVariables 原样保留（例如 %NOPE%\x）；
        // 这种路径若继续使用，会静默建到当前目录下的怪异名字里，必须直接报参数错误。
        foreach (var (optionName, path) in new[]
                 {
                     ("--game", gamePath),
                     ("--out", outputPath),
                     ("--workspace", workspacePath),
                     ("--bepinex", bepInExPath),
                     ("--speech-runtime", speechRuntimePath),
                     ("--speech-log", speechLogPath),
                     ("--manifest", manifestFilePath),
                     ("--cache-root", cacheRootPath),
                     ("--from", toolSourcePath),
                 })
        {
            if (!string.IsNullOrEmpty(path)
                && (path.Contains('%', StringComparison.Ordinal) || PowerShellEnvPattern.IsMatch(path)))
            {
                return Error(
                    $"路径里的环境变量没有展开（{optionName} {path}）。",
                    "环境变量不存在时 %VAR% 与 $env:VAR 都会原样保留；请检查变量名，或直接写绝对路径。");
            }
        }

        return new CliParseResult
        {
            Options = new CliOptions
            {
                Command = parsedCommand,
                GamePath = gamePath,
                OutputPath = outputPath,
                WorkspacePath = workspacePath,
                Json = json,
                DryRun = dryRun,
                Verbose = verbose,
                Advanced = advanced,
                BepInExPath = bepInExPath,
                SpeechRuntimePath = speechRuntimePath,
                SpeechLogPath = speechLogPath,
                Rollback = rollback,
                Force = force,
                Reuse = reuse,
                ReuseBuild = reuseBuild,
                AllowMissingHook = allowMissingHook,
                OptionOverrides = optionOverrides,
                Subcommand = subcommand,
                ToolId = toolId,
                ToolsManifestPath = manifestFilePath,
                ToolsCacheRoot = cacheRootPath,
                ToolSourcePath = toolSourcePath,
                Yes = yes,
                Apply = apply,
                ServePort = servePort,
                ServeToken = serveToken,
                ClarificationAnswers = clarificationAnswers,
                Interactive = interactive,
                Resume = resume,
                Confirm = confirm,
                Launch = launch,
                NoRollback = noRollback,
                ScanRoots = scanRoots.Select(r => ExpandPath(r) ?? r).ToList(),
                NoSteam = noSteam,
            },
            HelpRequested = help,
            VersionRequested = version,
        };
    }

    public static CliCommand ParseCommand(string text) => text.ToLowerInvariant() switch
    {
        "detect" => CliCommand.Detect,
        "auto" => CliCommand.Auto,
        "scan" => CliCommand.Scan,
        "tuning" => CliCommand.Tuning,
        "analyze" => CliCommand.Analyze,
        "plan" => CliCommand.Plan,
        "generate" => CliCommand.Generate,
        "build" => CliCommand.Build,
        "install" => CliCommand.Install,
        "verify" => CliCommand.Verify,
        "report" => CliCommand.Report,
        "clarify" => CliCommand.Clarify,
        "doctor" => CliCommand.Doctor,
        "diagnose" => CliCommand.Diagnose,
        "tools" => CliCommand.Tools,
        "serve" => CliCommand.Serve,
        "help" => CliCommand.Help,
        "version" => CliCommand.Version,
        _ => CliCommand.None,
    };

    /// <summary>
    /// 路径参数统一展开环境变量：<c>%LOCALAPPDATA%\GalA11yForge</c> 这种 cmd 写法也能正确落位，
    /// 不会因为字面 % 被当成当前目录下的怪异名字。
    /// </summary>
    private static string? ExpandPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        var expanded = Environment.ExpandEnvironmentVariables(value);
        return PowerShellEnvPattern.Replace(
            expanded,
            match => Environment.GetEnvironmentVariable(match.Groups[1].Value) ?? match.Value);
    }

    /// <summary>PowerShell 风格的 <c>$env:NAME</c> / <c>${env:NAME}</c>；未定义时原样保留，由调用方报参数错误。</summary>
    private static readonly Regex PowerShellEnvPattern = new(
        @"\$\{?env:([A-Za-z_][A-Za-z0-9_]*)\}?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static CliParseResult Error(string message, string suggestion)
        => new() { Error = ForgeError.Create(ForgeErrorCodes.ArgumentInvalid, message, suggestion) };
}

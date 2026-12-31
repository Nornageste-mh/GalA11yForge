using GalA11yForge.Adapters.GameCreator;
using GalA11yForge.Adapters.Il2Cpp;
using GalA11yForge.Adapters.KiriKiriZ;
using GalA11yForge.Adapters.KiriKiriZ.Deploy;
using GalA11yForge.Adapters.Renpy;
using GalA11yForge.Adapters.RpgMaker;
using GalA11yForge.Adapters.Tyrano;
using GalA11yForge.Adapters.UnityMono;
using GalA11yForge.Adapters.WebGal;
using GalA11yForge.Build;
using GalA11yForge.Core.Abstractions;
using GalA11yForge.Core.Auto;
using GalA11yForge.Core.Scanning;
using GalA11yForge.Core.Workspaces;
using GalA11yForge.Detection.GameCreator;
using GalA11yForge.Detection.Library;
using GalA11yForge.Detection.RpgMaker;
using GalA11yForge.Detection.Tyrano;
using GalA11yForge.Detection.WebGal;

namespace GalA11yForge.Adapters;

/// <summary>
/// 内置适配器（随工具分发）。与 workspace/adapters/adapter.json 里的外置适配器不同，
/// 这些不需要用户放置任何文件就能用；doctor 的 adapters 检查也认它。
/// </summary>
public sealed class BuiltInAdapter
{
    public string EngineId { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public IEngineAnalyzer? Analyzer { get; init; }

    public IPlanner? Planner { get; init; }

    public ICodeGenerator? Generator { get; init; }

    public IBuilder? Builder { get; init; }

    public IDeployer? Deployer { get; init; }

    public IVerifier? Verifier { get; init; }

    /// <summary>
    /// 部署器工厂：需要工作区/部署选项才能构造的部署器（IL2CPP 的 BepInEx6 部署器）走这里。
    /// CLI 里 install/verify 共用，保证两个命令用同一套选项。
    /// </summary>
    public Func<ForgeWorkspace, DeploymentOptions, IDeployer>? DeployerFactory { get; init; }

    /// <summary>
    /// 构建器工厂：需要工作区才能构造的构建器（Unity Mono 的 PluginBuilder）走这里。
    /// 能力评估据此判断“生成器/部署器是否接线”，不再把已支持的引擎误判成只读。
    /// </summary>
    public Func<ForgeWorkspace, IBuilder>? BuilderFactory { get; init; }

    /// <summary>
    /// 构建前必须先在游戏目录里生成 IL2CPP interop（BepInEx 6 首次启动产出 BepInEx/interop/*.dll）。
    /// 为 true 时 CLI 在 build 前做前置检查，缺失返回 E_DEPENDENCY_MISSING 并给出可执行指引。
    /// </summary>
    public bool RequiresIl2CppInterop { get; init; }

    /// <summary>生成器需要随包/上层的 Framework（语音平台代码）。</summary>
    public bool RequiresFramework { get; init; }

    /// <summary>纯 JS 插件/注入：没有 dotnet 构建步骤。</summary>
    public bool SkipsBuild { get; init; }

    /// <summary>该引擎路线当前的证据等级（决定一键流水线是否强制人工验收）。</summary>
    public EngineEvidenceLevel Evidence { get; init; } = EngineEvidenceLevel.Unknown;

    /// <summary>已知限制，会原样进入能力评估与报告。</summary>
    public IReadOnlyList<string> KnownLimitations { get; init; } = [];

    public bool IsUsable
        => Analyzer is not null
            || Planner is not null
            || Generator is not null
            || Deployer is not null
            || DeployerFactory is not null;

    public AdapterFact? ToFact()
    {
        if (!IsUsable)
        {
            return null;
        }

        return new AdapterFact
        {
            EngineId = EngineId,
            Name = Name,
            Version = Version,
            HasAnalyzer = Analyzer is not null,
            HasPlanner = Planner is not null,
            HasGenerator = Generator is not null,
            HasBuilder = Builder is not null || BuilderFactory is not null,
            HasDeployer = Deployer is not null || DeployerFactory is not null,
            HasVerifier = Verifier is not null,
            RequiresIl2CppInterop = RequiresIl2CppInterop,
            RequiresFramework = RequiresFramework,
            SkipsBuild = SkipsBuild,
            Evidence = Evidence,
            KnownLimitations = new List<string>(KnownLimitations),
        };
    }
}

public static class BuiltInAdapters
{
    private static readonly Dictionary<string, BuiltInAdapter> ByEngine = Build();

    public static GameLibraryScanner CreateScanner() =>
        new(new GameLibrarySource(), new GameInstallProbe(), id => Find(id)?.ToFact());

    public static int Count => ByEngine.Count;

    public static IEnumerable<string> EngineIds => ByEngine.Keys;

    public static bool TryGet(string engineId, out BuiltInAdapter adapter)
        => ByEngine.TryGetValue(engineId, out adapter!);

    public static BuiltInAdapter? Find(string engineId)
        => ByEngine.TryGetValue(engineId, out var adapter) ? adapter : null;

    private static Dictionary<string, BuiltInAdapter> Build()
    {
        var renpy = new RenpyAdapter();
        var unityMono = new UnityMonoAdapter();
        var il2cpp = new Il2CppAdapter();
        var rpgMaker = new RpgMakerAdapter();
        var rpgMakerConflict = new RpgMakerConflictAdapter();
        var tyrano = new TyranoAdapter();
        var gameCreator = new GameCreatorAdapter();
        var webGal = new WebGalAdapter();
        var kirikiriZ = new KiriKiriZAdapter(
            GalA11yForge.Adapters.KiriKiriZ.Build.MsvcX86NativeCompiler.LocateVcVars32() is not null
                ? GalA11yForge.Adapters.KiriKiriZ.Build.MsvcX86NativeCompiler.CompileAsync
                : null);
        var map = new Dictionary<string, BuiltInAdapter>(StringComparer.OrdinalIgnoreCase)
        {
            [UnityMonoAdapter.EngineId] = new BuiltInAdapter
            {
                EngineId = UnityMonoAdapter.EngineId,
                Name = "Unity Mono 适配器（Cecil 静态分析 + BepInEx 插件生成）",
                Version = UnityMonoAdapter.AdapterVersion,
                Analyzer = unityMono,
                Planner = unityMono,
                Generator = unityMono,
                RequiresFramework = true,
                Evidence = EngineEvidenceLevel.RealGamePartial,
                BuilderFactory = workspace => new PluginBuilder(workspace),
                DeployerFactory = (workspace, deploymentOptions) => new PluginDeployer(workspace, deploymentOptions),
                KnownLimitations =
                [
                    "真实游戏验证集中在少量样本（五天一夜/妹控计划等）；不同文本管线仍可能只覆盖部分界面。",
                    "《妹控计划》副本已验证安装、朗读日志和回滚（docs/150）；尚未完成人工 NVDA 听读验收。",
                ],
            },
            [Il2CppAdapter.EngineId] = new BuiltInAdapter
            {
                EngineId = Il2CppAdapter.EngineId,
                Name = "Unity IL2CPP 适配器（interop 静态分析 + BepInEx6 插件生成；安装/朗读待真机验证）",
                Version = Il2CppAdapter.AdapterVersion,
                Analyzer = il2cpp,
                Planner = il2cpp,
                Generator = il2cpp,
                RequiresFramework = true,
                RequiresIl2CppInterop = true,
                Evidence = EngineEvidenceLevel.SyntheticOnly,
                BuilderFactory = workspace => new PluginBuilder(workspace),
                KnownLimitations =
                [
                    "需要先用 BepInEx 6 启动一次游戏生成 interop；未在全部 IL2CPP 布局上验证。",
                    "仓库仅有合成测试和历史文字转述，缺少原始真机朗读日志；安装与听读仍需真机验收（docs/144）。",
                ],
                DeployerFactory = (workspace, deploymentOptions) => new Il2CppPluginDeployer(workspace, deploymentOptions),
            },
            [RenpyAdapter.EngineId] = new BuiltInAdapter
            {
                EngineId = RenpyAdapter.EngineId,
                Name = "Ren'Py 覆盖层适配器（game/ 优先加载）",
                Version = RenpyAdapter.AdapterVersion,
                Analyzer = renpy,
                Planner = renpy,
                Generator = renpy,
                Verifier = renpy,
                SkipsBuild = true,
                Evidence = EngineEvidenceLevel.RealGamePartial,
                KnownLimitations =
                [
                    "覆盖层安装与回滚已在真实副本验证，但未完成人耳验收。",
                    "Ren'Py 版本跨度大，旧版（6.x）与新版本事件路径可能不同。",
                ],
            },
            [RpgMakerHookCatalog.MvEngine] = new BuiltInAdapter
            {
                EngineId = RpgMakerHookCatalog.MvEngine,
                Name = RpgMakerAdapter.DisplayName,
                Version = RpgMakerAdapter.AdapterVersion,
                Analyzer = rpgMaker,
                Planner = rpgMaker,
                Generator = rpgMaker,
                SkipsBuild = true,
                Evidence = EngineEvidenceLevel.SyntheticOnly,
                KnownLimitations =
                [
                    "RPG Maker 只有合成夹具证据，未在真实游戏 + NVDA 上验证 aria-live 朗读。",
                ],
            },
            [RpgMakerHookCatalog.MzEngine] = new BuiltInAdapter
            {
                EngineId = RpgMakerHookCatalog.MzEngine,
                Name = RpgMakerAdapter.DisplayName,
                Version = RpgMakerAdapter.AdapterVersion,
                Analyzer = rpgMaker,
                Planner = rpgMaker,
                Generator = rpgMaker,
                SkipsBuild = true,
                Evidence = EngineEvidenceLevel.SyntheticOnly,
                KnownLimitations =
                [
                    "RPG Maker 只有合成夹具证据，未在真实游戏 + NVDA 上验证 aria-live 朗读。",
                ],
            },
            [RpgMakerHookCatalog.ConflictEngine] = new BuiltInAdapter
            {
                EngineId = RpgMakerHookCatalog.ConflictEngine,
                Name = RpgMakerConflictAdapter.DisplayName,
                Version = RpgMakerAdapter.AdapterVersion,
                Analyzer = rpgMakerConflict,
                Planner = rpgMakerConflict,
                Generator = rpgMakerConflict,
                SkipsBuild = true,
                Evidence = EngineEvidenceLevel.SyntheticOnly,
                KnownLimitations =
                [
                    "MV/MZ 指纹冲突：必须先确认具体版本才可继续，当前不会自动猜测。",
                ],
            },
            [TyranoHookCatalog.EngineId] = new BuiltInAdapter
            {
                EngineId = TyranoHookCatalog.EngineId,
                Name = TyranoAdapter.DisplayName,
                Version = TyranoAdapter.AdapterVersion,
                Analyzer = tyrano,
                Planner = tyrano,
                Generator = tyrano,
                SkipsBuild = true,
                Evidence = EngineEvidenceLevel.SyntheticOnly,
                KnownLimitations =
                [
                    "TyranoScript 只有合成夹具证据，未在 NW.js/浏览器 + NVDA 上验证 aria-live。",
                ],
            },
            [GameCreatorHookCatalog.EngineId] = new BuiltInAdapter
            {
                EngineId = GameCreatorHookCatalog.EngineId,
                Name = GameCreatorAdapter.DisplayName,
                Version = GameCreatorAdapter.AdapterVersion,
                Analyzer = gameCreator,
                Planner = gameCreator,
                Generator = gameCreator,
                SkipsBuild = true,
                Evidence = EngineEvidenceLevel.SyntheticOnly,
                KnownLimitations =
                [
                    "GameCreator 为纯 JS 注入方案（GameDialog/Laya 钩子 + aria-live），真机 NVDA 听读仍需人工验收。",
                ],
            },
            [WebGalHookCatalog.EngineId] = new BuiltInAdapter
            {
                EngineId = WebGalHookCatalog.EngineId,
                Name = WebGalAdapter.DisplayName,
                Version = WebGalAdapter.AdapterVersion,
                Analyzer = webGal,
                Planner = webGal,
                Generator = webGal,
                SkipsBuild = true,
                Evidence = EngineEvidenceLevel.SyntheticOnly,
                KnownLimitations =
                [
                    "WebGAL 为 React DOM 纯 JS 注入方案（MutationObserver + aria-live），真机 NVDA 听读仍需人工验收。",
                ],
            },
            [KiriKiriZConstants.EngineId] = new BuiltInAdapter
            {
                EngineId = KiriKiriZConstants.EngineId,
                Name = KiriKiriZConstants.DisplayName,
                Version = KiriKiriZConstants.AdapterVersion,
                Analyzer = kirikiriZ,
                Planner = kirikiriZ,
                Generator = kirikiriZ,
                Builder = kirikiriZ,
                Verifier = kirikiriZ,
                DeployerFactory = (workspace, _) => new KiriKiriZDeployer(workspace),
                RequiresFramework = false,
                SkipsBuild = false,
                Evidence = EngineEvidenceLevel.SyntheticOnly,
                KnownLimitations =
                [
                    "首批仅限 Windows x64 主机上的 x86（32 位）离线单机副本，且目录必须已有 plugin/。",
                    "主动播报统一走 Prism v0.18.4 单一出口；尚未完成授权真实副本与 NVDA 真人听读验收。",
                ],
            },
        };

        return map;
    }
}

using System.Text.Json;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Scanning;
using GalA11yForge.Core.Serialization;
using GalA11yForge.Core.Workspaces;

namespace GalA11yForge.Build;

/// <summary>把部署器各自的账本转换为统一的只读扫描结果，不创建目录、不执行恢复。</summary>
public sealed class GameInstallProbe : IGameInstallProbe
{
    private static readonly InstallCheck Unconfirmed = new(false);

    public LoaderCheck CheckLoader(string gameDirectory)
    {
        var report = LoaderCompatProbe.Probe(gameDirectory);
        var reason = report.IsUnsupported || report.IsDegraded
            ? report.ManualTodos.FirstOrDefault() ?? report.VerdictText : null;
        return new LoaderCheck(report.Compatibility, reason);
    }

    public bool IsInteropReady(string gameDirectory) => Il2CppInteropProbe.Probe(gameDirectory).ReadyForBuild;

    public InstallCheck? CheckInstall(string gameDirectory, string engine, ForgeWorkspace? workspace, string slug)
    {
        try
        {
            var local = LocalManifestPath(gameDirectory, engine);
            if (local is not null) return CheckLocal(gameDirectory, engine, local);
            if (workspace is null) return null;

            if (engine is "kirikiriz" or "kirikiri_z")
            {
                return CheckKiriKiriZWorkspaceManifest(gameDirectory, workspace, slug);
            }

            var path = InstallManifestStore.DefaultPath(workspace, slug);
            if (!File.Exists(path)) return null;
            var loaded = InstallManifestStore.Load(workspace, path);
            if (!loaded.Ok || loaded.Value is not { } manifest) return Unconfirmed;
            // 同名游戏可能共用 slug，不能凭 slug 把另一目录误标为已安装。
            if (manifest.RolledBack || manifest.DryRun || !PathGuard.SamePath(manifest.GamePath, gameDirectory))
                return null;
            if (manifest.Files is not { Count: > 0 }) return Unconfirmed;

            var complete = manifest.Files.All(file =>
            {
                var target = PathGuard.ResolveGameRelative(gameDirectory, file.RelativePath);
                return file.Action == DeployFileAction.Remove
                    ? !File.Exists(target) && !Directory.Exists(target)
                    : FileHashes.MatchesFile(target, file.Sha256After);
            });
            return new InstallCheck(complete, manifest.PluginVersion, manifest.DeploymentId, manifest.Files.Count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                   or ForgePathException or ArgumentException or NotSupportedException)
        {
            // 不能把损坏/不可读的账本当成未安装，更不能因此终止对其余游戏的扫描。
            return Unconfirmed;
        }
    }

    public static string ManifestPath(string game, string engine, ForgeWorkspace workspace, string slug) =>
        LocalManifestPath(game, engine)
        ?? (engine is "kirikiriz" or "kirikiri_z"
            ? Path.Combine(workspace.RootPath, "games", slug, "05-deploy", "deploy.json")
            : InstallManifestStore.DefaultPath(workspace, slug));

    private static InstallCheck? CheckKiriKiriZWorkspaceManifest(string gameDirectory, ForgeWorkspace workspace, string slug)
    {
        var path = Path.Combine(workspace.RootPath, "games", slug, "05-deploy", "deploy.json");
        if (!File.Exists(path)) return null;
        var manifest = ForgeJson.Deserialize<DeployManifest>(File.ReadAllText(path));
        if (manifest is null || string.IsNullOrWhiteSpace(manifest.GamePath)) return Unconfirmed;
        if (!PathGuard.SamePath(manifest.GamePath, gameDirectory)) return null;
        if (manifest.Files is not { Count: > 0 }) return Unconfirmed;

        var anyPresent = false;
        var allMatch = true;
        foreach (var file in manifest.Files)
        {
            var target = PathGuard.ResolveGameRelative(gameDirectory, file.RelativePath);
            if (File.Exists(target)) anyPresent = true;
            if (!FileHashes.MatchesFile(target, file.Sha256After)) allMatch = false;
        }

        // 所有已部署文件都已不在游戏目录说明已回滚
        if (!anyPresent) return null;
        return new InstallCheck(allMatch, null, manifest.DeploymentId, manifest.Files.Count);
    }

    private static string? LocalManifestPath(string game, string engine) =>
        engine switch
        {
            "rpgmaker_mv" or "rpgmaker_mz" or "rpgmaker_mv_mz" => RpgMakerDeployer.DefaultManifestPath(game),
            "tyranoscript" => TyranoDeployer.DefaultManifestPath(game),
            "gamecreator" or "webgal" => HtmlScriptDeployer.GetManifestPath(game),
            _ => null,
        };

    private static InstallCheck? CheckLocal(string game, string engine, string path)
    {
        if (!File.Exists(path)) return null;
        PathGuard.EnsureNoReparsePoints(game, path);
        var json = File.ReadAllText(path);

        if (engine is "rpgmaker_mv" or "rpgmaker_mz" or "rpgmaker_mv_mz")
        {
            var manifest = ForgeJson.Deserialize<RpgMakerManifest>(json);
            if (manifest is not { Kind: RpgMakerManifest.CurrentKind, SchemaVersion: 1 }) return Unconfirmed;
            if (manifest.RolledBack) return null;
            if (manifest.Files is not { Count: > 0 }) return Unconfirmed;
            var complete = PathGuard.SamePath(manifest.GamePath, game)
                && manifest.Files.All(f => f is not null && Matches(game, f.RelativePath, f.Sha256After));
            return new InstallCheck(complete, manifest.PluginVersion, manifest.DeploymentId, manifest.Files.Count);
        }

        if (engine == "tyranoscript")
        {
            var manifest = ForgeJson.Deserialize<TyranoManifest>(json);
            if (manifest is not { Kind: TyranoDeployer.ManifestKind, SchemaVersion: 1 }) return Unconfirmed;
            if (manifest.RolledBack) return null;
            if (manifest.NewFiles is not { Count: > 0 }) return Unconfirmed;
            var complete = PathGuard.SamePath(manifest.GamePath, game)
                && Matches(game, manifest.IndexHtmlRelativePath, manifest.IndexHtmlShaAfter)
                && manifest.NewFiles.All(f => f is not null && Matches(game, f.RelativePath, f.Sha256));
            return new InstallCheck(complete, manifest.PluginVersion, manifest.DeploymentId, manifest.NewFiles.Count + 1);
        }

        var html = ForgeJson.Deserialize<HtmlScriptManifest>(json);
        var spec = engine == "webgal" ? HtmlScriptDeploySpec.WebGal : HtmlScriptDeploySpec.GameCreator;
        if (html is not { SchemaVersion: 1 } || html.Kind != spec.ManifestKind || html.Family != engine) return Unconfirmed;
        if (html.RolledBack) return null;
        var installed = PathGuard.SamePath(html.GamePath, game)
            && Matches(game, html.PluginRelativePath, html.PluginSha256)
            && Matches(game, html.IndexHtmlRelativePath, html.IndexHtmlShaAfter);
        return new InstallCheck(installed, html.PluginVersion, html.DeploymentId, 2);
    }

    private static bool Matches(string game, string relativePath, string? expected) =>
        FileHashes.IsSha256(expected) && FileHashes.MatchesFile(PathGuard.ResolveGameRelative(game, relativePath), expected);
}

using System.Text.Json;
using GalA11yForge.Adapters;
using GalA11yForge.Core.Scanning;
using GalA11yForge.Core.Serialization;

namespace GalA11yForge.Cli;

internal static class ScanCommand
{
    public static async Task<int> RunAsync(
        CliOptions options,
        TextWriter stdout,
        CancellationToken cancellationToken)
    {
        var request = new ScanRequest(options.WorkspacePath, options.GamePath, options.ScanRoots, !options.NoSteam);
        var result = BuiltInAdapters.CreateScanner().Scan(request, cancellationToken);
        var counts = result.Counts;
        var summaryMessage = result.Total == 0
            ? "未发现游戏目录（可用 --root 指定游戏库目录，或直接填入单个游戏目录）。"
            : $"扫描完成：共 {result.Total} 个游戏——已装补丁 {counts[ScanStatus.Patched]}，"
              + $"半装/已改动 {counts[ScanStatus.PartialInstall]}，未完成事务 {counts[ScanStatus.DirtyTransaction]}，"
              + $"可一键无障碍 {counts[ScanStatus.ReadyForAuto]}，需准备依赖 {counts[ScanStatus.NeedsDependency]}，"
              + $"已有外部补丁 {counts[ScanStatus.PatchedExternal]}，需人工分析 {counts[ScanStatus.ManualAnalysis]}，"
              + $"运行库受限 {counts[ScanStatus.Blocked]}。";

        if (options.Json)
        {
            var payload = new CliResponse
            {
                Ok = true,
                Command = "scan",
                Message = summaryMessage,
                Data = result,
            };
            await stdout.WriteLineAsync(JsonSerializer.Serialize(payload, ForgeJson.Compact)).ConfigureAwait(false);
            return ExitCodes.Success;
        }

        await stdout.WriteLineAsync(summaryMessage).ConfigureAwait(false);
        if (result.RootsScanned.Count > 0)
        {
            await stdout.WriteLineAsync($"  扫描库目录：{string.Join("；", result.RootsScanned)}").ConfigureAwait(false);
        }

        if (result.Total > 0)
        {
            await stdout.WriteLineAsync(string.Empty).ConfigureAwait(false);
            foreach (var g in result.Games)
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
}

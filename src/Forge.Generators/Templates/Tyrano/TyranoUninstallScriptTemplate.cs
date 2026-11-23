namespace GalA11yForge.Generators.Templates;

/// <summary>
/// uninstall.ps1 模板：幂等回滚 TyranoScript 注入。
/// 优先用 <c>index.html.gala11y.bak</c> 还原；备份不在时按注入标记删除 script 标签；
/// 最后删除 <c>data/others/gala11y/</c>。重复运行返回“already clean”，退出码 0。
/// 提示文字只用 ASCII（无 BOM PowerShell 5.1 兼容）。
/// </summary>
internal static class TyranoUninstallScriptTemplate
{
    public const string Text = """
# GalA11y TyranoScript uninstall / rollback (idempotent; no forge.exe required).
# Usage: .\uninstall.ps1 -Game "D:\Games\YourGame"
param(
    [string]$Game = '{{GAME_DIR}}'
)
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($Game) -or $Game -eq '<game folder>') {
    Write-Host 'Please pass -Game "<game folder>" (the folder that contains index.html).'
    exit 1
}
if (-not (Test-Path -LiteralPath $Game)) {
    Write-Host "Game folder does not exist: $Game"
    exit 1
}

$indexFile = '{{INDEX_FILE}}'
$index = Join-Path $Game $indexFile
$pluginDir = Join-Path $Game '{{PS_PLUGIN_DIR}}'
$backup = Join-Path $Game '{{INDEX_FILE}}.gala11y.bak'
$beginMarker = '<!-- gala11y:tyrano:begin -->'
$endMarker = '<!-- gala11y:tyrano:end -->'
$changed = $false

if (Test-Path -LiteralPath $index) {
    $html = [System.IO.File]::ReadAllText($index)
    if ($html.IndexOf($beginMarker) -ge 0) {
        if (Test-Path -LiteralPath $backup) {
            Copy-Item -LiteralPath $backup -Destination $index -Force
            Write-Host '[OK] index.html restored from backup.'
            $changed = $true
        } else {
            $start = $html.IndexOf($beginMarker)
            $end = $html.IndexOf($endMarker)
            if ($end -ge $start) {
                $clean = $html.Substring(0, $start) + $html.Substring($end + $endMarker.Length)
                [System.IO.File]::WriteAllText($index, $clean, (New-Object System.Text.UTF8Encoding($false)))
                Write-Host '[OK] injected script tag removed (no backup available).'
                $changed = $true
            } else {
                Write-Host '[WARN] begin marker found but end marker missing; index.html left unchanged.'
            }
        }
    }
}

if (Test-Path -LiteralPath $backup) {
    Remove-Item -LiteralPath $backup -Force
    Write-Host '[OK] backup removed.'
    $changed = $true
}

if (Test-Path -LiteralPath $pluginDir) {
    Remove-Item -LiteralPath $pluginDir -Recurse -Force
    Write-Host '[OK] plugin folder removed.'
    $changed = $true
}

if (-not $changed) {
    Write-Host '[OK] already clean (nothing to remove).'
}
exit 0
""";
}

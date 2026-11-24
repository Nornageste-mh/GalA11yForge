namespace GalA11yForge.Generators.Templates;

/// <summary>
/// uninstall.ps1 模板：幂等回滚 TyranoScript 注入。
/// 优先用 <c>index.html.gala11y.bak</c> 还原；备份不在时按注入标记删除 script 块；
/// 只有确认 index.html 已恢复正常后才删除备份与插件目录；认不出注入时保留一切并退出非 0。
/// 重复运行返回“already clean”，退出码 0。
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
$legacyPattern = '(?is)<script\b[^>]*gala11y[^>]*>.*?</script>'
$changed = $false
$patched = $false
$restored = $false

if (-not (Test-Path -LiteralPath $index)) {
    Write-Host "Cannot find $index in the game folder: $index"
    Write-Host 'Nothing was removed; backup and plugin files were left untouched.'
    exit 1
}

$html = [System.IO.File]::ReadAllText($index)
$beginIndex = $html.IndexOf($beginMarker)
$legacyPresent = [regex]::IsMatch($html, $legacyPattern)

if ($beginIndex -ge 0 -or $legacyPresent) {
    $patched = $true
    if (Test-Path -LiteralPath $backup) {
        Copy-Item -LiteralPath $backup -Destination $index -Force
        Write-Host '[OK] index.html restored from backup.'
        $restored = $true
        $changed = $true
    } elseif ($beginIndex -ge 0) {
        $endIndex = $html.IndexOf($endMarker)
        if ($endIndex -ge $beginIndex) {
            $clean = $html.Substring(0, $beginIndex) + $html.Substring($endIndex + $endMarker.Length)
            [System.IO.File]::WriteAllText($index, $clean, (New-Object System.Text.UTF8Encoding($false)))
            Write-Host '[OK] injected script block removed (no backup available).'
            $restored = $true
            $changed = $true
        } else {
            Write-Host '[ERROR] begin marker found but end marker missing; index.html left unchanged.'
        }
    } else {
        $clean = [regex]::Replace($html, $legacyPattern, '')
        if ([string]::Equals($clean, $html, [System.StringComparison]::Ordinal)) {
            Write-Host '[ERROR] could not remove the legacy injected script tag; index.html left unchanged.'
        } else {
            [System.IO.File]::WriteAllText($index, $clean, (New-Object System.Text.UTF8Encoding($false)))
            Write-Host '[OK] legacy injected script tag removed (no backup available).'
            $restored = $true
            $changed = $true
        }
    }
}

if ($patched -and -not $restored) {
    Write-Host '[ERROR] the patch is still in index.html; backup and plugin files were left untouched.'
    Write-Host 'Restore index.html.gala11y.bak manually, or reinstall then uninstall with forge.exe.'
    exit 1
}

if ($restored -and (Test-Path -LiteralPath $backup)) {
    Remove-Item -LiteralPath $backup -Force
    Write-Host '[OK] backup removed.'
    $changed = $true
}

if (Test-Path -LiteralPath $pluginDir) {
    Remove-Item -LiteralPath $pluginDir -Recurse -Force
    Write-Host '[OK] plugin folder removed.'
    $changed = $true
}

# Remove the ledger only after a confirmed restore. A stale ledger makes forge verify --rollback
# think the game is still installed while the backup is already gone.
if ($restored) {
    $ledgerDir = Join-Path $Game '.gala11y'
    $ledgerFile = Join-Path $ledgerDir 'install-manifest.json'
    if (Test-Path -LiteralPath $ledgerFile) {
        Remove-Item -LiteralPath $ledgerFile -Force
        Write-Host '[OK] install ledger removed (rollback complete).'
        $changed = $true
    }
    if ((Test-Path -LiteralPath $ledgerDir) -and -not (Get-ChildItem -LiteralPath $ledgerDir -Force | Select-Object -First 1)) {
        Remove-Item -LiteralPath $ledgerDir -Force
    }
}

if (-not $patched -and (Test-Path -LiteralPath $backup)) {
    Write-Host '[WARN] no GalA11y injection found, but a backup file exists; backup left untouched.'
}

if (-not $changed) {
    Write-Host '[OK] already clean (nothing to remove).'
}
exit 0
""";
}

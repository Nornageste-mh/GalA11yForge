namespace GalA11yForge.Generators.Templates;

/// <summary>
/// install.ps1 模板：独立的 TyranoScript 注入脚本（不依赖 forge.exe）。
/// 备份 index.html、在 &lt;/body&gt; 前注入一个 script 标签、复制插件与账本。
///
/// 说明：生成物要求 UTF-8 无 BOM，而 Windows PowerShell 5.1 会把无 BOM UTF-8 当 ANSI 读，
/// 所以本脚本里的提示文字特意只用 ASCII，避免中文乱码。
/// 占位符 {{GAME_DIR}} 为空（未生成时）脚本会提示用 -Game 传入。
/// </summary>
internal static class TyranoInstallScriptTemplate
{
    public const string Text = """
# GalA11y TyranoScript one-click install (standalone; no forge.exe required).
# Usage: .\install.ps1 -Game "D:\Games\YourGame"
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
$pluginFile = '{{PLUGIN_FILE}}'
$manifestFile = '{{MANIFEST_FILE}}'
$index = Join-Path $Game $indexFile
$pluginSource = Join-Path $PSScriptRoot $pluginFile
$pluginDir = Join-Path $Game '{{PS_PLUGIN_DIR}}'
$pluginTarget = Join-Path $pluginDir $pluginFile
$backup = Join-Path $Game '{{INDEX_FILE}}.gala11y.bak'
$beginMarker = '<!-- gala11y:tyrano:begin -->'
$endMarker = '<!-- gala11y:tyrano:end -->'
$scriptTag = '<script src="./{{PLUGIN_DIR}}/{{PLUGIN_FILE}}"></script>'

if (-not (Test-Path -LiteralPath $index)) {
    Write-Host "Cannot find $indexFile in the game folder: $index"
    Write-Host 'This does not look like a TyranoScript game; nothing was changed.'
    exit 1
}
if (-not (Test-Path -LiteralPath $pluginSource)) {
    Write-Host "Cannot find $pluginFile next to this script: $pluginSource"
    exit 1
}

$html = [System.IO.File]::ReadAllText($index)
if ($html.IndexOf($beginMarker) -ge 0) {
    Write-Host '[OK] already installed: the injected script tag exists. Refreshing plugin files only.'
} else {
    if (-not (Test-Path -LiteralPath $backup)) {
        Copy-Item -LiteralPath $index -Destination $backup -Force
        Write-Host "[OK] backup created: $backup"
    } else {
        Write-Host "[OK] backup already exists: $backup"
    }

    $pos = $html.LastIndexOf('</body>')
    if ($pos -lt 0) {
        $pos = $html.LastIndexOf('</BODY>')
    }
    if ($pos -lt 0) {
        Write-Host 'Cannot find </body> in index.html; nothing was changed.'
        exit 1
    }

    $injected = $beginMarker + $scriptTag + $endMarker
    $newHtml = $html.Substring(0, $pos) + $injected + $html.Substring($pos)
    try {
        [System.IO.File]::WriteAllText($index, $newHtml, (New-Object System.Text.UTF8Encoding($false)))
        Write-Host '[OK] index.html patched with the a11y script tag.'
    } catch {
        if (Test-Path -LiteralPath $backup) {
            Copy-Item -LiteralPath $backup -Destination $index -Force
            Write-Host '[WARN] write failed; index.html restored from backup.'
        }
        Write-Host "Failed: $($_.Exception.Message)"
        exit 1
    }
}

if (-not (Test-Path -LiteralPath $pluginDir)) {
    New-Item -ItemType Directory -Path $pluginDir -Force | Out-Null
}
Copy-Item -LiteralPath $pluginSource -Destination $pluginTarget -Force
Write-Host "[OK] plugin copied to: $pluginTarget"

$manifestSource = Join-Path $PSScriptRoot $manifestFile
if (Test-Path -LiteralPath $manifestSource) {
    Copy-Item -LiteralPath $manifestSource -Destination (Join-Path $pluginDir $manifestFile) -Force
}

Write-Host '[OK] installed GalA11y Tyrano a11y patch.'
Write-Host 'Log file: <game folder>\gala11y-speech.log (no dialogue text by default).'
Write-Host 'Uninstall: .\uninstall.ps1 -Game "<game folder>"'
exit 0
""";
}

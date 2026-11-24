namespace GalA11yForge.Generators.Templates;

/// <summary>
/// uninstall.ps1 模板：只包装 forge verify --rollback，按安装清单恢复 plugins.js 并删除本插件。
/// 占位符 {{GAME_DIR}} 由生成器替换成计划里的游戏目录；为空时脚本会提示用 -Game 传入。
///
/// 说明：生成物要求 UTF-8 无 BOM，而 Windows PowerShell 5.1 会把无 BOM UTF-8 当 ANSI 读，
/// 所以本脚本里的提示文字特意只用 ASCII，避免中文乱码。
/// </summary>
internal static class RpgMakerUninstallScriptTemplate
{
    public const string Text = """
# GalA11y RPG Maker one-click rollback (delegates to GalA11y Forge; no install logic here).
# Usage: .\uninstall.ps1 -Game "D:\Games\YourGame" [-ForgeExe "D:\Tools\app\forge.exe"]
param(
    [string]$Game = '{{GAME_DIR}}',
    [string]$ForgeExe = ''
)
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($ForgeExe)) {
    $ForgeExe = $env:GALA11Y_FORGE_EXE
}
if ([string]::IsNullOrWhiteSpace($ForgeExe)) {
    $candidates = @(
        (Join-Path (Get-Location) 'app\forge.exe'),
        (Join-Path $PSScriptRoot 'app\forge.exe'),
        (Join-Path $PSScriptRoot '..\app\forge.exe'),
        (Join-Path (Get-Location) 'forge.exe')
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) {
            $ForgeExe = (Resolve-Path -LiteralPath $candidate).Path
            break
        }
    }
}
if ([string]::IsNullOrWhiteSpace($ForgeExe) -or -not (Test-Path -LiteralPath $ForgeExe)) {
    Write-Host 'Cannot find forge.exe.'
    Write-Host 'Run this from the GalA11y Forge release folder: .\app\forge.exe verify --rollback --game "<game folder>"'
    Write-Host 'Or pass -ForgeExe <path-to-forge.exe>, or set $env:GALA11Y_FORGE_EXE.'
    exit 1
}
if ([string]::IsNullOrWhiteSpace($Game) -or $Game -eq '<game folder>') {
    Write-Host 'Please pass -Game "<game folder>" (the folder that contains www\ or js\).'
    exit 1
}
if (-not (Test-Path -LiteralPath $Game)) {
    Write-Host "Game folder does not exist: $Game"
    exit 1
}

& $ForgeExe verify --rollback --game $Game
exit $LASTEXITCODE
""";
}

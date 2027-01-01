@echo off
setlocal
set "_SELF=%~f0"
set "_SELF_DIR=%~dp0"
set "_PS=powershell"
where pwsh >nul 2>nul && set "_PS=pwsh"
set "_TMP=%TEMP%\gala11y_%RANDOM%_%RANDOM%.ps1"
"%_PS%" -NoProfile -ExecutionPolicy Bypass -Command "$l=[IO.File]::ReadAllLines($env:_SELF,[Text.Encoding]::UTF8);$i=[Array]::IndexOf($l,':: === PS1_BEGIN ===');[IO.File]::WriteAllText($env:_TMP,($l[($i+1)..($l.Length-1)]-join[Environment]::NewLine),[Text.UTF8Encoding]::new($false))"
if errorlevel 1 exit /b %ERRORLEVEL%
set "GALA11Y_SCRIPT_ROOT=%_SELF_DIR:~0,-1%"
set "GALA11Y_SCRIPT_SELF=%_SELF%"
"%_PS%" -NoProfile -ExecutionPolicy Bypass -File "%_TMP%" %*
set "_RC=%ERRORLEVEL%"
del /f /q "%_TMP%" >nul 2>nul
exit /b %_RC%
:: === PS1_BEGIN ===
#requires -Version 5.1
<#
.SYNOPSIS
  KKZ 插件代理卸载/回滚（install.bat -Rollback 的薄包装 + 可选清理备份）。

.EXAMPLE
  .\uninstall.bat -GameDir 'D:\Steam\steamapps\common\SenrenBanka' -TargetDll 'plugin\menu.dll'

.EXAMPLE
  .\uninstall.bat -GameDir 'D:\Steam\steamapps\common\SenrenBanka' -TargetDll 'plugin\menu.dll' -PurgeBackup
#>
param(
    [Parameter(Mandatory = $true)][string]$GameDir,
    [Parameter(Mandatory = $true)][string]$TargetDll,
    [string]$BackupDir,
    [switch]$DryRun,
    [switch]$PurgeBackup,
    [string]$ExeName = 'SenrenBanka.exe'
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $env:GALA11Y_SCRIPT_SELF
$install = Join-Path $here 'install.bat'
if (-not (Test-Path -LiteralPath $install)) { throw "找不到 install.bat：$install" }

& $install -GameDir $GameDir -TargetDll $TargetDll -BackupDir $BackupDir -Rollback -DryRun:$DryRun -ExeName $ExeName

if ($PurgeBackup -and -not $DryRun) {
    $stem = [IO.Path]::GetFileNameWithoutExtension($TargetDll)
    if (-not $BackupDir) { $BackupDir = Join-Path $env:LOCALAPPDATA 'kkz-proxy-backup' }
    $dir = Join-Path $BackupDir ($stem + '-' + ((Resolve-Path -LiteralPath $GameDir).Path -replace '[^A-Za-z0-9]', '_'))
    if (Test-Path -LiteralPath $dir) {
        Remove-Item -LiteralPath $dir -Recurse -Force
        Write-Host "[kkz] 已清理备份目录 $dir"
    }
}

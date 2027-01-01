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
param(
    [string]$ProcessName = 'Forge.Gui',
    [string]$Out = 'D:\DSHWorkSpace\research\64-gui-uia-check\gui-uia.json'
)
# 用法：先启动 Forge.Gui.exe，再运行本脚本。只读 UIA 控件树，不点击、不输入。
# 外层建议加超时（历史上 UiaDump.exe 会挂死）：Start-Job + Wait-Job -Timeout 45。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$proc = Get-Process -Name $ProcessName -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $proc) { throw "process not found: $ProcessName" }
$main = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
if (-not $main) { throw "main window not found for pid $($proc.Id)" }

$walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
$rows = New-Object System.Collections.Generic.List[object]

function Walk($el, $depth) {
    if ($el -eq $null -or $rows.Count -ge 400) { return }
    try { $p = $el.Current } catch { $p = $null }
    if ($p -ne $null) {
        $r = $p.BoundingRectangle
        $rows.Add([pscustomobject]@{
            depth = $depth
            name = [string]$p.Name
            controlType = [string]$p.ControlType.ProgrammaticName
            automationId = [string]$p.AutomationId
            className = [string]$p.ClassName
            helpText = [string]$p.HelpText
            acceleratorKey = [string]$p.AcceleratorKey
            accessKey = [string]$p.AccessKey
            focusable = [bool]$p.IsKeyboardFocusable
            enabled = [bool]$p.IsEnabled
            left = [math]::Round($r.Left); top = [math]::Round($r.Top); width = [math]::Round($r.Width); height = [math]::Round($r.Height)
        })
    }
    try { $child = $walker.GetFirstChild($el) } catch { $child = $null }
    while ($child -ne $null) {
        Walk $child ($depth + 1)
        try { $child = $walker.GetNextSibling($child) } catch { $child = $null }
    }
}

Walk $main 0
$dir = Split-Path -Parent $Out
if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
$rows | ConvertTo-Json -Depth 4 | Out-File -FilePath $Out -Encoding utf8
$rows | Where-Object { $_.name -ne '' } | ForEach-Object {
    '{0}{1} | {2} | autoId={3} | access={4} | focus={5} | enabled={6}' -f ('  ' * $_.depth), $_.controlType.Replace('ControlType.',''), $_.name, $_.automationId, $_.accessKey, $_.focusable, $_.enabled
} | Select-Object -First 120
'count=' + $rows.Count
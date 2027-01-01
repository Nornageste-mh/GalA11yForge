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
#requires -Version 7.0
<#
.SYNOPSIS
  RealGameValidation：在独立游戏副本上跑通 auto 流水线并采集可追溯证据。
.DESCRIPTION
  只负责编排与采证，不重新实现业务逻辑：
    - 调用 forge detect / auto / verify（复用 AutoPipeline、Verify、Transactions）
    - 记录环境、检测报告、流水线 JSON、安装前后哈希、事务、运行期日志
    - 生成 record.json / record.md / 证据文件哈希
  证据等级：本脚本只能产出“真实游戏 + 自动检查/运行日志”级证据；
  人工读屏验收一律写 PENDING，不得自动标记通过。
.EXAMPLE
  pwsh -File Invoke-RealGameValidation.ps1 -Name ddlc-rt -Game 'D:\...\games\ddlc-rt' -Launch
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Game,
    [string]$Name,
    [string]$Workspace,
    [string]$RecordRoot = 'D:\DSHWorkspace\实验\gal-a11y-phase3\records',
    [string]$ForgeDll,
    [string]$BepInEx,
    [string]$FrameworkDir = 'D:\DSHWorkspace\无障碍模组开发\Framework',
    [string]$Exe,
    [switch]$Launch,
    [string]$SpeechLog,
    [string]$AutoKeys,
    [int]$LaunchWaitSeconds = 20,
    [switch]$Rollback,
    [switch]$SkipAuto,
    [switch]$SkipDetailedSpeechLog
)

$ErrorActionPreference = 'Stop'
$Game = (Resolve-Path -LiteralPath $Game).Path
if (-not $Name) { $Name = Split-Path -Leaf $Game }
$Name = $Name -replace '[^\w\.-]', '-'
if (-not $Workspace) { $Workspace = Join-Path (Split-Path -Parent $RecordRoot) "workspaces\$Name" }
if (-not $ForgeDll) { $ForgeDll = Join-Path $env:GALA11Y_SCRIPT_ROOT '..\..\src\Forge.Cli\bin\Debug\net8.0\forge.dll' }
$ForgeDll = (Resolve-Path -LiteralPath $ForgeDll).Path
if (-not (Test-Path -LiteralPath $Workspace)) { New-Item -ItemType Directory -Path $Workspace -Force | Out-Null }
$Workspace = (Resolve-Path -LiteralPath $Workspace).Path

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$recordDir = Join-Path (Join-Path $RecordRoot $Name) $stamp
New-Item -ItemType Directory -Path $recordDir -Force | Out-Null
$evidence = [ordered]@{}

function Save-Json($obj, [string]$path) {
    $dir = Split-Path -Parent $path
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $obj | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath $path -Encoding utf8
}
function Save-Text($text, [string]$path) {
    $dir = Split-Path -Parent $path
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $text | Set-Content -LiteralPath $path -Encoding utf8
}
function Get-JsonLine([string]$text) {
    if (-not $text) { return $null }
    foreach ($line in ($text -split "`r?`n")) {
        $t = $line.Trim()
        if ($t.StartsWith('{')) {
            try { return ($t | ConvertFrom-Json) } catch { }
        }
    }
    return $null
}
function Invoke-Forge([string[]]$arguments, [string]$outFile) {
    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = 'dotnet'
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    foreach ($a in @($ForgeDll) + $arguments) { $psi.ArgumentList.Add($a) }
    $p = [System.Diagnostics.Process]::Start($psi)
    $stdout = $p.StandardOutput.ReadToEnd()
    $stderr = $p.StandardError.ReadToEnd()
    $p.WaitForExit()
    if ($outFile) { Save-Text $stdout $outFile }
    return [pscustomobject]@{ ExitCode = $p.ExitCode; Stdout = $stdout; Stderr = $stderr }
}

# ---- 哈希清单 ----
$excludeRegex = '(?i)(^|/)(saves?|game/saves)(/|$)|\.log$|a11y_speech\.log$|traceback\.txt$|(^|/)Player\.log$|(^|/)log\.txt$'
function Get-FileSha256([string]$path) {
    for ($i = 0; $i -lt 5; $i++) {
        try {
            return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
        } catch {
            Start-Sleep -Milliseconds 500
        }
    }
    throw "无法读取文件哈希（可能被占用）：$path"
}
function Get-TreeManifest([string]$root) {
    $items = New-Object System.Collections.Generic.List[object]
    Get-ChildItem -LiteralPath $root -Recurse -File -Force -ErrorAction Stop | ForEach-Object {
        $rel = [System.IO.Path]::GetRelativePath($root, $_.FullName).Replace('\', '/')
        if ($rel -match $excludeRegex) { return }
        $items.Add([pscustomobject]@{
            path   = $rel
            sha256 = (Get-FileSha256 $_.FullName)
            size   = $_.Length
        })
    }
    return @($items | Sort-Object path)
}
function Get-ManifestMap($manifest) {
    $map = @{}
    foreach ($i in $manifest) { $map[$i.path] = $i }
    return $map
}
function Compare-Manifests($before, $after) {
    $b = Get-ManifestMap $before; $a = Get-ManifestMap $after
    $added = @($a.Keys | Where-Object { -not $b.ContainsKey($_) } | Sort-Object)
    $removed = @($b.Keys | Where-Object { -not $a.ContainsKey($_) } | Sort-Object)
    $modified = @($a.Keys | Where-Object { $b.ContainsKey($_) -and $b[$_].sha256 -ne $a[$_].sha256 } | Sort-Object)
    return [pscustomobject]@{ added = $added; removed = $removed; modified = $modified }
}

# ---- 1. 环境 ----
$exePath = $Exe
if (-not $exePath) {
    $candidates = @(Get-ChildItem -LiteralPath $Game -File -Filter '*.exe' | Where-Object { $_.Name -notmatch '^UnityCrashHandler' -and $_.Name -notmatch '^unins' })
    if ($candidates.Count -eq 1) { $exePath = $candidates[0].FullName }
    elseif ($candidates.Count -gt 1) { $exePath = $candidates[0].FullName }  # 记录候选，运行期需显式 -Exe
}
$gameFiles = @(Get-ChildItem -LiteralPath $Game -Recurse -File -Force -ErrorAction SilentlyContinue)
$envInfo = [ordered]@{
    capturedAt     = (Get-Date).ToString('o')
    machine        = $env:COMPUTERNAME
    os             = (Get-CimInstance Win32_OperatingSystem | Select-Object Caption, Version, BuildNumber, OSArchitecture)
    psVersion      = $PSVersionTable.PSVersion.ToString()
    gamePath       = $Game
    gameBytes      = ($gameFiles | Measure-Object Length -Sum).Sum
    gameFileCount  = $gameFiles.Count
    exe            = $exePath
    exeSha256      = if ($exePath) { (Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash.ToLowerInvariant() } else { $null }
    nvdaPath       = 'C:\Program Files\NVDA\nvda.exe'
    nvdaInstalled  = Test-Path -LiteralPath 'C:\Program Files\NVDA\nvda.exe'
    nvdaVersion    = if (Test-Path -LiteralPath 'C:\Program Files\NVDA\nvda.exe') { (Get-Item 'C:\Program Files\NVDA\nvda.exe').VersionInfo.FileVersion } else { $null }
    nvdaRunning    = [bool](Get-Process -Name nvda -ErrorAction SilentlyContinue)
    frameworkDir   = $FrameworkDir
    frameworkExists = Test-Path -LiteralPath $FrameworkDir
}
if (Test-Path -LiteralPath $FrameworkDir) {
    Push-Location $FrameworkDir
    try { $envInfo.frameworkGitHead = (& git rev-parse HEAD 2>$null) } finally { Pop-Location }
}
if ($BepInEx -and (Test-Path -LiteralPath $BepInEx)) {
    $envInfo.bepinex = [ordered]@{
        path   = (Resolve-Path -LiteralPath $BepInEx).Path
        size   = (Get-Item -LiteralPath $BepInEx).Length
        sha256 = (Get-FileHash -LiteralPath $BepInEx -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}
$v = Invoke-Forge @('--version', '--json') (Join-Path $recordDir 'environment\forge-version.json')
$envInfo.forgeVersion = Get-JsonLine $v.Stdout
$envInfo.dotnetVersion = (& dotnet --version 2>$null)
Save-Json $envInfo (Join-Path $recordDir 'environment\environment.json')
$evidence['environment'] = 'environment/environment.json'

# ---- 2. 检测 ----
$detect = Invoke-Forge @('detect', '--game', $Game, '--json') (Join-Path $recordDir 'detection\detect.json')
$detectJson = Get-JsonLine $detect.Stdout
$evidence['detection'] = 'detection/detect.json'

# ---- 3. 安装前哈希 ----
$before = Get-TreeManifest $Game
Save-Json $before (Join-Path $recordDir 'hashes\before.json')
$evidence['hashesBefore'] = 'hashes/before.json'

# ---- 4. auto ----
$auto = $null
$autoResult = $null
if (-not $SkipAuto) {
    $autoArgs = @('auto', '--game', $Game, '--workspace', $Workspace, '--json')
    if ($BepInEx -and (Test-Path -LiteralPath $BepInEx)) { $autoArgs += @('--bepinex', (Resolve-Path -LiteralPath $BepInEx).Path) }
    $autoResult = Invoke-Forge $autoArgs (Join-Path $recordDir 'pipeline\auto.stdout.json')
    Save-Text $autoResult.Stderr (Join-Path $recordDir 'pipeline\auto.stderr.log')
    Set-Content -LiteralPath (Join-Path $recordDir 'pipeline\auto.exitcode.txt') -Value $autoResult.ExitCode -Encoding utf8
    $auto = Get-JsonLine $autoResult.Stdout
    $evidence['pipeline'] = 'pipeline/auto.stdout.json'
    $evidence['pipelineExitCode'] = 'pipeline/auto.exitcode.txt'
    $evidence['pipelineStderr'] = 'pipeline/auto.stderr.log'
}

# ---- 5. 安装后哈希 + 差异 ----
$after = Get-TreeManifest $Game
Save-Json $after (Join-Path $recordDir 'hashes\after.json')
$diff = Compare-Manifests $before $after
$diffInfo = [pscustomobject]@{ addedCount = $diff.added.Count; removedCount = $diff.removed.Count; modifiedCount = $diff.modified.Count; added = $diff.added; removed = $diff.removed; modified = $diff.modified }
Save-Json $diffInfo (Join-Path $recordDir 'hashes\diff.json')
$evidence['hashesAfter'] = 'hashes/after.json'
$evidence['hashDiff'] = 'hashes/diff.json'

# ---- 6. 复制工作区产物 ----
$copied = New-Object System.Collections.Generic.List[string]
function Copy-Evidence([string]$pattern, [string]$subdir, [int]$newest = 1) {
    $files = @(Get-ChildItem -LiteralPath $Workspace -Recurse -File -Filter $pattern -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First $newest)
    foreach ($f in $files) {
        $dest = Join-Path $recordDir $subdir
        New-Item -ItemType Directory -Path $dest -Force | Out-Null
        Copy-Item -LiteralPath $f.FullName -Destination $dest -Force
        $copied.Add(([System.IO.Path]::GetRelativePath($recordDir, (Join-Path $dest $f.Name))).Replace('\', '/'))
    }
}
Copy-Evidence 'auto-report.json' 'workspace' 1
Copy-Evidence 'auto-report.md' 'workspace' 1
Copy-Evidence 'verify.json' 'workspace' 1
Copy-Evidence 'verify.md' 'workspace' 1
Copy-Evidence 'install-manifest.json' 'workspace' 1
Copy-Evidence 'txn.json' 'workspace' 1
$evidence['workspaceFiles'] = @($copied)

# ---- 7. 运行期 ----
$runtime = [ordered]@{ launched = $false }
$engineId = if ($detectJson -and $detectJson.data) { if ($detectJson.data.engineId) { [string]$detectJson.data.engineId } elseif ($detectJson.data.family) { [string]$detectJson.data.family } else { '' } } else { '' }

function Stop-GameProcesses {
    Get-Process -ErrorAction SilentlyContinue | Where-Object {
        try { $_.Path -and $_.Path.StartsWith($Game, [System.StringComparison]::OrdinalIgnoreCase) } catch { $false }
    } | ForEach-Object {
        try { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue } catch { }
    }
}

# 生成插件默认“详细日志=false”，不打开就拿不到逐句朗读证据。
# 先启动一次让 BepInEx 生成 cfg，把“诊断/详细日志”置 true，再启动正式采集。
function Enable-DetailedSpeechLog {
    $configDir = Join-Path $Game 'BepInEx\config'
    if (-not (Test-Path -LiteralPath $configDir)) { return $null }
    foreach ($cfg in @(Get-ChildItem -LiteralPath $configDir -File -Filter '*.cfg' -ErrorAction SilentlyContinue)) {
        $text = Get-Content -LiteralPath $cfg.FullName -Raw -Encoding utf8
        if (-not $text -or $text -notmatch '详细日志') { continue }
        if ($text -match '详细日志\s*=\s*true') {
            return [pscustomobject]@{ path = $cfg.FullName; changed = $false; sha256Before = $null; sha256After = (Get-FileHash -LiteralPath $cfg.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
        }
        $shaBefore = (Get-FileHash -LiteralPath $cfg.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $new = [regex]::Replace($text, '(?m)^(\s*详细日志\s*=\s*)false\s*$', '${1}true')
        if ($new -ne $text) {
            [System.IO.File]::WriteAllText($cfg.FullName, $new, [System.Text.UTF8Encoding]::new($false))
            return [pscustomobject]@{ path = $cfg.FullName; changed = $true; sha256Before = $shaBefore; sha256After = (Get-FileHash -LiteralPath $cfg.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
        }
    }
    return $null
}

if ($Launch -and $exePath) {
    $runtime.launchCount = 0
    if ($engineId -like 'unity*' -and -not $SkipDetailedSpeechLog) {
        $first = Start-Process -FilePath $exePath -WorkingDirectory (Split-Path -Parent $exePath) -PassThru
        $runtime.launchCount = 1
        # 首次启动只为让 BepInEx 生成插件配置；慢机器上 8 秒可能不够，轮询到配置出现为止。
        $cfgFound = $false
        $cfgDeadline = (Get-Date).AddSeconds([Math]::Max(15, $LaunchWaitSeconds))
        while ((Get-Date) -lt $cfgDeadline) {
            $cfgDir = Join-Path $Game 'BepInEx\config'
            if (Test-Path -LiteralPath $cfgDir) {
                $cfgHits = @(Get-ChildItem -LiteralPath $cfgDir -File -Filter '*.cfg' -ErrorAction SilentlyContinue | Where-Object {
                        try { (Get-Content -LiteralPath $_.FullName -Raw -Encoding utf8) -match '详细日志' } catch { $false }
                    })
                if ($cfgHits.Count -gt 0) { $cfgFound = $true; break }
            }
            Start-Sleep -Seconds 2
        }
        $runtime.firstLaunchConfigFound = $cfgFound
        $runtime.firstLaunchExitedEarly = $first.HasExited
        Stop-GameProcesses
        Start-Sleep -Seconds 2
        $runtime.detailedLog = Enable-DetailedSpeechLog
    }
    $proc = Start-Process -FilePath $exePath -WorkingDirectory (Split-Path -Parent $exePath) -PassThru
    $runtime.launchCount = [int]$runtime.launchCount + 1
    Start-Sleep -Seconds 8
    if ($AutoKeys -and -not $proc.HasExited) {
        $ws = New-Object -ComObject WScript.Shell
        foreach ($key in ($AutoKeys -split ',')) {
            $null = $ws.AppActivate($proc.Id)
            Start-Sleep -Milliseconds 700
            $ws.SendKeys($key.Trim())
            Start-Sleep -Milliseconds 1200
        }
    }
    $deadline = (Get-Date).AddSeconds([Math]::Max(1, $LaunchWaitSeconds - 8))
    while ((Get-Date) -lt $deadline -and -not $proc.HasExited) { Start-Sleep -Seconds 1 }
    $runtime.launched = $true
    $runtime.pid = $proc.Id
    $runtime.exitedEarly = $proc.HasExited
    $runtime.exitCode = if ($proc.HasExited) { $proc.ExitCode } else { $null }
    $runtime.windowTitle = $proc.MainWindowTitle
    $candidates = @()
    if ($engineId -like 'kirikiri*') {
        # D4（KiriKiri Z）：只采集本次脱敏结构化 JSONL 事件（run/epoch/seq/request），绝不复制旧日志尾部原文。
        if ($SpeechLog) { $candidates += $SpeechLog }
        $candidates += (Join-Path $Workspace "games\$Name\06-verify\kkz-events.jsonl")
        foreach ($c in $candidates) {
            if ($c -and (Test-Path -LiteralPath $c)) {
                $dest = Join-Path $recordDir 'runtime\kkz-events.jsonl'
                New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force | Out-Null
                Copy-Item -LiteralPath $c -Destination $dest -Force
                $runtime.runtimeLog = 'runtime/kkz-events.jsonl'
                $runtime.runtimeLogSource = $c
                $runtime.runtimeLogLines = @(Get-Content -LiteralPath $c).Count
                $runtime.runtimeLogTail = @()
                $runtime.desensitizedOnly = $true
                $evidence['runtimeLog'] = 'runtime/kkz-events.jsonl'
                break
            }
        }
    } else {
        if ($SpeechLog) { $candidates += $SpeechLog }
        $candidates += (Join-Path $Game 'a11y_speech.log')
        $candidates += (Join-Path $Game 'BepInEx\a11y_speech.log')
        $candidates += (Join-Path $Game 'BepInEx\LogOutput.log')
        foreach ($c in $candidates) {
            if ($c -and (Test-Path -LiteralPath $c)) {
                $dest = Join-Path $recordDir 'runtime\runtime.log'
                New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force | Out-Null
                Copy-Item -LiteralPath $c -Destination $dest -Force
                $runtime.runtimeLog = 'runtime/runtime.log'
                $runtime.runtimeLogSource = $c
                $runtime.runtimeLogLines = @(Get-Content -LiteralPath $c).Count
                $runtime.runtimeLogTail = @(Get-Content -LiteralPath $c -Tail 12)
                $evidence['runtimeLog'] = 'runtime/runtime.log'
                break
            }
        }
    }
    # 部分 Ren'Py 构建是启动器：Start-Process 的主进程会退出、真正游戏进程仍在。
    # 结束游戏目录下的所有进程，避免把游戏留在运行状态。
    Stop-GameProcesses
    $verifyArgs = @('verify', '--game', $Game, '--workspace', $Workspace, '--json')
    if (($engineId -like 'renpy*' -or $engineId -like 'kirikiri*') -and $runtime.runtimeLog) {
        $verifyArgs = @('verify', '--game', $Game, '--workspace', $Workspace, '--speech-log', (Join-Path $recordDir $runtime.runtimeLog), '--json')
    }
    $vr = Invoke-Forge $verifyArgs (Join-Path $recordDir 'runtime\verify-runtime.stdout.json')
    Save-Text $vr.Stderr (Join-Path $recordDir 'runtime\verify-runtime.stderr.log')
    $runtime.verifyExitCode = $vr.ExitCode
    $runtime.verify = Get-JsonLine $vr.Stdout
    $evidence['runtimeVerify'] = 'runtime/verify-runtime.stdout.json'
}
Save-Json $runtime (Join-Path $recordDir 'runtime\runtime.json')
$evidence['runtime'] = 'runtime/runtime.json'

# ---- 8. 回滚（可选） ----
# 注意：PowerShell 变量名大小写不敏感，不能把局部结果命名为 $rollback，
# 否则会把参数 [switch]$Rollback 覆盖成 $null，导致回滚永远不执行。
$rollbackInfo = $null
if ($Rollback) {
    $rb = Invoke-Forge @('verify', '--game', $Game, '--workspace', $Workspace, '--rollback', '--json') (Join-Path $recordDir 'rollback\rollback.stdout.json')
    Save-Text $rb.Stderr (Join-Path $recordDir 'rollback\rollback.stderr.log')
    $rollbackHash = Get-TreeManifest $Game
    Save-Json $rollbackHash (Join-Path $recordDir 'rollback\hashes-after-rollback.json')
    $rbDiff = Compare-Manifests $before $rollbackHash
    $rollbackInfo = [pscustomobject]@{ exitCode = $rb.ExitCode; json = (Get-JsonLine $rb.Stdout); diffVsBefore = [pscustomobject]@{ added = $rbDiff.added; removed = $rbDiff.removed; modified = $rbDiff.modified } }
    Save-Json $rollbackInfo (Join-Path $recordDir 'rollback\rollback.json')
    $evidence['rollback'] = 'rollback/rollback.json'
    $evidence['hashesAfterRollback'] = 'rollback/hashes-after-rollback.json'
}

# ---- 9. 证据文件哈希 + 记录 ----
$evidenceFiles = @()
foreach ($rel in @($evidence.Values | ForEach-Object { if ($_ -is [array]) { $_ } else { $_ } })) {
    $full = Join-Path $recordDir $rel
    if (Test-Path -LiteralPath $full) {
        $evidenceFiles += [pscustomobject]@{ file = $rel; sha256 = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToLowerInvariant(); size = (Get-Item -LiteralPath $full).Length }
    }
}
$engine = if ($detectJson -and $detectJson.data) { $detectJson.data } else { $null }
$stages = if ($auto -and $auto.data) { $auto.data.stages } else { @() }
$summary = [pscustomobject]@{
    schemaVersion  = 1
    name           = $Name
    recordDir      = $recordDir
    generatedAt    = (Get-Date).ToString('o')
    game           = $envInfo
    detection      = $engine
    autoStatus     = if ($auto) { $auto.data.status } else { $null }
    autoExitCode   = if ($autoResult) { $autoResult.ExitCode } else { $null }
    stages         = $stages
    transactionId  = if ($auto) { $auto.data.installTransactionId } else { $null }
    hashDiff       = $diffInfo
    runtime        = $runtime
    rollback       = $rollbackInfo
    evidenceLevel  = 'real_game_automated'
    humanAcceptance = 'PENDING'
    evidenceFiles  = $evidenceFiles
}
Save-Json $summary (Join-Path $recordDir 'record.json')

$stageRows = ($stages | ForEach-Object { "| $($_.stage) | $($_.status) | $($_.attempts) | $($_.summary -replace '\|','\|') |" }) -join "`n"
$md = @"
# 真实游戏验收记录 — $Name

- 记录目录：``$recordDir``
- 生成时间：$($summary.generatedAt)
- 游戏：``$Game``
- 引擎检测：$($engine.family) $($engine.version) $($engine.bitness) 位（置信度 $($engine.confidence)）
- auto 状态：$($summary.autoStatus)（退出码 $($summary.autoExitCode)）
- 安装事务：$($summary.transactionId)
- 证据等级：**真实游戏 + 自动化检查/运行日志**（real_game_automated）
- 人工读屏验收：**PENDING（本脚本不代签）**

## 1. 安装前后差异

- 新增 $($diffInfo.addedCount)、修改 $($diffInfo.modifiedCount)、删除 $($diffInfo.removedCount)
- 明细见 ``hashes/diff.json``；安装前 ``hashes/before.json``；安装后 ``hashes/after.json``。

## 2. 流水线阶段

| 阶段 | 状态 | 尝试 | 摘要 |
|---|---|---|---|
$stageRows

## 3. 运行期

- 启动：$($runtime.launched)；提前退出：$($runtime.exitedEarly)；退出码：$($runtime.exitCode)
- 运行期日志：$($runtime.runtimeLog)；行数：$($runtime.runtimeLogLines)
- 运行期 verify 退出码：$($runtime.verifyExitCode)
- 日志尾部：
``````
$($runtime.runtimeLogTail -join "`n")
``````

## 4. 回滚

$(if ($rollbackInfo) { "- 退出码：$($rollbackInfo.exitCode)；相对安装前：新增 $($rollbackInfo.diffVsBefore.added.Count)、修改 $($rollbackInfo.diffVsBefore.modified.Count)、删除 $($rollbackInfo.diffVsBefore.removed.Count)" } else { "- 未执行（加 -Rollback）" })

## 5. 人工读屏验收（必须人工填写）

| 项目 | 结果 | 备注 |
|---|---|---|
| 启动后能听到主菜单/首句 | PENDING | |
| 3 句正文朗读 | PENDING | |
| 1 个选项朗读与选择 | PENDING | |
| 语音中断/重复/延迟 | PENDING | |
| 回滚后原版可启动 | PENDING | |

## 6. 证据文件

| 文件 | SHA-256 | 字节 |
|---|---|---|
$((($evidenceFiles | ForEach-Object { "| $($_.file) | $($_.sha256) | $($_.size) |" }) -join "`n"))
"@
Save-Text $md (Join-Path $recordDir 'record.md')

Write-Host "RECORD=$recordDir"
Write-Host "STATUS=$($summary.autoStatus) EXIT=$($summary.autoExitCode) HASH_ADDED=$($diffInfo.addedCount) HASH_MODIFIED=$($diffInfo.modifiedCount)"
Write-Host "RUNTIME_VERIFY=$($runtime.verifyExitCode) RUNTIME_LOG_LINES=$($runtime.runtimeLogLines)"



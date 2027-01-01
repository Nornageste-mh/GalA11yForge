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
# 只读检查：源码压缩包也能运行 Markdown 与解决方案检查。
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $env:GALA11Y_SCRIPT_ROOT
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$problems = [Collections.Generic.List[string]]::new()

function Test-TableWidths([string]$name, [string]$content) {
    $columns = 0
    $number = 0
    $inCode = $false
    foreach ($line in $content -split '\r?\n') {
        $number++
        if ($line -match '^\s*```') { $inCode = !$inCode }
        if ($inCode -or $line -notmatch '^\s*\|.*\|\s*$') {
            $columns = 0
            continue
        }
        # Markdown 表格在代码跨度中也需要转义竖线。
        $count = [regex]::Matches($line, '(?<!\\)\|').Count - 1
        if ($columns -eq 0) { $columns = $count }
        if ($columns -ne $count) {
            $problems.Add("${name}:${number} 表格应有 $columns 列，实际 $count 列；检查未转义的 |。")
        }
    }
}

$markdown = @(
    Get-ChildItem -LiteralPath $repo -File -Filter '*.md'
    foreach ($dir in 'src', 'tests', 'docs', 'tools') {
        Get-ChildItem -LiteralPath (Join-Path $repo $dir) -Recurse -File -Filter '*.md' |
            Where-Object { $_.FullName -notmatch '[/\\](bin|obj|TestResults)[/\\]' }
    }
)
foreach ($file in $markdown) {
    $name = [IO.Path]::GetRelativePath($repo, $file.FullName)
    $content = $utf8.GetString([IO.File]::ReadAllBytes($file.FullName))
    $control = [regex]::Match($content, '[\x00-\x08\x0B\x0C\x0E-\x1F]|\r(?!\n)')
    if ($control.Success) {
        $line = ($content.Substring(0, $control.Index) -split '\n').Count
        $problems.Add((' {0}:{1} 含控制字符 U+{2:X4}' -f $name, $line, [int][char]$control.Value))
    }
    if ($file.DirectoryName -eq $repo) { Test-TableWidths $name $content }
}

# 正式工程只取 src/Forge.* 和 tests/Forge.* 第一级，排除实验和 golden 工程。
$sln = Join-Path $repo 'src/GalA11yForge.sln'
$members = [regex]::Matches([IO.File]::ReadAllText($sln), '(?m)^Project\(.+? = ".+?", "([^"]+\.csproj)"') |
    ForEach-Object { [IO.Path]::GetFullPath($_.Groups[1].Value, (Split-Path -Parent $sln)) }
$projects = foreach ($dir in 'src', 'tests') {
    foreach ($folder in Get-ChildItem -LiteralPath (Join-Path $repo $dir) -Directory -Filter 'Forge.*') {
        (Get-ChildItem -LiteralPath $folder.FullName -File -Filter '*.csproj').FullName
    }
}
foreach ($diff in Compare-Object $projects $members) {
    $problems.Add("工程和解决方案不一致：$($diff.InputObject)")
}

# .gitignore 不会让已跟踪文件消失；即使被强制添加也要阻止重新入库。
if (Test-Path -LiteralPath (Join-Path $repo '.git')) {
    $ignored = git -C $repo ls-files --cached --ignored --exclude-per-directory=.gitignore -- tools src/experiments
    if ($LASTEXITCODE -ne 0) { throw '无法检查 tools 的 Git 索引。' }
    foreach ($path in $ignored) { $problems.Add("存在不应跟踪的工具或实验产物：$path") }
}
if ($problems.Count) { throw ($problems -join [Environment]::NewLine) }
Write-Host "检查通过：$($markdown.Count) 份 Markdown，$($projects.Count) 个正式工程。"

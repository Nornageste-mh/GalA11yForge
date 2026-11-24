# Gal 无障碍辅助 Demo 快速生成工具（GalA11y Demo） 发布打包脚本
#
# 用法：
#   pwsh -File tools\release.ps1 -Version 0.2.87.0
#   pwsh -File tools\release.ps1 -Version 0.2.87.0 -SkipTests        # 已知测试全绿时可跳过
#   pwsh -File tools\release.ps1 -Version 0.2.86.0 -OutRoot C:\tmp\dryrun -AllowOverwrite   # 干跑，不碰 releases/
#
# 产物（releases/v<短版本>/）：
#   app/forge.exe                     CLI（自包含、单文件，PE 版本 = -Version）
#   app/Fingerprints/engine-fingerprints.json
#   app/bepinex*/                     BepInEx 官方离线包 + LGPL 许可证/声明（本机有才打）
#   gui/Forge.Gui.exe                 WinForms 读屏界面（自包含、单文件，PE 版本 = -Version）
#   Framework/                        语音桥源码（随包；干净机 generate 不再报 E_DEPENDENCY_MISSING）
#   GalA11yForge-v<短版本>-win-x64.zip  整包（app/ + gui/ + Framework/ + 校验和，目录结构完整）
#   SHA256SUMS.txt / SHA256SUMS.all.txt / <zip>.sha256
#
# 关键约束（T12 / 0.2.87 F6）：
#   1. Framework 是 Unity Mono generate 的硬依赖；找不到源就硬失败，不静默跳过。
#      来源顺序：-FrameworkDir → 环境变量 GALA11Y_FRAMEWORK_DIR → <仓库上级>\Framework
#                → <仓库根>\Framework → D:\DSHWorkBase\Framework（只读复制，绝不写 D 盘）。
#   2. 版本号参数化：构建时传 Version/FileVersion/AssemblyVersion/InformationalVersion，
#      发版前断言 forge.exe/Forge.Gui.exe 的 FileVersion 与 ProductVersion 均等于期望版本。
#   3. 整包 zip 是给用户的正式分发物：GitHub Release 的资产是扁平文件名，会丢掉
#      app\ gui\ Framework\ 目录结构；上传时以 zip 为主，散文件仅作单独下载备选。
#   4. PII 不入库：脚本与 tools/mail 不再内置个人邮箱/手机号；通知地址用 -NotifyTo 传入。
#   5. 发布后自检：把 zip 解包到临时目录，校验目录结构、Framework 文件、--version 输出、
#      两份 SHA256 清单逐文件复算，全部通过才打印 PASS。
#
# 注意：脚本只写 releases/（或 -OutRoot 指定的目录），不碰游戏目录、不碰 src 源码。

param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+(\.\d+)?$')]
    [string]$Version,

    [switch]$SkipTests,

    [switch]$AllowOverwrite,

    # 可选：显式指定 Framework 源目录（测试/离线打包用；优先级最高）。
    [string]$FrameworkDir = '',

    # 可选：输出根目录（干跑/局部测试用，避免覆盖正式 releases/）。
    [string]$OutRoot = '',

    # 可选：发版后通知的收件地址（不传则提示走 README 反馈渠道，不内置任何邮箱）。
    [string]$NotifyTo = ''
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$dotnet = 'D:\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }

# 目标版本统一为四段（0.2.87 -> 0.2.87.0）；目录沿用历史三段命名（releases/v0.2.87）。
$version4 = if (($Version -split '\.').Count -eq 3) { "$Version.0" } else { $Version }
$short = ($Version -split '\.')[0..2] -join '.'
if ($OutRoot) {
    $outRoot = if ([System.IO.Path]::IsPathRooted($OutRoot)) {
        [System.IO.Path]::GetFullPath($OutRoot)
    } else {
        [System.IO.Path]::GetFullPath((Join-Path (Get-Location).Path $OutRoot))
    }
} else {
    $outRoot = Join-Path $repo (Join-Path 'releases' "v$short")
}

function Write-Step([string]$number, [string]$text) {
    Write-Host "[$number/8] $text" -ForegroundColor Cyan
}

function Test-FrameworkCandidate([string]$path) {
    if (-not $path) { return $false }
    return ((Test-Path (Join-Path $path 'platform\Speech.cs')) -and
            (Test-Path (Join-Path $path 'contract\A11yHost.cs')))
}

function Resolve-FrameworkSource {
    # 1) 显式参数最优先；显式指定但不可用时立即失败，不静默回退（防止打错目录却误用别的 Framework）。
    if ($FrameworkDir) {
        if (Test-FrameworkCandidate $FrameworkDir) { return (Resolve-Path -LiteralPath $FrameworkDir).Path }
        throw "显式指定的 -FrameworkDir 不可用（要求含 platform\Speech.cs 与 contract\A11yHost.cs）：$FrameworkDir"
    }

    # 2) 环境变量；不可用时警告后继续试后备来源（环境变量可能来自旧会话）。
    if ($env:GALA11Y_FRAMEWORK_DIR) {
        if (Test-FrameworkCandidate $env:GALA11Y_FRAMEWORK_DIR) {
            return (Resolve-Path -LiteralPath $env:GALA11Y_FRAMEWORK_DIR).Path
        }
        Write-Warning "环境变量 GALA11Y_FRAMEWORK_DIR 指向的目录不可用：$($env:GALA11Y_FRAMEWORK_DIR)；继续尝试后备来源。"
    }

    # 3) 仓库上级 Framework → 4) 仓库根 Framework → 5) D:\DSHWorkBase\Framework（只读复制，不写 D 盘）。
    $candidates = @(
        (Join-Path (Split-Path $repo -Parent) 'Framework'),
        (Join-Path $repo 'Framework'),
        'D:\DSHWorkBase\Framework'
    )
    foreach ($candidate in $candidates) {
        if (Test-FrameworkCandidate $candidate) { return (Resolve-Path -LiteralPath $candidate).Path }
    }

    $tried = ($candidates | Where-Object { $_ } | ForEach-Object { "  - $_" }) -join [Environment]::NewLine
    throw @"
找不到可用的 Framework 目录（要求含 platform\Speech.cs 与 contract\A11yHost.cs）。已尝试：
$tried

修复办法（任选其一）：
  1. 设置环境变量 GALA11Y_FRAMEWORK_DIR 指向 Framework 目录；
  2. 用 -FrameworkDir <路径> 显式指定；
  3. 把 Framework 放到 <仓库上级>\Framework（例如 D:\DSHWorkBase\Framework 的镜像）。
注意：发布包必须自带 Framework，否则干净机器上 Unity Mono generate 会报 E_DEPENDENCY_MISSING。
"@
}

# ---------------------------------------------------------------------------
Write-Step '1' '检查版本常量...'
$forgeInfo = Join-Path $repo 'src\Forge.Core\ForgeInfo.cs'
$infoText = Get-Content $forgeInfo -Raw -Encoding UTF8
if ($infoText -notmatch "Version\s*=\s*`"$([regex]::Escape($version4))`"") {
    Write-Warning "src\Forge.Core\ForgeInfo.cs 里没有找到 Version = `"$version4`"。"
    Write-Warning "请先把版本常量改成 $version4 并重生成 golden（FORGE_UPDATE_GOLDEN=1）。"
    if (-not $AllowOverwrite) { throw '版本常量未就绪；确认要继续请加 -AllowOverwrite。' }
}

Write-Step '2' '定位 Framework 源（随包硬依赖；找不到直接失败）...'
$frameworkSrc = Resolve-FrameworkSource
$frameworkFileCount = (Get-ChildItem -LiteralPath $frameworkSrc -Recurse -File -Force | Where-Object { $_.FullName -notmatch '\\\.git\\' }).Count
Write-Host "  Framework 源：$frameworkSrc（$frameworkFileCount 个文件）"

if (-not $SkipTests) {
    Write-Step '3' '跑全量测试（少则几十秒，多则几分钟）...'
    & $dotnet test (Join-Path $repo 'src\GalA11yForge.sln') -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "全量测试失败（exit $LASTEXITCODE），停止打包。" }
} else {
    Write-Step '3' '已跳过测试（-SkipTests）。'
}

# ---------------------------------------------------------------------------
Write-Step '4' '发布 CLI + 复制 Framework/BepInEx...'
# README 与 tools\ 清单不是构建产物：README 由发版流程维护、tools\ 由 tools-manifest.json 手工放进包。
# 覆盖旧发布目录前先备份、建好新目录后自动恢复，避免重跑 release.ps1 把这两样静默清掉。
$preservedNames = @()
$preserveRoot = $null
if (Test-Path $outRoot) {
    if (-not $AllowOverwrite) { throw "$outRoot 已存在；确认要覆盖请加 -AllowOverwrite。" }
    $preserveRoot = Join-Path $env:TEMP ("gala11yforge-preserve-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $preserveRoot -Force | Out-Null
    foreach ($name in @('README.md', 'tools')) {
        $candidate = Join-Path $outRoot $name
        if (Test-Path -LiteralPath $candidate) {
            Copy-Item -LiteralPath $candidate -Destination $preserveRoot -Recurse -Force
            $preservedNames += $name
        }
    }
    Remove-Item -LiteralPath $outRoot -Recurse -Force
}
New-Item -ItemType Directory -Path $outRoot -Force | Out-Null
if ($preservedNames.Count -gt 0) {
    foreach ($name in $preservedNames) {
        Copy-Item -LiteralPath (Join-Path $preserveRoot $name) -Destination $outRoot -Recurse -Force
    }
    Write-Host "  已从旧发布目录恢复：$($preservedNames -join '、')（避免重打包丢 README/tools 清单）"
}
if ($null -ne $preserveRoot) {
    Remove-Item -LiteralPath $preserveRoot -Recurse -Force -ErrorAction SilentlyContinue
}

$appDir = Join-Path $outRoot 'app'
New-Item -ItemType Directory -Path $appDir -Force | Out-Null
# Version 属性由 src\Directory.Build.props 映射到 FileVersion/AssemblyVersion/InformationalVersion。
& $dotnet publish (Join-Path $repo 'src\Forge.Cli\Forge.Cli.csproj') -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
    -p:Version=$version4 -p:IncludeSourceRevisionInInformationalVersion=false `
    -o $appDir --nologo
if ($LASTEXITCODE -ne 0) { throw "CLI 发布失败（exit $LASTEXITCODE）。" }

# Framework 随包：解包后 Framework\ 与 app\、gui\ 同级。
# UnityMonoGenerator.ResolveFrameworkDirectory 会从 exe 目录向上搜索，app\forge.exe 与
# gui\Forge.Gui.exe 都会在第一层父目录命中 outRoot\Framework（T12 证据见
# docs/iteration/evidence/release-fix/framework-chain.log）。
$frameworkDst = Join-Path $outRoot 'Framework'
New-Item -ItemType Directory -Path $frameworkDst -Force | Out-Null
Get-ChildItem -LiteralPath $frameworkSrc -Force | Where-Object { $_.Name -ne '.git' } |
    Copy-Item -Destination $frameworkDst -Recurse -Force
foreach ($required in @('platform\Speech.cs', 'contract\A11yHost.cs')) {
    if (-not (Test-Path (Join-Path $frameworkDst $required))) {
        throw "Framework 复制后缺少 $required；发布包不可用。"
    }
}
foreach ($recommended in @('LICENSE', 'README.md')) {
    if (-not (Test-Path (Join-Path $frameworkDst $recommended))) {
        Write-Warning "Framework 源缺少 $recommended（建议补齐；当前仍继续打包）。"
    }
}
if (-not (Get-ChildItem -LiteralPath $frameworkDst -Filter 'NOTICE*' -ErrorAction SilentlyContinue)) {
    Write-Warning "Framework 源缺少 NOTICE 文件（建议补齐；当前仍继续打包）。"
}

# 指纹库：Build 时由 Forge.Detection 复制到输出；这里兜底再放一份。
$fingerprints = Join-Path $appDir 'Fingerprints\engine-fingerprints.json'
if (-not (Test-Path $fingerprints)) {
    $src = Join-Path $repo 'src\Forge.Detection\Fingerprints\engine-fingerprints.json'
    if (-not (Test-Path $src)) { throw "找不到指纹库：$src" }
    New-Item -ItemType Directory -Path (Split-Path -Parent $fingerprints) -Force | Out-Null
    Copy-Item $src $fingerprints
}

# 随包 BepInEx 离线包（官方原样 zip + LGPL 许可证 + 第三方声明）。
# 公开克隆里 zip 被 .gitignore 排除；本机准备发布包时必须存在，否则发布包会缺离线包。
$bepinexSrc = Join-Path $repo 'tools\bepinex'
if (Test-Path $bepinexSrc) {
    $bepinexDst = Join-Path $appDir 'bepinex'
    New-Item -ItemType Directory -Path $bepinexDst -Force | Out-Null
    Copy-Item (Join-Path $bepinexSrc '*') $bepinexDst -Recurse -Force
    if (-not (Test-Path (Join-Path $bepinexDst '*.zip'))) {
        Write-Warning "tools\bepinex 下没有 zip；发布包将缺 BepInEx 5 离线包（用户需 --bepinex 指定）。"
    }
} else {
    Write-Warning "未找到 $bepinexSrc；发布包将不带 BepInEx 离线包（用户需 --bepinex 指定）。"
}

# IL2CPP 用的 BepInEx 6 离线包（官方原样 zip + LGPL 许可证 + 版本说明）。
$bepinex6Src = Join-Path $repo 'tools\bepinex6'
if (Test-Path $bepinex6Src) {
    $bepinex6Dst = Join-Path $appDir 'bepinex6'
    New-Item -ItemType Directory -Path $bepinex6Dst -Force | Out-Null
    Copy-Item (Join-Path $bepinex6Src '*') $bepinex6Dst -Recurse -Force
    if (-not (Test-Path (Join-Path $bepinex6Dst '*.zip'))) {
        Write-Warning "tools\bepinex6 下没有 zip；发布包将缺 BepInEx 6 离线包（用户需 --bepinex 指定）。"
    }
} else {
    Write-Warning "未找到 $bepinex6Src；发布包将不带 BepInEx 6 离线包（用户需 --bepinex 指定）。"
}

# ---------------------------------------------------------------------------
Write-Step '5' '发布 GUI...'
$guiDir = Join-Path $outRoot 'gui'
New-Item -ItemType Directory -Path $guiDir -Force | Out-Null
& $dotnet publish (Join-Path $repo 'src\Forge.Gui\Forge.Gui.csproj') -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
    -p:Version=$version4 -p:IncludeSourceRevisionInInformationalVersion=false `
    -o $guiDir --nologo
if ($LASTEXITCODE -ne 0) { throw "GUI 发布失败（exit $LASTEXITCODE）。" }

# ---------------------------------------------------------------------------
Write-Step '6' '断言 PE 版本并计算校验和...'
$exe = Join-Path $appDir 'forge.exe'
$guiExe = Join-Path $guiDir 'Forge.Gui.exe'
foreach ($pair in @(@($exe, 'app\forge.exe'), @($guiExe, 'gui\Forge.Gui.exe'))) {
    $path = $pair[0]
    $label = $pair[1]
    if (-not (Test-Path $path)) { throw "缺少发布文件：$path" }
    $info = (Get-Item -LiteralPath $path).VersionInfo
    if ($info.FileVersion.Trim() -ne $version4) {
        throw "$label 的 FileVersion=$($info.FileVersion.Trim())，期望 $version4。请检查 src\Directory.Build.props 与 -p:Version 传递。"
    }
    if (-not $info.ProductVersion.Trim().StartsWith($version4, [System.StringComparison]::Ordinal)) {
        throw "$label 的 ProductVersion=$($info.ProductVersion.Trim())，期望以 $version4 开头。"
    }
    Write-Host "  $label  FileVersion=$($info.FileVersion.Trim())  ProductVersion=$($info.ProductVersion.Trim())"
}

$sumPath = Join-Path $outRoot 'SHA256SUMS.txt'
$lines = @()
foreach ($relative in @('app\forge.exe', 'app\Fingerprints\engine-fingerprints.json', 'gui\Forge.Gui.exe')) {
    $file = Join-Path $outRoot $relative
    if (-not (Test-Path $file)) { throw "缺少发布文件：$file" }
    $hash = (Get-FileHash $file -Algorithm SHA256).Hash
    $lines += "$hash  $($relative.Replace('\', '/'))"
}
$bepinexZip = Join-Path $outRoot 'app\bepinex\BepInEx_win_x64_5.4.23.5.zip'
if (Test-Path $bepinexZip) {
    $hash = (Get-FileHash $bepinexZip -Algorithm SHA256).Hash
    $lines += "$hash  app/bepinex/BepInEx_win_x64_5.4.23.5.zip"
}
$bepinex6Zip = Join-Path $outRoot 'app\bepinex6\BepInEx_win_x64_6.0.0-be.788.zip'
if (Test-Path $bepinex6Zip) {
    $hash = (Get-FileHash $bepinex6Zip -Algorithm SHA256).Hash
    $lines += "$hash  app/bepinex6/BepInEx_win_x64_6.0.0-be.788.zip"
}
Set-Content -Path $sumPath -Value ($lines -join "`r`n") -Encoding UTF8
$lines | ForEach-Object { Write-Host "  $_" }

# 全文件清单：覆盖发布目录里每一个文件（含 Framework），供逐字节核对。
$allLines = @()
$allFiles = Get-ChildItem -Path $outRoot -Recurse -File |
    Where-Object { $_.Name -notin @('SHA256SUMS.txt', 'SHA256SUMS.all.txt') } |
    Sort-Object FullName
foreach ($file in $allFiles) {
    $relative = $file.FullName.Substring($outRoot.Length).TrimStart('\').Replace('\', '/')
    $hash = (Get-FileHash $file.FullName -Algorithm SHA256).Hash
    $allLines += "$hash  $relative"
}
Set-Content -Path (Join-Path $outRoot 'SHA256SUMS.all.txt') -Value ($allLines -join "`r`n") -Encoding UTF8
Write-Host "  全文件清单：SHA256SUMS.all.txt（$($allFiles.Count) 个文件，含 Framework）"

# ---------------------------------------------------------------------------
Write-Step '7' '打成整包 zip（保留 app/ gui/ Framework/ 目录结构）...'
$zipName = "GalA11yForge-v$short-win-x64.zip"
$zipPath = Join-Path $outRoot $zipName
$staging = Join-Path $env:TEMP ("gala11yforge-zip-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging -Force | Out-Null
try {
    Get-ChildItem -Path $outRoot -Force |
        Where-Object { $_.Name -notmatch '\.zip(\.sha256)?$' } |
        Copy-Item -Destination $staging -Recurse -Force
    Compress-Archive -Path (Join-Path $staging '*') -DestinationPath $zipPath -CompressionLevel Optimal -Force
} finally {
    Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
}
if (-not (Test-Path $zipPath)) { throw "zip 未生成：$zipPath" }
$zipHash = (Get-FileHash $zipPath -Algorithm SHA256).Hash
Set-Content -Path "$zipPath.sha256" -Value "$zipHash  $zipName" -Encoding UTF8
Write-Host "  整包：$zipPath（$([math]::Round((Get-Item $zipPath).Length / 1MB, 1)) MB）"
Write-Host "  SHA256：$zipHash"

# ---------------------------------------------------------------------------
Write-Step '8' '发布后自检（解包 → 版本/Framework/清单复算）...'
$checkDir = Join-Path $env:TEMP ("gala11yforge-check-" + [guid]::NewGuid().ToString('N'))
$oldFrameworkEnv = $env:GALA11Y_FRAMEWORK_DIR
$oldLocation = Get-Location
try {
    Expand-Archive -LiteralPath $zipPath -DestinationPath $checkDir -Force

    foreach ($required in @(
            'app\forge.exe',
            'gui\Forge.Gui.exe',
            'app\Fingerprints\engine-fingerprints.json',
            'Framework\platform\Speech.cs',
            'Framework\contract\A11yHost.cs',
            'SHA256SUMS.txt',
            'SHA256SUMS.all.txt')) {
        if (-not (Test-Path (Join-Path $checkDir $required))) {
            throw "自检失败：zip 内缺少 $required"
        }
    }

    # 清掉环境变量，改用 zip 内 Framework；工作目录切到临时目录，排除"当前目录恰好有 Framework"的假阳性。
    Remove-Item Env:GALA11Y_FRAMEWORK_DIR -ErrorAction SilentlyContinue
    Set-Location $env:TEMP
    $versionOutput = (& (Join-Path $checkDir 'app\forge.exe') --version 2>&1 | Out-String).Trim()
    $versionExit = $LASTEXITCODE
    Set-Location $oldLocation
    Write-Host "  forge --version => $versionOutput"
    if ($versionExit -ne 0) { throw "自检失败：forge --version 退出码 $versionExit" }
    if ($versionOutput -notmatch [regex]::Escape($version4)) {
        throw "自检失败：--version 输出不含 $version4（ForgeInfo 与发布版本不一致？）"
    }

    foreach ($manifestName in @('SHA256SUMS.txt', 'SHA256SUMS.all.txt')) {
        $manifestPath = Join-Path $checkDir $manifestName
        $checked = 0
        $missing = 0
        $bad = 0
        foreach ($line in Get-Content -LiteralPath $manifestPath) {
            if ($line -notmatch '^([0-9a-fA-F]{64})\s{2}(.+)$') { continue }
            $expectedHash = $Matches[1]
            $relative = $Matches[2].Trim()
            $file = Join-Path $checkDir ($relative.Replace('/', '\'))
            if (-not (Test-Path $file)) { $missing++; Write-Warning "  清单缺文件：$relative"; continue }
            $actual = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
            if ($actual -ne $expectedHash) { $bad++; Write-Warning "  哈希不一致：$relative" }
            $checked++
        }
        if ($checked -eq 0) { throw "自检失败：$manifestName 没有可校验条目" }
        if ($missing -gt 0 -or $bad -gt 0) { throw "自检失败：$manifestName 缺文件 $missing 个、哈希不符 $bad 个" }
        Write-Host "  $manifestName 校验通过（$checked 个文件）"
    }

    Write-Host '  Framework 布局：Framework\ 与 app\、gui\ 同级；无论从 app\forge.exe 还是 gui\Forge.Gui.exe 向上搜索，第一层父目录即命中。'
    Write-Host ''
    Write-Host "PASS：发布包自检通过（版本 $version4，Framework $frameworkFileCount 个文件，zip SHA256 $zipHash）" -ForegroundColor Green
} finally {
    Set-Location $oldLocation
    if ($null -ne $oldFrameworkEnv) { $env:GALA11Y_FRAMEWORK_DIR = $oldFrameworkEnv }
    Remove-Item -LiteralPath $checkDir -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host "完成：$outRoot" -ForegroundColor Green
Write-Host "产物：$zipName（整包，含 app/、gui/、Framework/、SHA256SUMS*.txt）"
Write-Host "下一步（手动）："
Write-Host "  1. releases/v$short/README.md 已在重跑时自动保留；如要更新内容，改完用 tools\repack 或重跑本脚本（-AllowOverwrite）。"
Write-Host "     tools\tools-manifest.json 同样会被自动保留，不需要每次手工复制。"
Write-Host "  2. 更新 docs/20 发布说明、docs/12/19 测试数、docs/18 使用指南"
Write-Host "  3. 用真实游戏跑一次发布版 detect/analyze（确认 Fingerprints 在包内可用）"
if ($NotifyTo) {
    Write-Host "  4. 通知用户：$NotifyTo（本版要点、已验证/未验证、下一步）"
} else {
    Write-Host "  4. 通知用户：地址见 README 反馈渠道（也可用 -NotifyTo 指定，不内置任何个人邮箱）"
}

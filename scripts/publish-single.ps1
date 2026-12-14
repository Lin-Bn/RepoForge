#Requires -Version 7.0
<#
.SYNOPSIS
    生成 RepoForge 的单文件自包含 EXE（win-x64）。

.DESCRIPTION
    与 scripts/publish.ps1 的目录形态 ZIP 不同，本脚本使用 .NET Single File：
      * PublishSingleFile=true
      * IncludeNativeLibrariesForSelfExtract=true（WPF 原生 DLL 也进 EXE）
      * EnableCompressionInSingleFile=true（减小体积）
    最终 staging 目录必须只剩一个 RepoForge.exe；若仍出现 .dll/.json，脚本失败，
    而不是悄悄产出一个"看起来单文件、实际旁边还有依赖"的包。

    单文件 EXE 的取舍：
      * 首次启动会把原生库解压到临时目录，启动比目录版慢（本机约 1.1s vs 0.9s）；
      * 体积约 75MB，杀毒/SmartScreen 对单文件更敏感；
      * 外部插件仍放在 EXE 同目录的 plugins\ 下（宿主按 BaseDirectory 扫描）；
      * 文档（readme/CHANGELOG/LICENSE/Docs）不塞进 EXE，发布页需要单独提供。

.EXAMPLE
    pwsh -NoProfile -File scripts/publish-single.ps1
    pwsh -NoProfile -File scripts/publish-single.ps1 -Version 1.0.0
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string]$Runtime = 'win-x64',
    [string]$Output = 'artifacts',
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [switch]$SkipSign
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Read-VersionFromProps {
    param([string]$Path)
    [xml]$xml = Get-Content -LiteralPath $Path -Raw
    $node = $xml.SelectSingleNode('//Version')
    if ($null -eq $node -or [string]::IsNullOrWhiteSpace($node.InnerText)) {
        throw "Directory.Build.props 中找不到 <Version>：$Path"
    }
    return $node.InnerText.Trim()
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$csproj = Join-Path $repoRoot 'RepoForge\RepoForge.csproj'
$props = Join-Path $repoRoot 'Directory.Build.props'
if (-not (Test-Path -LiteralPath $csproj)) { throw "找不到 $csproj" }

if ([string]::IsNullOrWhiteSpace($Version)) {
    if (-not (Test-Path -LiteralPath $props)) { throw "找不到 $props" }
    $Version = Read-VersionFromProps -Path $props
}
if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+([-.][0-9A-Za-z][0-9A-Za-z.-]*)?$') {
    throw "版本号格式不合法：'$Version'"
}
if ($Runtime -notmatch '^win-[A-Za-z0-9]+$') {
    throw "Runtime 不合法：'$Runtime'"
}

$outputDir = if ([IO.Path]::IsPathRooted($Output)) { $Output } else { Join-Path $repoRoot $Output }
$staging = Join-Path $outputDir 'single'
$exeName = "RepoForge-$Version-$Runtime-single.exe"
$exePath = Join-Path $outputDir $exeName
$sumsPath = Join-Path $outputDir 'SHA256SUMS-single.txt'

try {
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
    if (Test-Path -LiteralPath $exePath) { Remove-Item -LiteralPath $exePath -Force }
    if (Test-Path -LiteralPath $sumsPath) { Remove-Item -LiteralPath $sumsPath -Force }
    New-Item -ItemType Directory -Path $staging -Force | Out-Null

    $publishArgs = @(
        'publish', $csproj,
        '-c', $Configuration,
        '-r', $Runtime,
        '--self-contained', 'true',
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true',
        '-p:DebugType=None',
        '-p:DebugSymbols=false',
        '--nologo',
        '-o', $staging
    )
    Write-Host ("dotnet {0}" -f ($publishArgs -join ' '))
    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败（退出码 $LASTEXITCODE）。" }

    $files = @(Get-ChildItem -LiteralPath $staging -File)
    $unexpected = @($files | Where-Object Name -ne 'RepoForge.exe')
    if ($unexpected.Count -gt 0) {
        $names = ($unexpected | ForEach-Object Name) -join '、'
        throw "单文件发布后仍有额外文件：$names。原生库未完全打包，拒绝产出假单文件。"
    }
    $builtExe = Join-Path $staging 'RepoForge.exe'
    if (-not (Test-Path -LiteralPath $builtExe -PathType Leaf)) {
        throw "单文件发布没有生成 RepoForge.exe。"
    }

    if (-not $SkipSign -and -not [string]::IsNullOrWhiteSpace($env:REPOFORGE_SIGN_CERT_BASE64)) {
        $sign = Join-Path $PSScriptRoot 'sign.ps1'
        if (-not (Test-Path -LiteralPath $sign)) { throw "找不到签名脚本：$sign" }
        Write-Host '签名：签名单文件 EXE（压缩前无外层 ZIP，签名直接作用于最终文件）。'
        & $sign -Path $builtExe
        if ($LASTEXITCODE -ne 0) { throw "代码签名失败（退出码 $LASTEXITCODE）。" }
    }
    else {
        Write-Host '签名：未配置证书，输出未签名单文件 EXE。'
    }

    Copy-Item -LiteralPath $builtExe -Destination $exePath -Force
    $hash = (Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $exeName" | Set-Content -LiteralPath $sumsPath -Encoding ascii

    $size = (Get-Item -LiteralPath $exePath).Length
    Write-Host ''
    Write-Host '========== 单文件 EXE 已生成 =========='
    Write-Host "版本 : $Version"
    Write-Host "文件 : $exePath"
    Write-Host ("大小 : {0:N0} 字节（{1:N2} MB）" -f $size, ($size / 1MB))
    Write-Host "SHA  : $hash"
    Write-Host "校验 : $sumsPath"
    Write-Host '提示 : 单文件首次启动需解压原生库，启动略慢；外部插件放 EXE 同目录 plugins\。'
}
catch {
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $exePath) { Remove-Item -LiteralPath $exePath -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $sumsPath) { Remove-Item -LiteralPath $sumsPath -Force -ErrorAction SilentlyContinue }
    throw
}

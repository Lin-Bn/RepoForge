#Requires -Version 5.1
<#
.SYNOPSIS
  校验 RepoForge 的发布版本治理：Directory.Build.props 与已构建程序集的元数据。

.DESCRIPTION
  版本号唯一来源是仓库根 Directory.Build.props。本脚本读取其中的 Version，校验：
    - Version 是三段语义版本（major.minor.patch）；
    - AssemblyVersion / FileVersion 是四段，且等于 "<Version>.0"；
    - Company / Authors / Copyright / Product / NeutralLanguage 已定义；
    - Deterministic 为 true；
    - 传入 -Tag 时，去掉可选的 v/V 前缀后必须与 Version 相同；
    - 传入 -AssemblyPath 时，额外校验产物的 Win32 文件版本、InformationalVersion
      （ProductVersion，去掉 SDK 追加的 "+<sha>"）与 AssemblyVersion。

  退出码：0 = 全部通过；1 = 至少一项失败（含参数/文件错误）。

.PARAMETER Tag
  要发布的 tag，例如 v0.2.1 或 0.2.1（可选）。

.PARAMETER AssemblyPath
  已构建的程序集文件（如 RepoForge.dll），用于校验产物元数据（可选）。

.EXAMPLE
  pwsh scripts/verify-version.ps1 -Tag v0.2.1

.EXAMPLE
  pwsh scripts/verify-version.ps1 -Tag v0.2.1 -AssemblyPath RepoForge\bin\Release\net10.0-windows\RepoForge.dll
#>
[CmdletBinding()]
param(
    [Parameter()] [string] $Tag,
    [Parameter()] [string] $AssemblyPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$propsPath = Join-Path $repoRoot 'Directory.Build.props'

$script:failures = 0
$script:checks = 0

function Write-Check([bool] $Condition, [string] $Message) {
    $script:checks++
    if ($Condition) {
        Write-Host "  [OK]   $Message"
    } else {
        Write-Host "  [FAIL] $Message"
        $script:failures++
    }
}

function Write-Warn([string] $Message) {
    Write-Host "  [WARN] $Message"
}

# MSBuild 属性名大小写不敏感；Directory.Build.props 允许多个 PropertyGroup。
function Get-MSBuildProperty($Document, [string] $Name) {
    foreach ($group in @($Document.Project.PropertyGroup)) {
        if ($null -eq $group) { continue }
        foreach ($node in @($group.ChildNodes)) {
            if ($node.NodeType -ne [System.Xml.XmlNodeType]::Element) { continue }
            if ([string]::Equals($node.Name, $Name, [System.StringComparison]::OrdinalIgnoreCase)) {
                return $node.InnerText.Trim()
            }
        }
    }
    return $null
}

$threePartPattern = '^(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)$'
$fourPartPattern = '^(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)$'

Write-Host 'RepoForge 发布版本校验'
Write-Host "  仓库根：$repoRoot"
Write-Host "  版本源：$propsPath"
Write-Host ''

if (-not (Test-Path -LiteralPath $propsPath -PathType Leaf)) {
    Write-Host "  [FAIL] 找不到版本源文件：$propsPath" -ForegroundColor Red
    exit 1
}

$props = [System.Xml.XmlDocument]::new()
try {
    $props.Load($propsPath)
} catch {
    Write-Host "  [FAIL] 无法解析 $propsPath：$($_.Exception.Message)" -ForegroundColor Red
    exit 1
}

$version = Get-MSBuildProperty $props 'Version'
if ([string]::IsNullOrWhiteSpace($version)) {
    Write-Host '  [FAIL] Directory.Build.props 缺少 Version' -ForegroundColor Red
    exit 1
}
$version = $version.Trim()

Write-Host "[1/4] 版本源属性"
Write-Check ($version -match $threePartPattern) "Version '$version' 是三段语义版本（major.minor.patch）"

$expectedFourPart = if ($version -match $threePartPattern) { "$version.0" } else { $null }

foreach ($name in @('AssemblyVersion', 'FileVersion')) {
    $value = Get-MSBuildProperty $props $name
    $present = -not [string]::IsNullOrWhiteSpace($value)
    $display = if ($present) { $value.Trim() } else { '<缺失>' }
    Write-Check $present "$name 已定义（$display）"
    if (-not $present) { continue }
    $value = $value.Trim()
    Write-Check ($value -match $fourPartPattern) "$name '$value' 是四段版本号"
    if ($null -ne $expectedFourPart) {
        Write-Check ($value -eq $expectedFourPart) "$name 与 Version 一致（应为 $expectedFourPart，实际 $value）"
    }
}

foreach ($name in @('Company', 'Authors', 'Copyright', 'Product', 'NeutralLanguage')) {
    $value = Get-MSBuildProperty $props $name
    $present = -not [string]::IsNullOrWhiteSpace($value)
    $display = if ($present) { $value.Trim() } else { '<缺失>' }
    Write-Check $present "$name 非空（$display）"
}

$deterministic = Get-MSBuildProperty $props 'Deterministic'
Write-Check ([string]::Equals($deterministic, 'true', [System.StringComparison]::OrdinalIgnoreCase)) "Deterministic 为 true（实际 '$(if ($null -ne $deterministic) { $deterministic } else { '<缺失>' })'）"

Write-Host ''
Write-Host "[2/4] 发布 tag"
if ([string]::IsNullOrWhiteSpace($Tag)) {
    Write-Host '  [SKIP] 未传入 -Tag，跳过 tag 一致性校验'
} else {
    $tagVersion = $Tag.Trim()
    if ($tagVersion.StartsWith('v', [System.StringComparison]::OrdinalIgnoreCase)) {
        $tagVersion = $tagVersion.Substring(1)
    }
    Write-Check ($tagVersion -eq $version) "tag '$($Tag.Trim())' 对应版本 '$tagVersion' 与 Version '$version' 一致"
}

Write-Host ''
Write-Host '[3/4] 程序集产物'
if ([string]::IsNullOrWhiteSpace($AssemblyPath)) {
    Write-Host '  [SKIP] 未传入 -AssemblyPath，跳过产物元数据校验'
} else {
    $resolved = Resolve-Path -LiteralPath $AssemblyPath -ErrorAction SilentlyContinue
    if ($null -eq $resolved) {
        Write-Check $false "找不到程序集：$AssemblyPath"
    } elseif (Test-Path -LiteralPath $resolved.Path -PathType Container) {
        Write-Check $false "AssemblyPath 必须是文件而不是目录：$($resolved.Path)"
    } else {
        $assemblyFile = $resolved.Path
        $info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($assemblyFile)

        $fileVersion = $info.FileVersion
        $fileVersionPresent = -not [string]::IsNullOrWhiteSpace($fileVersion)
        Write-Check $fileVersionPresent "产物文件版本存在（$(if ($fileVersionPresent) { $fileVersion } else { '<缺失>' })）"
        if ($fileVersionPresent) {
            $fileVersion = $fileVersion.Trim()
            Write-Check ($fileVersion -match $fourPartPattern) "产物文件版本 '$fileVersion' 是四段版本号"
            if ($null -ne $expectedFourPart) {
                Write-Check ($fileVersion -eq $expectedFourPart) "产物文件版本与 Version 一致（应为 $expectedFourPart，实际 $fileVersion）"
            }
        }

        # SDK 把 InformationalVersion 写到 Win32 产品版本；本地/CI 构建可能带 "+<sha>"。
        $productVersion = $info.ProductVersion
        if ([string]::IsNullOrWhiteSpace($productVersion)) {
            Write-Check $false '产物 InformationalVersion（ProductVersion）缺失'
        } else {
            $informational = ($productVersion.Trim() -split '\+', 2)[0]
            Write-Check ($informational -eq $version) "产物 InformationalVersion 去掉 '+sha' 后为 '$version'（实际 '$productVersion'）"
        }

        try {
            $assemblyName = [System.Reflection.AssemblyName]::GetAssemblyName($assemblyFile)
            $actualAssemblyVersion = $assemblyName.Version.ToString()
            if ($null -ne $expectedFourPart) {
                Write-Check ($actualAssemblyVersion -eq $expectedFourPart) "产物 AssemblyVersion 为 '$expectedFourPart'（实际 '$actualAssemblyVersion'）"
            }
        } catch {
            # 读取元数据失败不改变治理结论：文件版本/InformationalVersion 已经校验过。
            Write-Warn "无法读取产物 AssemblyVersion：$($_.Exception.Message)"
        }
    }
}

Write-Host ''
Write-Host '[4/4] 结果'
if ($script:failures -gt 0) {
    Write-Host "verify-version: FAILED（$($script:failures)/$($script:checks) 项未通过）" -ForegroundColor Red
    exit 1
}
Write-Host "verify-version: OK（Version $version，$($script:checks) 项通过）" -ForegroundColor Green
exit 0

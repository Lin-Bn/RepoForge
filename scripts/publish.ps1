#Requires -Version 7.0
<#
.SYNOPSIS
    生成 RepoForge 的 Windows 自包含发布包：staging 目录 + ZIP + SHA256SUMS.txt。

.DESCRIPTION
    行为：
      * 版本默认从 Directory.Build.props 读取；该文件还不存在时回退到 RepoForge.csproj 的 <Version>。
      * 用固定的发布参数构建自包含 win-x64：未修剪（PublishTrimmed=false）、非单文件
        （PublishSingleFile=false）。WPF 依赖反射 / BAML 资源与同目录程序集探测，
        裁剪或单文件会引入运行时缺资源问题，发布包明确保持「目录形态」。
      * staging 目录（默认 artifacts/publish）里包含发布输出 + readme.md + CHANGELOG.md +
        LICENSE + Docs/release.md；缺文档默认直接失败（正式发布不允许缺），本地演练可加
        -AllowMissingDocs 降级为警告。
      * 产物 ZIP 名：RepoForge-<Version>-<Runtime>.zip；同时在输出目录写 SHA256SUMS.txt
        （格式与 sha256sum -c 兼容：小写 hash + 两个空格 + 文件名）。
      * 若设置了 REPOFORGE_SIGN_CERT_BASE64，压缩前调用 scripts/sign.ps1 签名 staging 里的
        RepoForge.exe；未设置则打印 skipped，产物为未签名 exe。
      * 任何一步失败都会删除半成品（staging / zip / SHA256SUMS.txt）并以非 0 退出，
        不会留下一个看起来可发布的旧包。
      * 结束时打印 ZIP 大小和 staging 文件数/大小，便于核对发布包体积。

.PARAMETER Version
    包名版本，例如 0.2.1。省略时读 Directory.Build.props / RepoForge.csproj。

.PARAMETER Runtime
    目标 RID，默认 win-x64（当前只发布 Windows 桌面版）。

.PARAMETER Output
    输出目录，相对仓库根或绝对路径，默认 artifacts（.gitignore 已忽略）。

.PARAMETER Configuration
    发布配置，默认 Release。

.PARAMETER AllowMissingDocs
    文档缺失时只警告不失败；只用于打包脚本本身的本地演练。

.PARAMETER SkipSign
    即使环境里配置了证书也跳过签名（本地演练用）。

.EXAMPLE
    pwsh -NoProfile -File scripts/publish.ps1

.EXAMPLE
    pwsh -NoProfile -File scripts/publish.ps1 -Version 0.2.1 -AllowMissingDocs
#>
[CmdletBinding()]
param(
    [string]$Version,

    [string]$Runtime = 'win-x64',

    [string]$Output = 'artifacts',

    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',

    [switch]$AllowMissingDocs,

    [switch]$SkipSign
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Read-MSBuildProperty {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Name
    )

    try {
        [xml]$xml = Get-Content -LiteralPath $Path -Raw
        $node = $xml.SelectSingleNode("//$Name")
        if ($null -ne $node -and -not [string]::IsNullOrWhiteSpace($node.InnerText)) {
            return $node.InnerText.Trim()
        }
    }
    catch {
        Write-Warning "读取 $Path 失败：$($_.Exception.Message)"
    }
    return $null
}

function Get-DeclaredVersion {
    param([Parameter(Mandatory = $true)][string]$Root)

    $propsPath = Join-Path $Root 'Directory.Build.props'
    if (Test-Path -LiteralPath $propsPath) {
        $value = Read-MSBuildProperty -Path $propsPath -Name 'Version'
        if (-not [string]::IsNullOrWhiteSpace($value)) {
            return [pscustomobject]@{ Version = $value; Source = $propsPath }
        }
        throw "Directory.Build.props 中找不到 <Version>：$propsPath"
    }

    Write-Warning '未找到 Directory.Build.props，回退到 RepoForge/RepoForge.csproj 的 <Version>。'
    $csprojPath = Join-Path $Root 'RepoForge\RepoForge.csproj'
    $value = Read-MSBuildProperty -Path $csprojPath -Name 'Version'
    if (-not [string]::IsNullOrWhiteSpace($value)) {
        return [pscustomobject]@{ Version = $value; Source = $csprojPath }
    }
    throw '无法确定版本：Directory.Build.props 与 RepoForge.csproj 都没有 <Version>。'
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$csprojPath = Join-Path $repoRoot 'RepoForge\RepoForge.csproj'
if (-not (Test-Path -LiteralPath $csprojPath)) {
    throw "找不到工程文件：$csprojPath（脚本应位于仓库的 scripts\ 目录下）。"
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    $declared = Get-DeclaredVersion -Root $repoRoot
    $Version = $declared.Version
    Write-Host "版本：$Version（来自 $($declared.Source)）"
}

if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+([-.][0-9A-Za-z][0-9A-Za-z.-]*)?$') {
    throw "版本号格式不合法：'$Version'（期望 SemVer，例如 0.2.1）。"
}
if ($Runtime -notmatch '^win-[A-Za-z0-9]+$') {
    throw "Runtime 不合法：'$Runtime'（期望 RID，例如 win-x64）。"
}

$outputDir = if ([IO.Path]::IsPathRooted($Output)) { $Output } else { Join-Path $repoRoot $Output }
$stagingDir = Join-Path $outputDir 'publish'
$zipName = "RepoForge-$Version-$Runtime.zip"
$zipPath = Join-Path $outputDir $zipName
$sumsPath = Join-Path $outputDir 'SHA256SUMS.txt'

# 发布包必须带上的文档：缺任何一个，正式发布都不应该继续。
$documents = @(
    [pscustomobject]@{ Source = 'readme.md'; Destination = 'readme.md' },
    [pscustomobject]@{ Source = 'CHANGELOG.md'; Destination = 'CHANGELOG.md' },
    [pscustomobject]@{ Source = 'LICENSE'; Destination = 'LICENSE' },
    [pscustomobject]@{ Source = 'Docs\release.md'; Destination = 'Docs\release.md' }
)
$missingDocs = @($documents | Where-Object { -not (Test-Path -LiteralPath (Join-Path $repoRoot $_.Source)) })
if ($missingDocs.Count -gt 0) {
    $missingList = ($missingDocs | ForEach-Object { $_.Source }) -join '、'
    if ($AllowMissingDocs) {
        Write-Warning "缺少发布文档：$missingList（-AllowMissingDocs，继续打包，产物不完整）。"
    }
    else {
        throw "缺少发布文档：$missingList。请先完成版本治理任务；仅本地演练可显式加 -AllowMissingDocs。"
    }
}

try {
    # 先清掉上一次的半成品/旧包：失败时不会留下看起来可用的旧 artifact。
    if (Test-Path -LiteralPath $stagingDir) { Remove-Item -LiteralPath $stagingDir -Recurse -Force }
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
    if (Test-Path -LiteralPath $sumsPath) { Remove-Item -LiteralPath $sumsPath -Force }
    New-Item -ItemType Directory -Path $outputDir -Force | Out-Null

    $publishArguments = @(
        'publish', $csprojPath,
        '-c', $Configuration,
        '-r', $Runtime,
        '--self-contained', 'true',
        '-p:DebugType=None',
        '-p:DebugSymbols=false',
        # 显式关闭裁剪/单文件：WPF 反射与资源加载在裁剪后会缺程序集/ BAML。
        '-p:PublishTrimmed=false',
        '-p:PublishSingleFile=false',
        '--nologo',
        '-o', $stagingDir
    )
    Write-Host ("dotnet {0}" -f ($publishArguments -join ' '))
    & dotnet @publishArguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish 失败（退出码 $LASTEXITCODE）。"
    }

    $exePath = Join-Path $stagingDir 'RepoForge.exe'
    if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
        throw "发布输出缺少 RepoForge.exe：$stagingDir"
    }

    # 包名版本必须与产物 FileVersion 一致，避免把旧版本打进新名字的包。
    $fileVersion = (Get-Item -LiteralPath $exePath).VersionInfo.FileVersion
    if (-not [string]::IsNullOrWhiteSpace($fileVersion)) {
        $versionCore = ($Version -split '[-+]')[0]
        $fileVersionCore = $fileVersion -replace '^([0-9]+\.[0-9]+\.[0-9]+)(\.[0-9]+)?$', '$1'
        if ($fileVersionCore -ne $versionCore) {
            throw "产物版本与包名不一致：FileVersion=$fileVersion，包名版本=$Version。请同步 Directory.Build.props 后重试。"
        }
    }

    foreach ($document in $documents) {
        $sourcePath = Join-Path $repoRoot $document.Source
        if (-not (Test-Path -LiteralPath $sourcePath -PathType Leaf)) {
            Write-Warning "跳过缺失文档：$($document.Source)"
            continue
        }
        $destinationPath = Join-Path $stagingDir $document.Destination
        $destinationDir = Split-Path -Parent $destinationPath
        if (-not (Test-Path -LiteralPath $destinationDir)) {
            New-Item -ItemType Directory -Path $destinationDir -Force | Out-Null
        }
        Copy-Item -LiteralPath $sourcePath -Destination $destinationPath -Force
    }

    $certConfigured = -not [string]::IsNullOrWhiteSpace($env:REPOFORGE_SIGN_CERT_BASE64)
    if ($SkipSign) {
        Write-Host '签名：已通过 -SkipSign 跳过（产物未签名）。'
    }
    elseif ($certConfigured) {
        $signScript = Join-Path $PSScriptRoot 'sign.ps1'
        if (-not (Test-Path -LiteralPath $signScript -PathType Leaf)) {
            throw "找不到签名脚本：$signScript"
        }
        Write-Host '签名：检测到 REPOFORGE_SIGN_CERT_BASE64，压缩前签名 RepoForge.exe。'
        & $signScript -Path $exePath
        if ($LASTEXITCODE -ne 0) {
            throw "代码签名失败（scripts/sign.ps1 退出码 $LASTEXITCODE）。"
        }
    }
    else {
        Write-Host '签名：未配置 REPOFORGE_SIGN_CERT_BASE64，跳过（ZIP 内为未签名 exe）。'
    }

    Write-Host "打包：$zipName"
    $stagingItems = @(Get-ChildItem -LiteralPath $stagingDir -Force | ForEach-Object { $_.FullName })
    if ($stagingItems.Count -eq 0) {
        throw "staging 目录为空：$stagingDir"
    }
    Compress-Archive -Path $stagingItems -DestinationPath $zipPath -CompressionLevel Optimal -Force

    $zipInfo = Get-Item -LiteralPath $zipPath
    $sha256 = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    ("{0}  {1}" -f $sha256, $zipName) | Set-Content -LiteralPath $sumsPath -Encoding ascii

    $stagingFiles = @(Get-ChildItem -LiteralPath $stagingDir -Recurse -File)
    $stagingBytes = ($stagingFiles | Measure-Object -Property Length -Sum).Sum
    if ($null -eq $stagingBytes) { $stagingBytes = 0 }

    Write-Host ''
    Write-Host '========== 发布包已生成 =========='
    Write-Host ("版本     : {0}（{1}，自包含、未修剪、非单文件）" -f $Version, $Runtime)
    Write-Host ("ZIP      : {0}" -f $zipPath)
    Write-Host ("  大小   : {0:N2} MB（{1:N0} 字节）" -f ($zipInfo.Length / 1MB), $zipInfo.Length)
    Write-Host ("SHA256   : {0}" -f $sha256)
    Write-Host ("校验文件 : {0}" -f $sumsPath)
    Write-Host ("staging  : {0}" -f $stagingDir)
    Write-Host ("  内容   : {0} 个文件，{1:N2} MB" -f $stagingFiles.Count, ($stagingBytes / 1MB))
}
catch {
    Write-Error "发布失败：$($_.Exception.Message)" -ErrorAction Continue

    # 失败清理：不留下可能被误当成本次产物的半成品。
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $sumsPath) { Remove-Item -LiteralPath $sumsPath -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $stagingDir) {
        Remove-Item -LiteralPath $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    # staging/zip 都清掉后，输出目录若已为空也一并删除，避免留下空 artifacts-* 目录。
    if ((Test-Path -LiteralPath $outputDir) -and
        @(Get-ChildItem -LiteralPath $outputDir -Force -ErrorAction SilentlyContinue).Count -eq 0) {
        Remove-Item -LiteralPath $outputDir -Force -ErrorAction SilentlyContinue
    }
    exit 1
}

exit 0

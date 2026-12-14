#Requires -Version 7.0
<#
.SYNOPSIS
    可选的 Authenticode 代码签名：PFX 由环境变量提供，SHA256 摘要 + RFC3161 时间戳。

.DESCRIPTION
    证书通过环境变量传入，仓库和 CI 日志里都不会出现 PFX 本体：
      REPOFORGE_SIGN_CERT_BASE64   —— .pfx 文件的 base64（必需，空 = 未配置证书）
      REPOFORGE_SIGN_CERT_PASSWORD —— .pfx 密码（可选；空表示无密码）

    行为约定：
      * 未配置 REPOFORGE_SIGN_CERT_BASE64：打印 skipped 并返回 0。
        发布流水线因此可以在没有签名证书时照常产出「未签名」产物。
      * 配置了证书：解码到 %TEMP% 下的临时 pfx（finally 必定删除），
        用 PATH 或 Windows SDK 里的 signtool.exe 逐个签名，全部成功返回 0。
      * 证书已配置但任何一步失败（base64 非法、找不到 signtool、签名被拒、
        时间戳失败、文件没有签名）都返回非 0 —— 不允许「悄悄发未签名包」。

    签名算法固定 SHA256（/fd SHA256 /td SHA256），时间戳默认 DigiCert RFC3161。

.EXAMPLE
    pwsh -NoProfile -File scripts/sign.ps1 -Path artifacts/publish/RepoForge.exe

.EXAMPLE
    $env:REPOFORGE_SIGN_CERT_BASE64 = [Convert]::ToBase64String([IO.File]::ReadAllBytes('cert.pfx'))
    $env:REPOFORGE_SIGN_CERT_PASSWORD = 'secret'
    pwsh -NoProfile -File scripts/sign.ps1 -Path .\RepoForge.exe
#>
[CmdletBinding()]
param(
    # 待签名的文件；可以传多个。相对路径按当前工作目录解析。
    [Parameter(Mandatory = $true, Position = 0)]
    [string[]]$Path,

    # RFC3161 时间戳服务器；留空则使用默认值。
    [string]$TimestampUrl = 'http://timestamp.digicert.com',

    # 写入签名描述（signtool /d）。
    [string]$Description = 'RepoForge'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Find-SignTool {
    # 1) PATH 上已经有 signtool（Developer Command Prompt / 自定义 PATH）。
    $command = Get-Command -Name 'signtool.exe' -CommandType Application -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($null -ne $command) {
        return $command.Source
    }

    # 2) Windows SDK 的常见安装位置：取版本号最大的一个，再按当前可用架构挑。
    $roots = @()
    if (-not [string]::IsNullOrWhiteSpace(${env:ProgramFiles(x86)})) { $roots += ${env:ProgramFiles(x86)} }
    if (-not [string]::IsNullOrWhiteSpace($env:ProgramFiles)) { $roots += $env:ProgramFiles }

    foreach ($root in $roots) {
        $kitBin = Join-Path $root 'Windows Kits\10\bin'
        if (-not (Test-Path -LiteralPath $kitBin)) { continue }

        $versions = Get-ChildItem -LiteralPath $kitBin -Directory -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending
        foreach ($version in $versions) {
            foreach ($architecture in @('x64', 'x86', 'arm64')) {
                $candidate = Join-Path $version.FullName "$architecture\signtool.exe"
                if (Test-Path -LiteralPath $candidate) { return $candidate }
            }
        }
    }

    return $null
}

$certBase64 = $env:REPOFORGE_SIGN_CERT_BASE64
$certPassword = $env:REPOFORGE_SIGN_CERT_PASSWORD

if ([string]::IsNullOrWhiteSpace($certBase64)) {
    Write-Host '签名：skipped（未设置 REPOFORGE_SIGN_CERT_BASE64，产物保持未签名）。'
    exit 0
}

# 先把所有待签名文件校验一遍：缺文件时要在解码证书之前失败，避免半途而废。
$files = @()
foreach ($item in $Path) {
    if (-not (Test-Path -LiteralPath $item -PathType Leaf)) {
        Write-Error "签名失败：待签名文件不存在：$item" -ErrorAction Continue
        exit 1
    }
    $files += (Resolve-Path -LiteralPath $item).Path
}

$tempPfx = Join-Path ([IO.Path]::GetTempPath()) ('repoforge-sign-' + [guid]::NewGuid().ToString('N') + '.pfx')
$exitCode = 0

try {
    try {
        $pfxBytes = [Convert]::FromBase64String($certBase64)
    }
    catch {
        throw "REPOFORGE_SIGN_CERT_BASE64 不是合法的 base64：$($_.Exception.Message)"
    }
    if ($pfxBytes.Length -eq 0) {
        throw 'REPOFORGE_SIGN_CERT_BASE64 解码后为空。'
    }

    [IO.File]::WriteAllBytes($tempPfx, $pfxBytes)
    Write-Verbose "临时 PFX：$tempPfx（签名结束后删除）"

    $signTool = Find-SignTool
    if ([string]::IsNullOrWhiteSpace($signTool)) {
        throw '找不到 signtool.exe：PATH 和 Windows Kits\10\bin 里都没有。请安装 Windows SDK 或把 signtool 放进 PATH。'
    }
    Write-Host "签名工具：$signTool"
    Write-Host "时间戳  ：$TimestampUrl"

    foreach ($file in $files) {
        $arguments = @(
            'sign',
            '/fd', 'SHA256',
            '/td', 'SHA256',
            '/tr', $TimestampUrl,
            '/f', $tempPfx,
            '/d', $Description
        )
        # 空密码表示 pfx 无密码：此时不传 /p，否则 signtool 会把空密码当成错误密码。
        if (-not [string]::IsNullOrEmpty($certPassword)) {
            $arguments += @('/p', $certPassword)
        }
        $arguments += $file

        & $signTool @arguments
        if ($LASTEXITCODE -ne 0) {
            throw "signtool 签名失败：$file（退出码 $LASTEXITCODE）"
        }

        # signtool 退出码是权威结果；这里只确认文件上确实读得到签名证书。
        # 不校验信任链：自签名 / 测试证书在未导入根存储的机器上 verify 会失败，但不代表签名动作没生效。
        $signature = Get-AuthenticodeSignature -LiteralPath $file
        if ($null -eq $signature.SignerCertificate) {
            throw "签名后仍读不到签名证书：$file（状态 $($signature.Status)）"
        }

        Write-Host "签名完成：$file（证书：$($signature.SignerCertificate.Subject)）"
    }
}
catch {
    Write-Error "签名失败：$($_.Exception.Message)" -ErrorAction Continue
    $exitCode = 1
}
finally {
    if (Test-Path -LiteralPath $tempPfx) {
        Remove-Item -LiteralPath $tempPfx -Force -ErrorAction SilentlyContinue
    }
}

exit $exitCode

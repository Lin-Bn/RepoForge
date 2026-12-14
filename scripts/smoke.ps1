#Requires -Version 7.0
<#
.SYNOPSIS
    发布产物冒烟测试：真实启动 RepoForge.exe，验证主窗口、单实例与正常关闭。

.DESCRIPTION
    针对「发布后的自包含产物」而不是 Debug 输出做最小但真实的检查：
      1) 从 -PublishDir（默认 artifacts/publish）或 -ZipPath（解压到临时目录）启动 RepoForge.exe；
      2) REPOFORGE_DATA_ROOT / REPOFORGE_LEGACY_ROOT 都指向本次运行的临时目录，
         不读写真实的 %LocalAppData%\RepoForge，并断言数据根确实生效；
      3) 等待进程创建主窗口（MainWindowHandle ≠ 0），并确认进程仍然存活；
      4) 再启动第二个实例，要求它在超时内以退出码 0 静默退出（单实例 + 命名管道激活），
         第一实例保持存活；可用 -SkipSecondInstance 跳过这项检查；
      5) 发 WM_CLOSE 正常关闭主窗口，要求进程在超时内以 0 退出；
      6) 无论成功失败都杀掉残留进程并删除临时目录。

    任何一步失败都以非 0 退出（CI 里因此会阻断发布）。

.EXAMPLE
    pwsh -NoProfile -File scripts/smoke.ps1

.EXAMPLE
    pwsh -NoProfile -File scripts/smoke.ps1 -ZipPath artifacts/RepoForge-0.2.1-win-x64.zip

.EXAMPLE
    pwsh -NoProfile -File scripts/smoke.ps1 -SkipSecondInstance
#>
[CmdletBinding()]
param(
    # 发布目录；与 -ZipPath 二选一，都不传时使用 artifacts/publish。
    [string]$PublishDir,

    # 发布 ZIP；传入时先解压到临时目录再从那里启动。
    [string]$ZipPath,

    # 等待主窗口出现的上限（秒）。
    [int]$StartupTimeoutSeconds = 60,

    # 等待第二实例退出 / 主窗口关闭的上限（秒）。
    [int]$ExitTimeoutSeconds = 20,

    # 跳过第二实例检查（单实例相关验证不稳定时使用）。
    [switch]$SkipSecondInstance
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Resolve-RepoPath {
    param([Parameter(Mandatory = $true)][string]$Path)

    if ([IO.Path]::IsPathRooted($Path)) { return $Path }
    return (Join-Path $repoRoot $Path)
}

function Restore-EnvironmentVariable {
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        $Value
    )

    if ($null -eq $Value) {
        Remove-Item -LiteralPath "Env:$Name" -ErrorAction SilentlyContinue
    }
    else {
        Set-Item -LiteralPath "Env:$Name" -Value $Value
    }
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('repoforge-smoke-' + [guid]::NewGuid().ToString('N'))
$firstProcess = $null
$secondProcess = $null
$exitCode = 0

# 先保存原始环境变量，结束时恢复：不要把临时数据根泄漏给批次脚本后面的步骤。
$originalDataRoot = $env:REPOFORGE_DATA_ROOT
$originalLegacyRoot = $env:REPOFORGE_LEGACY_ROOT

try {
    New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

    if (-not [string]::IsNullOrWhiteSpace($ZipPath)) {
        $zipFullPath = Resolve-RepoPath -Path $ZipPath
        if (-not (Test-Path -LiteralPath $zipFullPath -PathType Leaf)) {
            throw "发布 ZIP 不存在：$zipFullPath"
        }
        $publishFullPath = Join-Path $tempRoot 'app'
        Write-Host "解压发布 ZIP：$zipFullPath"
        Expand-Archive -LiteralPath $zipFullPath -DestinationPath $publishFullPath -Force
    }
    elseif (-not [string]::IsNullOrWhiteSpace($PublishDir)) {
        $publishFullPath = Resolve-RepoPath -Path $PublishDir
    }
    else {
        $publishFullPath = Resolve-RepoPath -Path 'artifacts\publish'
    }

    $exePath = Join-Path $publishFullPath 'RepoForge.exe'
    if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
        throw "发布目录里没有 RepoForge.exe：$publishFullPath（先运行 scripts/publish.ps1）。"
    }

    $fileVersion = (Get-Item -LiteralPath $exePath).VersionInfo.FileVersion
    Write-Host "待测产物：$exePath（FileVersion=$fileVersion）"

    $dataRoot = Join-Path $tempRoot 'data'
    $legacyRoot = Join-Path $tempRoot 'legacy'
    New-Item -ItemType Directory -Path $dataRoot, $legacyRoot -Force | Out-Null
    $env:REPOFORGE_DATA_ROOT = $dataRoot
    $env:REPOFORGE_LEGACY_ROOT = $legacyRoot

    Write-Host "临时数据根：$dataRoot"
    Write-Host "临时旧配置根：$legacyRoot"

    $startedAt = Get-Date
    $firstProcess = Start-Process -FilePath $exePath -WorkingDirectory $publishFullPath -PassThru
    Write-Host "已启动第一实例：pid=$($firstProcess.Id)"

    $deadline = (Get-Date).AddSeconds($StartupTimeoutSeconds)
    $mainWindowHandle = [IntPtr]::Zero
    while ((Get-Date) -lt $deadline) {
        if ($firstProcess.HasExited) {
            throw "RepoForge.exe 启动后异常退出（退出码 $($firstProcess.ExitCode)）。"
        }
        $firstProcess.Refresh()
        if ($firstProcess.MainWindowHandle -ne [IntPtr]::Zero) {
            $mainWindowHandle = $firstProcess.MainWindowHandle
            break
        }
        Start-Sleep -Milliseconds 200
    }

    $startupSeconds = ((Get-Date) - $startedAt).TotalSeconds
    if ($mainWindowHandle -eq [IntPtr]::Zero) {
        throw "等待主窗口超时（$StartupTimeoutSeconds 秒）：进程仍在运行，但没有创建主窗口。"
    }
    $firstProcess.Refresh()
    Write-Host ("主窗口已就绪：handle=0x{0:X}，标题='{1}'，启动耗时 {2:N1}s" -f `
            $mainWindowHandle.ToInt64(), $firstProcess.MainWindowTitle, $startupSeconds)

    # REPOFORGE_DATA_ROOT 生效的证据：程序启动时应该在工作区根下创建 workspaces 目录。
    $workspacesDir = Join-Path $dataRoot 'workspaces'
    if (-not (Test-Path -LiteralPath $workspacesDir)) {
        throw "REPOFORGE_DATA_ROOT 未生效：$workspacesDir 不存在（可能写到了真实用户目录）。"
    }

    if ($SkipSecondInstance) {
        Write-Host '第二实例检查：skipped（-SkipSecondInstance）。'
    }
    else {
        # 第一实例 Show 之后才启动命名管道监听；等一小段时间避免刚启动时的激活竞态。
        Start-Sleep -Milliseconds 1500
        $secondStartedAt = Get-Date
        $secondProcess = Start-Process -FilePath $exePath -WorkingDirectory $publishFullPath -PassThru
        Write-Host "已启动第二实例：pid=$($secondProcess.Id)（期望静默退出）"

        if (-not $secondProcess.WaitForExit($ExitTimeoutSeconds * 1000)) {
            throw "第二实例未在 $ExitTimeoutSeconds 秒内退出（单实例保护或命名管道激活失败）。"
        }
        $secondSeconds = ((Get-Date) - $secondStartedAt).TotalSeconds
        if ($secondProcess.ExitCode -ne 0) {
            throw "第二实例退出码为 $($secondProcess.ExitCode)，期望 0。"
        }

        $firstProcess.Refresh()
        if ($firstProcess.HasExited) {
            throw '第二实例启动后第一实例退出了。'
        }
        Write-Host ("第二实例检查通过：{0:N1}s 内以退出码 0 退出，第一实例仍在运行。" -f $secondSeconds)
    }

    # 正常关闭：WM_CLOSE 走 WPF 的 OnMainWindowClose，退出码必须是 0。
    Write-Host '关闭主窗口…'
    if (-not $firstProcess.CloseMainWindow()) {
        throw 'CloseMainWindow 返回 false：进程可能已退出或没有主窗口。'
    }
    if (-not $firstProcess.WaitForExit($ExitTimeoutSeconds * 1000)) {
        throw "关闭主窗口后进程未在 $ExitTimeoutSeconds 秒内退出。"
    }
    if ($firstProcess.ExitCode -ne 0) {
        throw "正常关闭后退出码为 $($firstProcess.ExitCode)，期望 0。"
    }

    Write-Host '冒烟测试通过。'
}
catch {
    $exitCode = 1
    Write-Error "冒烟测试失败：$($_.Exception.Message)" -ErrorAction Continue
}
finally {
    foreach ($process in @($secondProcess, $firstProcess)) {
        if ($null -eq $process) { continue }
        try {
            if (-not $process.HasExited) {
                $process.Kill($true)
                $null = $process.WaitForExit(5000)
            }
        }
        catch {
            # 进程已经退出 / 无法访问：清理阶段不再抛错。
        }
    }

    Restore-EnvironmentVariable -Name 'REPOFORGE_DATA_ROOT' -Value $originalDataRoot
    Restore-EnvironmentVariable -Name 'REPOFORGE_LEGACY_ROOT' -Value $originalLegacyRoot

    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
    Write-Host "临时目录已清理：$tempRoot"
}

exit $exitCode

#requires -Version 5.1
<#
.SYNOPSIS
    准备 MachineLearning 的训练环境: cache/python/venv。

.DESCRIPTION
    venv 落在 cache 下, 不进仓库 (cache 已被 .gitignore 忽略);
    Module/MachineLearning 只保留 .py 源文件。

    装好后引擎侧 (SrvViewer -> Generate NTC) 默认就用这里的解释器启动训练脚本。

    依赖: torch(CPU) + numpy + pillow。
      torch     默认走 pytorch 官方 CPU 源, 不需要 CUDA;
      numpy/PIL 走 PyPI, 国内可用 -PipIndexUrl 换成镜像。

.EXAMPLE
    pwsh BuildScript/setup_ml_python.ps1

.EXAMPLE
    # 已有环境, 只做依赖自检
    pwsh BuildScript/setup_ml_python.ps1 -VerifyOnly

.EXAMPLE
    # 国内镜像 + 重建
    pwsh BuildScript/setup_ml_python.ps1 -PipIndexUrl https://pypi.tuna.tsinghua.edu.cn/simple -Force
#>
[CmdletBinding()]
param(
    # 指定系统解释器; 默认按 python / py -3 / python3 依次探测
    [string]$Python = '',

    # venv 目录; 默认 <repo>/cache/python/venv
    [string]$VenvDir = '',

    # torch 的下载源; 传空串表示直接用 PyPI
    [string]$TorchIndex = 'https://download.pytorch.org/whl/cpu',

    # numpy/pillow 的下载源; 空串表示 PyPI
    [string]$PipIndexUrl = '',

    # 删掉已有 venv 重新创建
    [switch]$Force,

    # 不装依赖, 只校验现有环境
    [switch]$VerifyOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# 让 pip 的输出不因控制台编码变成乱码
$env:PYTHONUTF8 = '1'
$env:PYTHONIOENCODING = 'utf-8'
$env:PIP_DISABLE_PIP_VERSION_CHECK = '1'

. "$PSScriptRoot\common\common.ps1"

$isWindowsHost = $true
$isWindowsVariable = Get-Variable -Name IsWindows -ErrorAction SilentlyContinue
if ($null -ne $isWindowsVariable) {
    $isWindowsHost = [bool]$isWindowsVariable.Value
}

function Get-VenvPython {
    param([Parameter(Mandatory = $true)][string]$Dir)

    if ($isWindowsHost) {
        return Join-Path $Dir 'Scripts\python.exe'
    }
    return Join-Path $Dir 'bin/python3'
}

function Resolve-SystemPython {
    param([string]$Explicit)

    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($Explicit)) {
        $candidates += , @($Explicit)
    }
    $candidates += , @('python')
    if ($isWindowsHost) {
        $candidates += , @('py', '-3')
    }
    $candidates += , @('python3')

    foreach ($candidate in $candidates) {
        $file = $candidate[0]
        $preArgs = @()
        if ($candidate.Count -gt 1) {
            $preArgs = $candidate[1..($candidate.Count - 1)]
        }

        if ($null -eq (Get-Command $file -ErrorAction SilentlyContinue)) {
            continue
        }

        $global:LASTEXITCODE = 0
        $probeArgs = $preArgs + @('-c', 'import sys; print("%d.%d" % sys.version_info[:2])')
        $versionText = & $file @probeArgs 2>$null
        if ($null -ne $LASTEXITCODE -and $LASTEXITCODE -ne 0) {
            continue
        }
        if ([string]::IsNullOrWhiteSpace($versionText)) {
            continue
        }

        $segments = $versionText.Trim().Split('.')
        if ($segments.Count -lt 2) {
            continue
        }
        $major = [int]$segments[0]
        $minor = [int]$segments[1]
        # torch 2.x 的最低要求是 3.9
        if ($major -lt 3 -or ($major -eq 3 -and $minor -lt 9)) {
            Write-Host "skip $file ($versionText): 需要 python 3.9+"
            continue
        }

        return @{
            File    = $file
            PreArgs = $preArgs
            Version = $versionText.Trim()
        }
    }

    throw '找不到可用的 python 3.9+。装一个后重跑本脚本, 或用 -Python 指定解释器路径。'
}

$repoRoot = Get-RepoRoot
if ([string]::IsNullOrWhiteSpace($VenvDir)) {
    $VenvDir = Join-Path $repoRoot 'cache\python\venv'
}
if (-not $isWindowsHost) {
    $VenvDir = $VenvDir.Replace('\', '/')
}

$venvPython = Get-VenvPython -Dir $VenvDir
$venvReady = Test-Path -LiteralPath $venvPython

if ($venvReady -and $Force) {
    Write-Host "删除已有 venv: $VenvDir"
    Remove-Item -LiteralPath $VenvDir -Recurse -Force
    $venvReady = $false
}

if (-not $venvReady -and $VerifyOnly) {
    throw "venv 不存在: $VenvDir (先不带 -VerifyOnly 跑一次)"
}

if (-not $venvReady) {
    $systemPython = Resolve-SystemPython -Explicit $Python
    Write-Host "使用系统 python: $($systemPython.File) $($systemPython.PreArgs -join ' ') (版本 $($systemPython.Version))"

    $createArgs = @($systemPython.PreArgs) + @('-m', 'venv', $VenvDir)
    Invoke-External -FilePath $systemPython.File -Arguments $createArgs

    if (-not (Test-Path -LiteralPath $venvPython)) {
        throw "venv 创建后仍找不到解释器: $venvPython"
    }
}
else {
    Write-Host "复用已有 venv: $VenvDir"
}

if (-not $VerifyOnly) {
    Invoke-External -FilePath $venvPython -Arguments @('-m', 'pip', 'install', '--upgrade', 'pip')

    # torch 单独装: 默认的 pytorch CPU 源里没有 CUDA 包, 体积和下载时间都可控
    $torchArgs = @('-m', 'pip', 'install')
    if (-not [string]::IsNullOrWhiteSpace($TorchIndex)) {
        $torchArgs += @('--index-url', $TorchIndex)
    }
    $torchArgs += @('torch')
    Invoke-External -FilePath $venvPython -Arguments $torchArgs

    $pkgArgs = @('-m', 'pip', 'install')
    if (-not [string]::IsNullOrWhiteSpace($PipIndexUrl)) {
        $pkgArgs += @('--index-url', $PipIndexUrl)
    }
    $pkgArgs += @('numpy', 'pillow')
    Invoke-External -FilePath $venvPython -Arguments $pkgArgs
}

# 训练脚本真正 import 的就是这三个, 能 import 就算环境可用
$verifyScript = 'import sys, torch, numpy, PIL;' +
    'print("python " + ".".join(str(x) for x in sys.version_info[:3]));' +
    'print("torch   " + torch.__version__);' +
    'print("numpy   " + numpy.__version__);' +
    'print("pillow  " + PIL.__version__)'
Invoke-External -FilePath $venvPython -Arguments @('-c', $verifyScript)

Write-Host ''
Write-Host "venv:   $VenvDir"
Write-Host "python: $venvPython"
Write-Host '引擎侧 (SrvViewer -> Generate NTC) 默认就从这个解释器启动 Module\MachineLearning 下的训练脚本。'
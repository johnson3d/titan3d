<#
DESCRIPTION
  Builds the self-contained Python 3.13 runtime that hosts the renderdoc MCP server
  (RenderDoc 1.47). Idempotent: does nothing when the runtime already passes the
  self-check, use -Force to rebuild from scratch.

  Runtime layout (3rd/native/renderdoc/python, git-ignored):
    python.exe, python313.dll, python313.zip    embeddable CPython 3.13.7
    Lib/site-packages                           python packages + renderdoc_mcp
    python313._pth                              puts Lib/site-packages on sys.path

  Committed inputs:
    prebuilt/renderdoc.pyd          custom 1.47 build of the python module
    prebuilt/d3dcompiler_47.dll     D3D compiler shipped with that build
    bin/renderdoc.dll               upstream v1.47 runtime, already in git because the
                                    engine uses it for its own RenderDoc API hook; the
                                    rebuilt pyd is verified against it by
                                    tests/dll_compat_probe.py, so the runtime reuses
                                    this copy instead of carrying a second 25 MB one
    prebuilt/requirements.txt       pinned package set for pip

  Optional offline inputs (skip the network when present):
    prebuilt/python313.zip   embeddable interpreter archive
    prebuilt/deps.zip        ready-made site-packages tree

    Otherwise python313.zip is downloaded from python.org (SHA256 verified) and the
    packages are installed with pip from prebuilt/requirements.txt.

  The setup needs no RenderDoc sources: the native binaries above are the only
  build products, so nothing is cloned or compiled here.

  Usage:
    ./setup.ps1           build when missing or stale
    ./setup.ps1 -Force    always rebuild

  Notes:
    * A running renderdoc MCP keeps python/ locked; stop it (disable the server in
      the IDE or close the editor) before rebuilding.
    * pip needs a working proxy when PyPI is not directly reachable. HTTPS_PROXY /
      HTTP_PROXY are honoured, otherwise the WinINET proxy of the current user is
      used.
#>

[CmdletBinding()]
param(
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = $PSScriptRoot
$runtime = Join-Path $root 'python'
$prebuilt = Join-Path $root 'prebuilt'
$pythonExe = Join-Path $runtime 'python.exe'
$depsDir = Join-Path $runtime 'Lib\site-packages'
$libDir = Join-Path $depsDir 'renderdoc_mcp\lib'
$pthFile = Join-Path $runtime 'python313._pth'
$stampFile = Join-Path $runtime '.setup-stamp'
$downloadCache = Join-Path $root 'python-download-cache'

$stampValue = 'renderdoc-1.47-py313-r3'
$expectedVersion = '1.47'
$embedVersion = '3.13.7'
$embedUrl = "https://www.python.org/ftp/python/$embedVersion/python-$embedVersion-embed-amd64.zip"
$embedSha256 = 'F6CCA216A359BE84797CABB54149CE5E062AFB16CC7567EB7FC51CACB2D86B65'
$embedCacheName = "python-$embedVersion-embed-amd64.zip"

# bin/renderdoc.dll ships in git for the engine's own RenderDoc API hook, so the
# runtime reuses that copy rather than a duplicate self-built one.
$prebuiltFiles = @('renderdoc.pyd', 'd3dcompiler_47.dll')
$engineDll = Join-Path $root 'bin\renderdoc.dll'
$requirements = Join-Path $prebuilt 'requirements.txt'
$optionalDepsZip = Join-Path $prebuilt 'deps.zip'
$optionalPythonZip = Join-Path $prebuilt 'python313.zip'

# Packages the MCP server never imports at runtime. Removing them keeps the
# runtime around 60 MB instead of 100 MB; pip/setuptools are not installed here
# because pip runs from the host interpreter, not from this runtime.
$dropPackages = @(
    'pygments', 'cryptography', 'cffi', 'pycparser', 'typer', 'click', 'shellingham',
    'win32com', 'win32comext', 'pythonwin', 'adodbapi', 'isapi', 'PyWin32.chm', 'bin'
)

function Write-Step([string]$Text) {
    Write-Host "==> $Text"
}

function Resolve-Proxy {
    $proxy = $env:HTTPS_PROXY
    if (-not $proxy) { $proxy = $env:https_proxy }
    if ($proxy) { return $proxy }

    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
    $settings = Get-ItemProperty -Path $key -ErrorAction SilentlyContinue
    if ($settings -and $settings.ProxyEnable -eq 1 -and $settings.ProxyServer) {
        $server = ($settings.ProxyServer -split ';')[0]
        if ($server -notmatch '^[a-z]+://') { $server = "http://$server" }
        return $server
    }
    return $null
}

function Assert-Prebuilt {
    $missing = @()
    foreach ($name in $prebuiltFiles) {
        if (-not (Test-Path (Join-Path $prebuilt $name))) { $missing += "prebuilt/$name" }
    }
    if (-not (Test-Path $engineDll)) { $missing += 'bin/renderdoc.dll' }
    if (-not (Test-Path $requirements) -and -not (Test-Path $optionalDepsZip)) {
        $missing += 'prebuilt/requirements.txt (or deps.zip)'
    }
    if ($missing.Count -gt 0) {
        throw "missing runtime inputs under ${root}: $($missing -join ', '). Re-run build_pyd.ps1 on a machine with the RenderDoc $expectedVersion sources."
    }
}

function Invoke-SelfCheck {
    if (-not (Test-Path $pythonExe)) { return $false }
    $probe = 'import renderdoc_mcp, renderdoc; print("RDMCP_OK", renderdoc.GetVersionString())'
    $output = & $pythonExe -c $probe 2>&1
    if ($LASTEXITCODE -ne 0) { return $false }
    return ("$output" -match "RDMCP_OK $([regex]::Escape($expectedVersion))")
}

function Test-RuntimeReady {
    if (-not (Test-Path $stampFile)) { return $false }
    if ((Get-Content -Path $stampFile -Raw).Trim() -ne $stampValue) { return $false }
    return (Invoke-SelfCheck)
}

function Get-InterpreterArchive {
    if (Test-Path $optionalPythonZip) {
        Write-Step "using offline interpreter archive (prebuilt/python313.zip)"
        return $optionalPythonZip
    }

    if (-not (Test-Path $downloadCache)) { New-Item -ItemType Directory -Path $downloadCache | Out-Null }
    $target = Join-Path $downloadCache $embedCacheName

    $valid = $false
    if (Test-Path $target) {
        $valid = ((Get-FileHash -Path $target -Algorithm SHA256).Hash -eq $embedSha256)
        if (-not $valid) { Write-Step "cached interpreter archive is corrupt, downloading again"; Remove-Item $target -Force }
    }

    if (-not $valid) {
        Write-Step "downloading python $embedVersion from python.org"
        $proxy = Resolve-Proxy
        $params = @{ Uri = $embedUrl; OutFile = $target; UseBasicParsing = $true }
        if ($proxy) { $params['Proxy'] = $proxy }
        try {
            Invoke-WebRequest @params
        } catch {
            throw "failed to download $embedUrl ($($_.Exception.Message)). Set HTTPS_PROXY or drop the archive into prebuilt/python313.zip."
        }
        $hash = (Get-FileHash -Path $target -Algorithm SHA256).Hash
        if ($hash -ne $embedSha256) {
            Remove-Item $target -Force
            throw "SHA256 mismatch for $embedUrl (got $hash). Refusing to use an unverified interpreter."
        }
    }
    return $target
}

function Expand-Interpreter {
    $archive = Get-InterpreterArchive
    Write-Step "unpacking interpreter ($embedVersion)"
    [System.IO.Compression.ZipFile]::ExtractToDirectory($archive, $runtime)
}

function Get-PipHost {
    $candidates = @(
        @{ Exe = 'py'; Prefix = @('-3.13') },
        @{ Exe = 'py'; Prefix = @('-3') },
        @{ Exe = 'python'; Prefix = @() },
        @{ Exe = 'python3'; Prefix = @() }
    )
    foreach ($spec in $candidates) {
        if (-not (Get-Command $spec.Exe -ErrorAction SilentlyContinue)) { continue }
        $versionArgs = $spec.Prefix + @('-c', 'import sys; print("%d.%d" % sys.version_info[:2])')
        $version = & $spec.Exe @versionArgs 2>$null
        if ($LASTEXITCODE -ne 0) { continue }
        if (("$version").Trim() -ne '3.13') { continue }
        & $spec.Exe @($spec.Prefix + @('-m', 'pip', '--version')) 2>$null | Out-Null
        if ($LASTEXITCODE -eq 0) { return $spec }
    }
    return $null
}

function Remove-UnusedPackages {
    foreach ($name in $dropPackages) {
        Get-ChildItem -Path $depsDir -Filter "$name*" -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -eq $name -or $_.Name -like "$name-*" } |
            ForEach-Object { Remove-Item $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }
    }
    Get-ChildItem -Path $depsDir -Filter '_cffi_backend*.pyd' -ErrorAction SilentlyContinue |
        ForEach-Object { Remove-Item $_.FullName -Force -ErrorAction SilentlyContinue }
    # The PyPI wheel ships Linux and stale Windows builds of RenderDoc; the custom
    # 1.47 binaries are copied in afterwards.
    if (Test-Path $libDir) {
        Get-ChildItem -Path $libDir -Filter '*.so' -ErrorAction SilentlyContinue |
            ForEach-Object { Remove-Item $_.FullName -Force -ErrorAction SilentlyContinue }
    }
}

function Install-Packages {
    if (Test-Path $optionalDepsZip) {
        Write-Step "using offline package archive (prebuilt/deps.zip)"
        [System.IO.Compression.ZipFile]::ExtractToDirectory($optionalDepsZip, $depsDir)
        Remove-UnusedPackages
        return
    }

    $pipHost = Get-PipHost
    if (-not $pipHost) {
        throw "no Python 3.13 with pip found (tried 'py -3.13', 'py -3', 'python'). Install Python 3.13, or restore prebuilt/deps.zip."
    }

    New-Item -ItemType Directory -Force -Path $depsDir | Out-Null
    Write-Step "installing pinned packages with $($pipHost.Exe) -m pip"
    $pipArgs = $pipHost.Prefix + @(
        '-m', 'pip', 'install',
        '--disable-pip-version-check',
        '--no-warn-script-location',
        '--no-compile',
        '--target', $depsDir,
        '-r', $requirements
    )
    $proxy = Resolve-Proxy
    if ($proxy) { $pipArgs += @('--proxy', $proxy) }

    & $pipHost.Exe @pipArgs
    if ($LASTEXITCODE -ne 0) {
        throw "pip install failed (exit $LASTEXITCODE). Set HTTPS_PROXY or restore prebuilt/deps.zip."
    }
    if (-not (Test-Path (Join-Path $depsDir 'renderdoc_mcp'))) {
        throw "pip finished but $depsDir\renderdoc_mcp is missing."
    }
    Remove-UnusedPackages
}

function Install-CustomBuild {
    Write-Step "installing custom RenderDoc build $expectedVersion"
    New-Item -ItemType Directory -Force -Path $libDir | Out-Null
    foreach ($name in $prebuiltFiles) {
        Copy-Item (Join-Path $prebuilt $name) (Join-Path $libDir $name) -Force
    }
    Copy-Item $engineDll (Join-Path $libDir 'renderdoc.dll') -Force
}

function Write-Pth {
    # 'import site' is required so pywin32.pth is processed (it appends win32\lib
    # to sys.path, which the MCP Windows helpers depend on).
    $pth = @('python313.zip', '.', 'Lib\site-packages', 'import site')
    Set-Content -Path $pthFile -Value $pth -Encoding Ascii
}

function New-Runtime {
    if (Test-Path $runtime) {
        Write-Step "removing previous runtime"
        try {
            Remove-Item $runtime -Recurse -Force
        } catch {
            throw "cannot remove ${runtime}: $($_.Exception.Message). Stop the renderdoc MCP server (or close the editor) and retry."
        }
    }
    New-Item -ItemType Directory -Path $runtime | Out-Null

    Expand-Interpreter
    Write-Pth
    Install-Packages
    Install-CustomBuild

    Write-Step "verifying runtime"
    if (-not (Invoke-SelfCheck)) {
        throw "self-check failed: 'import renderdoc_mcp, renderdoc' did not report RenderDoc $expectedVersion"
    }

    Set-Content -Path $stampFile -Value $stampValue -Encoding Ascii
    $version = & $pythonExe -c 'import sys; print(sys.version.split()[0])'
    Write-Step "ready: python $version, RenderDoc $expectedVersion"
}

Assert-Prebuilt

if (-not $Force -and (Test-RuntimeReady)) {
    Write-Step "runtime already ready ($stampValue)"
    return
}

New-Runtime

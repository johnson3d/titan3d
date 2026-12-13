#requires -Version 5.1
<#
.SYNOPSIS
Build the RenderDoc replay python module (renderdoc.pyd) from the vendored v1.47 sources.
.DESCRIPTION
Uses the repo's own swig fork under src\qrenderdoc\3rdparty\swig and a self-contained
python 3.13 override directory so no system python site-packages are touched.
Result lands in src\x64\Release\pymodules\ (renderdoc.pyd, renderdoc.dll, renderdoc.py).

Prerequisites (both are gitignored, prepare them once per version bump):
  1. git clone --depth 1 --branch v1.47 https://github.com/baldurk/renderdoc.git src
  2. unpack python-3.13.x-embed-amd64.zip into python313\, then add the headers and
     import library from a full CPython 3.13 install: include\ and libs\python313.lib

After a successful build, refresh the shipped binaries:
  copy src\x64\Release\pymodules\renderdoc.pyd   prebuilt\renderdoc.pyd
  copy <renderdoc-bin>\d3dcompiler_47.dll         prebuilt\d3dcompiler_47.dll

bin\renderdoc.dll is the upstream v1.47 runtime, shared with the engine's RenderDoc
hook; the rebuilt pyd is verified layout-compatible against it by
tests\dll_compat_probe.py, so no second copy lives in prebuilt\. When the pyd moves
to another version, replace bin\renderdoc.dll with the matching build (self-built or
upstream) and re-run that probe.

Then rebuild the runtime with setup.ps1. When the python packages change, refresh
prebuilt\requirements.txt as described in its header.

Offline bundles (prebuilt\python313.zip, prebuilt\deps.zip) are optional and
git-ignored; setup.ps1 downloads/installs instead. Generate them with
`py -3.13 pack_prebuilt.py` only for machines without network access.
#>
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Development')]
    [string]$Configuration = 'Release',
    [string]$PythonOverride = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
if (-not $PythonOverride) { $PythonOverride = Join-Path $root 'python313' }

$msbuildCandidates = @(
    'C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe',
    'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe',
    'C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe'
)
$msbuild = $msbuildCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $msbuild) { throw 'MSBuild.exe not found in known Visual Studio locations.' }

foreach ($required in @('include\Python.h', 'python313.zip', 'libs\python313.lib')) {
    if (-not (Test-Path -LiteralPath (Join-Path $PythonOverride $required))) {
        throw "python override is incomplete, missing $required under $PythonOverride"
    }
}

# Build the project directly instead of through the solution: passing
# /t:pyrenderdoc_module to the sln forwards an unknown target to every project.
$solutionDir = (Join-Path $root 'src') + '\'
$project = Join-Path $root 'src\qrenderdoc\Code\pyrenderdoc\pyrenderdoc_module.vcxproj'

$commonArgs = @(
    "/p:Configuration=$Configuration"
    '/p:Platform=x64'
    "/p:SolutionDir=$solutionDir"
    "/p:VSPythonOverridePath=$PythonOverride"
    '/p:BuildProjectReferences=true'
    '/m'
    '/nologo'
    '/v:m'
)

# The solution links these three breakpad libraries by bare name from
# $(SolutionDir)x64\<cfg>, they are not project references, so build them first.
$prerequisiteProjects = @(
    'src\renderdoc\3rdparty\breakpad\client\windows\common.vcxproj'
    'src\renderdoc\3rdparty\breakpad\client\windows\crash_generation\crash_generation_client.vcxproj'
    'src\renderdoc\3rdparty\breakpad\client\windows\handler\exception_handler.vcxproj'
)

Write-Host "MSBuild   : $msbuild"
Write-Host "Project   : $project"
Write-Host "Python    : $PythonOverride"
Write-Host "Config    : $Configuration|x64 -> renderdoc.pyd"

foreach ($relative in $prerequisiteProjects) {
    Write-Host "Prereq    : $relative"
    & $msbuild (Join-Path $root $relative) @commonArgs
    if ($LASTEXITCODE -ne 0) { throw "prerequisite build failed: $relative" }
}

& $msbuild $project @commonArgs
exit $LASTEXITCODE

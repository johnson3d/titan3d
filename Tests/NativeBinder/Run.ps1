# Run from an x64 Visual Studio Developer PowerShell with the repository SDK.
param([switch]$TestEngine)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$out = Join-Path $root 'intermediate/NativeBinderProbe'
$project = Join-Path $root 'App/CodeTools/CppWeavingTools/CppWeavingTools.csproj'
$test = Join-Path $PSScriptRoot 'NativeBinder.csproj'

function Invoke-BinderCommand([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments
    if ($LASTEXITCODE) { throw "$Program failed ($LASTEXITCODE)" }
}

$oldPath = $env:PATH
Push-Location $root
try {
    if ($TestEngine) {
        $native = Join-Path $root 'binaries/release'
        $env:PATH = "$native;$env:PATH"
        Invoke-BinderCommand dotnet @('run', '--project', $test, '-c', 'Release',
            '--property:TestEngine=true', '--', (Join-Path $native 'Core.Window.dll'))
        return
    }
    Invoke-BinderCommand dotnet @('build', $project, '-c', 'Release', '-v:q')
    $tool = (dotnet msbuild $project -p:Configuration=Release -getProperty:TargetPath).Trim()
    # Scan the same handle exports that the probe compiles, alongside its own test exports.
    # Keep inputs outside the generator's output cleanup scope.
    $sources = New-Item -ItemType Directory -Force -Path (Join-Path $root 'intermediate/NativeBinderProbeSources')
    Copy-Item -LiteralPath "$root/CSharpCode/Base/TtNativeBinder.native.cs", "$PSScriptRoot/CSharpCode/Exports.native.cs" -Destination $sources.FullName
    Invoke-BinderCommand dotnet @($tool, "TitanRoot=$PSScriptRoot", 'Platform=Windows', 'Configuration=Release',
        'BindingBackend=FunctionPointer', "ManagedSources=$($sources.FullName)", "CppOut=$out", "CsOut=$out")
    foreach ($name in 'TitanBinder.cpp2cs.cpp', 'TitanManaged.h', 'TitanBinder.cpp2cs.cs') {
        $source = [IO.File]::ReadAllText((Join-Path $out $name))
        if ($source -match '(?<!\r)\n|\r(?!\n)') {
            throw "Expected Windows CRLF line endings in $name"
        }
    }
    $files = Get-ChildItem -LiteralPath $out -Filter '*.cpp2cs.cpp' -Recurse
    Set-Location $out
    Invoke-BinderCommand cl.exe (@('/nologo','/LD','/EHsc','/std:c++20','/utf-8','/DHasModule_Probe',
        "/I$out", '/Fe:Probe.dll', "$PSScriptRoot/Core.Window/Probe.cpp") + $files.FullName)
    $exports = dumpbin.exe /nologo /exports Probe.dll
    if ($LASTEXITCODE -or ($exports -match 'TSDK_') -or !($exports -match 'Titan_BindApi')) {
        throw 'Unexpected native exports'
    }
    Set-Location $root
    Invoke-BinderCommand dotnet @('run', '--project', $test, '-c', 'Release')
} finally {
    $env:PATH = $oldPath
    Pop-Location
}

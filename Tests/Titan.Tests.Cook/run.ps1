# Cook 调度状态机纯逻辑测试 (假通道, 不起子进程)。
# 被测源码直接编进测试 exe; Engine.Window.dll 只提供协议类型, 取自 binaries\net11.0 (需先构建过一次引擎)。
# 不登记进 EngineAll.sln: 本工程没有 ProjectReference, 进 sln 后干净构建可能先于 Engine.Window 编译而失败。
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$repo = Resolve-Path (Join-Path $here '..\..')
. (Join-Path $repo 'BuildScript\common\common.ps1')
$tfm = Get-TitanTargetFramework
$bin = Join-Path $repo "binaries\$tfm"
if ((Test-Path (Join-Path $bin 'Engine.Window.dll')) -eq $false) {
    Write-Output "missing $bin\Engine.Window.dll, build the engine first"
    exit 2
}

& dotnet build (Join-Path $here 'Titan.Tests.Cook.csproj') -nologo -v:q -p:BuildProjectReferences=false
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$out = Join-Path $repo "intermediate\csharp\Tests\Titan.Tests.Cook\bin\Debug\$tfm"
# 产物路径由根 Directory.Build.props 的 BaseOutputPath 统一改到 intermediate\csharp\<相对路径>\bin,
# 不是工程目录下的 bin\Debug。
# Engine.Window 的运行时依赖不随 Reference 复制, 缺了会在加载协议类型时 FileNotFoundException
Copy-Item (Join-Path $bin '*.dll') $out -Force
& (Join-Path $out 'Titan.Tests.Cook.exe')
exit $LASTEXITCODE

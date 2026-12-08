param([switch]$CoreOnly, [switch]$Loader, [string]$InventorPath = '')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$dotnet = Join-Path $repo '.tools\dotnet\dotnet.exe'
if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = 'dotnet' }
Push-Location $repo
try {
    & $dotnet run --project tests/DogBone.Tests
    if ($LASTEXITCODE -ne 0) { throw '几何算法测试失败。' }
    if (!$CoreOnly) {
        $testArgs = @('run', '--project', 'tests/DogBone.InventorTests')
        if ($InventorPath) { $testArgs += @('--property', "InventorPath=$InventorPath") }
        if ($Loader) { $testArgs += @('--', '--loader') }
        & $dotnet @testArgs
        if ($LASTEXITCODE -ne 0) { throw 'Inventor 测试未通过，见 artifacts 下的报告。脚本只连接已运行的 Inventor。' }
        if (!$Loader) {
            $pickingArgs = @('run', '--project', 'tests/DogBone.InventorTests')
            if ($InventorPath) { $pickingArgs += @('--property', "InventorPath=$InventorPath") }
            $pickingArgs += @('--', '--picking')
            & $dotnet @pickingArgs
            if ($LASTEXITCODE -ne 0) { throw '模型点选测试未通过，见 artifacts/picking-tests.json。' }
        }
    }
} finally { Pop-Location }

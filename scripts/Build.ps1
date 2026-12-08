param([string]$DotNet = '', [string]$InventorPath = '')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (!$DotNet) {
    $localDotNet = Join-Path $repo '.tools\dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $localDotNet) { $DotNet = $localDotNet } else { $DotNet = 'dotnet' }
}
$packageVersion = '0.1.52'
$package = Join-Path $repo "dist\DogBone-$packageVersion"
$payload = Join-Path $package 'payload'
# Clear the previous payload so stale private Inventor PIA copies cannot survive a publish.
if (Test-Path -LiteralPath $payload) { Remove-Item -LiteralPath $payload -Recurse -Force }
$publishArgs = @('publish', (Join-Path $repo 'src\DogBone.AddIn\DogBone.AddIn.csproj'), '-c', 'Release', '--self-contained', 'false', '-o', (Join-Path $package 'payload'))
if ($InventorPath) { $publishArgs += "-p:InventorPath=$InventorPath" }
& $DotNet @publishArgs
if ($LASTEXITCODE -ne 0) { throw '插件编译失败。' }
foreach ($name in @('Autodesk.Inventor.Interop.dll', 'Autodesk.Inventor.Interop.xml', 'stdole.dll')) {
    $stale = Join-Path $payload $name
    if (Test-Path -LiteralPath $stale) { Remove-Item -LiteralPath $stale -Force }
}
New-Item -ItemType Directory -Force -Path (Join-Path $package 'scripts') | Out-Null
Copy-Item -LiteralPath (Join-Path $repo 'packaging\Autodesk.DogBone.Inventor.addin') -Destination $package -Force
Copy-Item -LiteralPath (Join-Path $repo 'packaging\安装.cmd') -Destination $package -Force
Copy-Item -LiteralPath (Join-Path $repo 'packaging\升级.cmd') -Destination $package -Force
foreach ($name in @('Install.ps1', 'Uninstall.ps1', 'Upgrade.ps1')) { Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination (Join-Path $package 'scripts') -Force }
foreach ($name in @('README.md', 'TESTING.md')) { Copy-Item -LiteralPath (Join-Path $repo $name) -Destination $package -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $package 'reports') | Out-Null
foreach ($name in @('core-tests.json', 'dock-keyboard.json', 'inventor-tests.json', 'picking-tests.json', 'loader-tests.json', 'installer-tests.json', 'upgrade-tests.json')) {
    $packagedReport = Join-Path $package "reports\$name"
    if (Test-Path -LiteralPath $packagedReport) { Remove-Item -LiteralPath $packagedReport }
    $report = Join-Path $repo "artifacts\$name"
    if (!(Test-Path -LiteralPath $report)) { continue }
    $result = Get-Content -LiteralPath $report -Raw -Encoding UTF8 | ConvertFrom-Json
    $current = switch ($name) {
        'core-tests.json' { @($result | Where-Object { !$_.passed }).Count -eq 0 }
        'dock-keyboard.json' { $result.version -eq "$packageVersion.0" -and $result.status -eq 'passed' }
        'inventor-tests.json' { $result.addInVersion -eq "$packageVersion.0" -and $result.status -eq 'passed' }
        'picking-tests.json' { $result.addInVersion -eq "$packageVersion.0" -and $result.status -eq 'passed' }
        'loader-tests.json' { $result.passed -and $result.loadedLocation -like "*\$packageVersion\*" }
        'installer-tests.json' { $result.passed -and $result.version -eq $packageVersion }
        'upgrade-tests.json' { $result.passed -and $result.version -eq $packageVersion }
    }
    if ($current) { Copy-Item -LiteralPath $report -Destination (Join-Path $package 'reports') -Force }
}
foreach ($name in @('dialog-Relief.png', 'dialog-Relief-Direction.png')) {
    $packagedImage = Join-Path $package "reports\$name"
    if (Test-Path -LiteralPath $packagedImage) { Remove-Item -LiteralPath $packagedImage }
    if (Test-Path -LiteralPath (Join-Path $package 'reports\inventor-tests.json')) {
        $image = Join-Path $repo "artifacts\$name"
        if (Test-Path -LiteralPath $image) { Copy-Item -LiteralPath $image -Destination (Join-Path $package 'reports') -Force }
    }
}
foreach ($name in @('native-ribbon.png', 'native-properties-relief.png', 'native-properties-fingers.png')) {
    $packagedImage = Join-Path $package "reports\$name"
    if (Test-Path -LiteralPath $packagedImage) { Remove-Item -LiteralPath $packagedImage }
    if (Test-Path -LiteralPath (Join-Path $package 'reports\loader-tests.json')) {
        $image = Join-Path $repo "artifacts\$name"
        if (Test-Path -LiteralPath $image) { Copy-Item -LiteralPath $image -Destination (Join-Path $package 'reports') -Force }
    }
}
$upgradeName = "DogBone-$packageVersion-Upgrade"
$upgrade = Join-Path $repo "dist\$upgradeName"
if (Test-Path -LiteralPath $upgrade) { Remove-Item -LiteralPath $upgrade -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $upgrade 'scripts') | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $upgrade 'payload') | Out-Null
Copy-Item -Path (Join-Path $package 'payload\*') -Destination (Join-Path $upgrade 'payload') -Force
foreach ($name in @('Install.ps1', 'Upgrade.ps1')) { Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination (Join-Path $upgrade 'scripts') -Force }
foreach ($name in @('Autodesk.DogBone.Inventor.addin', '升级.cmd', '升级说明.md')) { Copy-Item -LiteralPath (Join-Path $repo "packaging\$name") -Destination $upgrade -Force }
$upgradeZip = Join-Path $repo "dist\$upgradeName.zip"
Compress-Archive -Path $upgrade -DestinationPath $upgradeZip -Force
New-Item -ItemType Directory -Force -Path (Join-Path $package '升级包') | Out-Null
Copy-Item -LiteralPath $upgradeZip -Destination (Join-Path $package '升级包') -Force
Copy-Item -LiteralPath (Join-Path $repo 'packaging\升级说明.md') -Destination (Join-Path $package '升级包') -Force
Compress-Archive -Path $package -DestinationPath (Join-Path $repo "dist\DogBone-$packageVersion.zip") -Force
Write-Host "测试包：$package"
Write-Host "独立升级包：$upgradeZip"








param([ValidateSet('2026', '2027')][string]$Version = '2027', [string]$PackageRoot = '', [string]$AddinsRoot = '')
$ErrorActionPreference = 'Stop'
$owner = '{3F2D8B19-41B9-4D91-A2E5-7AD99135D4B1}'
if (!$PackageRoot) {
    $PackageRoot = Split-Path $PSScriptRoot -Parent
    if (!(Test-Path -LiteralPath (Join-Path $PackageRoot 'payload\DogBone.AddIn.dll'))) { $PackageRoot = Join-Path $PackageRoot 'dist\DogBone-0.1.31' }
}
if (!(Test-Path -LiteralPath (Join-Path $PackageRoot 'payload\DogBone.AddIn.dll'))) { throw '未找到插件文件，请先构建或解压完整测试包。' }
$packageVersion = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $PackageRoot 'payload\DogBone.AddIn.dll')).Version.ToString(3)
if (!$AddinsRoot) { $AddinsRoot = Join-Path $env:APPDATA "Autodesk\Inventor $Version\Addins" }
$root = [IO.Path]::GetFullPath($AddinsRoot)
$destination = [IO.Path]::GetFullPath((Join-Path $root 'DogBone.V1'))
$manifestPath = Join-Path $root 'Autodesk.DogBone.Inventor.addin'
[xml]$manifest = Get-Content -LiteralPath (Join-Path $PackageRoot 'Autodesk.DogBone.Inventor.addin') -Raw -Encoding UTF8
if ($manifest.Addin.ClientId -ne $owner) { throw '测试包标识不匹配。' }
if (Test-Path -LiteralPath $destination) {
    $marker = Join-Path $destination '.dogbone-owned'
    if (!(Test-Path -LiteralPath $marker) -or (Get-Content -LiteralPath $marker -Raw).Trim() -ne $owner) { throw '目标文件夹不属于本插件，停止覆盖。' }
}
if (Test-Path -LiteralPath $manifestPath) {
    [xml]$existing = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8
    if ($existing.Addin.ClientId -ne $owner) { throw '现有插件清单标识不同，停止覆盖。' }
}
New-Item -ItemType Directory -Force -Path $destination | Out-Null
Set-Content -LiteralPath (Join-Path $destination '.dogbone-owned') -Value $owner -Encoding UTF8
$versionDirectory = Join-Path $destination $packageVersion
New-Item -ItemType Directory -Force -Path $versionDirectory | Out-Null
try { Copy-Item -Path (Join-Path $PackageRoot 'payload\*') -Destination $versionDirectory -Force }
catch { throw "无法复制插件。请先在 Inventor 附加模块管理器卸载本插件，或关闭 Inventor 后安装。$($_.Exception.Message)" }
$manifest.Addin.Assembly = [string](Join-Path $versionDirectory 'DogBone.AddIn.dll')
$manifest.Save($manifestPath)
Write-Host "已安装到当前用户 Inventor $Version：$manifestPath"
Write-Host '在附加模块管理器中刷新并加载“板件连接”，或下次正常启动 Inventor 后加载。脚本不会启动 Inventor。'

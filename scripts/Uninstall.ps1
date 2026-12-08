param([ValidateSet('2026', '2027')][string]$Version = '2027', [string]$AddinsRoot = '')
$ErrorActionPreference = 'Stop'
$owner = '{3F2D8B19-41B9-4D91-A2E5-7AD99135D4B1}'
if (!$AddinsRoot) { $AddinsRoot = Join-Path $env:APPDATA "Autodesk\Inventor $Version\Addins" }
$root = [IO.Path]::GetFullPath($AddinsRoot).TrimEnd('\')
$destination = [IO.Path]::GetFullPath((Join-Path $root 'DogBone.V1'))
if ([IO.Path]::GetDirectoryName($destination) -ne $root) { throw '卸载路径校验失败。' }
$manifestPath = Join-Path $root 'Autodesk.DogBone.Inventor.addin'
if (Test-Path -LiteralPath $destination) {
    $marker = Join-Path $destination '.dogbone-owned'
    if (!(Test-Path -LiteralPath $marker) -or (Get-Content -LiteralPath $marker -Raw).Trim() -ne $owner) { throw '目标文件夹不属于本插件，停止删除。' }
}
if (Test-Path -LiteralPath $manifestPath) {
    [xml]$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8
    if ($manifest.Addin.ClientId -ne $owner) { throw '现有插件清单标识不同，停止删除。' }
}
if (Test-Path -LiteralPath $destination) { Remove-Item -LiteralPath $destination -Recurse -Force }
if (Test-Path -LiteralPath $manifestPath) { Remove-Item -LiteralPath $manifestPath -Force }
Write-Host '已卸载当前用户的板件连接测试插件；模型文件未删除。'

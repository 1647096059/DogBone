param([ValidateSet('', '2026', '2027')][string]$Version = '', [string]$PackageRoot = '', [string]$AddinsRoot = '')
$ErrorActionPreference = 'Stop'
$owner = '{3F2D8B19-41B9-4D91-A2E5-7AD99135D4B1}'
if (!$PackageRoot) { $PackageRoot = Split-Path $PSScriptRoot -Parent }
$payload = Join-Path $PackageRoot 'payload\DogBone.AddIn.dll'
if (!(Test-Path -LiteralPath $payload)) { throw '未找到升级文件，请完整解压升级包后再运行。' }
$newVersion = [Reflection.AssemblyName]::GetAssemblyName($payload).Version
if (Get-Process -Name Inventor -ErrorAction SilentlyContinue) { throw '请保存工作并关闭所有 Inventor 窗口，然后重新运行升级。脚本不会自动关闭 Inventor。' }
$targets = @()
if ($AddinsRoot) {
    if (!$Version) { $Version = '2027' }
    $targets += [pscustomobject]@{ Version = $Version; Root = $AddinsRoot }
} else {
    $versions = if ($Version) { @($Version) } else { @('2026', '2027') }
    foreach ($year in $versions) {
        $root = Join-Path $env:APPDATA "Autodesk\Inventor $year\Addins"
        if (Test-Path -LiteralPath (Join-Path $root 'Autodesk.DogBone.Inventor.addin')) {
            $targets += [pscustomobject]@{ Version = $year; Root = $root }
        }
    }
}
if (!$targets.Count) { throw '当前用户没有找到已安装的板件连接插件。首次使用请运行完整安装包中的“安装.cmd”。' }
# Validate every target before changing any installation.
foreach ($target in $targets) {
    $manifestPath = Join-Path $target.Root 'Autodesk.DogBone.Inventor.addin'
    if (!(Test-Path -LiteralPath $manifestPath)) { throw '未找到旧版插件清单，升级停止；首次使用请运行“安装.cmd”。' }
    [xml]$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8
    if ($manifest.Addin.ClientId -ne $owner) { throw '现有插件清单标识不同，停止升级。' }
    $marker = Join-Path $target.Root 'DogBone.V1\.dogbone-owned'
    if (!(Test-Path -LiteralPath $marker) -or (Get-Content -LiteralPath $marker -Raw).Trim() -ne $owner) { throw '目标文件夹不属于本插件，停止升级。' }
    $assembly = [string]$manifest.Addin.Assembly
    if (![IO.Path]::IsPathRooted($assembly)) { $assembly = Join-Path $target.Root $assembly }
    if (!(Test-Path -LiteralPath $assembly)) { throw '旧版插件文件缺失，请使用完整安装包重新安装。' }
    $oldVersion = [Reflection.AssemblyName]::GetAssemblyName($assembly).Version
    if ($oldVersion -gt $newVersion) { throw "已安装版本 $oldVersion 比升级包 $newVersion 更新，停止降级。" }
    $target | Add-Member -NotePropertyName OldVersion -NotePropertyValue $oldVersion.ToString(3)
}
foreach ($target in $targets) {
    Write-Host "正在升级 Inventor $($target.Version)：$($target.OldVersion) → $($newVersion.ToString(3))"
    & (Join-Path $PSScriptRoot 'Install.ps1') -Version $target.Version -PackageRoot $PackageRoot -AddinsRoot $target.Root
}
Write-Host '升级完成。正常打开 Inventor 即可使用新版；已有模型和插件历史节点保留。'

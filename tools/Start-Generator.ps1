[CmdletBinding()]
param(
    [string]$SolidWorksInteropDir = $env:SolidWorksInteropDir,
    [switch]$PrepareOnly
)
$ErrorActionPreference = 'Stop'
$folder = $PSScriptRoot
$exe = Join-Path $folder 'SolidWorksTemplateBatchGenerator.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw '请先解压完整的 win-x64 发布包，或从源码运行 build.ps1。' }
$names = @('SolidWorks.Interop.sldworks.dll', 'SolidWorks.Interop.swconst.dll')
function Resolve-SwInterop([string]$location) {
    $choices = @()
    if ($location) {
        $choices += $location
    } else {
        $keys = Get-ChildItem -LiteralPath 'HKLM:\SOFTWARE\SolidWorks' -ErrorAction SilentlyContinue |
            Where-Object { $_.PSChildName -match '^SOLIDWORKS( \d{4})?$' } | Sort-Object PSChildName -Descending
        foreach ($key in $keys) {
            $setup = Get-ItemProperty -LiteralPath (Join-Path $key.PSPath 'Setup') -ErrorAction SilentlyContinue
            if ($setup.'SolidWorks Folder') { $choices += $setup.'SolidWorks Folder' }
        }
        $choices += (Join-Path $env:ProgramFiles 'SOLIDWORKS Corp\SOLIDWORKS')
    }
    foreach ($candidate in ($choices | Select-Object -Unique)) {
        foreach ($dir in @($candidate, (Join-Path $candidate 'api\redist'))) {
            if ((Test-Path -LiteralPath (Join-Path $dir $names[0]) -PathType Leaf) -and
                (Test-Path -LiteralPath (Join-Path $dir $names[1]) -PathType Leaf)) { return (Resolve-Path -LiteralPath $dir).Path }
        }
    }
    throw '找不到两份 SOLIDWORKS Interop DLL。请用 -SolidWorksInteropDir 指定安装目录，详见 README。'
}
$interop = Resolve-SwInterop $SolidWorksInteropDir
foreach ($name in $names) {
    $source = Join-Path $interop $name
    $target = Join-Path $folder $name
    if (-not (Test-Path -LiteralPath $target) -or (Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
        Copy-Item -LiteralPath $source -Destination $target -Force
    }
}
Write-Host "SOLIDWORKS Interop   $interop"
if (-not $PrepareOnly) { Start-Process -FilePath $exe -WorkingDirectory $folder }


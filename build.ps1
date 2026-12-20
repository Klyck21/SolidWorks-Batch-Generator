[CmdletBinding()]
param(
    [string]$SolidWorksInteropDir = $env:SolidWorksInteropDir,
    [string]$BuildDirectory = (Join-Path $PSScriptRoot 'build')
)
$ErrorActionPreference = 'Stop'
if (-not $SolidWorksInteropDir) { throw '请用 -SolidWorksInteropDir 指定本机 SOLIDWORKS Interop DLL 所在目录。' }
$interop = (Resolve-Path -LiteralPath $SolidWorksInteropDir).Path
foreach ($file in @('SolidWorks.Interop.sldworks.dll','SolidWorks.Interop.swconst.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $interop $file) -PathType Leaf)) { throw "指定目录中缺少 $file" }
}
$project = Join-Path $PSScriptRoot 'src\SolidWorksTemplateBatchGenerator\SolidWorksTemplateBatchGenerator.csproj'
$output = Join-Path ([IO.Path]::GetFullPath($BuildDirectory)) 'SolidWorksTemplateBatchGenerator'
$feed = Join-Path ([IO.Path]::GetFullPath($BuildDirectory)) '_empty-nuget-feed'
New-Item -ItemType Directory -Force -Path $output, $feed | Out-Null
dotnet restore $project --source $feed "-p:SolidWorksInteropDir=$interop"
if ($LASTEXITCODE -ne 0) { throw '还原失败，请检查 .NET SDK 和 .NET Framework 4.8 Developer Pack。' }
dotnet build $project -c Release --no-restore "-p:SolidWorksInteropDir=$interop" -o $output
if ($LASTEXITCODE -ne 0) { throw '编译失败，请检查编译信息。' }
foreach ($name in @('Start-Generator.ps1','Start-Generator.cmd')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "tools\$name") -Destination $output -Force
}
$demo = Join-Path $output 'examples'
New-Item -ItemType Directory -Force -Path $demo | Out-Null
foreach ($name in @('DemoRing.csv','CreateDemo.cs','CreateDemo.cmd')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "examples\$name") -Destination $demo -Force
}
Write-Host "编译完成，运行 $output\Start-Generator.cmd"


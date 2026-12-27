param(
    [Parameter(Mandatory)][string]$Game,
    [string]$Python = 'python',
    [switch]$Reindex
)
$ErrorActionPreference = 'Stop'
$compiler = 'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe'
$data = Join-Path $Game 'EscapeFromTarkov_Data'
$managed = Join-Path $data 'Managed'
$build = Join-Path $PSScriptRoot 'build'
$catalog = Join-Path $build 'Catalog.tsv'
$indexer = Join-Path $PSScriptRoot 'Index.py'
$plugin = Join-Path $build 'BepInEx\plugins\StreetsLite.dll'
New-Item -ItemType Directory -Force -Path (Split-Path $plugin) | Out-Null
if ($Reindex -or !(Test-Path -LiteralPath $catalog) -or
    (Get-Item $indexer).LastWriteTime -gt (Get-Item $catalog).LastWriteTime) {
    & $Python $indexer $data $catalog
    if ($LASTEXITCODE) { throw 'Catalog generation failed' }
}
$references = foreach ($name in @('Assembly-CSharp','Comfort','UnityEngine','UnityEngine.CoreModule',
    'UnityEngine.PhysicsModule','UnityEngine.InputLegacyModule','UnityEngine.TerrainModule',
    'UnityEngine.ParticleSystemModule','UnityEngine.WindModule','netstandard')) {
    "/r:$managed\$name.dll"
}
$references += "/r:$Game\BepInEx\core\0Harmony.dll"
$sources = Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | Select-Object -ExpandProperty FullName
& $compiler /nologo /optimize+ /target:library /codepage:65001 "/out:$plugin" "/resource:$catalog,Catalog.tsv" "/r:$Game\BepInEx\core\BepInEx.dll" @references @sources
if ($LASTEXITCODE) { throw 'Compilation failed' }
Compress-Archive -LiteralPath (Join-Path $build 'BepInEx') -DestinationPath (Join-Path $build 'StreetsLite.zip') -Force
Write-Output $plugin

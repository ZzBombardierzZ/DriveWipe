# Builds standalone, single-file DriveWipe.exe (GUI) and drivewipe-cli.exe (CLI) into .\dist
# No .NET install is needed on the machine that runs them.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory $dist | Out-Null

foreach ($proj in 'DriveWipe.App', 'DriveWipe.Cli') {
    # Each project gets its own publish folder: single-file publish cleans its output folder.
    $out = Join-Path $root "artifacts\publish\$proj"
    dotnet publish (Join-Path $root "src\$proj") -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
        -o $out
    if ($LASTEXITCODE -ne 0) { throw "publish of $proj failed" }
    Copy-Item (Join-Path $out '*.exe') $dist
}
Get-ChildItem $dist | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }

<#
.SYNOPSIS
  Publishes Cantibeam for win-x64 as a single file and builds the NSIS installer.
.PARAMETER Version
  Version number, e.g. 2026.0. Defaults to the <Version> in Directory.Build.props.
.PARAMETER MakeNsis
  Path to makensis.exe. Defaults to makensis on PATH or the standard install location.
#>
param(
    [string]$Version,
    [string]$MakeNsis
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if (-not $Version) {
    $Version = ([xml](Get-Content "$root\Directory.Build.props")).Project.PropertyGroup.Version | Select-Object -First 1
}
if (-not $MakeNsis) {
    $MakeNsis = (Get-Command makensis -ErrorAction SilentlyContinue).Source
    if (-not $MakeNsis) { $MakeNsis = "${env:ProgramFiles(x86)}\NSIS\makensis.exe" }
}
if (-not (Test-Path $MakeNsis)) { throw "makensis not found. Install NSIS 3 (https://nsis.sourceforge.io) or pass -MakeNsis." }

$publish = "$root\artifacts\publish\win-x64"
$output = "$root\artifacts\installer"
New-Item -ItemType Directory -Force $output | Out-Null

dotnet publish "$root\src\Cantibeam.App\Cantibeam.App.csproj" -c Release -r win-x64 -o $publish -p:Version=$Version
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

$parts = @($Version.Split('-')[0].Split('.') | ForEach-Object { [int]$_ })
while ($parts.Count -lt 4) { $parts += 0 }
$fileVersion = ($parts[0..3] -join '.')

& $MakeNsis /V3 "/DVERSION=$Version" "/DFILE_VERSION=$fileVersion" "/DSOURCE_DIR=$publish" "/DOUTPUT_DIR=$output" "$root\installer\cantibeam.nsi"
if ($LASTEXITCODE -ne 0) { throw "makensis failed" }

Get-ChildItem $output -Filter *.exe | ForEach-Object {
    $hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $($_.Name)" | Set-Content "$($_.FullName).sha256" -Encoding ascii
    Write-Host "Built $($_.FullName)`nSHA-256 $hash"
}

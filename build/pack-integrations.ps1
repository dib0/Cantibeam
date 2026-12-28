<#
.SYNOPSIS
    Packs the Stream Deck plugin and the Bitfocus Companion module for a release.
.DESCRIPTION
    Writes artifacts/integrations/Cantibeam.streamDeckPlugin, which the Elgato Stream Deck program installs on a
    double-click (a zip of the plugin folder), and cantibeam-<version>.tgz, which Companion imports on its Modules
    page. The tests of both run first.
.PARAMETER Output
    Folder for both files. Defaults to artifacts/integrations.
#>
param([string]$Output)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$output = if ($Output) { $Output } else { "$root\artifacts\integrations" }
New-Item -ItemType Directory -Force $output | Out-Null

node --test "$root/integrations/streamdeck/test/*.test.js"
if ($LASTEXITCODE -ne 0) { throw "The Stream Deck plugin's tests failed" }

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$folder = Get-Item "$root\integrations\streamdeck\io.github.dib0.cantibeam.sdPlugin"
$plugin = "$output\Cantibeam.streamDeckPlugin"
Remove-Item $plugin -ErrorAction SilentlyContinue
$zip = [System.IO.Compression.ZipFile]::Open($plugin, 'Create')
try {
    Get-ChildItem $folder.FullName -Recurse -File | ForEach-Object {
        $name = $folder.Name + '/' + $_.FullName.Substring($folder.FullName.Length + 1).Replace('\', '/')
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $name) | Out-Null
    }
}
finally {
    $zip.Dispose()
}
Write-Host "Built $plugin"

Push-Location "$root\integrations\companion"
try {
    npm ci --no-audit --no-fund
    if ($LASTEXITCODE -ne 0) { throw "npm ci failed for the Companion module" }
    npm test
    if ($LASTEXITCODE -ne 0) { throw "The Companion module's tests failed" }
    Remove-Item *.tgz -ErrorAction SilentlyContinue
    npx companion-module-build
    if ($LASTEXITCODE -ne 0) { throw "companion-module-build failed" }
    Move-Item *.tgz $output -Force
}
finally {
    Pop-Location
}
Get-ChildItem $output -Filter *.tgz | ForEach-Object { Write-Host "Built $($_.FullName)" }

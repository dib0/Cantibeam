<#
.SYNOPSIS
    Packs the Stream Deck plugin and the Bitfocus Companion module for a release.
.DESCRIPTION
    Writes artifacts/integrations/Cantibeam.streamDeckPlugin, which the Elgato Stream Deck program installs on a
    double-click: a zip of the plugin folder. The plugin's tests run first.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$output = "$root\artifacts\integrations"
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

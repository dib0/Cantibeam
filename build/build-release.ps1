#requires -Version 7
<#
.SYNOPSIS
  Builds everything of a release that this computer can build, into artifacts/latest.
.DESCRIPTION
  Empties artifacts/latest first, so it only ever holds one release, and then fills it with:
    - the Windows installer (build-installer.ps1; needs NSIS 3),
    - the Linux tarballs for x64 and ARM64 (publish-linux.sh; needs bash, Git for Windows has one),
    - the Stream Deck plugin and the Companion module (pack-integrations.ps1; needs Node.js),
    - the Android app (needs the MAUI android workload and a JDK 17+): with a keystore an AAB for Google Play
      and an APK, both signed with its key; without one a test APK signed with the debug key.
  What is needed is looked for before anything is removed. When a step fails the folder is emptied again: it
  holds a whole release or nothing.
  The macOS app is not built here: it needs a Mac (publish-macos.sh, or the macos.yml workflow on the release tag).
.PARAMETER Version
  Version number, e.g. 2027.4. Defaults to the <Version> in Directory.Build.props.
.PARAMETER Skip
  Parts to leave out: Installer, Linux, Integrations, Android.
.PARAMETER MakeNsis
  Path to makensis.exe. Defaults to makensis on PATH, the standard install location, or a portable NSIS
  unpacked under artifacts/tools.
.PARAMETER JavaSdk
  Folder of a JDK 17 or later for the Android build. Defaults to the newest one under Program Files.
.PARAMETER AndroidKeystore
  The keystore with the upload key for Google Play. Defaults to the environment variable
  CANTIBEAM_ANDROID_KEYSTORE. Its password is read from CANTIBEAM_ANDROID_KEYSTORE_PASSWORD, and that of the
  key from CANTIBEAM_ANDROID_KEY_PASSWORD when it has one of its own: passwords are never arguments.
.PARAMETER AndroidKeyAlias
  The name of the key in the keystore. Defaults to the environment variable CANTIBEAM_ANDROID_KEY_ALIAS.
.PARAMETER CertificateFile
  Passed on to build-installer.ps1, as are CertificateThumbprint and RequireSigning.
#>
param(
    [string]$Version,
    [ValidateSet('Installer', 'Linux', 'Integrations', 'Android')][string[]]$Skip = @(),
    [string]$MakeNsis,
    [string]$JavaSdk,
    [string]$AndroidKeystore = $env:CANTIBEAM_ANDROID_KEYSTORE,
    [string]$AndroidKeyAlias = $env:CANTIBEAM_ANDROID_KEY_ALIAS,
    [string]$CertificateFile,
    [string]$CertificateThumbprint,
    [switch]$RequireSigning
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$latest = "$root\artifacts\latest"

if (-not $Version) {
    $Version = ([xml](Get-Content "$root\Directory.Build.props")).Project.PropertyGroup.Version | Select-Object -First 1
}
$parts = @('Installer', 'Linux', 'Integrations', 'Android') | Where-Object { $_ -notin $Skip }
$notBuilt = @($Skip | ForEach-Object { "$_ (skipped)" })
if (-not $IsWindows -and 'Installer' -in $parts) {
    $parts = $parts | Where-Object { $_ -ne 'Installer' }
    $notBuilt += 'Installer (needs Windows)'
}

# Everything that is needed, before anything is removed.
if ('Installer' -in $parts) {
    if (-not $MakeNsis) { $MakeNsis = (Get-Command makensis -ErrorAction SilentlyContinue).Source }
    if (-not $MakeNsis -and (Test-Path "${env:ProgramFiles(x86)}\NSIS\makensis.exe")) { $MakeNsis = "${env:ProgramFiles(x86)}\NSIS\makensis.exe" }
    if (-not $MakeNsis -and (Test-Path "$root\artifacts\tools")) {
        $MakeNsis = Get-ChildItem "$root\artifacts\tools" -Recurse -Filter makensis.exe | Where-Object { $_.Directory.Name -ne 'Bin' } |
            Sort-Object FullName | Select-Object -Last 1 -ExpandProperty FullName
    }
    if (-not $MakeNsis -or -not (Test-Path $MakeNsis)) {
        throw "makensis not found. Install NSIS 3 (https://nsis.sourceforge.io), unpack its zip under artifacts\tools, pass -MakeNsis, or use -Skip Installer."
    }
}
if ('Linux' -in $parts) {
    $bash = if ($IsWindows) {
        # Not the bash.exe of WSL in System32, which sees other paths.
        @("$env:ProgramFiles\Git\bin\bash.exe", (Get-Command bash -ErrorAction SilentlyContinue).Source) |
            Where-Object { $_ -and (Test-Path $_) -and $_ -notlike "$env:SystemRoot\*" } | Select-Object -First 1
    } else { (Get-Command bash -ErrorAction SilentlyContinue).Source }
    if (-not $bash) { throw "bash not found (Git for Windows has one). Install it or use -Skip Linux." }
}
if ('Integrations' -in $parts) {
    if (-not (Get-Command node -ErrorAction SilentlyContinue)) { throw "Node.js not found. Install it or use -Skip Integrations." }
    # The Companion module's tests make a certificate with openssl; Git for Windows has one.
    if (-not (Get-Command openssl -ErrorAction SilentlyContinue)) {
        if (-not (Test-Path "$env:ProgramFiles\Git\mingw64\bin\openssl.exe")) { throw "openssl not found (Git for Windows has one). Install it or use -Skip Integrations." }
        $env:PATH += ";$env:ProgramFiles\Git\mingw64\bin"
    }
}
if ('Android' -in $parts -and -not $JavaSdk -and $IsWindows) {
    $JavaSdk = Get-ChildItem "$env:ProgramFiles\Java", "$env:ProgramFiles\Microsoft", "$env:ProgramFiles\Eclipse Adoptium" -Directory -Filter 'jdk-*' -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^jdk-(\d+)' -and [int]$Matches[1] -ge 17 } |
        Sort-Object { [int]($_.Name -replace '^jdk-(\d+).*', '$1') } | Select-Object -Last 1 -ExpandProperty FullName
    if (-not $JavaSdk) { throw "No JDK 17 or later found for the Android build. Pass -JavaSdk or use -Skip Android." }
}
if ('Android' -in $parts -and $AndroidKeystore) {
    if (-not (Test-Path $AndroidKeystore -PathType Leaf)) { throw "The Android keystore $AndroidKeystore does not exist." }
    $AndroidKeystore = (Resolve-Path $AndroidKeystore).Path
    if (-not $AndroidKeyAlias) { throw "The Android keystore needs the name of its key: pass -AndroidKeyAlias or set CANTIBEAM_ANDROID_KEY_ALIAS." }
    if (-not $env:CANTIBEAM_ANDROID_KEYSTORE_PASSWORD) { throw "Set CANTIBEAM_ANDROID_KEYSTORE_PASSWORD to the password of the Android keystore." }
}

$commit = (git -C $root rev-parse --short HEAD)
if (git -C $root status --porcelain) { Write-Warning "The working folder has changes that are not committed: this build is not the same as commit $commit." }
Write-Host "Cantibeam $Version from $commit -> $latest" -ForegroundColor Cyan

function Clear-Folder([string]$folder) {
    if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }
}

# A tarball made on Windows loses which files may be run, so there it is written here, with those marks.
function Write-Tarball([string]$folder, [string]$tarball) {
    $name = Split-Path $folder -Leaf
    $runs = 'cantibeam', 'install.sh'
    $gzip = [System.IO.Compression.GZipStream]::new([System.IO.File]::Create($tarball), [System.IO.Compression.CompressionLevel]::Optimal)
    $tar = [System.Formats.Tar.TarWriter]::new($gzip, [System.Formats.Tar.TarEntryFormat]::Ustar, $false)
    try {
        $entry = [System.Formats.Tar.UstarTarEntry]::new([System.Formats.Tar.TarEntryType]::Directory, "$name/")
        $entry.Mode = [System.IO.UnixFileMode]0x1ED   # 755
        $tar.WriteEntry($entry)
        foreach ($file in Get-ChildItem $folder -File | Sort-Object Name) {
            $entry = [System.Formats.Tar.UstarTarEntry]::new([System.Formats.Tar.TarEntryType]::RegularFile, "$name/$($file.Name)")
            $entry.Mode = [System.IO.UnixFileMode]$(if ($file.Name -in $runs) { 0x1ED } else { 0x1A4 })   # 755 or 644
            $entry.ModificationTime = $file.LastWriteTimeUtc
            $entry.DataStream = $file.OpenRead()
            try { $tar.WriteEntry($entry) } finally { $entry.DataStream.Dispose() }
        }
    }
    finally {
        $tar.Dispose()
    }
    $hash = (Get-FileHash $tarball -Algorithm SHA256).Hash.ToLowerInvariant()
    [System.IO.File]::WriteAllText("$tarball.sha256", "$hash  $(Split-Path $tarball -Leaf)`n")
}

Clear-Folder $latest
New-Item -ItemType Directory -Force $latest | Out-Null
try {
    if ('Installer' -in $parts) {
        Write-Host "`n== Windows installer ==" -ForegroundColor Cyan
        Clear-Folder "$root\artifacts\publish\win-x64"
        $signing = @{}
        if ($CertificateFile) { $signing.CertificateFile = $CertificateFile }
        if ($CertificateThumbprint) { $signing.CertificateThumbprint = $CertificateThumbprint }
        if ($RequireSigning) { $signing.RequireSigning = $true }
        & "$PSScriptRoot\build-installer.ps1" -Version $Version -MakeNsis $MakeNsis -Output $latest @signing
    }

    if ('Linux' -in $parts) {
        foreach ($rid in 'linux-x64', 'linux-arm64') {
            Write-Host "`n== Linux tarball, $rid ==" -ForegroundColor Cyan
            Clear-Folder "$root\artifacts\publish\$rid"
            & $bash ("$PSScriptRoot\publish-linux.sh" -replace '\\', '/') $Version $rid ($latest -replace '\\', '/')
            if ($LASTEXITCODE -ne 0) { throw "publish-linux.sh failed for $rid" }
            $folder = "$latest\cantibeam-$Version-$rid"
            if ($IsWindows) { Write-Tarball $folder "$folder.tar.gz" }
            Remove-Item $folder -Recurse -Force
        }
    }

    if ('Integrations' -in $parts) {
        Write-Host "`n== Stream Deck plugin and Companion module ==" -ForegroundColor Cyan
        & "$PSScriptRoot\pack-integrations.ps1" -Output $latest
    }

    if ('Android' -in $parts) {
        Write-Host "`n== Android app ($($AndroidKeystore ? 'AAB and APK, signed with the keystore' : 'test APK')) ==" -ForegroundColor Cyan
        $project = "$root\src\Cantibeam.Mobile"
        $publish = "$project\bin\Release\net11.0-android\publish"
        Clear-Folder $publish
        $arguments = @('-f', 'net11.0-android', '-c', 'Release', "-p:Version=$Version")
        if ($JavaSdk) { $arguments += "-p:JavaSdkDirectory=$($JavaSdk -replace '\\', '/')" }
        if ($AndroidKeystore) {
            # MSBuild reads the passwords from the environment itself (env:), so they are not on a command line.
            $keyPassword = $env:CANTIBEAM_ANDROID_KEY_PASSWORD ? 'CANTIBEAM_ANDROID_KEY_PASSWORD' : 'CANTIBEAM_ANDROID_KEYSTORE_PASSWORD'
            $arguments += '-p:AndroidPackageFormats=aab%3Bapk', '-p:AndroidKeyStore=true',
                "-p:AndroidSigningKeyStore=$($AndroidKeystore -replace '\\', '/')", "-p:AndroidSigningKeyAlias=$AndroidKeyAlias",
                '-p:AndroidSigningStorePass=env:CANTIBEAM_ANDROID_KEYSTORE_PASSWORD', "-p:AndroidSigningKeyPass=env:$keyPassword"
        }
        else {
            $arguments += '-p:AndroidPackageFormats=apk'
        }
        dotnet publish "$project\Cantibeam.Mobile.csproj" @arguments
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for the Android app" }
        $apk = Get-ChildItem $publish -Filter '*-Signed.apk' | Select-Object -First 1
        if (-not $apk) { throw "The Android build made no signed APK" }
        if ($AndroidKeystore) {
            $aab = Get-ChildItem $publish -Filter '*-Signed.aab' | Select-Object -First 1
            if (-not $aab) { throw "The Android build made no signed AAB" }
            Copy-Item $aab.FullName "$latest\cantibeam-$Version-android.aab"
            Copy-Item $apk.FullName "$latest\cantibeam-$Version-android.apk"
        }
        else {
            # Signed with the debug key: for trying it on a phone, not for a store.
            Copy-Item $apk.FullName "$latest\cantibeam-$Version-android-test-not-for-play.apk"
            Write-Warning "No Android keystore: only a test APK with the debug key was made, and no AAB for Google Play. Pass -AndroidKeystore or set CANTIBEAM_ANDROID_KEYSTORE."
        }
    }
}
catch {
    Clear-Folder $latest
    New-Item -ItemType Directory -Force $latest | Out-Null
    Write-Host "`nThe release build failed; $latest was emptied again." -ForegroundColor Red
    throw
}

Write-Host "`nCantibeam $Version from $commit, in ${latest}:" -ForegroundColor Green
Get-ChildItem $latest | Sort-Object Name | ForEach-Object { Write-Host ("  {0,-58} {1,8:N1} MB" -f $_.Name, ($_.Length / 1MB)) }
$notBuilt += 'macOS app (needs a Mac: build/publish-macos.sh, or the macos.yml workflow on the release tag)'
Write-Host "Not built:`n  $($notBuilt -join "`n  ")"

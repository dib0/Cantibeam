<#
.SYNOPSIS
  Publishes Cantibeam for win-x64 as a single file and builds the NSIS installer.
.PARAMETER Version
  Version number, e.g. 2027.5. Defaults to the <Version> in Directory.Build.props.
.PARAMETER MakeNsis
  Path to makensis.exe. Defaults to makensis on PATH or the standard install location.
.PARAMETER Output
  Folder for the installer. Defaults to artifacts/installer.
.PARAMETER CertificateFile
  A code-signing certificate (.pfx) to sign Cantibeam.exe, the installer and its uninstaller with. Its
  password is read from the environment variable CANTIBEAM_SIGN_PASSWORD. See sign.ps1.
.PARAMETER CertificateThumbprint
  Or: the SHA-1 thumbprint of a code-signing certificate in the Windows certificate store.
.PARAMETER RequireSigning
  Fail instead of building unsigned when no certificate is given (for release builds).
.NOTES
  Without a certificate the build is unsigned, and Windows SmartScreen warns when the installer is run.
  Signing needs NSIS 3.08 or later (for signing the uninstaller).
#>
param(
    [string]$Version,
    [string]$MakeNsis,
    [string]$Output,
    [string]$CertificateFile,
    [string]$CertificateThumbprint,
    [switch]$RequireSigning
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

# sign.ps1 reads the certificate from the environment, also when makensis calls it for the installer.
if ($CertificateFile) { $env:CANTIBEAM_SIGN_CERTIFICATE = (Resolve-Path $CertificateFile).Path }
if ($CertificateThumbprint) { $env:CANTIBEAM_SIGN_THUMBPRINT = $CertificateThumbprint }
$sign = [bool]($env:CANTIBEAM_SIGN_CERTIFICATE -or $env:CANTIBEAM_SIGN_THUMBPRINT)
if (-not $sign) {
    if ($RequireSigning) { throw "No code-signing certificate: pass -CertificateFile or -CertificateThumbprint (see build/sign.ps1)." }
    Write-Warning "No code-signing certificate given: building unsigned. Windows SmartScreen will warn about the installer."
}

$publish = "$root\artifacts\publish\win-x64"
$output = if ($Output) { $Output } else { "$root\artifacts\installer" }
New-Item -ItemType Directory -Force $output | Out-Null

dotnet publish "$root\src\Cantibeam.App\Cantibeam.App.csproj" -c Release -r win-x64 -o $publish -p:Version=$Version
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
if ($sign) { & "$PSScriptRoot\sign.ps1" "$publish\Cantibeam.exe" }

$parts = @($Version.Split('-')[0].Split('.') | ForEach-Object { [int]$_ })
while ($parts.Count -lt 4) { $parts += 0 }
$fileVersion = ($parts[0..3] -join '.')

$repositoryUrl = ([xml](Get-Content "$root\Directory.Build.props")).Project.PropertyGroup.RepositoryUrl | Select-Object -First 1
$nsisArguments = @('/V3', "/DVERSION=$Version", "/DREPOSITORY_URL=$repositoryUrl", "/DFILE_VERSION=$fileVersion", "/DSOURCE_DIR=$publish", "/DOUTPUT_DIR=$output")
if ($sign) { $nsisArguments += "/DSIGN_SCRIPT=$PSScriptRoot\sign.ps1" }
& $MakeNsis @nsisArguments "$root\installer\cantibeam.nsi"
if ($LASTEXITCODE -ne 0) { throw "makensis failed" }

Get-ChildItem $output -Filter *.exe | ForEach-Object {
    $hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $($_.Name)" | Set-Content "$($_.FullName).sha256" -Encoding ascii
    $signature = (Get-AuthenticodeSignature $_.FullName).SignerCertificate
    Write-Host "Built $($_.FullName)`nSHA-256 $hash`n$(if ($signature) { "Signed by $($signature.Subject)" } else { 'Not signed' })"
}

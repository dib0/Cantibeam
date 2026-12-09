<#
.SYNOPSIS
  Signs files (Cantibeam.exe, the installer and its uninstaller) with an Authenticode code-signing certificate.
.DESCRIPTION
  The certificate is a .pfx file or one in the Windows certificate store, given as parameters or in
  environment variables, so that build-installer.ps1 and makensis (which calls this script for the
  installer and the uninstaller) use the same one. The password is only read from an environment
  variable, never from a parameter, so it does not end up in a shell history or build log.

  CANTIBEAM_SIGN_CERTIFICATE  path to a .pfx file
  CANTIBEAM_SIGN_PASSWORD     its password, if it has one
  CANTIBEAM_SIGN_THUMBPRINT   or: the SHA-1 thumbprint of a certificate in the store (for example on a token)
  CANTIBEAM_SIGN_TIMESTAMP    timestamp server (default http://timestamp.digicert.com; "none" for none)
  CANTIBEAM_SIGNTOOL          path to signtool.exe (default: on PATH or the newest Windows SDK)
.EXAMPLE
  $env:CANTIBEAM_SIGN_PASSWORD = Read-Host -MaskInput
  pwsh build/sign.ps1 -CertificateFile C:\keys\cantibeam.pfx artifacts\publish\win-x64\Cantibeam.exe
#>
param(
    [Parameter(Mandatory, Position = 0, ValueFromRemainingArguments)]
    [string[]]$Files,
    [string]$CertificateFile = $env:CANTIBEAM_SIGN_CERTIFICATE,
    [string]$Thumbprint = $env:CANTIBEAM_SIGN_THUMBPRINT,
    [string]$TimestampUrl = $(if ($env:CANTIBEAM_SIGN_TIMESTAMP) { $env:CANTIBEAM_SIGN_TIMESTAMP } else { 'http://timestamp.digicert.com' }),
    [string]$SignTool = $env:CANTIBEAM_SIGNTOOL
)
$ErrorActionPreference = 'Stop'

if (-not $CertificateFile -and -not $Thumbprint) {
    throw 'No certificate: set CANTIBEAM_SIGN_CERTIFICATE (a .pfx file) or CANTIBEAM_SIGN_THUMBPRINT (a certificate in the store).'
}

if (-not $SignTool) {
    $SignTool = (Get-Command signtool -ErrorAction SilentlyContinue).Source
}
if (-not $SignTool) {
    $SignTool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $SignTool -or -not (Test-Path $SignTool)) {
    throw 'signtool.exe not found. Install the Windows SDK (signing tools) or set CANTIBEAM_SIGNTOOL.'
}

$arguments = @('sign', '/fd', 'SHA256', '/d', 'Cantibeam')
if ($CertificateFile) {
    $arguments += @('/f', (Resolve-Path $CertificateFile).Path)
    if ($env:CANTIBEAM_SIGN_PASSWORD) { $arguments += @('/p', $env:CANTIBEAM_SIGN_PASSWORD) }
}
else {
    $arguments += @('/sha1', $Thumbprint)
}
if ($TimestampUrl -and $TimestampUrl -ne 'none') {
    $arguments += @('/tr', $TimestampUrl, '/td', 'SHA256')
}

foreach ($file in $Files) {
    $path = (Resolve-Path $file).Path
    # Timestamp servers are sometimes briefly unavailable: try a few times before failing the build.
    for ($attempt = 1; ; $attempt++) {
        & $SignTool @arguments $path | Out-Host
        if ($LASTEXITCODE -eq 0) { break }
        if ($attempt -ge 3) { throw "signtool could not sign $path (exit code $LASTEXITCODE)." }
        Start-Sleep -Seconds (5 * $attempt)
    }
    Write-Host "Signed $path"
}

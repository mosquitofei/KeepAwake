# Sign the KeepAwake binaries with a local self-signed code-signing certificate.
#
# A self-signed certificate removes "unsigned" only on machines that trust it, so
# this script also adds the public certificate to the current user's Root and
# TrustedPublisher stores. Other machines need the .cer installed the same way.
#
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\sign.ps1
#         [-Password <pfx password>] [-SkipTrust]
# ASCII only: Windows PowerShell reads a .ps1 without a BOM as ANSI.
[CmdletBinding()]
param(
  [string]$Password = 'KeepAwake-Local',
  [switch]$SkipTrust
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$publish = Join-Path $root 'publish'
$certDir = Join-Path $root 'certs'
$pfx = Join-Path $certDir 'keep-awake.pfx'
$cer = Join-Path $certDir 'keep-awake.cer'
$thumbFile = Join-Path $certDir 'thumbprint.txt'
$subject = 'CN=KeepAwake Local Self-Signed, O=KeepAwake, C=CN'

if (-not (Test-Path $certDir)) { New-Item -ItemType Directory -Path $certDir | Out-Null }
$secure = ConvertTo-SecureString -String $Password -AsPlainText -Force

# Reuse the stored certificate, or create one (and export it for other machines).
$cert = $null
if ((Test-Path $pfx) -and (Test-Path $thumbFile)) {
  $thumbprint = (Get-Content $thumbFile -Raw).Trim()
  $cert = Get-Item "Cert:\CurrentUser\My\$thumbprint" -ErrorAction SilentlyContinue
  if ($cert -eq $null) {
    Import-PfxCertificate -FilePath $pfx -CertStoreLocation Cert:\CurrentUser\My -Password $secure | Out-Null
    $cert = Get-Item "Cert:\CurrentUser\My\$thumbprint"
  }
  Write-Output ("using existing certificate " + $cert.Thumbprint)
} else {
  $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject `
    -CertStoreLocation Cert:\CurrentUser\My -KeyExportPolicy Exportable `
    -KeyUsage DigitalSignature -HashAlgorithm SHA256 -NotAfter (Get-Date).AddYears(5)
  Export-PfxCertificate -Cert $cert -FilePath $pfx -Password $secure | Out-Null
  Export-Certificate -Cert $cert -FilePath $cer -Type CERT | Out-Null
  Set-Content -Path $thumbFile -Value $cert.Thumbprint -Encoding ASCII
  Write-Output ("created certificate " + $cert.Thumbprint)
}

if (-not (Test-Path $cer)) {
  Export-Certificate -Cert $cert -FilePath $cer -Type CERT | Out-Null
}

# Timestamping keeps the signature valid after the certificate expires. A local
# self-signed signature is accepted without one, so network failure is not fatal.
$timestamp = 'http://timestamp.digicert.com'
foreach ($name in @('KeepAwake.exe', 'KeepAwakeCli.exe')) {
  $path = Join-Path $publish $name
  if (-not (Test-Path $path)) { Write-Output ("skip missing " + $name); continue }
  $signature = $null
  try {
    $signature = Set-AuthenticodeSignature -FilePath $path -Certificate $cert `
      -HashAlgorithm SHA256 -TimestampServer $timestamp
  } catch {
    Write-Output ("timestamp unavailable (" + $_.Exception.Message + "); signing without it")
  }
  if ($signature -eq $null -or $signature.Status -ne 'Valid') {
    $signature = Set-AuthenticodeSignature -FilePath $path -Certificate $cert -HashAlgorithm SHA256
  }
  Write-Output ("signed " + $name + ": " + $signature.Status)
}

if (-not $SkipTrust) {
  # CurrentUser stores need no elevation; both are required for the publisher to
  # count as trusted (Root builds the chain, TrustedPublisher grants the identity).
  & certutil.exe -user -addstore -f Root $cer | Out-Null
  Write-Output ("current-user Root store: exit " + $LASTEXITCODE)
  & certutil.exe -user -addstore -f TrustedPublisher $cer | Out-Null
  Write-Output ("current-user TrustedPublisher store: exit " + $LASTEXITCODE)
}

Write-Output ''
Write-Output 'verification:'
foreach ($name in @('KeepAwake.exe', 'KeepAwakeCli.exe')) {
  $path = Join-Path $publish $name
  if (-not (Test-Path $path)) { continue }
  $result = Get-AuthenticodeSignature $path
  $signer = if ($result.SignerCertificate -ne $null) { $result.SignerCertificate.Subject } else { '(none)' }
  Write-Output ("  " + $name + " -> " + $result.Status + " / " + $signer)
}
Write-Output ''
Write-Output ('certificate for other machines: ' + $cer)
Write-Output '  elevated command on each machine: certutil -addstore -f Root "<path>\keep-awake.cer"'
Write-Output '  and: certutil -addstore -f TrustedPublisher "<path>\keep-awake.cer"'

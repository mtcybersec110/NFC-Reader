<#
    Signs the built executables with a code signing certificate.

    The certificate is looked up in the current user's certificate store by
    the subject name given with -Subject (default: "NFC Reader").

    Two ways to get a certificate:

      1. A real code signing certificate from a public CA (recommended).
         Import the .pfx with certutil /importpfx and then run this script.
         Only these make VirusTotal show a trusted signature.

      2. A self signed certificate for local use (free):
         New-SelfSignedCodeSigningCert -Subject "NFC Reader" `
             -CertStoreLocation Cert:\CurrentUser\My -Type CodeSigningCert
         This makes the file "signed", but the certificate is untrusted -
         VirusTotal will say "signed with an untrusted certificate" and some
         engines treat that like an unsigned file.

    Usage:
        powershell -ExecutionPolicy Bypass -File tools\sign.ps1
        powershell -ExecutionPolicy Bypass -File tools\sign.ps1 -Subject "My Company"
        powershell -ExecutionPolicy Bypass -File tools\sign.ps1 -Files "NFCReader.exe"
#>
[CmdletBinding()]
param(
    [string]$Subject = "NFC Reader",
    [string[]]$Files = @("NFCReader.exe", "SelfTest.exe"),
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Definition)

$cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert -ErrorAction SilentlyContinue |
        Where-Object { $_.Subject -like "*$Subject*" } |
        Select-Object -First 1

if (-not $cert) {
    Write-Warning "No code signing certificate with the subject '$Subject' was found in Cert:\CurrentUser\My."
    Write-Host ""
    Write-Host "  Create a free self signed certificate with:"
    Write-Host "    New-SelfSignedCodeSigningCert -Subject `"$Subject`" ``"
    Write-Host "        -CertStoreLocation Cert:\CurrentUser\My -Type CodeSigningCert"
    Write-Host ""
    Write-Host "  or import a real certificate from a public CA:"
    Write-Host "    certutil -user -importpfx MyCompany.pfx"
    exit 1
}

Write-Host "Signing with:" -ForegroundColor Cyan
Write-Host ("    subject  : " + $cert.Subject)
Write-Host ("    expires  : " + $cert.NotAfter)
Write-Host ("    issuer   : " + $cert.Issuer)
if ($cert.Issuer -eq $cert.Subject) {
    Write-Warning "This is a SELF SIGNED certificate - VirusTotal will report an untrusted signature."
}
Write-Host ""

foreach ($file in $Files) {
    # absolute paths are used as they are, relative ones are resolved
    # against the project folder
    $path = if ([System.IO.Path]::IsPathRooted($file)) { $file } else { Join-Path $root $file }
    if (-not (Test-Path $path)) {
        Write-Warning "$file not found - skipped."
        continue
    }
    try {
        Set-AuthenticodeSignature -FilePath $path -Certificate $cert `
            -HashAlgorithm SHA256 -TimestampServer $TimestampUrl | Out-Null
        $status = (Get-AuthenticodeSignature $path).Status
        Write-Host ("  {0,-18} {1}" -f $file, $status) -ForegroundColor Green
    }
    catch {
        Write-Warning "$file could not be signed: $($_.Exception.Message)"
    }
}

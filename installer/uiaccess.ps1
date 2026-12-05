# Run by the installer, as administrator. Lets SnipHdr.Keys.exe run with UI Access, so Print Screen works while an
# administrator window (some games) is in front. Windows grants UI Access only to a signed program in Program Files, so:
#   1. make a code-signing certificate on this PC and trust it,
#   2. sign SnipHdr.Keys.exe with it,
#   3. delete the certificate's private key, so nothing else can ever be signed with it.
# The same approach as AutoHotkey's UI Access build. -Remove (on uninstall) deletes the trusted certificate.
#   uiaccess.ps1 -Target "C:\Program Files\SnipHDR\SnipHdr.Keys.exe"
#   uiaccess.ps1 -Remove
param([string]$Target, [switch]$Remove)
$ErrorActionPreference = 'Stop'
$subject = 'CN=SnipHDR UI Access (this PC only)'

function Remove-SnipHdrCertificates {
    foreach ($store in 'Cert:\LocalMachine\Root', 'Cert:\LocalMachine\My') {
        Get-ChildItem $store | Where-Object Subject -eq $subject | ForEach-Object {
            if ($store -like '*\My') { Remove-Item $_.PSPath -DeleteKey } else { Remove-Item $_.PSPath }
        }
    }
}

# A reinstall or update replaces the file, so start fresh each time.
Remove-SnipHdrCertificates
if ($Remove) { exit 0 }

$cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject -CertStoreLocation 'Cert:\LocalMachine\My' `
    -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddYears(30)
try {
    # Trust it (for code signing only: it carries just that purpose), then sign.
    $public = Join-Path $env:TEMP "sniphdr-uiaccess-$PID.cer"
    Export-Certificate -Cert $cert -FilePath $public | Out-Null
    Import-Certificate -FilePath $public -CertStoreLocation 'Cert:\LocalMachine\Root' | Out-Null
    Remove-Item $public
    $signature = Set-AuthenticodeSignature -FilePath $Target -Certificate $cert -HashAlgorithm SHA256
} finally {
    # The private key goes whatever happened.
    Remove-Item "Cert:\LocalMachine\My\$($cert.Thumbprint)" -DeleteKey
}

if ($signature.Status -ne 'Valid') { throw "signing failed: $($signature.StatusMessage)" }
exit 0

# Verifies that WinGestures.exe has a valid Authenticode signature.
# Used by CI after Azure Artifact Signing. Fails the build if unsigned or invalid.
param(
    [Parameter(Mandatory = $true)]
    [string] $ExePath
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $ExePath)) {
    throw "File not found: $ExePath"
}

$sig = Get-AuthenticodeSignature -FilePath $ExePath
"Status: $($sig.Status)"
if ($sig.SignerCertificate) {
    "Subject: $($sig.SignerCertificate.Subject)"
    "Issuer: $($sig.SignerCertificate.Issuer)"
    "Thumbprint: $($sig.SignerCertificate.Thumbprint)"
}
if ($sig.TimeStamperCertificate) {
    "Timestamp: $($sig.TimeStamperCertificate.Subject)"
}

if ($sig.Status -ne 'Valid') {
    throw "Authenticode signature is not Valid (got $($sig.Status)). $($sig.StatusMessage)"
}

"Authenticode signature is Valid."

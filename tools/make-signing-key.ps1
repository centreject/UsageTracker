# Creates the RSA key pair that signs release hash files (.zip.sha256 -> .zip.sha256.sig).
# The private key stays OUTSIDE the repository; only the public key is embedded in src\UpdateKey.cs.
# Usage: .\tools\make-signing-key.ps1 [-KeyPath <file>] [-Force]
# Back up the private key file: without it, new releases cannot be auto-updated
# (the app then only opens the release page).
# (ASCII only: Windows PowerShell 5.1 reads BOM-less scripts as the ANSI code page.)
param(
    [string]$KeyPath = (Join-Path $env:USERPROFILE '.usagetracker\update-signing-key.xml'),
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
if ((Test-Path $KeyPath) -and -not $Force) { throw "Key already exists: $KeyPath (use -Force to replace it)" }
New-Item -ItemType Directory -Force (Split-Path $KeyPath) | Out-Null

$rsa = New-Object Security.Cryptography.RSACryptoServiceProvider 3072
try {
    [IO.File]::WriteAllText($KeyPath, $rsa.ToXmlString($true), (New-Object Text.UTF8Encoding $false))
    $public = $rsa.ToXmlString($false)
} finally { $rsa.Dispose() }

# Only the current user may read the private key file
& icacls $KeyPath /inheritance:r /grant:r "$($env:USERNAME):(R,W)" | Out-Null

Write-Host "Private key: $KeyPath  (back this up; never commit it)"
Write-Host "Public key (put into src\UpdateKey.cs PublicKeyXml):"
Write-Host $public

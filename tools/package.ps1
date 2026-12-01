# Makes the release files from bin\: dist\UsageTracker-v<ver>.zip, .zip.sha256 and .zip.sha256.sig
# The in-app updater (Updater.cs) needs all three assets on the GitHub release; it checks the .sig
# against the public key in src\UpdateKey.cs. The private key lives outside the repository
# (tools\make-signing-key.ps1). Without it (e.g. CI) the .sig is skipped and that zip cannot auto-update.
# Usage: .\tools\package.ps1 [-NoBuild] [-KeyPath <file>] [-RequireSignature]
#   then gh release create v<ver> dist\UsageTracker-v<ver>.zip dist\UsageTracker-v<ver>.zip.sha256 dist\UsageTracker-v<ver>.zip.sha256.sig ...
param(
    [switch]$NoBuild,
    [string]$KeyPath = (Join-Path $env:USERPROFILE '.usagetracker\update-signing-key.xml'),
    [switch]$RequireSignature
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\.."
if (-not $NoBuild) { & "$root\build.ps1" | Out-Host }
$ver = (Get-Content "$root\VERSION" -Raw).Trim()
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
$zip = Join-Path $dist "UsageTracker-v$ver.zip"
Remove-Item $zip, "$zip.sha256", "$zip.sha256.sig" -ErrorAction SilentlyContinue
Compress-Archive -Path "$root\bin\UsageTracker.exe", "$root\bin\UsageTracker.exe.config", "$root\README.md" -DestinationPath $zip
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256", "$hash  UsageTracker-v$ver.zip`n", (New-Object Text.UTF8Encoding $false))
Write-Host "Packaged $zip"
Write-Host "SHA-256 $hash"

if (Test-Path $KeyPath) {
    $rsa = New-Object Security.Cryptography.RSACryptoServiceProvider
    try {
        $rsa.PersistKeyInCsp = $false
        $rsa.FromXmlString([IO.File]::ReadAllText($KeyPath))
        $data = [IO.File]::ReadAllBytes("$zip.sha256")
        $sig = $rsa.SignData($data, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
        [IO.File]::WriteAllText("$zip.sha256.sig", [Convert]::ToBase64String($sig) + "`n", (New-Object Text.UTF8Encoding $false))
    } finally { $rsa.Dispose() }
    Write-Host "Signed $zip.sha256.sig"
} elseif ($RequireSignature) {
    throw "Signing key not found: $KeyPath"
} else {
    Write-Warning "Signing key not found ($KeyPath): no .sig, this package cannot auto-update."
}

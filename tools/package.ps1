# Makes the release files from bin\:
#   dist\UsageTracker-v<ver>-setup.exe (+ .sha256)   installer for people (Inno Setup, installer\UsageTracker.iss)
#   dist\UsageTracker-v<ver>.zip, .zip.sha256, .zip.sha256.sig   used by the in-app updater
# The in-app updater (Updater.cs) needs the three zip assets on the GitHub release; it checks the .sig
# against the public key in src\UpdateKey.cs. The private key lives outside the repository
# (tools\make-signing-key.ps1). Without it (e.g. CI) the .sig is skipped and that zip cannot auto-update.
# The setup needs Inno Setup 6 (ISCC.exe); it is skipped with a warning when ISCC is missing,
# unless -RequireInstaller or -RequireSignature (release builds) is given.
# Usage: .\tools\package.ps1 [-NoBuild] [-KeyPath <file>] [-RequireSignature] [-RequireInstaller]
#   then gh release create v<ver> dist\UsageTracker-v<ver>-setup.exe dist\UsageTracker-v<ver>-setup.exe.sha256 dist\UsageTracker-v<ver>.zip dist\UsageTracker-v<ver>.zip.sha256 dist\UsageTracker-v<ver>.zip.sha256.sig ...
param(
    [switch]$NoBuild,
    [string]$KeyPath = (Join-Path $env:USERPROFILE '.usagetracker\update-signing-key.xml'),
    [switch]$RequireSignature,
    [switch]$RequireInstaller
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\.."
$ver = (Get-Content "$root\VERSION" -Raw).Trim()

if ($RequireSignature -and -not (Test-Path $KeyPath)) {
    throw "Signing key not found: $KeyPath"
}
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (($RequireInstaller -or $RequireSignature) -and -not $iscc) {
    throw 'Inno Setup 6 (ISCC.exe) not found: winget install JRSoftware.InnoSetup --scope user'
}

# Release builds exclude SelfTest*.cs via -NoTests
if (-not $NoBuild) { & "$root\build.ps1" -NoTests | Out-Host }

$exe = Join-Path $root 'bin\UsageTracker.exe'
$cfg = Join-Path $root 'bin\UsageTracker.exe.config'
if (-not (Test-Path $exe) -or -not (Test-Path $cfg)) {
    throw "Missing build output in $root\bin. Run .\build.ps1 -NoTests first."
}
$gotVer = ((Get-Item $exe).VersionInfo.ProductVersion).Trim()
if ($gotVer -ne $ver) {
    throw "bin\UsageTracker.exe version ($gotVer) does not match VERSION ($ver). Rebuild before packaging."
}

$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
$zip = Join-Path $dist "UsageTracker-v$ver.zip"
Remove-Item $zip, "$zip.sha256", "$zip.sha256.sig" -ErrorAction SilentlyContinue
Compress-Archive -Path $exe, $cfg, "$root\README.md" -DestinationPath $zip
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
        # Self-verify against embedded public key in src\UpdateKey.cs
        # (primary or backup key: either may sign)
        $pubMatches = [regex]::Matches([IO.File]::ReadAllText("$root\src\UpdateKey.cs"), '<RSAKeyValue>.*?</RSAKeyValue>')
        if ($pubMatches.Count -eq 0) { throw 'PublicKeyXml not found in src\UpdateKey.cs' }
        $verified = $false
        foreach ($pubMatch in $pubMatches) {
            $pubRsa = New-Object Security.Cryptography.RSACryptoServiceProvider
            try {
                $pubRsa.PersistKeyInCsp = $false
                $pubRsa.FromXmlString($pubMatch.Value)
                if ($pubRsa.VerifyData($data, $sig, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)) { $verified = $true }
            } finally { $pubRsa.Dispose() }
        }
        if (-not $verified) { throw 'Generated signature failed verification against src\UpdateKey.cs' }
        [IO.File]::WriteAllText("$zip.sha256.sig", [Convert]::ToBase64String($sig) + "`n", (New-Object Text.UTF8Encoding $false))
    } finally { $rsa.Dispose() }
    Write-Host "Signed and verified $zip.sha256.sig"
} else {
    Write-Warning "Signing key not found ($KeyPath): no .sig, this package cannot auto-update."
}

# Installer (Inno Setup 6)
$setup = Join-Path $dist "UsageTracker-v$ver-setup.exe"
Remove-Item $setup, "$setup.sha256" -ErrorAction SilentlyContinue
if ($iscc) {
    & $iscc /Q "/DAppVersion=$ver" (Join-Path $root 'installer\UsageTracker.iss') | Out-Host
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $setup)) { throw "ISCC failed (exit code $LASTEXITCODE)" }
    $shash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$setup.sha256", "$shash  UsageTracker-v$ver-setup.exe`n", (New-Object Text.UTF8Encoding $false))
    Write-Host "Installer $setup"
    Write-Host "SHA-256 $shash"
} else {
    Write-Warning 'Inno Setup 6 (ISCC.exe) not found: no installer was made.'
}

[CmdletBinding()]
param([switch]$Initialise)

# Run with PowerShell 7 on the release PC. The public verification key is
# embedded in the app. Only an encrypted copy of the private key is stored,
# under the ignored tools directory. Neither key is part of the update feed.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -lt 7 -or !$IsWindows) { throw 'Use PowerShell 7 on the Windows release PC.' }
$projectRoot = Split-Path -Parent $PSScriptRoot
$publicPath = Join-Path $PSScriptRoot 'update-public.txt'
$keyFolder = if ($env:TULLIVO_SIGNING_DIRECTORY) { $env:TULLIVO_SIGNING_DIRECTORY } else { Join-Path $projectRoot '.tools\signing' }
$privatePath = Join-Path $keyFolder 'Tullivo.dpapi'
$algorithm = [Security.Cryptography.HashAlgorithmName]::SHA256
$scope = [Security.Cryptography.DataProtectionScope]::CurrentUser
$signer = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
[byte[]]$secret = @()
try {
    if ($Initialise) {
        if ((Test-Path -LiteralPath $privatePath) -or (Test-Path -LiteralPath $publicPath)) { throw 'A signing key already exists. It will not be replaced.' }
        $null = New-Item -ItemType Directory -Path $keyFolder -Force
        $secret = $signer.ExportPkcs8PrivateKey()
        $protected = [Security.Cryptography.ProtectedData]::Protect($secret, $null, $scope)
        [IO.File]::WriteAllBytes($privatePath, $protected)
        [IO.File]::WriteAllText($publicPath, [Convert]::ToBase64String($signer.ExportSubjectPublicKeyInfo()) + [char]10)
        Write-Host 'Created an update signing key protected by Windows for this account.'
        return
    }
    if (!(Test-Path -LiteralPath $privatePath)) { throw 'Sign the release on the original release PC using the account that owns the update key.' }
    $secret = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($privatePath),$null,$scope)
    $length = 0
    $signer.ImportPkcs8PrivateKey($secret,[ref]$length)
    if ([Convert]::ToBase64String($signer.ExportSubjectPublicKeyInfo()) -cne [IO.File]::ReadAllText($publicPath).Trim()) {
        throw 'The release signing key does not match the app.'
    }
    $version = ([xml](Get-Content -LiteralPath (Join-Path $projectRoot 'src/Tullivo.Prototype/Tullivo.Prototype.csproj') -Raw)).Project.PropertyGroup.Version
    $msi = Get-Item -LiteralPath (Join-Path $projectRoot 'artifacts/Tullivo-Setup-x64.msi')
    $app = Get-Item -LiteralPath (Join-Path $projectRoot 'artifacts/Tullivo/Tullivo.exe')
    if (($app.VersionInfo.ProductVersion -split '[-+]')[0] -ne $version) { throw 'Publish the updated app before signing.' }
    $hash = (Get-FileHash -LiteralPath $msi.FullName -Algorithm SHA256).Hash
    $text = @('Tullivo-Setup-x64.msi', $version, $msi.Length.ToString([Globalization.CultureInfo]::InvariantCulture), $hash) -join [char]10
    $sig = $signer.SignData([Text.Encoding]::ASCII.GetBytes($text),$algorithm)
    $output = Join-Path $msi.DirectoryName 'Tullivo-Windows-x64.update'
    [IO.File]::WriteAllText($output, $text + [char]10 + [Convert]::ToBase64String($sig) + [char]10, [Text.Encoding]::ASCII)
    Write-Host "Signed Tullivo $version  $output"
} finally {
    [Array]::Clear($secret,0,$secret.Length)
    $signer.Dispose()
}

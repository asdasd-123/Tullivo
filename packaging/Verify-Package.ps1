[CmdletBinding()]
param([switch]$WithInstaller)

# Offline checks. Neither the MSI nor the program is installed or launched.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$source = (Resolve-Path -LiteralPath (Join-Path $artifacts 'Tullivo')).Path
$stamp = [guid]::NewGuid().ToString('N').Substring(0,8)
$area = Join-Path $artifacts "qa\Extract $([char]0x00FC) $stamp"
$null = New-Item -ItemType Directory -Path $area

function Confirm-PackageHash([string]$path) {
    $expected = ((Get-Content -LiteralPath "$path.sha256" -First 1) -split '\s+')[0]
    $actual = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
    if ($expected -ne $actual) { throw "Wrong archive hash  $path" }
    Write-Host "SHA-256 passed  $(Split-Path -Leaf $path)  $actual"
}

$expectedFiles = @{}
foreach ($file in Get-ChildItem -LiteralPath $source -File -Force -Recurse) {
    $name = $file.FullName.Substring($source.Length + 1)
    if ($name -notmatch '^(Tullivo\.exe|DirectML\.dll|Tullivo-Quick-Guide\.pdf|START HERE\.txt|Analysis\\worker\.py|Notices\\[^\\]+\.txt|libvlc\\win-x64\\.+)$' -or
        $name -match '\.(mp4|mov|jpg|jpeg|avi|webp|wmv|mkv|db|zip|pdb|onnx|pt|partial|csv|log)$' -or
        ($name -match '\.(png|json)$' -and $name -notmatch '^libvlc\\win-x64\\lua\\http\\')) {
        throw "Unexpected file in package  $name"
    }
    if ($file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw "Unexpected link  $name" }
    $expectedFiles.Add($name,(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash)
}
foreach ($file in @('Tullivo.exe', 'Tullivo-Quick-Guide.pdf', 'START HERE.txt', 'Notices\Components.txt', 'Notices\packages.txt', 'Analysis\worker.py',
    'DirectML.dll', 'Notices\Tullivo.txt', 'Notices\Microsoft.ML.OnnxRuntime.DirectML.txt', 'Notices\Microsoft.AI.DirectML.txt', 'Notices\Vortice-SharpGen.txt',
    'libvlc\win-x64\plugins\stream_out\libstream_out_smem_plugin.dll', 'libvlc\win-x64\plugins\stream_out\libstream_out_transcode_plugin.dll',
    'libvlc\win-x64\libvlc.dll', 'libvlc\win-x64\libvlccore.dll', 'libvlc\win-x64\plugins\plugins.dat',
    'libvlc\win-x64\plugins\codec\libavcodec_plugin.dll')) {
    if (!$expectedFiles.ContainsKey($file)) { throw "Missing file  $file" }
}

function Confirm-ExtractedFile([string]$path, [string]$name) {
    if (!$expectedFiles.ContainsKey($name)) { throw "Extra file  $name" }
    $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
    if ($expectedFiles[$name] -ne $hash) { throw "Hash mismatch  $name" }
}

$zip = Join-Path $artifacts 'Tullivo-Windows-x64.zip'
Confirm-PackageHash $zip
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipArea = Join-Path $area 'Portable'
[IO.Compression.ZipFile]::ExtractToDirectory($zip, $zipArea)
$unpacked = Join-Path $zipArea 'Tullivo'
$payload = @(Get-ChildItem -LiteralPath $zipArea -File -Recurse -Force)
if ($payload.Count -ne $expectedFiles.Count) { throw "Unexpected ZIP file count  $($payload.Count)" }
foreach ($file in $payload) {
    if (!$file.FullName.StartsWith("$unpacked\",[StringComparison]::OrdinalIgnoreCase)) { throw 'Wrong ZIP root' }
    Confirm-ExtractedFile $file.FullName $file.FullName.Substring($unpacked.Length + 1)
}
Write-Host "All $($expectedFiles.Count) files in the extracted ZIP match the clean publish folder."

if ($WithInstaller) {
    $msi = Join-Path $artifacts 'Tullivo-Setup-x64.msi'
    Confirm-PackageHash $msi
    $wix = Join-Path $root '.tools/wix/wix.exe'
    $local = Join-Path $root '.tools/dotnet10'
    if (Test-Path -LiteralPath "$local/dotnet.exe") { $env:DOTNET_ROOT = $local }
    $export = Join-Path $area 'Installer'
    $manifestPath = Join-Path $area 'setup.wxs'
    & $wix msi decompile -x $export -o $manifestPath $msi | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Could not unpack the MSI.' }
    [xml]$manifest = Get-Content -LiteralPath $manifestPath -Raw
    $package = $manifest.Wix.Package
    if ($package.Scope -ne 'perUser' -or $package.Name -ne 'Tullivo') { throw 'Incorrect installer scope or product name.' }
    $appVersion = ((Get-Item -LiteralPath (Join-Path $source 'Tullivo.exe')).VersionInfo.ProductVersion -split '[-+]')[0]
    if ($package.Version -cne $appVersion) { throw 'Windows Installer and Tullivo have different versions.' }
    if ([guid]$package.UpgradeCode -ne [guid]'7123F17C-08B6-4888-BDF4-AC208C8E6916' -or
        !$package.SelectSingleNode("./*[local-name()='MajorUpgrade' and @DowngradeErrorMessage]")) {
        throw 'The installer does not have the expected upgrade rules.'
    }
    $files = $manifest.SelectNodes("//*[local-name()='File']")
    if ($files.Count -ne $expectedFiles.Count) { throw "Unexpected MSI file count  $($files.Count)" }
    $seen = @{}
    foreach ($file in $files) {
        $name = $file.GetAttribute('Name')
        $dir = $file.ParentNode.ParentNode
        while ($dir.GetAttribute('Id') -ne 'INSTALLFOLDER') {
            if ($dir.LocalName -ne 'Directory') { throw "File outside install directory  $name" }
            $name = Join-Path $dir.GetAttribute('Name') $name
            $dir = $dir.ParentNode
        }
        $seen.Add($name,$true)
        $id = $file.GetAttribute('Id')
        if ($id -notmatch '^file[A-F0-9]+$') { throw 'Unexpected cabinet entry.' }
        Confirm-ExtractedFile (Join-Path $export "File\$id") $name
    }
    $shortcuts = $manifest.SelectNodes("//*[local-name()='Shortcut']")
    foreach ($dir in @('ProgramMenuFolder','DesktopFolder')) {
        if (!($shortcuts | Where-Object { $_.Directory -eq $dir -and $_.Target -eq '[INSTALLFOLDER]Tullivo.exe' })) {
            throw "Missing Tullivo shortcut  $dir"
        }
    }
    foreach ($component in $manifest.SelectNodes("//*[local-name()='Component']")) {
        if (!$component.SelectSingleNode(".//*[local-name()='RegistryValue' and @Root='HKCU' and @KeyPath='yes']")) {
            throw "No per-user key path  $($component.GetAttribute('Id'))"
        }
    }
    foreach ($dialog in @('Welcome','Progress','Completed','CancelSetup')) {
        if (!$manifest.SelectSingleNode("//*[local-name()='Dialog' and @Id='$dialog']")) { throw "Missing dialog  $dialog" }
    }
    if ($manifest.SelectNodes("//*[local-name()='CustomAction']").Count) { throw 'Unexpected installer custom action.' }
    Write-Host "MSI files, shortcuts, setup screens and per-user installation entries checked without installing."
}
Write-Output $unpacked

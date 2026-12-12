[CmdletBinding()]
param(
    [switch]$Installer,
    [switch]$NoRestore,
    [switch]$SkipZip
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    $project = 'src/Tullivo.Prototype'
    $dotnet = 'dotnet.exe'
    if (Test-Path -LiteralPath '.tools/dotnet10/dotnet.exe') {
        $env:DOTNET_ROOT = Join-Path $PSScriptRoot '.tools/dotnet10'
        $dotnet = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
        $env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot '.tools/dotnet-home'
        $env:NUGET_PACKAGES = Join-Path $PSScriptRoot '.tools/packages'
    }
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_NOLOGO = '1'
    $out = Join-Path $PSScriptRoot 'artifacts'
    $stamp = [guid]::NewGuid().ToString('N').Substring(0, 10)
    $staging = Join-Path $out "build-$stamp"
    $app = Join-Path $staging 'Tullivo'
    $null = New-Item -ItemType Directory -Path $app -Force
    $version = ([xml](Get-Content -LiteralPath "$project/Tullivo.Prototype.csproj" -Raw)).Project.PropertyGroup.Version
    if (!$NoRestore) {
        & $dotnet restore $project -r win-x64 --configfile NuGet.Config -p:SelfContained=true -p:UsedAvaloniaProducts= --locked-mode
        if ($LASTEXITCODE -ne 0) { throw 'Restore failed. Use .NET 10 and the checked-in lock file.' }
    }
    & $dotnet publish $project -c Release -r win-x64 --self-contained true --no-restore -p:UsedAvaloniaProducts= -p:UseSharedCompilation=false -o $app
    if ($LASTEXITCODE -ne 0) { throw 'Windows publish failed.' }
    $exe = Join-Path $app 'Tullivo.exe'
    $plugins = Join-Path $app 'libvlc/win-x64/plugins'
    if (!(Test-Path -LiteralPath $exe) -or !(Test-Path -LiteralPath "$plugins/codec/libavcodec_plugin.dll")) {
        throw 'The application or VLC video decoders are missing.'
    }
    $preparation = Start-Process -FilePath $exe -ArgumentList '--prepare-video' -WindowStyle Hidden -PassThru -Wait
    if ($preparation.ExitCode -ne 0 -or !(Test-Path -LiteralPath "$plugins/plugins.dat")) {
        throw 'VLC could not prepare its plugin catalogue.'
    }
    Copy-Item -LiteralPath 'packaging/START HERE.txt' -Destination $app
    Copy-Item -LiteralPath 'output/pdf/Tullivo-Quick-Guide.pdf' -Destination $app
    $notices = Join-Path $app 'Notices'
    Copy-Item -LiteralPath 'packaging/Notices' -Destination $notices -Recurse
    Copy-Item -LiteralPath 'LICENSE' -Destination "$notices/Tullivo.txt"
    $assets = Get-Content -LiteralPath "$project/obj/project.assets.json" -Raw | ConvertFrom-Json
    $packages = @($assets.packageFolders.PSObject.Properties.Name)
    $lockFile = Get-Content -LiteralPath "$project/packages.lock.json" -Raw | ConvertFrom-Json
    $locked = $lockFile.dependencies.'net10.0'.PSObject.Properties
    $list = @($locked | ForEach-Object { "$($_.Name) $($_.Value.resolved)" })
    $list | Sort-Object | Set-Content -LiteralPath "$notices/packages.txt" -Encoding UTF8
    $thirdParty = [ordered]@{
        'Avalonia.Angle.Windows.Natives' = 'LICENSE'
        'HarfBuzzSharp.NativeAssets.Win32' = 'LICENSE.txt'
        'SkiaSharp.NativeAssets.Win32' = 'LICENSE.txt'
        'LiteDB' = 'LICENSE'
        'Microsoft.AI.DirectML' = 'LICENSE.txt'
        'Microsoft.ML.OnnxRuntime.DirectML' = 'LICENSE'
        'Microsoft.ML.OnnxRuntime.Managed' = 'LICENSE.txt'
    }
    foreach ($dependency in $thirdParty.Keys) {
        $ver = $lockFile.dependencies.'net10.0'.$dependency.resolved
        $rel = "$($dependency.ToLowerInvariant())/$ver/$($thirdParty[$dependency])"
        $files = @($packages | ForEach-Object { Join-Path $_ $rel } | Where-Object { Test-Path -LiteralPath $_ })
        if (!$files.Count) { throw "Missing $dependency notice" }
        Copy-Item -LiteralPath $files[0] -Destination "$notices/$dependency.txt"
        if ($dependency -like 'Microsoft.*') {
            $folder = Split-Path -Parent $files[0]
            Copy-Item -LiteralPath (Join-Path $folder 'ThirdPartyNotices.txt') -Destination "$notices/$dependency-Third-Party.txt"
        }
    }
    $runtime = Get-Content -LiteralPath "$project/bin/Release/net10.0/win-x64/Tullivo.runtimeconfig.json" -Raw | ConvertFrom-Json
    $rt = ($runtime.runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App').version
    $paths = @($packages | ForEach-Object { Join-Path $_ "microsoft.netcore.app.runtime.win-x64/$rt" } | Where-Object { Test-Path -LiteralPath $_ })
    if (!$paths.Count) { throw "The .NET $rt licence is missing" }
    Copy-Item -LiteralPath (Join-Path $paths[0] 'LICENSE.TXT') -Destination "$notices/Dotnet-Licence.txt"
    Copy-Item -LiteralPath (Join-Path $paths[0] 'THIRD-PARTY-NOTICES.TXT') -Destination "$notices/Dotnet-Third-Party.txt"
    Add-Content -LiteralPath "$notices/packages.txt" -Value "Microsoft.NETCore.App $rt" -Encoding UTF8

    $zip = Join-Path $staging 'Tullivo-Windows-x64.zip'
    $msi = Join-Path $staging 'Tullivo-Setup-x64.msi'
    if (!$SkipZip) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
    }
    if ($Installer) {
        $wix = Join-Path $PSScriptRoot '.tools/wix/wix.exe'
        if (!(Test-Path -LiteralPath $wix)) {
            & $dotnet tool install wix --version 5.0.2 --tool-path .tools/wix --configfile NuGet.Config --allow-roll-forward
            if ($LASTEXITCODE -ne 0) { throw 'Could not restore the local WiX tool.' }
        }
        $icon = Join-Path $PSScriptRoot "$project/Family/Tullivo.ico"
        $installerFiles = Join-Path $staging 'ApplicationFiles.wxs'
        & .\packaging\Write-InstallerFiles.ps1 -SourceDir $app -OutputFile $installerFiles
        & $wix build -arch x64 -d "Version=$version" -d "Icon=$icon" -pdbtype none -o $msi packaging/Tullivo.wxs $installerFiles
        if ($LASTEXITCODE -ne 0) { throw 'Windows Installer packaging failed.' }
    }

    # Publish only from this build's clean staging folder. Do not mix older
    # DLLs, test galleries or local analysis data into a distribution.
    $target = Join-Path $out 'Tullivo'
    $old = Join-Path $out "previous-$stamp"
    if ((Split-Path -Parent $target) -ne $out -or (Split-Path -Parent $app) -ne $staging) {
        throw 'Invalid build path.'
    }
    if (Test-Path -LiteralPath $target) {
        if (!(Test-Path -LiteralPath "$target/Tullivo.exe") -or (Get-Item -LiteralPath $target).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "The target is not a Tullivo build. Use $app instead."
        }
        Rename-Item -LiteralPath $target -NewName (Split-Path -Leaf $old)
    }
    Move-Item -LiteralPath $app -Destination $target
    Write-Host "Ready  $target\Tullivo.exe"
    foreach ($package in @($zip, $msi)) {
        if (Test-Path -LiteralPath $package) {
            $file = Join-Path $out (Split-Path -Leaf $package)
            Move-Item -LiteralPath $package -Destination $file -Force
            $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
            "$hash  $(Split-Path -Leaf $file)" | Set-Content -LiteralPath "$file.sha256" -Encoding ASCII
            Write-Host "Ready  $file"
        }
    }
} finally {
    Pop-Location
}

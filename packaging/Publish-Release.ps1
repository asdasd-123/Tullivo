[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [switch]$Publish,
    [string]$Notes = ''
)

# Attach the installer, portable archive, checksums and signed update descriptor.
# Never change repository visibility or push source from a release script.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = 'asdasd-123/Tullivo'
$project = Split-Path -Parent $PSScriptRoot
$previousCheckRoot = $env:TULLIVO_CHECK_ROOT
Push-Location $project
try {
    $csproj = 'src/Tullivo.Prototype/Tullivo.Prototype.csproj'
    $current = ([xml](Get-Content -LiteralPath $csproj -Raw)).Project.PropertyGroup.Version
    if ($Version -cne $current) { throw "Project version is $current. Set the project's Version before publishing." }
    $feed = Get-Content -LiteralPath 'src/Tullivo.Prototype/Windows/UpdateFeed.cs' -Raw
    if (!$feed.Contains('const string Repository = "' + $repo + '"')) { throw 'The release location does not match the app.' }
    if ($PSVersionTable.PSVersion.Major -lt 7 -or !$IsWindows) { throw 'Use PowerShell 7 on the Windows release PC.' }
    $msi = (Resolve-Path -LiteralPath 'artifacts/Tullivo-Setup-x64.msi').Path
    $zip = (Resolve-Path -LiteralPath 'artifacts/Tullivo-Windows-x64.zip').Path
    $unpacked = & ./packaging/Verify-Package.ps1 -WithInstaller
    & ./packaging/Sign-Update.ps1
    $description = (Resolve-Path -LiteralPath 'artifacts/Tullivo-Windows-x64.update').Path
    $env:TULLIVO_CHECK_ROOT = Join-Path $project "artifacts/qa/release-$Version"
    $exe = Join-Path $unpacked 'Tullivo.exe'
    $check = Start-Process -FilePath $exe -ArgumentList '--update-check','artifacts' -WorkingDirectory $project -WindowStyle Hidden -Wait -PassThru
    if ($check.ExitCode -ne 0) { throw 'The packaged app rejected the release. Inspect the isolated update check.' }
    Write-Host "Verified Tullivo $Version for Windows x64."
    if (!$Publish) {
        Write-Host 'Dry run complete. No files have been published.'
        return
    }
    $info = & gh repo view $repo --json nameWithOwner,isPrivate,latestRelease
    if ($LASTEXITCODE -ne 0) { throw "Cannot read $repo. Check your GitHub sign-in and network connection." }
    $remote = $info | ConvertFrom-Json
    if ($remote.nameWithOwner -ne $repo -or $remote.isPrivate) { throw 'Updates require a public Tullivo repository. No changes have been made to GitHub.' }
    if ($remote.latestRelease -and [version]$remote.latestRelease.tagName.TrimStart('v') -ge [version]$Version) {
        throw 'Please increment the project version. Existing releases are never replaced.'
    }
    $dirty = & git status --porcelain --untracked-files=normal
    if ($LASTEXITCODE -ne 0 -or $dirty) { throw 'Commit and push the intended source version before publishing.' }
    $commit = & git rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-f]{40}$') { throw 'Could not identify the release commit.' }
    $pushed = & gh api "repos/$repo/commits/$commit" --jq '.sha'
    if ($LASTEXITCODE -ne 0 -or $pushed -ne $commit) { throw 'Push this source commit to GitHub before publishing.' }
    if (!$Notes) { $Notes = "Tullivo $Version for Windows x64. Open Tullivo-Setup-x64.msi and follow the prompts. The .update file is for the app." }
    & gh release create "v$Version" $msi $zip "$msi.sha256" "$zip.sha256" $description --repo $repo --target $commit --title "Tullivo $Version" --notes $Notes --latest
    if ($LASTEXITCODE -ne 0) { throw 'GitHub did not confirm publication.' }
} finally {
    $env:TULLIVO_CHECK_ROOT = $previousCheckRoot
    Pop-Location
}

[CmdletBinding()]
param(
    [string]$AppDirectory,
    [ValidateSet('library-check','scan-check','update-check','family-check','watch-check','self-test','ui-check','warm-check','log-check','scale-check','shell-check')]
    [string[]]$Check = @('library-check','scan-check','update-check','family-check','watch-check','self-test','ui-check','warm-check','log-check'),
    [string]$CameraSamples,
    [switch]$Signed
)

# Exercise a shipped copy, independently of any running library or watcher.
# The optional camera folder supplies sample JPEGs and a video for playback checks.
# Never place logs, test data or generated settings inside the app or library.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -lt 7 -or !$IsWindows) { throw 'Run in PowerShell 7 on Windows.' }
$project = Split-Path -Parent $PSScriptRoot
$packages = Join-Path $project 'artifacts'
if (!$AppDirectory) { $AppDirectory = Join-Path $packages 'Tullivo' }
$exe = (Resolve-Path -LiteralPath (Join-Path $AppDirectory 'Tullivo.exe')).Path
if ($CameraSamples) { $CameraSamples = (Resolve-Path -LiteralPath $CameraSamples).Path }
$run = Join-Path $packages ("qa/Release-" + [guid]::NewGuid().ToString('N').Substring(0,8))
$null = New-Item -ItemType Directory -Path $run
Write-Host "Test results and media    $run"
$results = @()
foreach ($name in $Check) {
    $work = Join-Path $run $name
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $exe
    $info.WorkingDirectory = $project
    $info.UseShellExecute = $false
    $info.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $info.Environment['TULLIVO_CHECK_ROOT'] = $work
    $info.ArgumentList.Add("--$name")
    if ($Signed -and $name -eq 'update-check') { $info.ArgumentList.Add($packages) }
    if ($CameraSamples -and $name -in @('family-check','warm-check')) { $info.ArgumentList.Add($CameraSamples) }
    $elapsed = [Diagnostics.Stopwatch]::StartNew()
    $process = [Diagnostics.Process]::Start($info)
    try {
        $process.WaitForExit()
        $elapsed.Stop()
        $code = $process.ExitCode
    } finally { $process.Dispose() }
    $seconds = [Math]::Round($elapsed.Elapsed.TotalSeconds, 2)
    $status = if ($code -eq 0) { 'PASS' } else { 'FAIL' }
    Write-Host "$status    $name    $seconds s    exit $code"
    $results += [pscustomobject]@{ Check = $name; Status = $status; ExitCode = $code; Seconds = $seconds }
    $results | Export-Csv -LiteralPath (Join-Path $run 'results.csv') -Encoding utf8
}
if ($results | Where-Object Status -eq 'FAIL') { throw "One or more checks failed. See the results in $run" }

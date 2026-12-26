[CmdletBinding()]
param(
    [ValidateSet('Development', 'Device', 'Preview')]
    [string]$Target = 'Device',
    [string[]]$AppArgs = @()
)

$ErrorActionPreference = 'Stop'
$buildRoot = Join-Path $PSScriptRoot 'build'
$lane = if ($Target -eq 'Preview') { 'temp/preview' } else { $Target.ToLowerInvariant() }
$directory = Join-Path $buildRoot $lane
$exe = Join-Path $directory 'AIUsageMonitor.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Build $Target first." }

# The native host chooses its extraction path before managed Main runs.
# Set it only for this child, leaving the developer shell untouched.
$start = [Diagnostics.ProcessStartInfo]::new()
$start.FileName = $exe
$start.WorkingDirectory = $directory
$start.UseShellExecute = $false
$start.EnvironmentVariables['DOTNET_BUNDLE_EXTRACT_BASE_DIR'] = Join-Path $buildRoot 'temp/runtime'
foreach ($argument in $AppArgs) {
    if ($argument -notmatch '^[-a-zA-Z0-9_=.]+$') { throw 'Expected a simple application flag.' }
}
$start.Arguments = $AppArgs -join ' '
if ($Target -eq 'Preview' -and $AppArgs -contains '--capture') {
    $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
}
$process = [Diagnostics.Process]::Start($start)
try {
    if ($Target -eq 'Preview') {
        $process.WaitForExit()
        if ($process.ExitCode) { throw "Preview failed: $($process.ExitCode)" }
    }
} finally { $process.Dispose() }

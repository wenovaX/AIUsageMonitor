[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateSet('Cache', 'Device', 'Store', 'Legacy', 'All')]
    [string]$Target = 'Cache'
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $PSScriptRoot).Path
$buildRoot = Join-Path $root 'build'
$paths = [System.Collections.Generic.List[string]]::new()

if ($IsMacOS -and $Target -in @('Cache', 'All')) {
    $preview = if ($WhatIfPreference) { @('--dry-run') } else { @() }
    if ($WhatIfPreference -or $PSCmdlet.ShouldProcess((Join-Path $buildRoot 'temp'), 'Remove Mac build cache')) {
        & python3 (Join-Path $root 'clean-build-mac.py') @preview
        if ($LASTEXITCODE -ne 0) { throw 'Mac cache cleanup failed.' }
    }
} elseif ($Target -in @('Cache', 'All')) {
    foreach ($name in @('build/development', 'build/temp', 'bin', 'obj', 'tempbin', 'tempobj', '.vs')) {
        $paths.Add((Join-Path $root $name))
    }
    foreach ($test in @(Get-ChildItem -LiteralPath (Join-Path $root 'tests') -Directory)) {
        $paths.Add((Join-Path $test.FullName 'bin'))
        $paths.Add((Join-Path $test.FullName 'obj'))
    }
}
if ($Target -in @('Device', 'All')) { $paths.Add((Join-Path $buildRoot 'device')) }
if ($Target -in @('Store', 'All')) { $paths.Add((Join-Path $buildRoot 'store')) }
if ($Target -in @('Legacy', 'All') -and (Test-Path -LiteralPath $buildRoot)) {
    foreach ($directory in Get-ChildItem -LiteralPath $buildRoot -Directory -Force) {
        if ($directory.Name -match '^(Release_\d{8}_\d{6}|latest-release-final|Pro-check-\d{8}_\d{6}|gemini-smoke-[a-f0-9]+)$') {
            $paths.Add($directory.FullName)
        }
    }
}

function Clear-GeneratedDirectory([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $resolved = (Resolve-Path -LiteralPath $Path).Path
    if (-not $resolved.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Cleanup path is outside the project: $resolved"
    }

    $directory = Get-Item -LiteralPath $resolved -Force
    $ancestor = $directory
    while ($ancestor -and $ancestor.FullName -ne $root) {
        if ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Refusing linked path: $($ancestor.FullName)"
        }
        $ancestor = $ancestor.Parent
    }
    $children = @(Get-ChildItem -LiteralPath $resolved -Directory -Recurse -Force)
    if ($children | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }) {
        throw "Refusing cleanup containing linked directories: $resolved"
    }
    if ($children | Where-Object Name -eq 'userdata') {
        Write-Warning "Preserved folder containing runtime account data: $resolved"
        return
    }

    if ($PSCmdlet.ShouldProcess($resolved, 'Remove generated directory')) {
        Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction Stop
    }
}
foreach ($path in $paths) { Clear-GeneratedDirectory $path }

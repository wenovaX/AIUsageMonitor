[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateSet('Cache', 'Device', 'Store', 'Legacy', 'Runtime', 'All')]
    [string]$Target = 'Cache'
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $PSScriptRoot).Path
$buildRoot = Join-Path $root 'build'
$paths = [System.Collections.Generic.List[string]]::new()

if ($IsMacOS -and $Target -in @('Cache', 'All')) {
    $preview = if ($WhatIfPreference) { @('--dry-run') } else { @() }
    if ($WhatIfPreference -or $PSCmdlet.ShouldProcess($buildRoot, 'Remove Mac build cache and generated Release files beside the app')) {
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
    if ($Target -eq 'Legacy') {
        foreach ($lane in @('device', 'store', 'temp/preview')) {
            $parent = Join-Path $buildRoot $lane
            if (-not (Test-Path -LiteralPath $parent)) { continue }
            foreach ($directory in Get-ChildItem -LiteralPath $parent -Directory -Force) {
                if ($directory.Name -match '^(Release_\d{8}_\d{6}|\d{8}_\d{6}_[a-f0-9]{8})$') {
                    $paths.Add($directory.FullName)
                }
            }
        }
    }
}

$inUse = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$inspectable = $true
if ($env:OS -eq 'Windows_NT') {
    foreach ($process in @(Get-Process -Name AIDeck,AIUsageMonitor -ErrorAction SilentlyContinue)) {
        try {
            if (-not $process.Path -or -not $process.Modules.Count) { throw 'Process information unavailable.' }
            foreach ($module in $process.Modules) {
                $null = $inUse.Add([IO.Path]::GetDirectoryName($module.FileName))
            }
        } catch {
            $inspectable = $false
            Write-Warning 'Cannot inspect a running app. Keeping runtime caches.'
        }
    }
}

function Clear-GeneratedDirectory([string]$Path, [string]$RuntimeRoot) {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $resolved = (Resolve-Path -LiteralPath $Path).ProviderPath
    $directory = Get-Item -LiteralPath $resolved -Force
    if (-not $directory.PSIsContainer) { throw 'Expected a directory.' }
    if ($RuntimeRoot) {
        if ($directory.Parent.FullName -ne $RuntimeRoot -or $directory.Name -cnotmatch '^[a-zA-Z0-9_-]{12}$') {
            throw 'Invalid runtime cache path.'
        }
        # Older incomplete extractions can contain only the native language folders.
        foreach ($locale in @('en-US', 'ko-KR', 'ja-JP')) {
            if (-not [IO.Directory]::Exists((Join-Path $resolved $locale))) { return }
        }
    } elseif (-not $resolved.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Cleanup path is outside the project: $resolved"
    }

    $prefix = $resolved + [IO.Path]::DirectorySeparatorChar
    foreach ($used in $inUse) {
        if ($used -eq $resolved -or $used.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
            Write-Warning "Preserved running app: $resolved"
            return
        }
    }
    $ancestor = $directory
    while ($ancestor -and $ancestor.FullName -ne $root) {
        if ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Refusing linked path: $($ancestor.FullName)"
        }
        $ancestor = $ancestor.Parent
    }
    # Inspect each directory before descending. Never follow junctions or links.
    $pending = [System.Collections.Generic.Stack[IO.DirectoryInfo]]::new()
    $pending.Push($directory)
    while ($pending.Count) {
        $current = $pending.Pop()
        foreach ($entry in $current.EnumerateFileSystemInfos()) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Refusing cleanup containing a link: $resolved"
            }
            if ($entry -is [IO.DirectoryInfo]) {
                if ($entry.Name -in @('userdata','codex-profiles','agy-profiles','AIUsageMonitor.exe.WebView2','.git')) {
                    Write-Warning "Preserved folder containing runtime data: $resolved"
                    return
                }
                $pending.Push($entry)
            } elseif ($entry.Name -in @('auth.json','accounts.json','codex_accounts.json','tokens.json','api_projects.json') -and
                $current.FullName -notmatch '[\\/]documentation-preview-data[\\/]data$') {
                Write-Warning "Preserved folder containing account files: $resolved"
                return
            }
        }
    }

    if ($PSCmdlet.ShouldProcess($resolved, 'Remove generated directory')) {
        Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction Stop
    }
}
foreach ($path in $paths) { Clear-GeneratedDirectory $path }

if ($env:OS -eq 'Windows_NT' -and $inspectable -and $Target -in @('Runtime', 'Cache', 'All')) {
    # Only the application's own .NET bundles in this user's temporary directories.
    # No shared NuGet, system temp or other apps' extractions.
    $tempRoots = @([IO.Path]::GetTempPath(), $env:TEMP, $env:TMP, (Join-Path $env:LOCALAPPDATA 'Temp')) |
        Where-Object { $_ } | ForEach-Object { [IO.Path]::GetFullPath($_).TrimEnd('\') } | Sort-Object -Unique
    foreach ($base in $tempRoots) {
        if ($base -eq (Join-Path $env:SystemRoot 'Temp')) { continue }
        foreach ($hostName in 'AIDeck', 'AIUsageMonitor') {
            $cache = Join-Path $base ".net/$hostName"
            if (-not (Test-Path -LiteralPath $cache -PathType Container)) { continue }
            $cache = (Resolve-Path -LiteralPath $cache).ProviderPath
            foreach ($bundle in Get-ChildItem -LiteralPath $cache -Directory -Force) {
                if ($bundle.Name -cmatch '^[a-zA-Z0-9_-]{12}$') {
                    Clear-GeneratedDirectory $bundle.FullName $cache
                }
            }
        }
    }
}

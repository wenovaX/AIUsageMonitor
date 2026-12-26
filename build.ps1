[CmdletBinding()]
param(
    [ValidateSet('Development', 'Device', 'Store', 'Preview')]
    [string]$Target = 'Development'
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$buildRoot = Join-Path $root 'build'
$jobId = (Get-Date -Format 'yyyyMMdd_HHmmss') + '_' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
$jobTemp = Join-Path $buildRoot "temp/jobs/$jobId"
$framework = 'net10.0-windows10.0.19041.0'
$common = @('AIUsageMonitor.csproj', '-f', $framework, "-p:TargetFrameworks=$framework", '-r', 'win-x64',
    '-p:UseMonoRuntime=false', '-p:UseSharedCompilation=false', '-nr:false')

if ($Target -eq 'Store') {
    [xml]$manifest = Get-Content -LiteralPath (Join-Path $root 'Platforms/Windows/Package.appxmanifest') -Raw
    $identity = $manifest.Package.Identity
    if ($identity.Name -eq 'maui-package-name-placeholder' -or $identity.Publisher -eq 'CN=User Name') {
        throw 'Associate the Windows application with its Microsoft Store identity before building a Store package.'
    }
}

# Both artifacts have been checked before publication. Replace files individually
# so executable-local userdata never moves, even on rollback.
function Publish-DevicePair([string]$Stage, [string]$Destination) {
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    $installed = @()
    try {
        foreach ($name in @('AIUsageMonitor.exe', 'AIUsageMonitor.zip')) {
            $source = Join-Path $Stage $name
            $targetPath = Join-Path $Destination $name
            $backup = Join-Path $jobTemp "$name.previous"
            if ([IO.File]::Exists($targetPath)) {
                [IO.File]::Replace($source, $targetPath, $backup)
            } else {
                [IO.File]::Move($source, $targetPath)
            }
            $installed += $name
        }
    } catch {
        foreach ($name in $installed) {
            $targetPath = Join-Path $Destination $name
            $backup = Join-Path $jobTemp "$name.previous"
            if ([IO.File]::Exists($backup)) {
                [IO.File]::Replace($backup, $targetPath, (Join-Path $Stage $name))
            } else {
                [IO.File]::Move($targetPath, (Join-Path $Stage $name))
            }
        }
        throw
    }
    foreach ($name in $installed) {
        $backup = Join-Path $jobTemp "$name.previous"
        if ([IO.File]::Exists($backup)) { Remove-Item -LiteralPath $backup -Force }
        Write-Output (Join-Path $Destination $name)
    }
}

New-Item -ItemType Directory -Path $jobTemp -Force | Out-Null
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
$env:TEMP = $jobTemp
$env:TMP = $jobTemp
Push-Location -LiteralPath $root
try {
    switch ($Target) {
        'Development' {
            $output = Join-Path $buildRoot 'development'
            # WinUI appends its XBF path directly to OutputPath.
            dotnet build @common -c Debug -p:BuildLane=development "-p:OutputPath=$output/"
            if ($LASTEXITCODE -ne 0) { throw 'Development build failed.' }
            Write-Output (Join-Path $output 'AIUsageMonitor.exe')
        }
        'Device' {
            $output = Join-Path $jobTemp 'publish'
            dotnet publish @common -c Release --self-contained true -p:BuildLane=device -p:DocumentationPreview=false -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishReadyToRun=false -p:DebugType=None -p:DebugSymbols=false -o $output
            if ($LASTEXITCODE -ne 0) { throw 'Device build failed.' }
            $exe = Join-Path $output 'AIUsageMonitor.exe'
            & (Join-Path $root 'verify-bundle.ps1') -Exe $exe
            Compress-Archive -LiteralPath $exe -DestinationPath (Join-Path $output 'AIUsageMonitor.zip')
            Publish-DevicePair $output (Join-Path $buildRoot 'device')
        }
        'Store' {
            $output = Join-Path $buildRoot 'store'
            New-Item -ItemType Directory -Path $output -Force | Out-Null
            $packageDirectory = $output + [IO.Path]::DirectorySeparatorChar
            dotnet publish @common -c Release --self-contained true -p:BuildLane=store -p:DocumentationPreview=false -p:WindowsPackageType=MSIX -p:WindowsAppSDKSelfContained=true -p:PublishSingleFile=false -p:GenerateAppxPackageOnBuild=true -p:UapAppxPackageBuildMode=StoreUpload -p:AppxPackageSigningEnabled=false "-p:AppxPackageDir=$packageDirectory" -o (Join-Path $jobTemp 'publish')
            if ($LASTEXITCODE -ne 0) { throw 'Store package build failed.' }
            Write-Output $output
        }
        'Preview' {
            $output = Join-Path $buildRoot 'temp/preview'
            dotnet publish @common -c Release --self-contained true -p:BuildLane=preview -p:DocumentationPreview=true -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o $output
            if ($LASTEXITCODE -ne 0) { throw 'Preview build failed.' }
            Write-Output (Join-Path $output 'AIUsageMonitor.exe')
        }
    }
}
finally {
    Pop-Location
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
}

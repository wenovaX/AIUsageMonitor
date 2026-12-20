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
$common = @('AIUsageMonitor.csproj', '-f', $framework, "-p:TargetFrameworks=$framework", '-r', 'win-x64', '-p:UseMonoRuntime=false')

if ($Target -eq 'Store') {
    [xml]$manifest = Get-Content -LiteralPath (Join-Path $root 'Platforms/Windows/Package.appxmanifest') -Raw
    $identity = $manifest.Package.Identity
    if ($identity.Name -eq 'maui-package-name-placeholder' -or $identity.Publisher -eq 'CN=User Name') {
        throw 'Associate the Windows application with its Microsoft Store identity before building a Store package.'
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
            dotnet build @common -c Debug -p:BuildLane=development
            if ($LASTEXITCODE -ne 0) { throw 'Development build failed.' }
            Write-Output (Join-Path $buildRoot 'development')
        }
        'Device' {
            $output = Join-Path $buildRoot "device/$jobId"
            dotnet publish @common -c Release --self-contained true -p:BuildLane=device -p:DocumentationPreview=false -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishReadyToRun=false -p:DebugType=None -p:DebugSymbols=false -o $output
            if ($LASTEXITCODE -ne 0) { throw 'Device build failed.' }
            [xml]$project = Get-Content -LiteralPath (Join-Path $root 'AIUsageMonitor.csproj') -Raw
            $version = $project.Project.PropertyGroup.ApplicationDisplayVersion | Select-Object -First 1
            $exe = Join-Path $output 'AIUsageMonitor.exe'
            $zip = Join-Path $output "AIUsageMonitor-v$version-win-x64-single-file.zip"
            Compress-Archive -LiteralPath $exe -DestinationPath $zip
            Write-Output $exe
            Write-Output $zip
        }
        'Store' {
            $output = Join-Path $buildRoot "store/$jobId"
            New-Item -ItemType Directory -Path $output -Force | Out-Null
            $packageDirectory = $output + [IO.Path]::DirectorySeparatorChar
            dotnet publish @common -c Release --self-contained true -p:BuildLane=store -p:DocumentationPreview=false -p:WindowsPackageType=MSIX -p:WindowsAppSDKSelfContained=true -p:PublishSingleFile=false -p:GenerateAppxPackageOnBuild=true -p:UapAppxPackageBuildMode=StoreUpload -p:AppxPackageSigningEnabled=false "-p:AppxPackageDir=$packageDirectory" -o (Join-Path $jobTemp 'publish')
            if ($LASTEXITCODE -ne 0) { throw 'Store package build failed.' }
            Write-Output $output
        }
        'Preview' {
            $output = Join-Path $buildRoot "temp/preview/$jobId"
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

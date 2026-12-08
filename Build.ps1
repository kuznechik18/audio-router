[CmdletBinding()]
param(
    [string]$DotNet = 'dotnet',
    [string]$Destination = (Join-Path $PSScriptRoot 'artifacts'),
    [switch]$SkipChecks
)

$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
    throw 'Windows x64 and the .NET 10 SDK are required.'
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$DotNet = (Get-Command $DotNet -ErrorAction Stop).Source
$Destination = [IO.Path]::GetFullPath($Destination)
$sdkVersion = (& $DotNet --version).Trim()
if ($LASTEXITCODE -ne 0 -or $sdkVersion -notmatch '^10\.') {
    throw 'Select the .NET 10 SDK executable with -DotNet.'
}

function Run-DotNet {
    & $DotNet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet exited with $LASTEXITCODE." }
}

$project = Join-Path $PSScriptRoot 'AudioRouter/AudioRouter.csproj'
$solution = Join-Path $PSScriptRoot 'AudioRouter.sln'
$config = Join-Path $PSScriptRoot 'NuGet.Config'
$stage = Join-Path $Destination ('.stage-' + [Guid]::NewGuid().ToString('N'))
$framework = Join-Path $stage 'framework'
$standalone = Join-Path $stage 'standalone'
New-Item -ItemType Directory -Force $Destination, $framework, $standalone | Out-Null

try {
    Run-DotNet build $solution -c Release '-m:1' '-nr:false' "-p:RestoreConfigFile=$config"

    if (!$SkipChecks) {
        $checks = Join-Path $PSScriptRoot 'Checks/bin/Release/net10.0-windows/AudioRouter.Checks.dll'
        Run-DotNet $checks
    }

    Run-DotNet restore $project -r win-x64 --configfile $config '-p:SelfContained=false'
    Run-DotNet publish $project -c Release -r win-x64 --no-restore --self-contained false --output $framework '-p:DebugType=None'

    Run-DotNet restore $project -r win-x64 --configfile $config '-p:SelfContained=true' '-p:PublishSingleFile=true'
    Run-DotNet publish $project -c Release -r win-x64 --no-restore --self-contained true --output $standalone '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:DebugType=None'

    foreach ($edition in @($framework, $standalone)) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination $edition
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'THIRD-PARTY.md') -Destination $edition
    }

    $sdkRoot = Split-Path -Parent $DotNet
    foreach ($notice in @('LICENSE.txt', 'ThirdPartyNotices.txt')) {
        $file = Join-Path $sdkRoot $notice
        if (!(Test-Path -LiteralPath $file)) {
            throw "Could not locate .NET notice $notice next to the SDK executable."
        }
        Copy-Item -LiteralPath $file -Destination (Join-Path $standalone ('dotnet-' + $notice))
    }

    Compress-Archive -Path (Join-Path $framework '*') -DestinationPath (Join-Path $Destination 'AudioRouter-Framework-dependent-x64.zip') -Force
    Compress-Archive -Path (Join-Path $standalone '*') -DestinationPath (Join-Path $Destination 'AudioRouter-Self-contained-x64.zip') -Force
    Copy-Item -LiteralPath (Join-Path $standalone 'AudioRouter.exe') -Destination (Join-Path $Destination 'AudioRouter.exe') -Force
}
finally {
    if (Test-Path -LiteralPath $stage) {
        $fullStage = (Resolve-Path -LiteralPath $stage).Path
        $fullDestination = (Resolve-Path -LiteralPath $Destination).Path.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
        if ($fullStage.StartsWith($fullDestination, [StringComparison]::OrdinalIgnoreCase) -and
            [IO.Path]::GetFileName($fullStage).StartsWith('.stage-', [StringComparison]::Ordinal)) {
            Remove-Item -LiteralPath $fullStage -Recurse -Force
        }
    }
}

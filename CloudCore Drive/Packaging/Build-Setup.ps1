[CmdletBinding()]
param([string]$DotNetExe, [string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
$projectDir = Split-Path -Parent $PSScriptRoot
$repo = Split-Path -Parent $projectDir
$project = Join-Path $projectDir 'CloudCoreDrive.csproj'
$workspace = New-Item -ItemType Directory -Force (Join-Path $repo 'artifacts/cloudcore-drive')
$deps = New-Item -ItemType Directory -Force (Join-Path $workspace 'dependencies')
$stage = New-Item -ItemType Directory -Force (Join-Path $workspace ('build-' + [Guid]::NewGuid().ToString('N')))
$locks = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Dependencies.json') -Raw | ConvertFrom-Json

if (!$DotNetExe) {
    $localSdk = Join-Path $repo '.sdk/dotnet.exe'
    if (Test-Path -LiteralPath $localSdk) { $DotNetExe = $localSdk }
    else { $DotNetExe = (Get-Command dotnet -CommandType Application).Source }
}

function Invoke-Build([string[]]$Arguments) {
    & $DotNetExe @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) failed ($LASTEXITCODE)." }
}

function Get-Dependency([string]$Url, [string]$Name, [string]$Sha256) {
    $path = Join-Path $deps $Name
    if (!(Test-Path -LiteralPath $path)) {
        $temp = "$path.download"
        Invoke-WebRequest -Uri $Url -OutFile $temp
        if ((Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash -ne $Sha256) {
            throw "$Name download failed checksum verification."
        }
        Move-Item -LiteralPath $temp -Destination $path
    }
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $Sha256) {
        throw "$Name failed checksum verification. Remove the cached file before running the build again."
    }
    $path
}

$rcloneFile = "rclone-v$($locks.rclone.version)-windows-amd64.zip"
$rclone = Get-Dependency "https://downloads.rclone.org/v$($locks.rclone.version)/$rcloneFile" $rcloneFile $locks.rclone.sha256
$winFspFile = "winfsp-$($locks.winFsp.version).msi"
$winFspUrl = "https://github.com/winfsp/winfsp/releases/download/$($locks.winFsp.tag)/$winFspFile"
$winFsp = Get-Dependency $winFspUrl $winFspFile $locks.winFsp.sha256

$previousHome = $env:DOTNET_CLI_HOME
$previousPackages = $env:NUGET_PACKAGES
try {
    if (!$env:DOTNET_CLI_HOME) { $env:DOTNET_CLI_HOME = $workspace.FullName }
    if (!$env:NUGET_PACKAGES -and (Test-Path (Join-Path $repo '.sdk/packages'))) {
        $env:NUGET_PACKAGES = Join-Path $repo '.sdk/packages'
    }

    $brand = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup
    if ($brand.PublisherName -cne 'CloudCoreSoft') { throw 'App publisher must be CloudCoreSoft.' }

    $publish = Join-Path $stage 'app'
    Invoke-Build @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'false',
        '-p:DebugType=None', '-p:DebugSymbols=false', '-p:NuGetAudit=false', '-o', $publish)
    $expanded = Join-Path $stage 'rclone'
    Expand-Archive -LiteralPath $rclone -DestinationPath $expanded
    $engine = New-Item -ItemType Directory -Path (Join-Path $publish 'Engine')
    $distribution = Join-Path $expanded ([IO.Path]::GetFileNameWithoutExtension($rcloneFile))
    foreach ($item in @('rclone.exe', 'README.txt')) {
        Copy-Item -LiteralPath (Join-Path $distribution $item) -Destination $engine
    }

    $config = Get-Content -LiteralPath (Join-Path $publish 'CloudCoreDrive.runtimeconfig.json') -Raw | ConvertFrom-Json
    $desktop = ($config.runtimeOptions.frameworks | Where-Object name -CEQ 'Microsoft.WindowsDesktop.App').version
    $core = ($config.runtimeOptions.frameworks | Where-Object name -CEQ 'Microsoft.NETCore.App').version
    if ($config.runtimeOptions.rollForward -cne 'LatestPatch' -or $desktop -notmatch '^10\.0\.\d+$' -or
        $core -notmatch '^10\.0\.\d+$' -or [version]$desktop -gt [version]$locks.desktopRuntime.version -or
        [version]$core -gt [version]$locks.desktopRuntime.version) {
        throw 'Pinned runtime and published runtime requirements are inconsistent.'
    }

    $common = @('-p:NuGetAudit=false', "-p:ReleaseVersion=$($brand.Version)", "-p:ProductName=$($brand.Product)",
        "-p:PublisherName=$($brand.PublisherName)", "-p:PublisherUrl=$($brand.PublisherUrl)",
        "-p:DesktopMinimum=$desktop", "-p:CoreMinimum=$core")
    $msiDir = Join-Path $stage 'msi'
    Invoke-Build (@('build', (Join-Path $PSScriptRoot 'CloudCoreDrive.Installer.wixproj'), '-c', 'Release',
        '-o', $msiDir, "-p:BaseIntermediateOutputPath=$(Join-Path $stage 'msi-obj')/",
        "-p:AppPayloadDirectory=$publish") + $common)
    $msi = Join-Path $msiDir 'CloudCoreDrive.msi'
    $setupDir = Join-Path $stage 'bundle'
    $runtimeFile = "windowsdesktop-runtime-$($locks.desktopRuntime.version)-win-x64.exe"
    Invoke-Build (@('build', (Join-Path $PSScriptRoot 'Online/CloudCoreDrive.Setup.wixproj'), '-c', 'Release',
        '-o', $setupDir, "-p:BaseIntermediateOutputPath=$(Join-Path $stage 'bundle-obj')/", "-p:AppMsi=$msi",
        "-p:RuntimeFile=$runtimeFile", "-p:RuntimeUrl=https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/$($locks.desktopRuntime.version)/$runtimeFile",
        "-p:RuntimeSize=$($locks.desktopRuntime.size)", "-p:RuntimeHash=$($locks.desktopRuntime.sha512)",
        "-p:WinFspMsi=$winFsp", "-p:WinFspUrl=$winFspUrl", "-p:WinFspVersion=$($locks.winFsp.version)") + $common)
    $bundle = Join-Path $setupDir 'CloudCoreDriveSetup.exe'

    & (Join-Path $PSScriptRoot 'Verify-Publisher.ps1') -AppDirectory $publish -Msi $msi -Setup $bundle
    if (!$OutputDirectory) { $OutputDirectory = Join-Path $workspace 'setup' }
    $output = New-Item -ItemType Directory -Force $OutputDirectory
    $setup = Join-Path $output 'Setup.exe'
    Copy-Item -LiteralPath $bundle -Destination $setup -Force
    Get-Item -LiteralPath $setup
}
finally {
    $env:DOTNET_CLI_HOME = $previousHome
    $env:NUGET_PACKAGES = $previousPackages
}

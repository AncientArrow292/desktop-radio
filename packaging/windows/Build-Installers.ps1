[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,4})$')]
    [string] $Version
)

$ErrorActionPreference = 'Stop'
$releaseVersion = [version] $Version
if ($releaseVersion.Major -gt 255 -or $releaseVersion.Minor -gt 255 -or $releaseVersion.Build -gt 65535) {
    throw 'The version must be within the limits of Windows Installer (255.255.65535).'
}

$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$project = Join-Path $projectRoot 'src/GtaRadio.Windows/GtaRadio.Windows.csproj'
$manifestPath = Join-Path $projectRoot 'src/GtaRadio.Core/data/radio-manifest.json'
$artworkPath = Join-Path $projectRoot 'img'
$iconPath = Join-Path $projectRoot 'src/GtaRadio.Windows/assets/GtaRadio.ico'
$stations = (Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json).stations
$missingArtwork = @(foreach ($station in $stations) {
    if ($station.artwork) {
        $filename = [IO.Path]::GetFileName($station.artwork)
        if (!(Test-Path -LiteralPath (Join-Path $artworkPath $filename) -PathType Leaf)) { $filename }
    }
})
if (!(Test-Path -LiteralPath $iconPath -PathType Leaf)) { $missingArtwork += 'GtaRadio.ico' }
if ($missingArtwork) { throw "The installer needs the original artwork files. Missing: $($missingArtwork -join ', ')." }
$installerSource = Join-Path $PSScriptRoot 'DesktopRadio.wxs'
$artifactFolder = Join-Path $projectRoot "artifacts/windows/$Version"
$toolFolder = Join-Path $projectRoot 'tmp/release-tools'
$stagingFolder = Join-Path $projectRoot "tmp/windows-package/$Version"
$wix = Join-Path $toolFolder 'wix.exe'
$wixVersion = '5.0.2'
$dotnetCommand = Get-Command dotnet.exe -ErrorAction SilentlyContinue
$dotnet = if ($dotnetCommand) { $dotnetCommand.Source } else { Join-Path $env:ProgramFiles 'dotnet/dotnet.exe' }
if (!(Test-Path -LiteralPath $dotnet)) {
    throw 'Install the .NET 8 SDK for Windows and build again.'
}

if (!(Test-Path -LiteralPath $wix)) {
    & $dotnet tool install wix --version $wixVersion --tool-path $toolFolder
    if ($LASTEXITCODE -ne 0) { throw 'WiX installation failed.' }
}

New-Item -ItemType Directory -Path $artifactFolder -Force | Out-Null
$installers = foreach ($architecture in 'x86', 'x64') {
    $staging = Join-Path $stagingFolder $architecture
    & $dotnet build $project -c Release -t:Rebuild -o $staging --nologo `
        "-p:Platform=$architecture" "-p:PlatformTarget=$architecture" `
        '-p:PublicRelease=true' "-p:Version=$Version" | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "The $architecture build failed." }

    $installer = Join-Path $artifactFolder "Desktop-Radio-$Version-win-$architecture.msi"
    & $wix build $installerSource -arch $architecture -b $staging -b (Join-Path $staging 'data') `
        -d "ReleaseVersion=$Version" -dcl high -pdbtype none -o $installer | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "The $architecture MSI build failed." }
    $installer
}

$checksums = foreach ($installer in $installers) {
    $hash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $([IO.Path]::GetFileName($installer))"
}
$checksums | Set-Content -LiteralPath (Join-Path $artifactFolder 'SHA256SUMS.txt') -Encoding ascii
Get-Item -LiteralPath $installers | Select-Object Name, Length, FullName


[CmdletBinding()]
param(
    [string]$ManifestUrl = '',
    [string]$Version = '',
    [string]$Destination = '',
    [string]$WixRoot = ''
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
if ([string]::IsNullOrWhiteSpace($Destination)) { $Destination = Join-Path $root 'dist\installer' }
$Destination = [IO.Path]::GetFullPath($Destination)
[IO.Directory]::CreateDirectory($Destination) | Out-Null

if ([string]::IsNullOrWhiteSpace($Version)) {
    $assemblySource = Get-Content -LiteralPath (Join-Path $root 'src\Assembly.cs') -Raw
    $match = [regex]::Match($assemblySource, 'AssemblyInformationalVersion\("([^"]+)"\)')
    if (-not $match.Success) { throw 'Could not read AssemblyInformationalVersion from src/Assembly.cs.' }
    $Version = $match.Groups[1].Value
}
if ([string]::IsNullOrWhiteSpace($ManifestUrl)) {
    $ManifestUrl = "https://github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice/releases/download/v$Version/fluxform-acquisition-manifest.json"
}
$uri = [Uri]$ManifestUrl
$loopback = $uri.Scheme -eq 'http' -and @('localhost', '127.0.0.1', '::1') -contains $uri.Host.ToLowerInvariant()
if ($uri.Scheme -ne 'https' -and $uri.Scheme -ne 'file' -and -not $loopback) { throw 'ManifestUrl must be HTTPS (or loopback HTTP for tests).' }

& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Build-Acquisition.ps1') -Destination $Destination
if ($LASTEXITCODE -ne 0) { throw 'Acquisition engine build failed.' }
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Build-TorrentRuntime.ps1') -OutDir (Join-Path $Destination 'sharing-runtime')
if ($LASTEXITCODE -ne 0) { throw 'Torrent runtime build failed.' }
$acquisition = Join-Path $Destination 'FLUXFORM.Acquisition.exe'
$seederRuntime = Join-Path $Destination 'sharing-runtime'

if ([string]::IsNullOrWhiteSpace($WixRoot)) { $WixRoot = Join-Path $root 'dist\build-tools\wix314' }
$candle = Join-Path $WixRoot 'candle.exe'
$light = Join-Path $WixRoot 'light.exe'
if (-not (Test-Path -LiteralPath $candle) -or -not (Test-Path -LiteralPath $light)) {
    $downloadDir = Join-Path $root 'dist\build-tools'
    [IO.Directory]::CreateDirectory($downloadDir) | Out-Null
    $zip = Join-Path $downloadDir 'wix314-binaries.zip'
    $expected = '6ac824e1642d6f7277d0ed7ea09411a508f6116ba6fae0aa5f2c7daa2ff43d31'
    if (-not (Test-Path -LiteralPath $zip) -or ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant() -ne $expected)) {
        Write-Host 'Downloading pinned portable WiX 3.14.1 toolchain'
        Invoke-WebRequest -Uri 'https://github.com/wixtoolset/wix3/releases/download/wix3141rtm/wix314-binaries.zip' -OutFile $zip -UseBasicParsing
    }
    $actual = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $expected) { throw "Portable WiX hash mismatch. Expected $expected, received $actual" }
    if (Test-Path -LiteralPath $WixRoot) { Remove-Item -LiteralPath $WixRoot -Recurse -Force }
    [IO.Directory]::CreateDirectory($WixRoot) | Out-Null
    Expand-Archive -LiteralPath $zip -DestinationPath $WixRoot -Force
}
if (-not (Test-Path -LiteralPath $candle) -or -not (Test-Path -LiteralPath $light)) { throw "WiX portable toolchain incomplete under $WixRoot" }

$logo = Join-Path $root 'ff-icon.png'
$wxs = Join-Path $PSScriptRoot 'FLUXFORM.Bundle.wxs'
$obj = Join-Path $Destination 'FLUXFORM.Bundle.wixobj'
$output = Join-Path $Destination ("FLUXFORM-Bundle-$Version.exe")
$bootstrapperSource = Join-Path $PSScriptRoot 'FluxformBootstrapper.cs'
$bootstrapperDll = Join-Path $Destination 'FLUXFORM.Bootstrapper.dll'
$bootstrapperConfig = Join-Path $PSScriptRoot 'BootstrapperCore.config'
$bootstrapperCore = Join-Path $WixRoot 'sdk\BootstrapperCore.dll'
$csc = Join-Path ${env:WINDIR} 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Prepare-InitiatrixAssets.ps1') -Destination (Join-Path $Destination 'initiatrix-assets') | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'INITIATRIX asset preparation failed.' }
$assetDir = Join-Path $Destination 'initiatrix-assets'
$icon = Join-Path $assetDir 'installer-icon.ico'
if (-not (Test-Path -LiteralPath $icon)) { throw "Generated installer icon missing: $icon" }
$resourceArgs = @()
foreach ($asset in Get-ChildItem -LiteralPath $assetDir -File) {
    if ($asset.Name -eq 'asset-manifest.json') { continue }
    $resourceArgs += "/resource:$($asset.FullName),Fluxform.Initiatrix.$($asset.Name)"
}
$cscArgs = @('/nologo','/target:library',"/out:$bootstrapperDll",'/reference:System.dll','/reference:System.Core.dll','/reference:System.Drawing.dll','/reference:System.Windows.Forms.dll','/reference:System.Web.Extensions.dll','/reference:System.Management.dll',"/reference:$bootstrapperCore") + $resourceArgs + @($bootstrapperSource)
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw 'Managed bootstrapper compilation failed.' }
$burnVersion = ($Version -split '-')[0]
if ($Version -match '^([0-9]+[.][0-9]+[.][0-9]+)-rc[.]([0-9]+)$') {
    $burnVersion = $Matches[1] + '.' + $Matches[2]
} elseif ($Version -eq '2.0.0') { $burnVersion = '2.0.0.65535' }
$installedCheck = 'FluxformInstalledVersion >= v' + $burnVersion
if ($Version -match '-rc[.]') { $installedCheck = 'FluxformInstalledVersion = \"' + $Version + '\"' }
$candleArgs = @('-nologo', '-ext', 'WixBalExtension', '-ext', 'WixUtilExtension', "-dVersion=$burnVersion", "-dInstalledVersionCheck=$installedCheck", "-dManifestUrl=$ManifestUrl", "-dAcquisitionExe=$acquisition", "-dIcon=$icon", "-dLogo=$logo", "-dBootstrapperDll=$bootstrapperDll", "-dBootstrapperConfig=$bootstrapperConfig", "-dSeederRuntime=$seederRuntime", '-out', $obj, $wxs)
& $candle @candleArgs
if ($LASTEXITCODE -ne 0) { throw 'candle failed.' }
$lightArgs = @('-nologo', '-ext', 'WixBalExtension', '-ext', 'WixUtilExtension', '-out', $output, $obj)
& $light @lightArgs
if ($LASTEXITCODE -ne 0) { throw 'light failed.' }
if (-not (Test-Path -LiteralPath $output)) { throw "Expected bundle output missing: $output" }
$item = Get-Item -LiteralPath $output
if ($item.Length -ge 100MB) { throw "Bundle is not below 100 MiB: $($item.Length) bytes" }
$hash = Get-FileHash -LiteralPath $output -Algorithm SHA256
"$($hash.Hash.ToLowerInvariant())  $($item.Name)" | Set-Content -LiteralPath ($output + '.sha256.txt') -Encoding ASCII
[pscustomobject]@{ Output = $item.FullName; Bytes = $item.Length; Sha256 = $hash.Hash.ToLowerInvariant(); ManifestUrl = $ManifestUrl }

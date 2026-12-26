[CmdletBinding()]
param(
    [string]$ManifestUrl = '',
    [string]$Version = '',
    [string]$Destination = '',
    [string]$MakeNsis = ''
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
if ($uri.Scheme -ne 'https' -and $uri.Scheme -ne 'file' -and -not $loopback) {
    throw 'ManifestUrl must be HTTPS (or loopback HTTP for tests).'
}

& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Build-Acquisition.ps1') -Destination $Destination
if ($LASTEXITCODE -ne 0) { throw 'Acquisition engine build failed.' }
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Build-TorrentRuntime.ps1') -OutDir (Join-Path $Destination 'sharing-runtime')
if ($LASTEXITCODE -ne 0) { throw 'Torrent runtime build failed.' }
$seederRuntime = Join-Path $Destination 'sharing-runtime'
if (-not (Test-Path -LiteralPath (Join-Path $seederRuntime 'FLUXFORM.Seeder.exe'))) { throw "Sharing runtime missing: $seederRuntime" }
$acquisition = Join-Path $Destination 'FLUXFORM.Acquisition.exe'
if (-not (Test-Path -LiteralPath $acquisition)) { throw "Acquisition executable missing: $acquisition" }

if ([string]::IsNullOrWhiteSpace($MakeNsis)) {
    $command = Get-Command makensis.exe -ErrorAction SilentlyContinue
    if ($command) { $MakeNsis = $command.Source }
}
if ([string]::IsNullOrWhiteSpace($MakeNsis)) {
    foreach ($candidate in @(
        (Join-Path ${env:ProgramFiles(x86)} 'NSIS\makensis.exe'),
        (Join-Path $env:ProgramFiles 'NSIS\makensis.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\NSIS\makensis.exe')
    )) {
        if ($candidate -and (Test-Path -LiteralPath $candidate)) { $MakeNsis = $candidate; break }
    }
}
if ([string]::IsNullOrWhiteSpace($MakeNsis) -or -not (Test-Path -LiteralPath $MakeNsis)) {
    $toolRoot = Join-Path $root 'dist\build-tools\nsis-portable'
    $portableMakeNsis = Join-Path $toolRoot 'nsis-3.13\makensis.exe'
    if (-not (Test-Path -LiteralPath $portableMakeNsis)) {
        $nsisUrl = 'https://downloads.sourceforge.net/project/nsis/NSIS%203/3.13/nsis-3.13.zip'
        $nsisSha256 = 'ba63dffc4410ee89193e1cb5a41989991bd77c61068da17e3156d136b7b0b3d8'
        $downloadDir = Join-Path $root 'dist\build-tools'
        [IO.Directory]::CreateDirectory($downloadDir) | Out-Null
        $zip = Join-Path $downloadDir 'nsis-3.13.zip'
        if (-not (Test-Path -LiteralPath $zip) -or ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant() -ne $nsisSha256)) {
            Write-Host "Downloading pinned portable NSIS 3.13 toolchain"
            Invoke-WebRequest -Uri $nsisUrl -OutFile $zip -UseBasicParsing
        }
        $actual = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $nsisSha256) { throw "Portable NSIS hash mismatch. Expected $nsisSha256, received $actual" }
        if (Test-Path -LiteralPath $toolRoot) { Remove-Item -LiteralPath $toolRoot -Recurse -Force }
        [IO.Directory]::CreateDirectory($toolRoot) | Out-Null
        Expand-Archive -LiteralPath $zip -DestinationPath $toolRoot -Force
    }
    if (Test-Path -LiteralPath $portableMakeNsis) { $MakeNsis = $portableMakeNsis }
}
if ([string]::IsNullOrWhiteSpace($MakeNsis) -or -not (Test-Path -LiteralPath $MakeNsis)) {
    throw 'makensis.exe was not found. Install NSIS 3.x, pass -MakeNsis, or allow the pinned portable toolchain download.'
}

# Some Windows hosts cannot load the x86 compiler (ERROR_ILLEGAL_DLL_RELOCATION).
# Probe only the automatic selection. Never replace an explicit -MakeNsis override.
if (-not $PSBoundParameters.ContainsKey('MakeNsis') -and [Environment]::Is64BitOperatingSystem) {
    try { & $MakeNsis /VERSION | Out-Null }
    catch {
        $cause = $_.Exception.GetBaseException()
        if ($cause.NativeErrorCode -ne 623 -and $_.Exception.Message -notmatch 'Illegal System DLL Relocation') { throw }
        Write-Host 'Using pinned native x64 NSIS 3.13 (requires Python 3.14+ with zstd).'
        $native = Join-Path $Destination 'build-tools\nsis-x64'
        [IO.Directory]::CreateDirectory($native) | Out-Null
        $archive = Join-Path $native 'compiler.tar.zst'
        $pin = '2dad0590dfb611de31becd17a3ae9de7d4cdb2d0722f2d4812bcab5dd4c5996f'
        if (!(Test-Path $archive) -or (Get-FileHash $archive).Hash -ne $pin) {
            Invoke-WebRequest -UseBasicParsing -Uri 'https://repo.msys2.org/mingw/mingw64/mingw-w64-x86_64-nsis-3.13-3-any.pkg.tar.zst' -OutFile $archive
        }
        if ((Get-FileHash $archive).Hash -ne $pin) { throw 'Native NSIS compiler digest mismatch.' }
        & python -I -c "import sys,tarfile; t=tarfile.open(sys.argv[1]); t.extractall(sys.argv[2], members=[x for x in t if x.isfile() and x.name.startswith('mingw64/')], filter='data')" $archive $native
        if ($LASTEXITCODE -ne 0) { throw 'Cannot extract native NSIS. Use Python 3.14+ or pass -MakeNsis.' }
        $MakeNsis = Join-Path $native 'mingw64\bin\makensis.exe'
    }
}

$numeric = ($Version -split '[^0-9.]')[0]
if ([string]::IsNullOrWhiteSpace($numeric)) { $numeric = '1.0.0.0' }
if ($Version -match '^([0-9]+[.][0-9]+[.][0-9]+)-rc[.]([0-9]+)$') { $numeric = $Matches[1] + '.' + $Matches[2] }
if ($Version -in @('2.0.0','2.1.0')) { $numeric = ($Version + '.65535') }
while (([regex]::Matches($numeric, '\.')).Count -lt 3) { $numeric += '.0' }
$output = Join-Path $Destination ("FLUXFORM-Setup-$Version.exe")
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Prepare-InitiatrixAssets.ps1') -Destination (Join-Path $Destination 'initiatrix-assets') | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'INITIATRIX asset preparation failed.' }
$icon = Join-Path $Destination 'initiatrix-assets\installer-icon.ico'
if (-not (Test-Path -LiteralPath $icon)) { throw "Generated installer icon missing: $icon" }
foreach ($value in @($ManifestUrl, $acquisition, $output, $icon)) {
    if ($value.IndexOf('"') -ge 0 -or $value.IndexOf("'") -ge 0) { throw "Installer configuration value contains an unsupported quote character: $value" }
}

$config = Join-Path $Destination 'fluxform-installer-config.nsh'
@(
    "!define PRODUCT_VERSION `"$Version`"",
    "!define INSTALLER_VERSION `"$numeric`"",
    "!define MANIFEST_URL `"$ManifestUrl`"",
    "!define ACQUISITION_EXE `"$acquisition`"",
    "!define INSTALLER_OUTPUT `"$output`"",
    "!define BRAND_ICON `"$icon`"",
    "!define SEEDER_RUNTIME `"$seederRuntime`""
) | Set-Content -LiteralPath $config -Encoding ASCII

$script = Join-Path $PSScriptRoot 'FLUXFORM.nsi'
& $MakeNsis /V2 "/DCONFIG_FILE=$config" $script
if ($LASTEXITCODE -ne 0) { throw 'makensis failed.' }
if (-not (Test-Path -LiteralPath $output)) { throw "Expected installer output missing: $output" }

$item = Get-Item -LiteralPath $output
if ($item.Length -ge 100MB) { throw "Installer is not below 100 MiB: $($item.Length) bytes" }
$hash = Get-FileHash -LiteralPath $output -Algorithm SHA256
"$($hash.Hash.ToLowerInvariant())  $($item.Name)" | Set-Content -LiteralPath ($output + '.sha256.txt') -Encoding ASCII
[pscustomobject]@{
    Output = $item.FullName
    Bytes = $item.Length
    Sha256 = $hash.Hash.ToLowerInvariant()
    ManifestUrl = $ManifestUrl
}

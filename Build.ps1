[CmdletBinding()]
param([string]$Destination = '')
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($Destination)) { $Destination = Join-Path $PSScriptRoot 'dist\HEARTLINK\FLUXFORM' }
$Destination = [IO.Path]::GetFullPath($Destination)
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw 'The Windows .NET Framework C# compiler was not found.' }

$out = Join-Path $Destination 'FLUXFORM.exe'
$engine = Join-Path $Destination 'engine'
$profiles = Join-Path $Destination 'profiles'
$assets = Join-Path $Destination 'assets'
[IO.Directory]::CreateDirectory($engine) | Out-Null
[IO.Directory]::CreateDirectory($profiles) | Out-Null
[IO.Directory]::CreateDirectory($assets) | Out-Null
$names = @('Aesthetrix.cs', 'Assembly.cs', 'CleanOutput.cs', 'Dependencies.cs', 'DesignSystem.cs', 'Engine.cs', 'Identity.cs', 'IdentityWorkspace.cs', 'Materials.cs', 'Motion.cs', 'Portal.cs', 'Portable.cs', 'Primitives.cs', 'Profiles.cs', 'ProfilePanel.cs', 'Preferences.cs', 'Registry.cs', 'Settings.cs', 'ShmTransport.cs', 'Voxtrix.cs', 'VoiceWorkspace.cs', 'Studio.cs', 'Tempo.cs', 'TorrentSharing.cs', 'Validation.cs', 'WindowChrome.cs', 'WorkspaceSurfaces.cs', 'Spectrix.cs', 'SpectrixIntegration.cs', 'SpectrixAudit.cs', 'RefinementWorkspace.cs', 'MakeupWorkspace.cs', 'BlemishWorkspace.cs', 'Onboarding.cs', 'Prismatix.cs', 'Shell.cs', 'StudioSurface.cs', 'EditLook.cs', 'HybratrixWorkspace.cs', 'HybratrixCamera.cs', 'HybratrixAutotune.cs', 'Wardrobe.cs', 'VoiceStudio.cs', 'VocalResonance.cs', 'PrismatixTour.cs')
$sources = $names | ForEach-Object { Join-Path $PSScriptRoot ('src\' + $_) }
$manifest = Join-Path $PSScriptRoot 'src\Portal.manifest'
$brandIcon = Join-Path $PSScriptRoot 'ff-icon.ico'
$brandLogo = Join-Path $PSScriptRoot 'ff-icon.png'
$brandArtwork = Join-Path $PSScriptRoot 'ff-icon_bg.png'
$brandFont = Join-Path $PSScriptRoot 'src\Resources\creature.ttf'
$fontLicense = Join-Path $PSScriptRoot 'src\Resources\Prototype.txt'
$genesisSource = @('GENESIS-AEON.png', 'GENESIS-LYRA.png', 'GENESIS-ORION.png', 'GENESIS-VESPER.png') | ForEach-Object { Join-Path $PSScriptRoot ('src\Resources\genesis\' + $_) }
foreach ($brandAsset in @($brandIcon, $brandLogo, $brandArtwork, $brandFont, $fontLicense) + $genesisSource) {
    if (-not (Test-Path -LiteralPath $brandAsset)) { throw "Official brand asset missing: $brandAsset" }
}
$options = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001',
    '/reference:System.Drawing.dll', '/reference:System.Windows.Forms.dll', '/reference:System.Web.Extensions.dll',
    "/out:$out", "/win32manifest:$manifest", "/win32icon:$brandIcon",
    "/resource:$brandLogo,Fluxform.Resources.ff-icon.png",
    "/resource:$brandArtwork,Fluxform.Resources.ff-icon_bg.png",
    "/resource:$brandIcon,Fluxform.Resources.ff-icon.ico",
    "/resource:$brandFont,Fluxform.Resources.creature.ttf")
& $compiler @options @sources
if ($LASTEXITCODE -ne 0) { throw 'PORTAL build failed.' }

$fontAssets = Join-Path $assets 'fonts'
[IO.Directory]::CreateDirectory($fontAssets) | Out-Null
Copy-Item -LiteralPath $brandLogo, $brandArtwork, $brandIcon -Destination $assets
Copy-Item -LiteralPath $brandFont, $fontLicense -Destination $fontAssets
# FLUX//GENESIS — Generation I: original synthetic portraits shipped as application assets.
$genesisAssets = Join-Path $assets 'identities\genesis'
[IO.Directory]::CreateDirectory($genesisAssets) | Out-Null
Copy-Item -Path (Join-Path $PSScriptRoot 'src\Resources\genesis\GENESIS-*.png') -Destination $genesisAssets
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'engine\portal_worker.py'), (Join-Path $PSScriptRoot 'engine\heartlink.py'), (Join-Path $PSScriptRoot 'engine\dependencies.py'), (Join-Path $PSScriptRoot 'engine\first_run_setup.py'), (Join-Path $PSScriptRoot 'engine\cosmetrix.py'), (Join-Path $PSScriptRoot 'engine\hybratrix.py'), (Join-Path $PSScriptRoot 'engine\portable_runtime.py'), (Join-Path $PSScriptRoot 'engine\shm_transport.py'), (Join-Path $PSScriptRoot 'engine\registry.py'), (Join-Path $PSScriptRoot 'engine\parameter_registry.json'), (Join-Path $PSScriptRoot 'engine\spectrix_influence.json'), (Join-Path $PSScriptRoot 'engine\spectrix_landmarks.json') -Destination $engine
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'profiles\Neutral.json') -Destination $profiles
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.txt'), (Join-Path $PSScriptRoot 'THIRD-PARTY.txt'), (Join-Path $PSScriptRoot 'THIRD_PARTY_NOTICES'), (Join-Path $PSScriptRoot 'LICENSE'), (Join-Path $PSScriptRoot 'NOTICE'), (Join-Path $PSScriptRoot 'FLUXIDENTITY.md') -Destination $Destination
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'docs\RESPONSIBLE-USE.md') -Destination (Join-Path $Destination 'RESPONSIBLE-USE.md')
Get-Item -LiteralPath $out | Select-Object FullName, Length

[CmdletBinding()]
param([string]$Destination = '', [string]$AcquisitionDestination = '')
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($Destination)) { $Destination = Join-Path $PSScriptRoot 'dist\HEARTLINK\FLUXFORM' }
$Destination = [IO.Path]::GetFullPath($Destination)
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw 'The Windows .NET Framework C# compiler was not found.' }

$out = Join-Path $Destination 'FLUXFORM.exe'
$engine = Join-Path $Destination 'engine'
$chronotrix = Join-Path $Destination 'chronotrix'
$profiles = Join-Path $Destination 'profiles'
$assets = Join-Path $Destination 'assets'
[IO.Directory]::CreateDirectory($engine) | Out-Null
[IO.Directory]::CreateDirectory($chronotrix) | Out-Null
[IO.Directory]::CreateDirectory($profiles) | Out-Null
[IO.Directory]::CreateDirectory($assets) | Out-Null
$names = @('Aesthetrix.cs', 'Assembly.cs', 'CleanOutput.cs', 'Dependencies.cs', 'DesignSystem.cs', 'Diagnostics.cs', 'Observatory.cs', 'Engine.cs', 'Identity.cs', 'IdentityWorkspace.cs', 'Materials.cs', 'Motion.cs', 'Portal.cs', 'Portable.cs', 'Primitives.cs', 'Profiles.cs', 'ProfilePanel.cs', 'Preferences.cs', 'Registry.cs', 'Settings.cs', 'ShmTransport.cs', 'Update.cs', 'Voxtrix.cs', 'VoiceAudit.cs', 'VoiceWorkspace.cs', 'VoiceWizard.cs', 'Studio.cs', 'Tempo.cs', 'TorrentSharing.cs', 'Components.cs', 'ComponentLayout.cs', 'Validation.cs', 'OutputComposition.cs', 'VirtualCamera.cs', 'VirtualCameraHost.cs', 'WindowChrome.cs', 'WorkspaceSurfaces.cs', 'Spectrix.cs', 'SpectrixIntegration.cs', 'SpectrixAudit.cs', 'RefinementWorkspace.cs', 'MakeupWorkspace.cs', 'BlemishWorkspace.cs', 'Onboarding.cs', 'Prismatix.cs', 'Shell.cs', 'StudioSurface.cs', 'EditLook.cs', 'HybratrixWorkspace.cs', 'HybratrixCamera.cs', 'HybratrixAutotune.cs', 'Wardrobe.cs', 'VoiceStudio.cs', 'VocalResonance.cs', 'PrismatixTour.cs', 'Symmetrix.cs', 'SymmetrixCompare.cs', 'SymmetrixCompareUI.cs', 'SymmetrixUI.cs', 'SymmetrixWorkspace.cs', 'WizardChrome.cs')
$sources = $names | ForEach-Object { Join-Path $PSScriptRoot ('src\' + $_) }
$sources += Join-Path $PSScriptRoot 'src\RenderWorkspace.cs'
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
$sources += (Join-Path $PSScriptRoot 'src\RenderDelivery.cs')
$options += '/reference:System.IO.Compression.dll'
foreach ($worker in @('worker.py','media.py','transform.py','subjects.py','checksubjects.py','restyle.py')) {
    $workerPath = Join-Path $PSScriptRoot "chronotrix\$worker"
    $options += "/resource:$workerPath,Render.$worker"
}
if ([string]::IsNullOrWhiteSpace($AcquisitionDestination)) { $AcquisitionDestination = Join-Path $PSScriptRoot 'dist\installer' }
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'packaging\installer\Build-Acquisition.ps1') -Destination $acquisitionDestination
if ($LASTEXITCODE -ne 0) { throw 'Update helper build failed.' }
$pins = Join-Path $acquisitionDestination 'component-pins.json'
$catalog = @{}
$catalog['updater\FLUXFORM.Updater.exe'] = (Get-FileHash -LiteralPath (Join-Path $acquisitionDestination 'FLUXFORM.Acquisition.exe')).Hash
foreach ($file in Get-ChildItem (Join-Path $acquisitionDestination 'sharing-runtime') -File) {
    $catalog[$file.Name] = (Get-FileHash -LiteralPath $file.FullName).Hash
}
$catalog | ConvertTo-Json | Set-Content -LiteralPath $pins -Encoding UTF8
$options += "/resource:$pins,ComponentPins"
& $compiler @options @sources
if ($LASTEXITCODE -ne 0) { throw 'PORTAL build failed.' }

$updaterDir = Join-Path $Destination 'updater'
[IO.Directory]::CreateDirectory($updaterDir) | Out-Null
Copy-Item -LiteralPath (Join-Path $acquisitionDestination 'FLUXFORM.Acquisition.exe') -Destination (Join-Path $updaterDir 'FLUXFORM.Updater.exe') -Force

$fontAssets = Join-Path $assets 'fonts'
[IO.Directory]::CreateDirectory($fontAssets) | Out-Null
Copy-Item -LiteralPath $brandLogo, $brandArtwork, $brandIcon -Destination $assets
Copy-Item -LiteralPath $brandFont, $fontLicense -Destination $fontAssets
# FLUX//GENESIS — Generation I: original synthetic portraits shipped as application assets.
$genesisAssets = Join-Path $assets 'identities\genesis'
[IO.Directory]::CreateDirectory($genesisAssets) | Out-Null
Copy-Item -Path (Join-Path $PSScriptRoot 'src\Resources\genesis\GENESIS-*.png') -Destination $genesisAssets
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'engine\portal_worker.py'), (Join-Path $PSScriptRoot 'engine\heartlink.py'), (Join-Path $PSScriptRoot 'engine\dependencies.py'), (Join-Path $PSScriptRoot 'engine\first_run_setup.py'), (Join-Path $PSScriptRoot 'engine\cosmetrix.py'), (Join-Path $PSScriptRoot 'engine\hybratrix.py'), (Join-Path $PSScriptRoot 'engine\portable_runtime.py'), (Join-Path $PSScriptRoot 'engine\shm_transport.py'), (Join-Path $PSScriptRoot 'engine\registry.py'), (Join-Path $PSScriptRoot 'engine\parameter_registry.json'), (Join-Path $PSScriptRoot 'engine\spectrix_influence.json'), (Join-Path $PSScriptRoot 'engine\spectrix_landmarks.json') -Destination $engine
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'chronotrix\worker.py'), (Join-Path $PSScriptRoot 'chronotrix\media.py'), (Join-Path $PSScriptRoot 'chronotrix\transform.py'), (Join-Path $PSScriptRoot 'chronotrix\subjects.py'), (Join-Path $PSScriptRoot 'chronotrix\checksubjects.py'), (Join-Path $PSScriptRoot 'chronotrix\restyle.py'), (Join-Path $PSScriptRoot 'chronotrix\README.md'), (Join-Path $PSScriptRoot 'chronotrix\requirements.txt'), (Join-Path $PSScriptRoot 'chronotrix\dependency-inventory.json') -Destination $chronotrix
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'profiles\Neutral.json') -Destination $profiles
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.txt'), (Join-Path $PSScriptRoot 'THIRD-PARTY.txt'), (Join-Path $PSScriptRoot 'THIRD_PARTY_NOTICES'), (Join-Path $PSScriptRoot 'LICENSE'), (Join-Path $PSScriptRoot 'NOTICE'), (Join-Path $PSScriptRoot 'FLUXIDENTITY.md') -Destination $Destination
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'docs\RESPONSIBLE-USE.md') -Destination (Join-Path $Destination 'RESPONSIBLE-USE.md')

# A staged VOXTRIX add-on payload is version-gated by addon.json's
# compatible_portal_version against the app version in Portal.cs. The payload
# itself is serviced independently, so restamp the descriptor (and its
# addon-manifest entry) whenever this build target changes hands — otherwise
# every release silently disables voice on developer installs.
$addonJson = Join-Path $Destination 'voxtrix\addon.json'
if (Test-Path -LiteralPath $addonJson) {
    $portalVersion = ([regex]::Match((Get-Content -LiteralPath (Join-Path $PSScriptRoot 'src\Portal.cs') -Raw), 'private const string Version = "([^"]+)"')).Groups[1].Value
    $addon = Get-Content -LiteralPath $addonJson -Raw | ConvertFrom-Json
    $addon.compatible_portal_version = $portalVersion
    $addon.addon_version = $portalVersion
    ($addon | ConvertTo-Json -Depth 16) + "`n" | Set-Content -LiteralPath $addonJson -Encoding UTF8 -NoNewline
    $addonManifest = Join-Path $Destination 'voxtrix\addon-manifest.json'
    if (Test-Path -LiteralPath $addonManifest) {
        $manifest = Get-Content -LiteralPath $addonManifest -Raw | ConvertFrom-Json
        $addonHash = (Get-FileHash -LiteralPath $addonJson -Algorithm SHA256).Hash.ToLowerInvariant()
        foreach ($entry in $manifest.files) {
            if ($entry.path -eq 'addon.json') {
                $entry.size = (Get-Item -LiteralPath $addonJson).Length
                $entry.sha256 = $addonHash
            }
        }
        ($manifest | ConvertTo-Json -Depth 8) + "`n" | Set-Content -LiteralPath $addonManifest -Encoding UTF8 -NoNewline
    }
}
Get-Item -LiteralPath $out | Select-Object FullName, Length

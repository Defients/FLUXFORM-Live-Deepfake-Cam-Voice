[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Release,[Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference = 'Stop'
$releaseRoot=(Resolve-Path -LiteralPath $Release).Path
$o=[IO.Path]::GetFullPath($Destination)
if(Test-Path -LiteralPath $o){throw 'Choose a fresh destination.'}
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$i=$PSScriptRoot
$exe=Join-Path $o 'FLUXFORM-Offline-2.0.0-rc.1.exe'
$manifest=Get-Content (Join-Path $releaseRoot 'fluxform-acquisition-manifest.json') -Raw | ConvertFrom-Json
if($manifest.product.version -ne '2.0.0-rc.1' -or $manifest.product.distribution_class -ne 'PRIVATE_REFERENCE'){throw 'Expected a private RC1 package.'}
Push-Location $root
try {
    python -B (Join-Path $i 'local_payload.py') $releaseRoot $o
    if($LASTEXITCODE){throw 'Local payload verification failed.'}
    $manifest=Get-Content "$o\local.json" -Raw|ConvertFrom-Json
    $manifest.mirrors[0].base_url="file:///local-payload/"
    $manifest|ConvertTo-Json -Depth 30|Set-Content "$o\local.json" -Encoding utf8
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /optimize+ /codepage:65001 /target:winexe /define:LOCAL_OFFLINE /main:Fluxform.Acquisition.Offline /win32icon:ff-icon.ico /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll "/resource:$o\local.json,release.json" "/out:$exe" "$i\Acquisition.cs" "$i\Offline.cs" "$root\src\RenderDelivery.cs";if($LASTEXITCODE){exit 1}
    Get-ChildItem -LiteralPath $o -File|Get-FileHash|ForEach-Object {$_.Hash.ToLowerInvariant()+' *'+(Split-Path $_.Path -Leaf)}|Set-Content "$o\SHA256SUMS.txt" -Encoding ascii
} finally {Pop-Location}


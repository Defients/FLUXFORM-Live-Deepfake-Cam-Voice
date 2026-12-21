[CmdletBinding()]
param([string]$Destination = '')
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
if ([string]::IsNullOrWhiteSpace($Destination)) { $Destination = Join-Path $root 'dist\installer' }
$Destination = [IO.Path]::GetFullPath($Destination)
[IO.Directory]::CreateDirectory($Destination) | Out-Null

$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw 'The Windows .NET Framework C# compiler was not found.' }

$assemblySource = Get-Content -LiteralPath (Join-Path $root 'src\Assembly.cs') -Raw
$match = [regex]::Match($assemblySource, 'AssemblyInformationalVersion\("([^"]+)"\)')
if (-not $match.Success) { throw 'Could not read AssemblyInformationalVersion from src/Assembly.cs.' }
$version = $match.Groups[1].Value
$numeric = ($version -split '[^0-9.]')[0]
if ([string]::IsNullOrWhiteSpace($numeric)) { $numeric = '1.0.0.0' }
while (([regex]::Matches($numeric, '\.')).Count -lt 3) { $numeric += '.0' }

$generated = Join-Path $env:TEMP ('fluxform-acquisition-assembly-' + [Guid]::NewGuid().ToString('N') + '.cs')
@'
using System.Reflection;
[assembly: AssemblyTitle("FLUXFORM Acquisition")]
[assembly: AssemblyProduct("FLUXFORM")]
[assembly: AssemblyDescription("FLUXFORM release acquisition and verification engine")]
[assembly: AssemblyCompany("Deffy Pyah Urz")]
[assembly: AssemblyVersion("__NUMERIC__")]
[assembly: AssemblyFileVersion("__NUMERIC__")]
[assembly: AssemblyInformationalVersion("__VERSION__")]
'@.Replace('__NUMERIC__', $numeric).Replace('__VERSION__', $version) | Set-Content -LiteralPath $generated -Encoding UTF8

$source = Join-Path $PSScriptRoot 'Acquisition.cs'
$icon = Join-Path $root 'ff-icon.ico'
$references = @(
    '/reference:System.Drawing.dll',
    '/reference:System.Windows.Forms.dll',
    '/reference:System.Web.Extensions.dll',
    '/reference:System.IO.Compression.dll',
    '/reference:System.IO.Compression.FileSystem.dll'
)
$common = @('/nologo', '/platform:x64', '/optimize+', '/codepage:65001', "/win32icon:$icon") + $references

$delivery = (Join-Path $root 'src\RenderDelivery.cs')
foreach ($worker in @('worker.py','media.py','transform.py','subjects.py','checksubjects.py','restyle.py')) {
    $workerPath = Join-Path $root "chronotrix\$worker"
    $common += "/resource:$workerPath,Render.$worker"
}
$layout = Join-Path $root 'src\ComponentLayout.cs'
$maintenance = Join-Path $PSScriptRoot 'Maintenance.cs'
$runtime = Join-Path $Destination 'sharing-runtime'
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Build-TorrentRuntime.ps1') -OutDir $runtime
if ($LASTEXITCODE -ne 0) { throw 'Sharing runtime build failed.' }
foreach ($file in Get-ChildItem -LiteralPath $runtime -Recurse -File) {
    $relative = $file.FullName.Substring($runtime.Length+1).Replace('\','/')
    if ($relative -match '^(FLUXFORM\.Seeder\.exe|[^/]+\.dll|licenses/[^/]+)$') {
        $common += "/resource:$($file.FullName),Sharing/$relative"
    }
}
$interactive = Join-Path $Destination 'FLUXFORM.Acquisition.exe'
$console = Join-Path $Destination 'FLUXFORM.Acquisition.Console.exe'
try {
    & $compiler @common '/target:winexe' "/out:$interactive" $generated $source $delivery $layout $maintenance
    if ($LASTEXITCODE -ne 0) { throw 'FLUXFORM.Acquisition.exe build failed.' }
    & $compiler @common '/target:exe' '/define:CONSOLE' "/out:$console" $generated $source $delivery $layout $maintenance
    if ($LASTEXITCODE -ne 0) { throw 'FLUXFORM.Acquisition.Console.exe build failed.' }
}
finally {
    if (Test-Path -LiteralPath $generated) { Remove-Item -LiteralPath $generated -Force }
}

Get-Item -LiteralPath $interactive, $console | Select-Object FullName, Length

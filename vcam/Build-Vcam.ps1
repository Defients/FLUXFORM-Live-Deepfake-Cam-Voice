[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$msbuild = 'C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\MSBuild.exe'
if (-not (Test-Path -LiteralPath $msbuild)) { throw "MSBuild not found: $msbuild" }
& $msbuild (Join-Path $PSScriptRoot 'native\FluxformVcamSource\FluxformVcamSource.vcxproj') -p:Configuration=Release -p:Platform=x64 -v:m
if ($LASTEXITCODE -ne 0) { throw 'FluxformVcamSource build failed.' }
& $msbuild (Join-Path $PSScriptRoot 'native\FluxformVcamCtl\FluxformVcamCtl.vcxproj') -p:Configuration=Release -p:Platform=x64 -v:m
if ($LASTEXITCODE -ne 0) { throw 'FluxformVcamCtl build failed.' }
Get-Item (Join-Path $PSScriptRoot 'native\FluxformVcamSource\x64\Release\FluxformVcamSource.dll'), (Join-Path $PSScriptRoot 'native\FluxformVcamCtl\x64\Release\FluxformVcamCtl.exe') | Select-Object FullName, Length

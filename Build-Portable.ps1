[CmdletBinding()]
param([switch]$NoZip)
$ErrorActionPreference = 'Stop'
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Build.ps1')
if ($LASTEXITCODE -ne 0) { throw 'FLUXFORM GUI build failed.' }
$args = @((Join-Path $PSScriptRoot 'packaging\build_portable.py'))
if ($NoZip) { $args += '--no-zip' }
& py -3.12 -I -B @args
if ($LASTEXITCODE -ne 0) { throw 'Portable package build failed.' }

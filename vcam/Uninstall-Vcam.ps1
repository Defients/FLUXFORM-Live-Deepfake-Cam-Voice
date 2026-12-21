[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Uninstall-Vcam.ps1 must be run elevated.'
}
$dll = Join-Path $env:ProgramData 'FLUXFORM\vcam\native\FluxformVcamSource.dll'
if (Test-Path -LiteralPath $dll) {
    & regsvr32.exe /s /u $dll
    if ($LASTEXITCODE -ne 0) { throw "regsvr32 uninstall failed with exit code $LASTEXITCODE" }
}
Write-Host 'FLUXFORM virtual camera COM registration removed. ProgramData files were left in place for diagnostics.'

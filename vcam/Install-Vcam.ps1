[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Install-Vcam.ps1 must be run elevated once. Runtime camera use does not require elevation.'
}
$target = Join-Path $env:ProgramData 'FLUXFORM\vcam'
$native = Join-Path $target 'native'
New-Item -ItemType Directory -Force -Path $native | Out-Null
# Shipped add-on trees use the flat layout (vcam/native/<binary>); development
# trees carry the deep MSBuild output layout.  Prefer flat, fall back to deep.
$flatDll = Join-Path $PSScriptRoot 'native\FluxformVcamSource.dll'
$deepDll = Join-Path $PSScriptRoot 'native\FluxformVcamSource\x64\Release\FluxformVcamSource.dll'
$sourceDll = if (Test-Path -LiteralPath $flatDll) { $flatDll } else { $deepDll }
$flatCtl = Join-Path $PSScriptRoot 'native\FluxformVcamCtl.exe'
$deepCtl = Join-Path $PSScriptRoot 'native\FluxformVcamCtl\x64\Release\FluxformVcamCtl.exe'
$sourceCtl = if (Test-Path -LiteralPath $flatCtl) { $flatCtl } else { $deepCtl }
foreach ($file in @($sourceDll, $sourceCtl)) {
    if (-not (Test-Path -LiteralPath $file)) { throw "Driver payload missing: $file. In a development tree run vcam/Build-Vcam.ps1 first; in an installed tree the vcam add-on component is incomplete." }
}
# A loaded media-source DLL cannot be overwritten while Frame Server holds it
# (proven during the watchdog update): stop the services for the copy window,
# then restore them.  Both services are demand-start; stopping them when not
# running is not an error.
# Stop the monitor FIRST: it restarts FrameServer on demand and would undo a
# server-only stop inside the copy window.  The copy retries because service
# shutdown and DLL unload are not instantaneous even after Stop-Service returns.
$stopped = @()
foreach ($service in 'FrameServerMonitor', 'FrameServer') {
    $entry = Get-Service -Name $service -ErrorAction SilentlyContinue
    if ($entry -and $entry.Status -eq 'Running') {
        Stop-Service -Name $service -Force -ErrorAction Stop
        $stopped += $service
    }
}
# The transport file is created by the non-elevated FLUXFORM session, but a copy
# left by an elevated run is owned by Administrators with read-only rights for
# Users, so the session can never reopen it for writing and the camera stays
# black.  Remove the stale file while Frame Server is stopped (it holds the
# mapping); the next session recreates it with its own ownership.
$transport = Join-Path $target 'transport.bin'
try { Remove-Item -LiteralPath $transport -Force -ErrorAction Stop }
catch [System.Management.Automation.ItemNotFoundException] { }
catch { Write-Warning "Could not reset the camera transport file ($($_.Exception.Message)). Close other FLUXFORM sessions and repair again." }
$copied = $false
$registeredDll = Join-Path $native 'FluxformVcamSource.dll'
try {
    foreach ($attempt in 1..20) {
        try {
            Copy-Item -LiteralPath $sourceDll, $sourceCtl -Destination $native -Force -ErrorAction Stop
            $copied = $true
            Write-Host "copy ok on attempt $attempt"
            break
        }
        catch [System.IO.IOException] { Start-Sleep -Milliseconds 750 }
    }
}
finally {
    foreach ($service in $stopped) { Start-Service -Name $service -ErrorAction SilentlyContinue }
}
if (-not $copied) {
    # Upgrade-while-loaded fallback: a live camera session can keep the old DLL
    # image locked even when the service stop is refused.  Install beside it
    # under a versioned name and repoint the COM registration — the locked
    # original becomes unreferenced garbage the next reboot can clean.
    Copy-Item -LiteralPath $sourceCtl -Destination $native -Force -ErrorAction SilentlyContinue
    $registeredDll = Join-Path $native ('FluxformVcamSource.' + (Get-Date -Format 'yyyyMMddHHmmss') + '.dll')
    Copy-Item -LiteralPath $sourceDll -Destination $registeredDll -Force -ErrorAction Stop
    Write-Host "active session holds the old DLL; installed beside it as $registeredDll"
}
icacls $native /inheritance:e | Out-Null
icacls $native /grant 'NT AUTHORITY\LocalService:(OI)(CI)(RX)' /t | Out-Null
icacls $target /grant 'NT AUTHORITY\LocalService:(OI)(CI)(RX)' /t | Out-Null
& regsvr32.exe /s $registeredDll
if ($LASTEXITCODE -ne 0) { throw "regsvr32 failed with exit code $LASTEXITCODE" }
Write-Host "FLUXFORM virtual camera add-on installed. Controller: $(Join-Path $native 'FluxformVcamCtl.exe')"
Write-Host 'Enable the device in FLUXFORM Settings output page (FLUXFORM Camera device toggle).  The ctl binary remains proof tooling only.'

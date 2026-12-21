[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$log = Join-Path $env:ProgramData 'FLUXFORM\vcam\update.log'
function Log($m) { "$(Get-Date -Format o) $m" | Out-File -Append -Encoding utf8 $log }
'' | Out-File -Encoding utf8 $log
try {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'not elevated' }
    Log 'elevated: yes'
    $target = Join-Path $env:ProgramData 'FLUXFORM\vcam\native'
    $sourceDll = Join-Path $PSScriptRoot 'native\FluxformVcamSource\x64\Release\FluxformVcamSource.dll'
    $sourceCtl = Join-Path $PSScriptRoot 'native\FluxformVcamCtl\x64\Release\FluxformVcamCtl.exe'
    foreach ($svc in 'FrameServer', 'FrameServerMonitor') {
        $s = Get-Service -Name $svc -ErrorAction SilentlyContinue
        if ($s -and $s.Status -eq 'Running') {
            Log "stopping $svc"
            Stop-Service -Name $svc -Force -ErrorAction SilentlyContinue
        }
    }
    Start-Sleep -Milliseconds 800
    try {
        Copy-Item -LiteralPath $sourceDll, $sourceCtl -Destination $target -Force -ErrorAction Stop
        Log 'copy: direct ok'
    } catch {
        Log "copy direct failed: $($_.Exception.Message) -- trying rename swap"
        $old = Join-Path $target 'FluxformVcamSource.dll'
        $bak = Join-Path $target ('FluxformVcamSource.dll.old-' + [DateTimeOffset]::Now.ToUnixTimeSeconds())
        Rename-Item -LiteralPath $old -NewName (Split-Path -Leaf $bak) -ErrorAction Stop
        Copy-Item -LiteralPath $sourceDll, $sourceCtl -Destination $target -Force -ErrorAction Stop
        Remove-Item -LiteralPath $bak -Force -ErrorAction SilentlyContinue
        Log 'copy: rename-swap ok'
    }
    icacls $target /inheritance:e | Out-Null
    icacls $target /grant 'NT AUTHORITY\LocalService:(OI)(CI)(RX)' /t | Out-Null
    icacls (Join-Path $env:ProgramData 'FLUXFORM\vcam') /grant 'NT AUTHORITY\LocalService:(OI)(CI)(RX)' /t | Out-Null
    & regsvr32.exe /s (Join-Path $target 'FluxformVcamSource.dll')
    Log "regsvr32 rc=$LASTEXITCODE"
    foreach ($svc in 'FrameServerMonitor', 'FrameServer') {
        $s = Get-Service -Name $svc -ErrorAction SilentlyContinue
        if ($s -and $s.Status -ne 'Running') {
            Start-Service -Name $svc -ErrorAction SilentlyContinue
            Log "started $svc : $((Get-Service -Name $svc).Status)"
        }
    }
    $dll = Get-Item (Join-Path $target 'FluxformVcamSource.dll')
    Log "installed dll written: $($dll.LastWriteTime)"
    Log 'update complete'
} catch {
    Log "ERROR: $($_.Exception.Message)"
}

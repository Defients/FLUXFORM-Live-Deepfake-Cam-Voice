[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PortableTree,
    [Parameter(Mandatory = $true)][string]$WorkspaceRoot,
    [string]$Python = 'py',
    [string]$Mode = 'portable-check'
)
$ErrorActionPreference='Continue'
$env:PATH='C:\Windows\System32;C:\Windows'
Remove-Item Env:PYTHONPATH -ErrorAction SilentlyContinue
Remove-Item Env:PYTHONHOME -ErrorAction SilentlyContinue
if ($Python -eq 'py') {
    & py -3.12 -I -B (Join-Path $WorkspaceRoot 'tests\run_portable_probe.py') $PortableTree $Mode
} else {
    & $Python (Join-Path $WorkspaceRoot 'tests\run_portable_probe.py') $PortableTree $Mode
}
exit $LASTEXITCODE

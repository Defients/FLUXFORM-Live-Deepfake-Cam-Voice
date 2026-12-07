[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PortableTree,
    [Parameter(Mandatory = $true)][string]$WorkspaceRoot,
    [string]$Result = 'gui-validation.json'
)
$env:PATH='C:\Windows\System32;C:\Windows'
Remove-Item Env:PYTHONPATH -ErrorAction SilentlyContinue
Remove-Item Env:PYTHONHOME -ErrorAction SilentlyContinue
$root=$PortableTree
& (Join-Path $root 'FLUXFORM.exe') '--heartlink-test' `
  (Join-Path $root 'runtime\python.exe') `
  (Join-Path $root 'vendor\dot\src\dot') `
  (Join-Path $root 'vendor\fluxrefine\rc3') `
  (Join-Path $WorkspaceRoot 'tests\replay_worker.py') `
  (Join-Path $WorkspaceRoot 'tests\generated\art0.png') `
  (Join-Path $WorkspaceRoot 'tests\generated\art1.png') `
  $Result
exit $LASTEXITCODE

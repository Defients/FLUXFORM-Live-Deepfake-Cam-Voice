param([Parameter(Mandatory=$true)][string]$Candidate,[switch]$Voice)
$ErrorActionPreference='Stop'
$d=(Resolve-Path $Candidate).Path
$homeDir="$d\fixture"
if(!(Test-Path "$homeDir\download-cache") -or $homeDir -notlike '*\tests\generated\*\fixture'){throw 'Requires isolated fixture'}
$assembly=[Reflection.Assembly]::LoadFile("$d\installer\FLUXFORM.Acquisition.Console.exe")
$t=$assembly.GetType('Fluxform.Acquisition.AcquisitionEngine',$true)
$b=[Reflection.BindingFlags]'NonPublic,Instance'
$static=[Reflection.BindingFlags]'NonPublic,Static'
$engine=[Activator]::CreateInstance($t,[object[]]@($null))
$progress=New-Object 'System.Progress[string]'
$script:maintenanceLog=New-Object 'System.Collections.Generic.List[string]'
$logAction=[Action[string]]{ param($line) $script:maintenanceLog.Add($line) | Out-Null; [IO.File]::AppendAllText("$homeDir\engine-maintenance.log",$line+"`r`n") }
$engine.add_Log($logAction)
function Invoke-MaintenanceCase([string]$id,[string]$action){
 $script:maintenanceLog.Clear()
 $t.GetMethod("Maintain",$b).Invoke($engine,[object[]]@($homeDir,$id,$action,$progress.PSObject.BaseObject))
 if(Test-Path "$homeDir\component-pending.json"){throw 'journal remains'}
 $receipt=Get-Content "$homeDir\install-state.json" -Raw|ConvertFrom-Json
 if($receipt.($id+'_installed') -ne ($action -ne 'remove') -or $receipt.extension -ne 12){throw "receipt mismatch $id"}
 foreach($sentinel in $sentinels){if([IO.File]::ReadAllText("$homeDir\$sentinel") -ne 'safe'){throw "sentinel $sentinel"}}
 "PASS $id $action"
}
$sentinels=@('app\voxtrix\voices\test.pth','app\chronotrix\jobs\test.json','app\identities\test.json','app\vcam\keep.txt','sharing-runtime\private.txt')
foreach($s in $sentinels){[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName("$homeDir\$s"))|Out-Null; [IO.File]::WriteAllText("$homeDir\$s",'safe')}
$receipt=@{install_root=$homeDir;kind='fluxform-install-state';schema_version=1;layout='machine-portable-v1';components=@(@{id='core'});extension=12}
[IO.File]::WriteAllText("$homeDir\install-state.json",($receipt|ConvertTo-Json -Depth 6))
$files=[Collections.Generic.List[string]]::new()
$files.Add('app/vcam/keep.txt')
$files.Add('app/vcam/not-staged.txt')
$token=[Guid]::NewGuid().ToString('N')
$new="$homeDir\.component-$token\new\app\vcam"
[IO.Directory]::CreateDirectory($new)|Out-Null
[IO.File]::WriteAllText("$new\keep.txt",'changed')
$failed=$false
try{$t.GetMethod('CommitComponent',$b).Invoke($engine,[object[]]@($homeDir,$token,$files,$false))}
catch{$failed=$true; "Injected failure: "+$_.Exception.GetBaseException().Message}
if(!$failed -or [IO.File]::ReadAllText("$homeDir\app\vcam\keep.txt") -ne 'safe' -or (Test-Path "$homeDir\component-pending.json")){throw 'rollback failed'}
'PASS partial commit rollback'
$items=[ordered]@{sharing='sharing-runtime\FLUXFORM.Seeder.exe';vcam='app\vcam\native\FluxformVcamSource.dll';render='app\chronotrix\runtime\python.exe'}
if($Voice){$items.voice='app\voxtrix\host\voxtrix-host.exe'}
foreach($id in $items.Keys){
 $target="$homeDir\"+$items[$id]
 Invoke-MaintenanceCase $id install
 $hash=(Get-FileHash $target).Hash
 [IO.File]::WriteAllText($target,'damaged')
 Invoke-MaintenanceCase $id repair
 if((Get-FileHash $target).Hash -ne $hash){throw "repair $id"}
 if($id -eq 'voice'){
  if(-not ($script:maintenanceLog -match 'Extracted 1 changed VOXTRIX files')){throw 'voice repair did not select exactly the damaged file'}
  if($script:maintenanceLog -match 'Verifying cached FLUXFORM-VOXTRIX'){throw 'voice repair repeated whole-part cache verification'}
 }
 if($id -eq 'render'){
  foreach($script in 'worker','checksubjects','media','transform','restyle','subjects'){
    if(!(Test-Path "$homeDir\app\chronotrix\$script.py")){throw "Missing embedded worker $script"}
  }
  & $target -B -c "import av, numpy;print(av.__version__,numpy.__version__)";if($LASTEXITCODE){throw 'render imports'}}
 if($id -eq 'vcam' -and (Test-Path 'Registry::HKEY_CLASSES_ROOT\CLSID\{16fa6ed9-fbc6-4ded-81eb-93f6d1f71437}\InprocServer32')){
    try{Invoke-MaintenanceCase $id remove;throw 'camera removal should refuse'}catch{if($_.Exception.GetBaseException().Message -notmatch 'still registered'){throw}}
    'PASS refused to remove registered camera'
    continue
 }
 if($id -eq 'voice'){
  Move-Item "$homeDir\download-cache" "$homeDir\cache-hidden"
  try{Invoke-MaintenanceCase $id remove}finally{Move-Item "$homeDir\cache-hidden" "$homeDir\download-cache"}
 }else{Invoke-MaintenanceCase $id remove}
 if(Test-Path $target){throw "remove $id"}
 if($id -ne 'voice'){Invoke-MaintenanceCase $id install}
}
if($engine.BytesDownloaded -ne 0){throw 'unexpected network'}
'PASS no payload downloads'

param([Parameter(Mandatory=$true)][string]$Candidate)
$ErrorActionPreference="Stop"
$c=(Resolve-Path $Candidate).Path
$asm=[Reflection.Assembly]::LoadFile("$c\installer\FLUXFORM.Acquisition.Console.exe")
$engine=$asm.GetType("Fluxform.Acquisition.AcquisitionEngine",$true)
$opts=$asm.GetType("Fluxform.Acquisition.InstallOptions",$true)
$binding=[Reflection.BindingFlags]'NonPublic,Static'
for($i=0;$i -lt 16;$i++){
 $d=[IO.Path]::Combine($c,"plan-"+[Guid]::NewGuid().ToString("N"))
 $app=[IO.Path]::Combine($d,'app')
 [IO.Directory]::CreateDirectory("$app\chronotrix") | Out-Null
 $rows=@(@{id="core"})
 if($i -band 1){$rows+=@{id="vcam"}}
 if($i -band 2){$rows+=@{id="voice"}}
 if($i -band 4){[IO.File]::WriteAllText("$app\chronotrix\managed.version","py31210-av1610-np226")}
 $state=@{layout="machine-portable-v1";schema_version=1;kind="fluxform-install-state";install_root=$d;components=$rows;sharing_removed=!(($i -band 8) -eq 8)}
 [IO.File]::WriteAllText("$d\install-state.json",($state|ConvertTo-Json -Depth 5))
 $o=[Activator]::CreateInstance($opts)
 $o.InstallRoot=$d
 $engine.GetMethod("RestoreSelection",$binding).Invoke($null,@($o,$app))
 if(($o.VcamPolicy -eq 'on') -ne [bool]($i -band 1) -or ($o.VoicePolicy -eq 'on') -ne [bool]($i -band 2) -or ($o.RenderPolicy -eq 'on') -ne [bool]($i -band 4) -or $engine.GetMethod("SharingRemoved",$binding).Invoke($null,@($d)) -ne $state.sharing_removed){throw "Selection drift $i"}
 if($o.TorrentTransportPolicy -ne "" -or $o.SharingPolicy -ne ""){throw "Unexpected consent"}
}
"PASS 16 repair selection combinations, no implicit sharing"
foreach($bad in @("..\escaped","/outside","C:\alternate","file:stream","x/../y")){
 $refused=$false
 try{$engine.GetMethod("SafeDestination",$binding).Invoke($null,@($d,$bad))|Out-Null}catch{$refused=$_.Exception.GetBaseException() -is [IO.InvalidDataException]}
 if(!$refused){throw "Path accepted $bad"}
}
"PASS invalid archive paths"

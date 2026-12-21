param([Parameter(Mandatory=$true)][string]$Candidate,[Parameter(Mandatory=$true)][string]$Manifest)
$ErrorActionPreference='Stop'
$root=(Resolve-Path $Candidate).Path
$app=[Reflection.Assembly]::LoadFile("$root\app\FLUXFORM.exe")
$helper=[Reflection.Assembly]::LoadFile("$root\installer\sharing-runtime\FLUXFORM.Seeder.exe")
$b=[Reflection.BindingFlags]'NonPublic,Static'
$folder=[IO.Path]::Combine($root,'manifest-'+[Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($folder)|Out-Null
$path=[IO.Path]::Combine($folder,'acquisition-manifest.json')
Copy-Item -LiteralPath $Manifest -Destination $path
$layout=$app.GetType('Fluxform.ComponentLayout',$true)
$failure=$layout.GetMethod('SharingMetadataProblem',$b).Invoke($null,@($folder))
if($failure){throw $failure}
$parser=$helper.GetType('Fluxform.Seeder.Program+TorrentManifest',$true)
$meta=$parser.GetMethod('Load').Invoke($null,@($path))
if($meta.Components.Count -ne 3){throw 'Expected core, voice and vcam'}
$pins=$app.GetType('Fluxform.Portal',$true).GetMethod('InstalledPins',$b).Invoke($null,@())
foreach($name in $pins.Keys){
 $file=if($name.StartsWith('updater')){"$root\app\$name"}else{"$root\installer\sharing-runtime\$name"}
 if((Get-FileHash -LiteralPath $file).Hash -ne $pins[$name]){throw "Pin mismatch $name"}
}
'PASS metadata accepted by app and helper without starting either, all '+$pins.Count+' file pins matched'

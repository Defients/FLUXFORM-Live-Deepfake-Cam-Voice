param([Parameter(Mandatory=$true)][string]$Binary)
$ErrorActionPreference='Stop'
$a=[Reflection.Assembly]::LoadFile((Resolve-Path $Binary).Path)
$t=$a.GetType('Fluxform.Portal',$true)
$o=[Runtime.Serialization.FormatterServices]::GetUninitializedObject($t)
$b=[Reflection.BindingFlags]'NonPublic,Instance'
$d=Join-Path $env:TEMP ('Flux test Δ '+[guid]::NewGuid())
$app=Join-Path $d 'ApP'
[IO.Directory]::CreateDirectory($app) | Out-Null
[IO.Directory]::CreateDirectory("$d\sharing-runtime") | Out-Null
[IO.File]::WriteAllText("$d\install-state.json",(@{kind='fluxform-install-state';layout='machine-portable-v1';install_root=$d;schema_version=1}|ConvertTo-Json))
foreach($name in 'FLUXFORM.Seeder.exe','MonoTorrent.dll','MonoTorrent.Client.dll'){
 [IO.File]::WriteAllText("$d\sharing-runtime\$name",'fixture')
}
$bt=@{enabled=$true;components=@{core=@{torrent_base64='YWJj';torrent_sha256='ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad'}}}
$manifest=@{kind='fluxform-acquisition-manifest';schema_version=1;transports=@{bittorrent=$bt}}
[IO.File]::WriteAllText("$d\acquisition-manifest.json",($manifest|ConvertTo-Json -Depth 8))
foreach($p in "$app\",$app,"$app/"){
 $t.GetField('root',$b).SetValue($o,$p)
 $actual=$t.GetMethod('SharingInstallRoot',$b).Invoke($o,@())
 if($actual -ne $d){throw "Expected $d got $actual for $p"}
 if(!$t.GetMethod('SharingAvailable',$b).Invoke($o,@())){throw 'fixture helper not detected'}
 if(!$t.GetMethod('DetectInstalledLayout',$b).Invoke($o,[object[]]@($null))){throw 'updater and sharing disagree'}
 $settings=$t.GetMethod('SharingSettingsPath',$b).Invoke($o,@())
 if($settings.StartsWith($d) -or (Test-Path $settings)){throw 'sharing settings scope or read mutation'}

}
if(Test-Path "$app\app"){throw 'nested state created'}
$bt.enabled=$false
[IO.File]::WriteAllText("$d\acquisition-manifest.json",($manifest|ConvertTo-Json -Depth 8))
if($t.GetMethod('SharingProblem',$b).Invoke($o,@()) -notlike '*HTTP-only*'){throw 'HTTP-only release not identified'}
$bt.enabled=$true
$bt.components.core.torrent_base64='eHl6'
[IO.File]::WriteAllText("$d\acquisition-manifest.json",($manifest|ConvertTo-Json -Depth 8))
if($t.GetMethod('SharingAvailable',$b).Invoke($o,@())){throw 'bad metadata accepted'}
'PASS disabled and damaged peer metadata'
Rename-Item "$d\install-state.json" 'old.json'
if($t.GetMethod('SharingInstallRoot',$b).Invoke($o,@()) -eq $d){throw 'unmanaged parent'}
'PASS resolver'
$layout=$a.GetType('Fluxform.ComponentLayout',$true)
$managed=$layout.GetMethod('Managed',[Reflection.BindingFlags]'NonPublic,Static')
$path=Join-Path $d 'install-state.json'
$original=Get-Content "$d\old.json" -Raw | ConvertFrom-Json
foreach($bad in '{','[]','null','{}',('x' * 1048577)){
 [IO.File]::WriteAllText($path,$bad)
 if($null -ne $managed.Invoke($null,@("$app"))){throw 'invalid receipt trusted'}
}
foreach($field in 'install_root','layout','kind','schema_version'){
 $copy=Get-Content "$d\old.json" -Raw|ConvertFrom-Json
 $copy.$field=if($field -eq 'schema_version'){2}else{$env:TEMP}
 [IO.File]::WriteAllText($path,($copy|ConvertTo-Json))
 if($null -ne $managed.Invoke($null,@("$app"))){throw "wrong $field trusted"}
}
foreach($p in [IO.Path]::GetPathRoot($d),$d,"$d\dev\app"){
 if($null -ne $managed.Invoke($null,@("$p"))){throw "unmanaged path trusted: $p"}
}
$other=Join-Path $d ("Second copy "+[char]0x03A9)
[IO.Directory]::CreateDirectory("$other\app")|Out-Null
$original.install_root=$other
$original.layout='per-user-portable-v1'
[IO.File]::WriteAllText("$other\install-state.json",($original|ConvertTo-Json))
$before=Get-ChildItem $other -Recurse|ForEach-Object FullName
if($managed.Invoke($null,@("$other\app\")) -ne $other){throw 'second install misidentified'}
if($layout.GetMethod('IsServiceRoot',[Reflection.BindingFlags]'NonPublic,Static').Invoke($null,@("$other"))){throw 'custom root granted elevation'}
if(Compare-Object $before (Get-ChildItem $other -Recurse|ForEach-Object FullName)){throw 'resolver wrote files'}
'PASS malformed, oversized, stale, root, Unicode and side-by-side layouts'

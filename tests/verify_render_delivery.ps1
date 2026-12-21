param([Parameter(Mandatory=$true)][string]$App,[Parameter(Mandatory=$true)][string]$Scratch)
$ErrorActionPreference='Stop'
if(Test-Path $Scratch){throw 'Use a fresh test folder'}
$cache=New-Item -ItemType Directory -Path "$Scratch/cache"
$type=[Reflection.Assembly]::LoadFrom((Resolve-Path $App).Path).GetType('RenderDelivery',$true)
$stage=$type.GetMethod('Stage',[Reflection.BindingFlags]'NonPublic,Static')
$pin=$type.GetField('Pins',[Reflection.BindingFlags]'NonPublic,Static').GetValue($null)[0]
$part=Join-Path $cache "$pin.part"
[IO.File]::WriteAllBytes($part,(New-Object byte[] 11133606))
function Invoke-RenderStage([string]$folder){
    $stage.Invoke($null,@($folder,$cache.FullName,[Action[string]]{param($m) Write-Host $m},[Action]{}))
}
try {Invoke-RenderStage "$Scratch/bad"; throw 'Corrupted file was accepted'}
catch {if($_.Exception.GetBaseException().Message -notlike '*verification failed*'){throw}}
if((Get-Item $part).Length -ne 0){throw 'Bad cache not reset'}
Invoke-RenderStage "$Scratch/first"
$stream=[IO.File]::OpenWrite($part)
try {$stream.SetLength(32768)} finally {$stream.Dispose()}
Invoke-RenderStage "$Scratch/retry"
foreach($dir in 'first','retry'){
    $r="$Scratch/$dir"
    $info=& "$r/runtime/python.exe" -I -B "$r/worker.py" hello | ConvertFrom-Json
    if($LASTEXITCODE -or $info.protocol -ne 1 -or $info.runtime.pyav -ne '16.1.0' -or $info.runtime.numpy -ne '2.2.6'){throw 'Runtime incompatible'}
}
Write-Host 'Render runtime delivery passed'

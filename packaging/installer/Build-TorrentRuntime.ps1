param(
  [string]$OutDir = "dist\installer\sharing-runtime",
  [string]$ToolDir = "dist\build-tools\torrent-runtime"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not (Test-Path $root)) { $root = (Get-Location).Path }
Set-Location $root
$outDir = if ([IO.Path]::IsPathRooted($OutDir)) { $OutDir } else { Join-Path $root $OutDir }
$toolDir = if ([IO.Path]::IsPathRooted($ToolDir)) { $ToolDir } else { Join-Path $root $ToolDir }
New-Item -ItemType Directory -Force -Path $outDir,$toolDir | Out-Null

$packages = @(
  @{ id="monotorrent"; version="3.0.2"; sha256="4765c03424515407b598ecdc7165784a8f39910603536a5649639fadb5c08a0c" },
  @{ id="reusabletasks"; version="4.0.0"; sha256="f19eb041a3d0317645aaf4a2f562f98dd98b1e89672d0c199a61b4f8e5323dea" },
  @{ id="standardsocketshttphandler"; version="2.2.0.4"; sha256="b6415ba3af289f98443a41ce79a8a16a96566be48c72e074e6f3e043ecc893f9" },
  @{ id="system.memory"; version="4.5.1"; sha256="ec9850352bc4e898a0335aa69a1cce5f736267a7a4f36478c2140d6fe1690738" },
  @{ id="system.buffers"; version="4.4.0"; sha256="293c408586b0146d95e555f58f0de9cf1dc8ad05d1827d53b2f8233e0c406ea0" },
  @{ id="system.numerics.vectors"; version="4.4.0"; sha256="6ae5d02b67e52ff2699c1feb11c01c526e2f60c09830432258e0809486aabb65" },
  @{ id="system.runtime.compilerservices.unsafe"; version="4.5.0"; sha256="83d8c8750b57480858f9ecd0b583601c4528411dc7cf39c7b3724ccc3f5b8a9e" },
  @{ id="microsoft.net.compilers.toolset"; version="4.9.2"; sha256="97c63db1e2b6b52fb59b086d45709a8af6a99a9b21cd454a29d6bc6f8925deeb" },
  @{ id="microsoft.netframework.referenceassemblies.net472"; version="1.0.3"; sha256="ffa0a5570a39f911399164d0581ffddef99b5e3dfbaa5f220e5ce22969bcf57c" }
)
function Get-PinnedPackage($pkg) {
  $nupkg = Join-Path $toolDir ($pkg.id + "." + $pkg.version + ".nupkg")
  if (-not (Test-Path $nupkg)) {
    $url = "https://api.nuget.org/v3-flatcontainer/$($pkg.id)/$($pkg.version)/$($pkg.id).$($pkg.version).nupkg"
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $nupkg
  }
  $actual = (Get-FileHash -Algorithm SHA256 $nupkg).Hash.ToLowerInvariant()
  if ($actual -ne $pkg.sha256) { throw "pinned package hash mismatch for $($pkg.id): $actual" }
  $extract = Join-Path $toolDir ($pkg.id + "-" + $pkg.version)
  if (-not (Test-Path $extract)) {
    $zip = $nupkg + ".zip"
    Copy-Item $nupkg $zip -Force
    Expand-Archive -LiteralPath $zip -DestinationPath $extract -Force
    Remove-Item $zip -Force
  }
  return $extract
}
$extracts = @{}
foreach ($pkg in $packages) { $extracts[$pkg.id] = Get-PinnedPackage $pkg }

function Copy-LibDlls($packageDir, $preferred) {
  $copied = @()
  foreach ($tfm in $preferred) {
    $dir = Join-Path $packageDir ("lib\" + $tfm)
    if (Test-Path $dir) {
      foreach ($dll in Get-ChildItem $dir -Filter *.dll) {
        Copy-Item $dll.FullName (Join-Path $outDir $dll.Name) -Force
        $copied += $dll.Name
      }
      break
    }
  }
  if (-not $copied) { throw "no compatible managed assemblies found in $packageDir" }
  return $copied
}
Get-ChildItem $outDir -Force | Remove-Item -Recurse -Force
Copy-LibDlls $extracts["monotorrent"] @("net472","netstandard2.0") | Out-Null
Copy-LibDlls $extracts["reusabletasks"] @("net472","netstandard2.0","netstandard1.3") | Out-Null
Copy-LibDlls $extracts["standardsocketshttphandler"] @("net472","netstandard2.0","netstandard1.3") | Out-Null
Copy-LibDlls $extracts["system.memory"] @("net472","netstandard2.0","netstandard1.1") | Out-Null
Copy-LibDlls $extracts["system.buffers"] @("net472","netstandard2.0","netstandard1.1") | Out-Null
Copy-LibDlls $extracts["system.numerics.vectors"] @("net472","netstandard2.0","netstandard1.0") | Out-Null
Copy-LibDlls $extracts["system.runtime.compilerservices.unsafe"] @("net472","netstandard2.0","netstandard1.0") | Out-Null

$licenseDir = Join-Path $outDir "licenses"
New-Item -ItemType Directory -Force -Path $licenseDir | Out-Null
foreach ($pair in $extracts.GetEnumerator()) {
  foreach ($file in Get-ChildItem $pair.Value -File | Where-Object { $_.Name -match '^(licen[cs]e|notice)' }) {
    Copy-Item $file.FullName (Join-Path $licenseDir ($pair.Key + "-" + $file.Name)) -Force
  }
}

$csc = Join-Path $extracts["microsoft.net.compilers.toolset"] "tasks\net472\csc.exe"
$refs = Join-Path $extracts["microsoft.netframework.referenceassemblies.net472"] "build\.NETFramework\v4.7.2"
if (-not (Test-Path $csc)) { throw "portable compiler missing: $csc" }
if (-not (Test-Path $refs)) { throw "net472 reference assemblies missing: $refs" }
$references = @("mscorlib.dll","System.dll","System.Core.dll","System.Net.Http.dll","System.Web.Extensions.dll","System.Xml.dll","netstandard.dll")
$refArgs = @()
foreach ($reference in $references) {
  $path = Join-Path $refs $reference
  if (-not (Test-Path $path)) { $path = Join-Path (Join-Path $refs "Facades") $reference }
  if (Test-Path $path) { $refArgs += "/reference:$path" }
}
foreach ($dll in Get-ChildItem $outDir -Filter *.dll) { $refArgs += "/reference:$($dll.FullName)" }
$outExe = Join-Path $outDir "FLUXFORM.Seeder.exe"
$source = Join-Path $root "packaging\installer\Seeder.cs"
& $csc /nologo /deterministic /target:exe /platform:anycpu /optimize+ /nostdlib /out:$outExe @refArgs $source (Join-Path $root 'src\ComponentLayout.cs')
if ($LASTEXITCODE -ne 0) { throw "FLUXFORM.Seeder compilation failed" }
& $outExe --help | Out-Null
if ($LASTEXITCODE -ne 0) { throw "FLUXFORM.Seeder smoke test failed" }
$files = Get-ChildItem $outDir -Recurse -File | Sort-Object FullName
$result = [ordered]@{ output=$outDir; exe=(Get-FileHash -Algorithm SHA256 $outExe).Hash.ToLowerInvariant(); file_count=$files.Count; bytes=($files | Measure-Object Length -Sum).Sum }
$result | ConvertTo-Json -Compress

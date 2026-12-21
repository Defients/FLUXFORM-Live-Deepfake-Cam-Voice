[CmdletBinding()]
param([string]$Destination = '')
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
if ([string]::IsNullOrWhiteSpace($Destination)) { $Destination = Join-Path $root 'dist\installer\initiatrix-assets' }
$Destination = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Recurse -Force }
[IO.Directory]::CreateDirectory($Destination) | Out-Null
Add-Type -AssemblyName System.Drawing

function Save-CropJpeg([string]$Source, [string]$Output, [int]$Width, [int]$Height, [int]$Quality = 84) {
    if (-not (Test-Path -LiteralPath $Source)) { throw "Missing INITIATRIX source asset: $Source" }
    $img = [System.Drawing.Image]::FromFile($Source)
    try {
        $scale = [Math]::Max($Width / $img.Width, $Height / $img.Height)
        $sw = [int][Math]::Ceiling($img.Width * $scale); $sh = [int][Math]::Ceiling($img.Height * $scale)
        $bmp = New-Object System.Drawing.Bitmap $Width, $Height
        try {
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            try {
                $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
                $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
                $g.Clear([System.Drawing.Color]::FromArgb(12,12,18))
                $x = [int](($Width - $sw) / 2); $y = [int](($Height - $sh) / 2)
                $g.DrawImage($img, $x, $y, $sw, $sh)
            } finally { $g.Dispose() }
            $codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' } | Select-Object -First 1
            $ep = New-Object System.Drawing.Imaging.EncoderParameters 1
            $ep.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), ([long]$Quality)
            $bmp.Save($Output, $codec, $ep)
        } finally { $bmp.Dispose() }
    } finally { $img.Dispose() }
}

function Save-CropRectJpeg([string]$Source, [string]$Output, [int]$X, [int]$Y, [int]$CropWidth, [int]$CropHeight, [int]$Width, [int]$Height, [int]$Quality = 84) {
    if (-not (Test-Path -LiteralPath $Source)) { throw "Missing INITIATRIX source asset: $Source" }
    $img = [System.Drawing.Image]::FromFile($Source)
    try {
        if ($X -lt 0 -or $Y -lt 0 -or $CropWidth -lt 1 -or $CropHeight -lt 1 -or $X + $CropWidth -gt $img.Width -or $Y + $CropHeight -gt $img.Height) {
            throw "Crop rectangle ${X},${Y},${CropWidth}x${CropHeight} is outside $Source ($($img.Width)x$($img.Height))"
        }
        $bmp = New-Object System.Drawing.Bitmap $Width, $Height
        try {
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            try {
                $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
                $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
                $g.Clear([System.Drawing.Color]::FromArgb(12,12,18))
                $dest = New-Object System.Drawing.Rectangle 0,0,$Width,$Height
                $g.DrawImage($img, $dest, $X, $Y, $CropWidth, $CropHeight, [System.Drawing.GraphicsUnit]::Pixel)
            } finally { $g.Dispose() }
            $codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' } | Select-Object -First 1
            $ep = New-Object System.Drawing.Imaging.EncoderParameters 1
            $ep.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), ([long]$Quality)
            $bmp.Save($Output, $codec, $ep)
        } finally { $bmp.Dispose() }
    } finally { $img.Dispose() }
}

function Save-ContainPng([string]$Source, [string]$Output, [int]$Width, [int]$Height) {
    if (-not (Test-Path -LiteralPath $Source)) { throw "Missing INITIATRIX source asset: $Source" }
    $img = [System.Drawing.Image]::FromFile($Source)
    try {
        $scale = [Math]::Min($Width / $img.Width, $Height / $img.Height)
        $sw = [Math]::Max(1, [int][Math]::Round($img.Width * $scale)); $sh = [Math]::Max(1, [int][Math]::Round($img.Height * $scale))
        $bmp = New-Object System.Drawing.Bitmap $Width, $Height
        try {
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            try {
                $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
                $g.Clear([System.Drawing.Color]::Transparent)
                $g.DrawImage($img, [int](($Width - $sw) / 2), [int](($Height - $sh) / 2), $sw, $sh)
            } finally { $g.Dispose() }
            $bmp.Save($Output, [System.Drawing.Imaging.ImageFormat]::Png)
        } finally { $bmp.Dispose() }
    } finally { $img.Dispose() }
}

function Save-InstallerIcon([string]$Source, [string]$Output) {
    if (-not (Test-Path -LiteralPath $Source)) { throw "Missing installer icon source asset: $Source" }
    $img = [System.Drawing.Image]::FromFile($Source)
    try {
        $frames = @()
        foreach ($size in @(16, 24, 32, 48, 64, 128, 256)) {
            $bmp = New-Object System.Drawing.Bitmap $size, $size
            try {
                $g = [System.Drawing.Graphics]::FromImage($bmp)
                try {
                    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
                    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
                    $g.Clear([System.Drawing.Color]::Transparent)
                    $side = [Math]::Min($img.Width, $img.Height)
                    $sx = [int](($img.Width - $side) / 2); $sy = [int](($img.Height - $side) / 2)
                    $dest = New-Object System.Drawing.Rectangle 0,0,$size,$size
                    $g.DrawImage($img, $dest, $sx, $sy, $side, $side, [System.Drawing.GraphicsUnit]::Pixel)
                } finally { $g.Dispose() }
                $png = New-Object System.IO.MemoryStream
                try {
                    $bmp.Save($png, [System.Drawing.Imaging.ImageFormat]::Png)
                    $frames += ,([pscustomobject]@{ Size=$size; Data=$png.ToArray() })
                } finally { $png.Dispose() }
            } finally { $bmp.Dispose() }
        }

        $stream = New-Object System.IO.MemoryStream
        $writer = New-Object System.IO.BinaryWriter($stream)
        try {
            $writer.Write([UInt16]0); $writer.Write([UInt16]1); $writer.Write([UInt16]$frames.Count)
            $offset = 6 + (16 * $frames.Count)
            foreach ($frame in $frames) {
                $dimension = if ($frame.Size -ge 256) { [byte]0 } else { [byte]$frame.Size }
                $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
                $writer.Write([byte]0); $writer.Write([byte]0)
                $writer.Write([UInt16]1); $writer.Write([UInt16]32)
                $writer.Write([UInt32]$frame.Data.Length); $writer.Write([UInt32]$offset)
                $offset += $frame.Data.Length
            }
            foreach ($frame in $frames) { $writer.Write($frame.Data) }
            $writer.Flush()
            [System.IO.File]::WriteAllBytes($Output, $stream.ToArray())
        } finally {
            $writer.Dispose(); $stream.Dispose()
        }
    } finally { $img.Dispose() }
}

$items = @()
function Add-Item([string]$Name, [string]$Source, [string]$Output, [string]$Kind) {
    $file = Get-Item -LiteralPath $Output
    $hash = (Get-FileHash -LiteralPath $Output -Algorithm SHA256).Hash.ToLowerInvariant()
    $script:items += [pscustomobject]@{ name=$Name; source=[IO.Path]::GetFullPath($Source); output=$file.Name; bytes=$file.Length; sha256=$hash; kind=$Kind }
}

$brandSrc = Join-Path $root 'ff-icon.png'
$heroSrc = Join-Path $root 'ff-icon_bg.png'
$installIconSrc = Join-Path $root 'ff-install.jpg'
if (-not (Test-Path -LiteralPath $installIconSrc)) { $installIconSrc = Join-Path $root 'ff-install.jpeg' }
Save-InstallerIcon $installIconSrc (Join-Path $Destination 'installer-icon.ico')
Add-Item 'installer-icon' $installIconSrc (Join-Path $Destination 'installer-icon.ico') 'installer-taskbar-icon'
Save-ContainPng $brandSrc (Join-Path $Destination 'brand.png') 320 320
Add-Item 'brand' $brandSrc (Join-Path $Destination 'brand.png') 'brand'
Save-CropJpeg $heroSrc (Join-Path $Destination 'hero.jpg') 960 620 86
Add-Item 'hero' $heroSrc (Join-Path $Destination 'hero.jpg') 'atmospheric-brand-art'

$shots = @(
    @('identities','docs\screenshots\rc1-identities.png',0,25,1440,810),
    @('refinement','docs\screenshots\rc1-refinement.png',0,25,1440,810),
    @('makeup','docs\screenshots\makeup-cosmetrix.png',720,55,880,495),
    @('lighting','docs\screenshots\hybratrix-lighting.png',720,55,880,495),
    @('voice','docs\screenshots\rc1-voice.png',0,25,1440,810),
    @('output','docs\screenshots\rc1-output.png',0,25,1440,810),
    @('render','docs\screenshots\rc1-render.png',0,25,1440,810),
    @('studio','docs\screenshots\rc1-studio.png',0,25,1440,810)
)
foreach ($shot in $shots) {
    $src = Join-Path $root $shot[1]
    $out = Join-Path $Destination ($shot[0] + '.jpg')
    Save-CropRectJpeg $src $out $shot[2] $shot[3] $shot[4] $shot[5] 880 495 84
    Add-Item $shot[0] $src $out 'genuine-application-capture-cropped'
}
$genesisSrc = Join-Path $root 'src\Resources\genesis\GENESIS-VESPER.png'
if (-not (Test-Path -LiteralPath $genesisSrc)) { $genesisSrc = Join-Path $root 'src\Resources\genesis\GENESIS-AEON.png' }
Save-CropJpeg $genesisSrc (Join-Path $Destination 'genesis.jpg') 540 675 86
Add-Item 'genesis' $genesisSrc (Join-Path $Destination 'genesis.jpg') 'GENESIS-portrait'

Copy-Item -LiteralPath (Join-Path $root 'src\Resources\creature.ttf') -Destination (Join-Path $Destination 'creature.ttf') -Force
Add-Item 'creature-font' (Join-Path $root 'src\Resources\creature.ttf') (Join-Path $Destination 'creature.ttf') 'font'
Copy-Item -LiteralPath (Join-Path $root 'src\Resources\Prototype.txt') -Destination (Join-Path $Destination 'Prototype.txt') -Force
Add-Item 'creature-font-license' (Join-Path $root 'src\Resources\Prototype.txt') (Join-Path $Destination 'Prototype.txt') 'license'

$manifest = [pscustomobject]@{ schema='fluxform-initiatrix-assets-v1'; generatedUtc=[DateTime]::UtcNow.ToString('o'); assets=$items }
($manifest | ConvertTo-Json -Depth 5) | Set-Content -LiteralPath (Join-Path $Destination 'asset-manifest.json') -Encoding UTF8
[pscustomobject]@{ Destination=$Destination; Assets=$items.Count; Bytes=($items | Measure-Object -Property bytes -Sum).Sum }

# Builds the Google Play listing images in build/store-art from the raw 1920x1080 shots that the
# UI capture build takes with -storeart (build/uicapture/storeart), in the game's motorsport style:
# graphite, racing red, Chakra Petch.
#   1. Unity -executeMethod ARCoinDriveRelease.BuildUiCapture -buildTarget Win64
#   2. build/uicapture/ARCoinDrive.exe -storeart        (full screen for about a minute)
#   3. powershell -ExecutionPolicy Bypass -File tools/BrandingCompose.ps1   (new logo and icon first)
#   4. powershell -ExecutionPolicy Bypass -File tools/StoreArtCompose.ps1
Add-Type -AssemblyName System.Drawing
$proj = Split-Path -Parent $PSScriptRoot
$raw  = "$proj\build\uicapture\storeart"
$out  = "$proj\build\store-art"
New-Item -ItemType Directory -Force $out | Out-Null
Get-ChildItem $out -File | Remove-Item

$fonts = New-Object Drawing.Text.PrivateFontCollection
$fonts.AddFontFile("$proj\Assets\Resources\Fonts\ChakraPetch-Bold.ttf")
$bold = $fonts.Families[0]

$jpeg = [Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | ? MimeType -eq 'image/jpeg'
$quality = New-Object Drawing.Imaging.EncoderParameters 1
$quality.Param[0] = New-Object Drawing.Imaging.EncoderParameter ([Drawing.Imaging.Encoder]::Quality), 93L

$white = [Drawing.Color]::White
$red   = [Drawing.Color]::FromArgb(255, 237, 43, 36)     # UiKit.AccentColor
$grey  = [Drawing.Color]::FromArgb(255, 196, 200, 206)

function New-Canvas($w, $h) {
    $b = New-Object Drawing.Bitmap $w, $h, ([Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g = [Drawing.Graphics]::FromImage($b)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    $g.TextRenderingHint = 'AntiAliasGridFit'
    return $b, $g
}

# One line of text, left aligned, shrunk to fit, slanted like the in-game titles.
function Draw-Text($g, $text, $size, $color, $x, $y, $maxWidth, $skew) {
    $probe = New-Object Drawing.Font $bold, $size, ([Drawing.FontStyle]::Bold), ([Drawing.GraphicsUnit]::Pixel)
    $measured = $g.MeasureString($text, $probe, 100000, [Drawing.StringFormat]::GenericTypographic).Width
    if ($measured -gt $maxWidth) { $size = $size * $maxWidth / $measured }
    $path = New-Object Drawing.Drawing2D.GraphicsPath
    $path.AddString($text, $bold, [int][Drawing.FontStyle]::Bold, $size, (New-Object Drawing.PointF $x, $y), [Drawing.StringFormat]::GenericTypographic)
    if ($skew) {
        $m = New-Object Drawing.Drawing2D.Matrix 1, 0, (-0.2), 1, (0.2 * ($y + $size / 2)), 0
        $path.Transform($m)
    }
    $shadow = $path.Clone(); $m = New-Object Drawing.Drawing2D.Matrix; $m.Translate(0, $size * .06); $shadow.Transform($m)
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(150, 0, 0, 0))), $shadow)
    $g.FillPath((New-Object Drawing.SolidBrush $color), $path)
    return $path.GetBounds()
}

# Graphite like the menu: a vertical gradient, faint carbon twill and two livery slashes on the right.
function Fill-Background($g, $w, $h) {
    $rect = New-Object Drawing.Rectangle 0, 0, $w, $h
    $brush = New-Object Drawing.Drawing2D.LinearGradientBrush $rect, ([Drawing.Color]::FromArgb(255, 34, 37, 42)), ([Drawing.Color]::FromArgb(255, 12, 13, 15)), 90
    $g.FillRectangle($brush, $rect)
    $twill = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(9, 255, 255, 255))
    $cell = 10
    for ($y = 0; $y -lt $h; $y += $cell) {
        for ($x = (($y / $cell) % 2) * $cell; $x -lt $w; $x += $cell * 2) { $g.FillRectangle($twill, $x, $y, $cell, $cell) }
    }
    foreach ($s in @(@(0.80, 0.045, 150), @(0.87, 0.02, 60))) {
        $x0 = $w * $s[0]; $sw = $w * $s[1]
        $pts = @((New-Object Drawing.PointF ($x0 + $h * 0.35), 0), (New-Object Drawing.PointF ($x0 + $h * 0.35 + $sw), 0),
                 (New-Object Drawing.PointF ($x0 + $sw), $h), (New-Object Drawing.PointF $x0, $h))
        $g.FillPolygon((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb($s[2], $red))), $pts)
    }
}

function Draw-Framed($g, $img, $x, $y, $w, $h) {
    $g.FillRectangle((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(130, 0, 0, 0))), $x + 10, $y + 14, $w, $h)
    $g.DrawImage($img, $x, $y, $w, $h)
    $g.DrawRectangle((New-Object Drawing.Pen ([Drawing.Color]::FromArgb(60, 255, 255, 255)), 2), $x, $y, $w, $h)
    # Racing-red bar along the bottom edge, like the selected tab in the game.
    $g.FillRectangle((New-Object Drawing.SolidBrush $red), $x, $y + $h, $w * 0.32, 8)
}

$shots = @(
    @('forest-chase',   'REAL CIRCUITS',           'One-minute laps against three rivals at Pine Valley'),
    @('forest-cockpit', 'DRIVE FROM THE COCKPIT',  'Behind the car, cockpit or TV cameras around the track'),
    @('desert-chase',   'BRAKE LATE, CORNER FAST', 'Grass and gravel slow you down: stay on the asphalt'),
    @('coast-tv',       'THREE VENUES',            'Pine Valley, Red Mesa and the Bayside waterfront'),
    @('coast-battle',   'CAR BATTLES',             'Ram rivals out of a shrinking ring'),
    @('garage',         'EIGHT REALISTIC CARS',    'From a hot hatch to a Le Mans prototype: tune and paint'),
    @('circuits',       '13 TRACKS FOR YOUR FLOOR','AR on ARCore phones: the track is sized to your room'),
    @('menu',           'PLAY WITH FRIENDS',       'Up to 4 players on the same Wi-Fi')
)
$n = 1
foreach ($s in $shots) {
    $src = [Drawing.Image]::FromFile("$raw\art-$($s[0]).png")
    $b, $g = New-Canvas 1920 1080
    Fill-Background $g 1920 1080
    $title = Draw-Text $g $s[1] 86 $white 150 34 1300 $true
    $g.FillRectangle((New-Object Drawing.SolidBrush $red), 150, 142, 84, 8)
    Draw-Text $g $s[2] 40 $grey 252 128 1350 $false | Out-Null
    # 16:9 game frame under the captions.
    Draw-Framed $g $src 260 206 1400 788
    $b.Save(("$out\screenshot-{0}.jpg" -f $n), $jpeg, $quality)
    $g.Dispose(); $b.Dispose(); $src.Dispose(); $n++
}

# Feature graphic 1024x500: the Red Mesa shot without the HUD, a graphite fade on the left, the wordmark.
$src = [Drawing.Image]::FromFile("$raw\art-desert-clean.png"); $b, $g = New-Canvas 1024 500
$g.DrawImage($src, (New-Object Drawing.Rectangle 0, 0, 1024, 500), (New-Object Drawing.Rectangle 0, 71, 1920, 938), [Drawing.GraphicsUnit]::Pixel)
# One brush for the whole fade: solid behind the logo, clear by x = 720 (two brushes leave a seam).
$rect = New-Object Drawing.Rectangle -2, 0, 722, 500
$brush = New-Object Drawing.Drawing2D.LinearGradientBrush $rect, ([Drawing.Color]::Black), ([Drawing.Color]::Black), 0
$blend = New-Object Drawing.Drawing2D.ColorBlend 3
$blend.Colors = @([Drawing.Color]::FromArgb(225, 14, 15, 17), [Drawing.Color]::FromArgb(225, 14, 15, 17), [Drawing.Color]::FromArgb(0, 14, 15, 17))
$blend.Positions = @(0.0, 0.42, 1.0)
$brush.InterpolationColors = $blend
$g.FillRectangle($brush, 0, 0, 719, 500)
$logo = [Drawing.Image]::FromFile("$proj\Assets\Resources\ARCoinDriveLogo.png")
$g.DrawImage($logo, 0, 70, 480, [int](480 * $logo.Height / $logo.Width))
Draw-Text $g 'Real cars. Real circuits. Your floor.' 28 $white 52 352 400 $false | Out-Null
$b.Save("$out\feature-graphic-1024x500.jpg", $jpeg, $quality)
$g.Dispose(); $b.Dispose(); $src.Dispose(); $logo.Dispose()

# App icon 512x512, 32-bit PNG.
$src = [Drawing.Image]::FromFile("$proj\Assets\Branding\AppIcon.png")
$b = New-Object Drawing.Bitmap 512, 512, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [Drawing.Graphics]::FromImage($b); $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
$g.DrawImage($src, 0, 0, 512, 512); $b.Save("$out\icon-512.png", [Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $b.Dispose(); $src.Dispose()

Get-ChildItem $out -File | % { "{0}  {1} KB" -f $_.Name, [math]::Round($_.Length / 1KB) }

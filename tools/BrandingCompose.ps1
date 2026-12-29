# App icon and splash logo in the game's motorsport style (graphite, racing red, Chakra Petch).
#
#   1. Build the UI capture exe and run it with -branding: build/uicapture/branding/icon-hero.png
#      (the Vortex S and a gold coin, rendered in the game, transparent background).
#   2. powershell -ExecutionPolicy Bypass -File tools/BrandingCompose.ps1
#   3. In Unity: Tools > AR Coin Drive > Apply Branding (or -executeMethod ARCoinDriveBranding.Apply).
#
# Writes Assets/Branding/AppIcon.png, AppIconBackground.png, AppIconForeground.png (adaptive icon,
# art inside the 66 % safe zone) and Assets/Resources/ARCoinDriveLogo.png (splash wordmark).

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$proj = Split-Path -Parent $PSScriptRoot
$hero = "$proj\build\uicapture\branding\icon-hero.png"
if (-not (Test-Path $hero)) { throw "Missing ${hero}: run the capture exe with -branding first." }

$fonts = New-Object Drawing.Text.PrivateFontCollection
$fonts.AddFontFile("$proj\Assets\Resources\Fonts\ChakraPetch-Bold.ttf")
$family = $fonts.Families[0]

$red = [Drawing.Color]::FromArgb(255, 237, 43, 36)     # UiKit.AccentColor (0.93, 0.17, 0.14)
$white = [Drawing.Color]::White

function New-Canvas([int]$w, [int]$h) {
    $b = New-Object Drawing.Bitmap $w, $h, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'; $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
    $g.TextRenderingHint = 'AntiAliasGridFit'
    return $b, $g
}

# Italic slant like the in-game wordmark (UiKit.BeginSkew 0.20): the top leans right about pivotY.
function Set-Skew($g, [float]$pivotY, [float]$amount) {
    $g.Transform = New-Object Drawing.Drawing2D.Matrix 1, 0, (-$amount), 1, ($amount * $pivotY), 0
}

function Text-Path([string]$text, [float]$size, [float]$x, [float]$y) {
    $path = New-Object Drawing.Drawing2D.GraphicsPath
    $path.AddString($text, $family, [int][Drawing.FontStyle]::Bold, $size, (New-Object Drawing.PointF $x, $y), [Drawing.StringFormat]::GenericTypographic)
    return $path
}

# Graphite studio backdrop: vertical gradient, a soft light from the top, carbon twill, livery slashes.
function Draw-Backdrop($g, [int]$size, [float]$inset) {
    $rect = New-Object Drawing.Rectangle 0, 0, $size, $size
    $grad = New-Object Drawing.Drawing2D.LinearGradientBrush $rect, ([Drawing.Color]::FromArgb(255, 44, 48, 54)), ([Drawing.Color]::FromArgb(255, 13, 14, 16)), 90
    $g.FillRectangle($grad, $rect)
    $glow = New-Object Drawing.Drawing2D.GraphicsPath
    $glow.AddEllipse([int](-$size * 0.25), [int](-$size * 0.55), [int]($size * 1.5), [int]($size * 1.1))
    $pgb = New-Object Drawing.Drawing2D.PathGradientBrush $glow
    $pgb.CenterColor = [Drawing.Color]::FromArgb(70, 255, 255, 255)
    $pgb.SurroundColors = @([Drawing.Color]::FromArgb(0, 255, 255, 255))
    $g.FillPath($pgb, $glow)
    # Carbon twill: faint diagonal cells.
    $cell = [int]($size / 96)
    $twill = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(14, 255, 255, 255))
    for ($y = 0; $y -lt $size; $y += $cell) {
        for ($x = 0; $x -lt $size; $x += $cell * 2) {
            $offset = (($y / $cell) % 2) * $cell
            $g.FillRectangle($twill, $x + $offset, $y, $cell, $cell)
        }
    }
    # Two racing-red slashes and a white one low on the right.
    # Slash positions are fractions of the visible width (inset trims the adaptive layer's hidden margin).
    $span = $size * (1 - 2 * $inset)
    $slash = { param($x, $w, $color)
        $pts = @((New-Object Drawing.PointF ($x + $size * 0.28), 0), (New-Object Drawing.PointF ($x + $size * 0.28 + $w), 0),
                 (New-Object Drawing.PointF ($x + $w), $size), (New-Object Drawing.PointF $x, $size))
        $g.FillPolygon((New-Object Drawing.SolidBrush $color), $pts) }
    & $slash ($size * $inset + $span * 0.70) ($span * 0.075) ([Drawing.Color]::FromArgb(150, $red))
    & $slash ($size * $inset + $span * 0.80) ($span * 0.035) ([Drawing.Color]::FromArgb(70, 255, 255, 255))
    & $slash ($size * $inset + $span * 0.86) ($span * 0.075) ([Drawing.Color]::FromArgb(90, $red))
    # Vignette.
    $vig = New-Object Drawing.Drawing2D.GraphicsPath
    $vig.AddEllipse([int](-$size * 0.2), [int](-$size * 0.2), [int]($size * 1.4), [int]($size * 1.4))
    $vb = New-Object Drawing.Drawing2D.PathGradientBrush $vig
    $vb.CenterColor = [Drawing.Color]::FromArgb(0, 0, 0, 0)
    $vb.SurroundColors = @([Drawing.Color]::FromArgb(150, 0, 0, 0))
    $g.FillPath($vb, $vig)
}

# The red "AR" plate of the wordmark.
function Draw-ArPlate($g, [float]$x, [float]$y, [float]$h) {
    $g.FillRectangle((New-Object Drawing.SolidBrush $red), $x, $y, $h * 2.1, $h)
    $size = $h * 0.78
    $path = Text-Path 'AR' $size 0 0
    $bounds = $path.GetBounds()
    $m = New-Object Drawing.Drawing2D.Matrix
    $m.Translate($x + ($h * 2.1 - $bounds.Width) / 2 - $bounds.X, $y + ($h - $bounds.Height) / 2 - $bounds.Y)
    $path.Transform($m)
    $g.FillPath((New-Object Drawing.SolidBrush $white), $path)
}

$heroImage = [Drawing.Image]::FromFile($hero)
# Crop the render to its visible pixels so the art can be fitted exactly.
$hb = New-Object Drawing.Bitmap $heroImage
$minX = $hb.Width; $minY = $hb.Height; $maxX = 0; $maxY = 0
$data = $hb.LockBits((New-Object Drawing.Rectangle 0, 0, $hb.Width, $hb.Height), 'ReadOnly', ([Drawing.Imaging.PixelFormat]::Format32bppArgb))
$bytes = New-Object byte[] ($data.Stride * $hb.Height)
[Runtime.InteropServices.Marshal]::Copy($data.Scan0, $bytes, 0, $bytes.Length)
$hb.UnlockBits($data)
for ($y = 0; $y -lt $hb.Height; $y += 2) {
    for ($x = 0; $x -lt $hb.Width; $x += 2) {
        if ($bytes[$y * $data.Stride + $x * 4 + 3] -gt 24) {
            if ($x -lt $minX) { $minX = $x }; if ($x -gt $maxX) { $maxX = $x }
            if ($y -lt $minY) { $minY = $y }; if ($y -gt $maxY) { $maxY = $y }
        }
    }
}
$crop = New-Object Drawing.Rectangle $minX, $minY, ($maxX - $minX + 2), ($maxY - $minY + 2)

function Draw-Hero($g, [float]$cx, [float]$cy, [float]$box) {
    $k = $box / [Math]::Max($crop.Width, $crop.Height)
    $w = $crop.Width * $k; $h = $crop.Height * $k
    # Soft floor shadow under the car.
    $shadow = New-Object Drawing.Drawing2D.GraphicsPath
    $shadow.AddEllipse([float]($cx - $w * 0.46), [float]($cy + $h * 0.36), [float]($w * 0.92), [float]($h * 0.16))
    $sb = New-Object Drawing.Drawing2D.PathGradientBrush $shadow
    $sb.CenterColor = [Drawing.Color]::FromArgb(150, 0, 0, 0)
    $sb.SurroundColors = @([Drawing.Color]::FromArgb(0, 0, 0, 0))
    $g.FillPath($sb, $shadow)
    $g.DrawImage($heroImage, (New-Object Drawing.RectangleF ($cx - $w / 2), ($cy - $h / 2), $w, $h), $crop, [Drawing.GraphicsUnit]::Pixel)
}

$out = "$proj\Assets\Branding"
$S = 1024

# The full icon.
$b, $g = New-Canvas $S $S
Draw-Backdrop $g $S 0
Draw-Hero $g ($S * 0.5) ($S * 0.55) ($S * 0.86)
Set-Skew $g ($S * 0.12) 0.2
Draw-ArPlate $g ($S * 0.085) ($S * 0.085) ($S * 0.12)
$b.Save("$out\AppIcon.png", [Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $b.Dispose()

# Adaptive icon (108 dp layers): the launcher shows only the central 72 dp, masked to a circle or
# squircle, so the backdrop's slashes move inwards and the art stays inside the 66 dp safe circle.
$b, $g = New-Canvas $S $S
Draw-Backdrop $g $S (1 / 6)
$b.Save("$out\AppIconBackground.png", [Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $b.Dispose()
$b, $g = New-Canvas $S $S
Draw-Hero $g ($S * 0.505) ($S * 0.535) ($S * 0.50)
Set-Skew $g ($S * 0.33) 0.2
Draw-ArPlate $g ($S * 0.315) ($S * 0.305) ($S * 0.056)
$b.Save("$out\AppIconForeground.png", [Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $b.Dispose()

# Splash wordmark, transparent: AR plate and hairline, COIN in white, DRIVE in red, livery stripes.
$W = 1400; $H = 640
$b, $g = New-Canvas $W $H
$size = 210
$coin = Text-Path 'COIN' $size 0 0
$drive = Text-Path 'DRIVE' $size 0 0
$coinWidth = $size * 0.30 + $g.MeasureString('COIN', (New-Object Drawing.Font $family, $size, ([Drawing.FontStyle]::Bold), ([Drawing.GraphicsUnit]::Pixel)), (New-Object Drawing.PointF 0, 0), [Drawing.StringFormat]::GenericTypographic).Width
$driveBounds = $drive.GetBounds()
$titleWidth = $coinWidth + $driveBounds.Right
$plateH = $size * 0.42
$stripeH = $size * 0.13
$titleH = $coin.GetBounds().Bottom
$block = $plateH + 18 + $titleH + 22 + $stripeH
$x = ($W - $titleWidth) / 2
$y = ($H - $block) / 2
Set-Skew $g ($y + $block / 2) 0.2
Draw-ArPlate $g $x $y $plateH
$g.FillRectangle((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(90, 255, 255, 255))), ($x + $plateH * 2.1 + 26), ($y + $plateH / 2 - 3), ($titleWidth - $plateH * 2.1 - 26), 6)
$ty = $y + $plateH + 18
foreach ($pair in @(@($coin, $white, 0), @($drive, $red, $coinWidth))) {
    $m = New-Object Drawing.Drawing2D.Matrix
    $m.Translate($x + $pair[2], $ty)
    $pair[0].Transform($m)
    $shadow = $pair[0].Clone()
    $sm = New-Object Drawing.Drawing2D.Matrix; $sm.Translate(0, 8); $shadow.Transform($sm)
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(110, 0, 0, 0))), $shadow)
    $g.FillPath((New-Object Drawing.SolidBrush $pair[1]), $pair[0])
}
$sy = $ty + $titleH + 22
$bar = $titleWidth * 0.64
$g.FillRectangle((New-Object Drawing.SolidBrush $red), $x, $sy, $bar, $stripeH)
$g.FillRectangle((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(230, 255, 255, 255))), ($x + $bar + 18), $sy, ($titleWidth * 0.16), $stripeH)
$g.FillRectangle((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(115, $red))), ($x + $bar + 36 + $titleWidth * 0.16), $sy, ($titleWidth * 0.2 - 36), $stripeH)
$b.Save("$proj\Assets\Resources\ARCoinDriveLogo.png", [Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $b.Dispose(); $heroImage.Dispose(); $hb.Dispose()

"AppIcon, AppIconBackground, AppIconForeground and ARCoinDriveLogo written."

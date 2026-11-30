# Draws the app icon source (1024 px PNG) from the same shapes as src\DdoddoConvert.App\Assets\app-icon.svg:
# a conversion arrow (magenta, this program's color in the DDODDO COMPANY icon set) carrying the company's four squares.
# Then convert it to .ico with the app itself:
#   powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
#   ddcv src\DdoddoConvert.App\Assets\app-source.png ico src\DdoddoConvert.App\Assets
param([string]$Out = (Join-Path $PSScriptRoot '..\src\DdoddoConvert.App\Assets\app-source.png'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$size = 1024
$k = $size / 640.0                      # SVG viewBox is 640 wide, starting at 192
function P([double]$x, [double]$y) { New-Object System.Drawing.PointF ([float](($x - 192) * $k)), ([float](($y - 192) * $k)) }

$bmp = New-Object System.Drawing.Bitmap $size, $size
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'
$g.PixelOffsetMode = 'HighQuality'
$g.Clear([System.Drawing.Color]::Transparent)

$brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush (P 330 780), (P 660 320),
    ([System.Drawing.ColorTranslator]::FromHtml('#7A1650')), ([System.Drawing.ColorTranslator]::FromHtml('#C93A86'))
$brush.WrapMode = 'TileFlipXY'
$arrow = [System.Drawing.PointF[]]@((P 216 404), (P 612 404), (P 612 252), (P 816 512), (P 612 772), (P 612 620), (P 216 620))
$path = New-Object System.Drawing.Drawing2D.GraphicsPath
$path.AddPolygon($arrow)
$g.FillPath($brush, $path)
# Rounded corners, as the SVG does with a round-joined stroke.
$pen = New-Object System.Drawing.Pen $brush, ([float](24 * $k))
$pen.LineJoin = 'Round'
$g.DrawPath($pen, $path)

$dot = New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml('#F7E4EF'))
foreach ($x in 250, 347, 444, 541) {
    $p = P $x 478
    $g.FillRectangle($dot, $p.X, $p.Y, [float](69 * $k), [float](69 * $k))
}

$g.Dispose()
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
"saved $Out"

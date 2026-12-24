# Windows ICO from the app's own vector control, independent of screen scale.
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $Directory)

$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use an STA PowerShell session.' }
Add-Type -AssemblyName PresentationFramework
[xml]$source = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\src\Aeris\UI\Drop.xaml') -Raw -Encoding utf8
$canvas = $source.Window.Grid.Canvas
foreach ($attribute in 'MouseLeftButtonDown','MouseMove','MouseLeftButtonUp','LostMouseCapture') {
    $canvas.RemoveAttribute($attribute)
}
$reader = [Xml.XmlNodeReader]::new($canvas)
try { $sphere = [Windows.Markup.XamlReader]::Load($reader) } finally { $reader.Dispose() }
foreach ($name in 'Sleeping','Paused','Listening') { $sphere.FindName($name).Visibility = 'Collapsed' }
$sphere.Measure([Windows.Size]::new(94,90))
$sphere.Arrange([Windows.Rect]::new(0,0,94,90))
$sphere.UpdateLayout()
$brush = [Windows.Media.VisualBrush]::new($sphere)
$brush.ViewboxUnits = 'Absolute'
$brush.Viewbox = [Windows.Rect]::new(6,3,82,82)
$sizes = 16,20,24,32,40,48,64,96,128,256
$frames = foreach ($size in $sizes) {
    $drawing = [Windows.Media.DrawingVisual]::new()
    $context = $drawing.RenderOpen()
    $context.DrawRectangle($brush, $null, [Windows.Rect]::new(0,0,$size,$size))
    $context.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($drawing)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $buffer = [IO.MemoryStream]::new()
    try {
        $encoder.Save($buffer)
        [pscustomobject]@{ Side = [byte]($size % 256); Bytes = $buffer.ToArray() }
    } finally { $buffer.Dispose() }
}

$folder = [IO.Directory]::CreateDirectory($Directory)
$path = Join-Path $folder.FullName 'Aeris.ico'
$writer = [IO.BinaryWriter]::new([IO.File]::Open($path, [IO.FileMode]::CreateNew))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$frames.Count)
    $offset = 6 + 16 * $frames.Count
    foreach ($frame in $frames) {
        $writer.Write([byte[]]@($frame.Side, $frame.Side, 0, 0))
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$frame.Bytes.Length)
        $writer.Write([uint32]$offset)
        $offset += $frame.Bytes.Length
    }
    foreach ($frame in $frames) { $writer.Write($frame.Bytes) }
} finally { $writer.Dispose() }
$path

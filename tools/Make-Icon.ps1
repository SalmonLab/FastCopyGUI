# Run with Windows PowerShell -STA. Generates the embedded icon from vector shapes.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore,WindowsBase
$blocks = foreach ($size in 16, 24, 32, 48, 64, 128, 256) {
    $visual = [System.Windows.Media.DrawingVisual]::new()
    $context = $visual.RenderOpen()
    $context.PushTransform([System.Windows.Media.ScaleTransform]::new($size / 64.0, $size / 64.0))
    $base = [System.Windows.Media.LinearGradientBrush]::new(
        [System.Windows.Media.ColorConverter]::ConvertFromString('#2476FF'),
        [System.Windows.Media.ColorConverter]::ConvertFromString('#2245C8'), 65)
    $context.DrawRoundedRectangle($base, $null, [System.Windows.Rect]::new(1, 1, 62, 62), 15, 15)
    foreach ($part in @(
        @('#B9DBFF','M10,20 L22,20 32,32 22,44 10,44 20,32 Z'),
        @('#FFFFFF','M27,15 L40,15 55,32 40,49 27,49 42,32 Z')
    )) {
        $brush = [System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.ColorConverter]::ConvertFromString($part[0]))
        $context.DrawGeometry($brush, $null, [System.Windows.Media.Geometry]::Parse($part[1]))
    }
    $context.Pop()
    $context.Close()
    $target = [System.Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[System.Windows.Media.PixelFormats]::Pbgra32)
    $target.Render($visual)
    $png = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($target))
    $stream = [System.IO.MemoryStream]::new()
    $png.Save($stream)
    [PSCustomObject]@{ Size=$size; Data=$stream.ToArray() }
    $stream.Dispose()
}
$file = Join-Path $PSScriptRoot '..\src\FastCopyGUI\App.ico'
$writer = [System.IO.BinaryWriter]::new([System.IO.File]::Create($file))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$blocks.Count)
    $offset = 6 + 16 * $blocks.Count
    foreach ($block in $blocks) {
        $writer.Write([byte]($block.Size % 256))
        $writer.Write([byte]($block.Size % 256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$block.Data.Length)
        $writer.Write([uint32]$offset)
        $offset += $block.Data.Length
    }
    foreach ($block in $blocks) { $writer.Write([byte[]]$block.Data) }
} finally { $writer.Dispose() }

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore,WindowsBase
$sizes=64,16,24,32,48,128,256
$stream=[IO.MemoryStream]::new()
$writer=[IO.BinaryWriter]::new($stream)
$writer.Write([int16]0)
$writer.Write([int16]1)
$writer.Write([int16]$sizes.Length)
$offset=6+16*$sizes.Length
$images=foreach($n in $sizes) {
    $v=[Windows.Media.DrawingVisual]::new()
    $dc=$v.RenderOpen()
    $dc.PushTransform([Windows.Media.ScaleTransform]::new(($n/32),($n/32)))
    $dc.DrawRoundedRectangle([Windows.Media.BrushConverter]::new().ConvertFromString('#00786B'),$null,[Windows.Rect]::new(0,0,32,32),7,7)
    $pen=[Windows.Media.Pen]::new([Windows.Media.Brushes]::White,2.25)
    $pen.LineJoin='Round'
    $pen.StartLineCap='Round'
    $pen.EndLineCap='Round'
    $dc.DrawGeometry($null,$pen,[Windows.Media.Geometry]::Parse('M6 12 V8 Q6 6 8 6 H12 M20 6 H24 Q26 6 26 8 V12 M6 20 V24 Q6 26 8 26 H12 M20 26 H24 Q26 26 26 24 V20 M9 20 L14 15 L18 19 L21 16 L23 18'))
    $dc.DrawEllipse([Windows.Media.BrushConverter]::new().ConvertFromString('#FFCE65'),$null,[Windows.Point]::new(19.5,11.25),2.35,2.35)
    $dc.Pop()
    $dc.Close()
    $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new($n,$n,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($v)
    $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $data=[IO.MemoryStream]::new()
    $encoder.Save($data)
    if($n -eq 64){[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot '..\Assets\Mark.png'),$data.ToArray())}
    $writer.Write([byte]($n%256))
    $writer.Write([byte]($n%256))
    $writer.Write([int16]0)
    $writer.Write([int16]1)
    $writer.Write([int16]32)
    $writer.Write([int]$data.Length)
    $writer.Write([int]$offset)
    $offset+=$data.Length
    ,$data.ToArray()
}
foreach($bytes in $images){$writer.Write([byte[]]$bytes)}
$writer.Flush()
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot '..\Assets\App.ico'),$stream.ToArray())
$writer.Dispose()

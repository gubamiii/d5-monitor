# Rebuild the vector monitor glyph at the standard Windows icon sizes.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$sizes = @(16,20,24,32,40,48,64,128,256)
$frames = [Collections.Generic.List[byte[]]]::new()
foreach ($size in $sizes) {
    $bmp = [Drawing.Bitmap]::new($size,$size)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.ScaleTransform($size/64.0,$size/64.0)
    $shape = [Drawing.Drawing2D.GraphicsPath]::new()
    $shape.AddArc(1,1,26,26,180,90)
    $shape.AddArc(37,1,26,26,270,90)
    $shape.AddArc(37,37,26,26,0,90)
    $shape.AddArc(1,37,26,26,90,90)
    $shape.CloseFigure()
    $ink = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#14272B'))
    $mint = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#65E2BA'))
    $g.FillPath($ink,$shape)
    $pen = [Drawing.Pen]::new($mint,5)
    $pen.LineJoin = [Drawing.Drawing2D.LineJoin]::Round
    $pen.StartCap = $pen.EndCap = [Drawing.Drawing2D.LineCap]::Round
    $g.DrawLines($pen,[Drawing.Point[]]@([Drawing.Point]::new(34,15),[Drawing.Point]::new(15,15),[Drawing.Point]::new(15,49),[Drawing.Point]::new(30,49),[Drawing.Point]::new(48,32)))
    $g.FillEllipse($mint,41,9,13,13)
    $g.FillRectangle($mint,24,25,6,13)
    $stream = [IO.MemoryStream]::new()
    $bmp.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
    $frames.Add($stream.ToArray())
    foreach ($item in @($stream,$pen,$ink,$mint,$shape,$g,$bmp)) { $item.Dispose() }
}
$output = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $PSScriptRoot '..\src\D5Monitor\monitor.ico')))
$output.Write([uint16]0)
$output.Write([uint16]1)
$output.Write([uint16]$sizes.Length)
$offset = 6+16*$sizes.Length
for ($i=0; $i -lt $sizes.Length; $i++) {
    $output.Write([byte]($sizes[$i]%256))
    $output.Write([byte]($sizes[$i]%256))
    $output.Write([uint16]0)
    $output.Write([uint16]1)
    $output.Write([uint16]32)
    $output.Write([int]$frames[$i].Length)
    $output.Write([int]$offset)
    $offset += $frames[$i].Length
}
foreach ($frame in $frames) { $output.Write($frame) }
$output.Dispose()

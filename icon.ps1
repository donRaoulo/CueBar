# Erzeugt app.ico: drei Balken in den Farben für wartet, läuft und fertig.
# Jede Größe wird eigens auf ganze Pixel gezeichnet, sonst verschwimmen die Balken im Infobereich.
Add-Type -AssemblyName System.Drawing
$images = foreach ($size in 16,20,24,32,40,48,64,128,256) {
    $bitmap = New-Object Drawing.Bitmap $size,$size
    $g = [Drawing.Graphics]::FromImage($bitmap); $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'Half'
    $width = [math]::Round($size * 15 / 64); $gap = [math]::Max(1, [math]::Round($size * 5.5 / 64)); $margin = [math]::Round($size / 16)
    $x = [math]::Floor(($size - 3 * $width - 2 * $gap) / 2); $bottom = $size - $margin
    foreach ($bar in @('#FFB02E', 0.6), @('#3D9BFF', 1.0), @('#35C27A', 0.79)) {
        $height = [math]::Round(($size - 2 * $margin) * $bar[1]); $top = $bottom - $height
        $path = New-Object Drawing.Drawing2D.GraphicsPath
        $path.AddArc($x, $top, $width, $width, 180, 180); $path.AddArc($x, $bottom - $width, $width, $width, 0, 180); $path.CloseFigure()
        $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml($bar[0]))), $path)
        $x += $width + $gap
    }
    $stream = New-Object IO.MemoryStream; $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
    [pscustomobject]@{ Size = $size; Png = $stream.ToArray() }
}
$w = New-Object IO.BinaryWriter ([IO.File]::Create("$PSScriptRoot\app.ico"))
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$images.Count)
$offset = 6 + 16 * $images.Count
foreach ($i in $images) {
    $w.Write([byte]($i.Size % 256)); $w.Write([byte]($i.Size % 256)); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$i.Png.Length); $w.Write([uint32]$offset); $offset += $i.Png.Length
}
foreach ($i in $images) { $w.Write([byte[]]$i.Png) }
$w.Close()

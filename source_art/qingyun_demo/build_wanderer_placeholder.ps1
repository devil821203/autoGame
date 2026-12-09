param([Parameter(Mandatory)][string]$OutputPath)
Add-Type -AssemblyName System.Drawing

$sheet = [Drawing.Bitmap]::new(896, 512, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
$canvas = [Drawing.Graphics]::FromImage($sheet)
$canvas.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
$colors = @{}
foreach ($key in @('ink','robe','shade','paper','skin','jade','gold')) {
    $hex = @{ink='#1e2b27';robe='#2c6e64';shade='#244d47';paper='#dfd9bc';skin='#edc39b';jade='#83b4a0';gold='#d0a367'}[$key]
    $colors[$key] = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($hex))
}
$edge = [Drawing.Pen]::new($colors.ink.Color, 2)
function Oval($color, $x, $y, $w, $h) {
    $canvas.FillEllipse($colors[$color], $x, $y, $w, $h)
    $canvas.DrawEllipse($edge, $x, $y, $w, $h)
}
function Polygon($color, [int[]]$xy) {
    [Drawing.Point[]]$points = for ($i=0; $i -lt $xy.Count; $i+=2) {
        [Drawing.Point]::new($xy[$i], $xy[$i+1])
    }
    $canvas.FillPolygon($colors[$color], $points)
    $canvas.DrawPolygon($edge, $points)
}
try {
    for ($row=0; $row -lt 4; $row++) {
        for ($column=0; $column -lt 7; $column++) {
            $canvas.ResetTransform()
            $canvas.TranslateTransform(128*$column, 128*$row)
            $stride = @(0, 0, 7, 10, 0, -7, -10)[$column]
            $bob = @(0, 1, 0, -2, 1, 0, -2)[$column]
            if ($row -in 1,2) {
                $dir = if ($row -eq 1) {-1} else {1}
                Oval 'ink' (53+$stride) (109-[math]::Max(0,-$stride)/2) 13 9
                Oval 'ink' (59-$stride) (109-[math]::Max(0,$stride)/2) 13 9
                Polygon 'shade' @(54,(62+$bob),75,(62+$bob),81,107,49,108)
                Polygon 'robe' @((54-$dir*3),(63+$bob),(68+$dir*3),(65+$bob),(72+$stride/2),93,52,91)
                Oval 'ink' 42 (23+$bob) 42 39
                Oval 'skin' (50+7*$dir) (36+$bob) 29 26
                Oval 'ink' (62+11*$dir) (43+$bob) 3 4
                Oval 'ink' (53-6*$dir) (10+$bob) 20 18
                Oval 'jade' (54-6*$dir) (23+$bob) 15 5
            } else {
                Oval 'ink' 48 (109-[math]::Max(0,$stride)/2) 15 9
                Oval 'ink' 65 (109-[math]::Max(0,-$stride)/2) 15 9
                Polygon 'robe' @(49,(61+$bob),79,(61+$bob),(90-$stride/3),106,(40-$stride/3),106)
                Polygon 'shade' @(47,(65+$bob),53,(67+$bob),(46+$stride/2),92,(36+$stride/2),89)
                Polygon 'shade' @(75,(65+$bob),81,(63+$bob),(92-$stride/2),89,(81-$stride/2),92)
                Oval 'ink' 42 (22+$bob) 44 40
                if ($row -eq 0) {
                    Oval 'skin' 47 (33+$bob) 34 29
                    Oval 'ink' 54 (43+$bob) 3 5
                    Oval 'ink' 71 (43+$bob) 3 5
                    Polygon 'paper' @(52,(64+$bob),63,(74+$bob),76,(65+$bob),64,(88+$bob))
                } else {
                    Polygon 'shade' @(58,(44+$bob),72,(44+$bob),75,(68+$bob),64,(79+$bob),56,(68+$bob))
                }
                Oval 'ink' 54 (9+$bob) 20 18
                Oval 'jade' 55 (21+$bob) 18 5
            }
            $canvas.FillRectangle($colors.gold, 50, (83+$bob), 28, 4)
        }
    }
    $sheet.Save($OutputPath, [Drawing.Imaging.ImageFormat]::Png)
} finally {
    $edge.Dispose()
    foreach ($brush in $colors.Values) { $brush.Dispose() }
    $canvas.Dispose()
    $sheet.Dispose()
}

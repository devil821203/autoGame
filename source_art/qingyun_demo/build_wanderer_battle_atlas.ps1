param(
    [string]$Source = (Join-Path $PSScriptRoot 'wanderer_battle_poses_master_v01.png'),
    [string]$Output = (Join-Path $PSScriptRoot '../../src/Presentation/assets/characters/animations/wanderer_battle_poses_placeholder_v01.png')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$sourceImage = [Drawing.Bitmap]::new((Resolve-Path -LiteralPath $Source).Path)
$atlas = [Drawing.Bitmap]::new(512, 256, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
$graphics = [Drawing.Graphics]::FromImage($atlas)
try {
    if ($sourceImage.Width -ne 1774 -or $sourceImage.Height -ne 887) {
        throw 'Expected the original 1774 by 887 master.'
    }
    $graphics.Clear([Drawing.Color]::Transparent)
    $graphics.CompositingMode = [Drawing.Drawing2D.CompositingMode]::SourceCopy
    $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    for ($row = 0; $row -lt 2; $row++) {
        for ($column = 0; $column -lt 4; $column++) {
            $left = [int][Math]::Floor($column * $sourceImage.Width / 4)
            $right = [int][Math]::Floor(($column + 1) * $sourceImage.Width / 4)
            $top = [int][Math]::Floor($row * $sourceImage.Height / 2)
            $bottom = [int][Math]::Floor(($row + 1) * $sourceImage.Height / 2)
            $firstX = $right
            $firstY = $bottom
            $lastX = $left
            $lastY = $top
            for ($y = $top; $y -lt $bottom; $y++) {
                for ($x = $left; $x -lt $right; $x++) {
                    if ($sourceImage.GetPixel($x,$y).A -lt 64) { continue }
                    if ($x -lt $firstX) { $firstX = $x }
                    if ($y -lt $firstY) { $firstY = $y }
                    if ($x -gt $lastX) { $lastX = $x }
                    if ($y -gt $lastY) { $lastY = $y }
                }
            }
            if ($lastX -le $firstX -or $lastY -le $firstY) { throw "Empty pose row=$row column=$column" }
            $firstX = [Math]::Max($left, $firstX - 3)
            $firstY = [Math]::Max($top, $firstY - 3)
            $endX = [Math]::Min($right, $lastX + 4)
            $endY = [Math]::Min($bottom, $lastY + 4)
            $bounds = [Drawing.Rectangle]::FromLTRB($firstX, $firstY, $endX, $endY)
            $width = [int][Math]::Round($bounds.Width * 0.24)
            $height = [int][Math]::Round($bounds.Height * 0.24)
            $centered = [int][Math]::Floor((128 - $width) / 2)
            $destination = [Drawing.Rectangle]::new($column * 128 + $centered, $row * 128 + 119 - $height, $width, $height)
            $graphics.DrawImage($sourceImage, $destination, $bounds, [Drawing.GraphicsUnit]::Pixel)
        }
    }
    $atlas.Save([IO.Path]::GetFullPath($Output), [Drawing.Imaging.ImageFormat]::Png)
}
finally {
    $graphics.Dispose()
    $atlas.Dispose()
    $sourceImage.Dispose()
}

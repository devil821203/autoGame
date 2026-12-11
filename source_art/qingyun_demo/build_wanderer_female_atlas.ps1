param(
    [string]$Master = (Join-Path $PSScriptRoot 'wanderer_female_four_way_master_v01.png'),
    [string]$Output = (Join-Path $PSScriptRoot '../../src/Presentation/assets/characters/animations/wanderer_female_four_way_placeholder_v01.png')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$source = [Drawing.Bitmap]::new((Resolve-Path -LiteralPath $Master).Path)
$atlas = [Drawing.Bitmap]::new(896, 512, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
$graphics = [Drawing.Graphics]::FromImage($atlas)
try {
    if ($source.Width -ne 1659 -or $source.Height -ne 948) { throw 'Expected the 7 by 4 master with 237-pixel cells' }
    $graphics.CompositingMode = [Drawing.Drawing2D.CompositingMode]::SourceCopy
    $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::Half
    $rowFeet = @(222, 215, 209, 212)
    $drawingSize = 119
    for ($row = 0; $row -lt 4; $row++) {
        # Each facing uses a fixed translation for all seven frames.
        $offset = 118 - [int][Math]::Floor($rowFeet[$row] * $drawingSize / 237)
        for ($column = 0; $column -lt 7; $column++) {
            $cell = [Drawing.Rectangle]::new($column * 128, $row * 128, 128, 128)
            $graphics.SetClip($cell)
            $from = [Drawing.Rectangle]::new($column * 237, $row * 237, 237, 237)
            $to = [Drawing.Rectangle]::new($cell.X + 4, $cell.Y + $offset, $drawingSize, $drawingSize)
            $graphics.DrawImage($source, $to, $from, [Drawing.GraphicsUnit]::Pixel)
        }
    }
    $atlas.Save([IO.Path]::GetFullPath($Output), [Drawing.Imaging.ImageFormat]::Png)
} finally {
    $graphics.Dispose()
    $atlas.Dispose()
    $source.Dispose()
}

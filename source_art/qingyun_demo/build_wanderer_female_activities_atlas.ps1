param(
    [string]$Source = (Join-Path $PSScriptRoot 'wanderer_female_activities_master_v01.png'),
    [string]$Output = (Join-Path $PSScriptRoot '../../src/Presentation/assets/characters/animations/wanderer_female_activities_placeholder_v01.png')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$sourceImage = [Drawing.Bitmap]::new((Resolve-Path -LiteralPath $Source).Path)
$atlas = [Drawing.Bitmap]::new(384, 256, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
$graphics = [Drawing.Graphics]::FromImage($atlas)
try {
    if ($sourceImage.Width -ne 1536 -or $sourceImage.Height -ne 1024) {
        throw 'Expected the original 1536 by 1024 master.'
    }
    # Reviewed content bounds in atlas order, with four extra source pixels on each edge.
    $bounds = @(
        [Drawing.Rectangle]::new(99, 12, 343, 478),
        [Drawing.Rectangle]::new(574, 12, 352, 474),
        [Drawing.Rectangle]::new(1096, 12, 373, 467),
        [Drawing.Rectangle]::new(49, 668, 477, 300),
        [Drawing.Rectangle]::new(621, 499, 247, 510),
        [Drawing.Rectangle]::new(1127, 498, 262, 513)
    )
    $graphics.Clear([Drawing.Color]::Transparent)
    $graphics.CompositingMode = [Drawing.Drawing2D.CompositingMode]::SourceCopy
    $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    for ($i = 0; $i -lt $bounds.Count; $i++) {
        $rect = $bounds[$i]
        $column = $i % 3
        $row = [Math]::Floor($i / 3)
        $width = [int][Math]::Round($rect.Width / 5)
        $height = [int][Math]::Round($rect.Height / 5)
        $left = [int][Math]::Floor((128 - $width) / 2)
        $destination = [Drawing.Rectangle]::new($column * 128 + $left, $row * 128 + 119 - $height, $width, $height)
        $graphics.DrawImage($sourceImage, $destination, $rect, [Drawing.GraphicsUnit]::Pixel)
    }
    $atlas.Save([IO.Path]::GetFullPath($Output), [Drawing.Imaging.ImageFormat]::Png)
}
finally {
    $graphics.Dispose()
    $atlas.Dispose()
    $sourceImage.Dispose()
}

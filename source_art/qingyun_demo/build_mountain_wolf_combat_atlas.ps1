param(
    [string]$MasterPath = (Join-Path $PSScriptRoot 'mountain_wolf_combat_master_v01.png'),
    [string]$AtlasPath = (Join-Path $PSScriptRoot '../../src/Presentation/assets/monsters/mountain_wolf_combat_atlas_v01.png'),
    [ValidateRange(90, 120)][int]$FootY = 112,
    [ValidateRange(0.16, 0.25)][double]$Scale = 0.25,
    [ValidateRange(0, 32)][int]$MinimumMargin = 20
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$source = [Drawing.Bitmap]::new((Resolve-Path -LiteralPath $MasterPath).Path)
$atlas = [Drawing.Bitmap]::new(384, 256, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
$target = [Drawing.Graphics]::FromImage($atlas)
try {
    if ($source.Width -ne 1536 -or $source.Height -ne 1024) { throw 'Expected a 1536 x 1024 pose sheet' }
    for ($index = 0; $index -lt 6; $index++) {
        $column = $index % 3
        $row = [int][Math]::Floor($index / 3)
        $x = $column * 512
        $y = $row * 512
        $left = 512
        $right = -1
        $top = 512
        $bottom = -1
        for ($scanY = 0; $scanY -lt 512; $scanY++) {
            for ($scanX = 0; $scanX -lt 512; $scanX++) {
                if ($source.GetPixel($x + $scanX, $y + $scanY).A -lt 127) { continue }
                $left = [Math]::Min($left, $scanX)
                $right = [Math]::Max($right, $scanX)
                $top = [Math]::Min($top, $scanY)
                $bottom = [Math]::Max($bottom, $scanY)
            }
        }
        if ($left -lt $MinimumMargin -or $right -gt (511 - $MinimumMargin) -or $top -lt $MinimumMargin -or
            $bottom -gt (511 - $MinimumMargin) -or $right -le $left -or $bottom -le $top) {
            throw "Pose $index does not have a complete isolated silhouette"
        }
        $frame = [Drawing.Bitmap]::new(128, 128, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $graphics = [Drawing.Graphics]::FromImage($frame)
        try {
            $graphics.CompositingMode = [Drawing.Drawing2D.CompositingMode]::SourceCopy
            $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $size = [int][Math]::Round(512 * $Scale)
            $destination = [Drawing.Rectangle]::new([int][Math]::Round(64 - ($left + $right) * $Scale / 2),
                [int][Math]::Round($FootY - $bottom * $Scale), $size, $size)
            $graphics.DrawImage($source, $destination, $x, $y, 512, 512, [Drawing.GraphicsUnit]::Pixel)
        }
        finally { $graphics.Dispose() }
        try { $target.DrawImageUnscaled($frame, $column * 128, $row * 128) }
        finally { $frame.Dispose() }
        "pose=$index bounds=$left,$top,$right,$bottom baseline=$FootY"
    }
    $atlas.Save([IO.Path]::GetFullPath($AtlasPath), [Drawing.Imaging.ImageFormat]::Png)
}
finally {
    $target.Dispose()
    $atlas.Dispose()
    $source.Dispose()
}

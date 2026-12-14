[CmdletBinding(DefaultParameterSetName = 'Base')]
param(
    [Parameter(ParameterSetName = 'Craft')][switch]$IncludeAlternate,
    [Parameter(ParameterSetName = 'Field')][switch]$IncludeFieldAlternate,
    [Parameter(ParameterSetName = 'Rest')][switch]$IncludeRestAlternate,
    [Parameter(ParameterSetName = 'CarryCultivate')][switch]$IncludeCarryCultivateAlternate
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$art = Join-Path $PSScriptRoot '../../src/Presentation/assets/characters/animations'
$master, $baseVersion, $outputVersion, $baseRows = switch ($PSCmdlet.ParameterSetName) {
    'Base' { 'wanderer_crafting_poses_master_v01.png', 'v01', 'v02', 2 }
    'Craft' { 'wanderer_crafting_poses_alternate_v01.png', 'v02', 'v03', 3 }
    'Field' { 'wanderer_field_poses_alternate_v01.png', 'v03', 'v04', 4 }
    'Rest' { 'wanderer_rest_meal_alternate_v01.png', 'v04', 'v05', 5 }
    'CarryCultivate' { 'wanderer_carry_cultivate_alternate_v01.png', 'v05', 'v06', 6 }
}
$source = [Drawing.Bitmap]::new((Join-Path $PSScriptRoot $master))
$cell = 128
$foot = 118

try {
    if ($source.Width -lt 2 * $cell -or $source.Height -lt 2 * $cell) { throw 'Expected a 2 by 2 master.' }
    $halfWidth = [int][Math]::Floor($source.Width / 2)
    $halfHeight = [int][Math]::Floor($source.Height / 2)
    $previousAtlases = 'wanderer_activities_placeholder', 'wanderer_female_activities_placeholder'
    for ($row = 0; $row -lt $previousAtlases.Count; $row++) {
        $name = $previousAtlases[$row]
        $previous = [Drawing.Bitmap]::new((Join-Path $art "${name}_${baseVersion}.png"))
        $atlas = [Drawing.Bitmap]::new(3 * $cell, ($baseRows + 1) * $cell, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $graphics = $null
        try {
            if ($previous.Width -ne 3 * $cell -or $previous.Height -ne $baseRows * $cell) { throw "Unexpected previous atlas size: $name" }
            for ($y = 0; $y -lt $previous.Height; $y++) {
                for ($x = 0; $x -lt $previous.Width; $x++) {
                    $atlas.SetPixel($x, $y, $previous.GetPixel($x, $y))
                }
            }
            $graphics = [Drawing.Graphics]::FromImage($atlas)
            $graphics.CompositingMode = [Drawing.Drawing2D.CompositingMode]::SourceCopy
            $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            for ($column = 0; $column -lt 2; $column++) {
                $x0 = $column * $halfWidth
                $y0 = $row * $halfHeight
                $left = $x0 + $halfWidth
                $top = $y0 + $halfHeight
                $right = $x0
                $bottom = $y0
                for ($y = $y0; $y -lt $y0 + $halfHeight; $y++) {
                    for ($x = $x0; $x -lt $x0 + $halfWidth; $x++) {
                        if ($source.GetPixel($x, $y).A -lt 32) { continue }
                        $left = [Math]::Min($left, $x)
                        $top = [Math]::Min($top, $y)
                        $right = [Math]::Max($right, $x)
                        $bottom = [Math]::Max($bottom, $y)
                    }
                }
                if ($left -ge $right -or $top -ge $bottom -or $left -lt $x0 + 3 -or $top -lt $y0 + 3 -or
                    $right -ge $x0 + $halfWidth - 3 -or $bottom -ge $y0 + $halfHeight - 3) {
                    throw "The pose is empty or crosses its quadrant: $row, $column"
                }
                $rect = [Drawing.Rectangle]::FromLTRB($left - 2, $top - 2, $right + 3, $bottom + 3)
                $maxWidth, $maxHeight = if ($IncludeRestAlternate) {
                    if ($column -eq 0) { 100.0, 67.0 } else { 89.0, 108.0 }
                } elseif ($IncludeCarryCultivateAlternate) {
                    if ($column -eq 0) { 89.0, 108.0 } else { 88.0, 102.0 }
                } else { 105.0, 92.0 }
                $scale = [Math]::Min($maxWidth / $rect.Width, $maxHeight / $rect.Height)
                $width = [int][Math]::Round($rect.Width * $scale)
                $height = [int][Math]::Round($rect.Height * $scale)
                $x = $column * $cell + [int][Math]::Floor(($cell - $width) / 2)
                $target = [Drawing.Rectangle]::new($x, $baseRows * $cell + $foot + 1 - $height, $width, $height)
                $graphics.DrawImage($source, $target, $rect, [Drawing.GraphicsUnit]::Pixel)
            }
            $atlas.Save((Join-Path $art "${name}_${outputVersion}.png"), [Drawing.Imaging.ImageFormat]::Png)
        }
        finally {
            if ($null -ne $graphics) { $graphics.Dispose() }
            $atlas.Dispose()
            $previous.Dispose()
        }
    }
}
finally { $source.Dispose() }

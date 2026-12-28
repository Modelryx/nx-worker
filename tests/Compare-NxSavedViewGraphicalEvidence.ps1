param(
    [Parameter(Mandatory)][string]$FullEvidence,
    [Parameter(Mandatory)][string]$ArrangementEvidence,
    [Parameter(Mandatory)][string]$ReferenceSetEvidence,
    [Parameter(Mandatory)][string]$EmptyEvidence
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$bitmaps = @()
$views = @()
try {
    foreach ($directory in @($FullEvidence, $ArrangementEvidence, $ReferenceSetEvidence, $EmptyEvidence)) {
        $manifest = Get-Content -LiteralPath (Join-Path $directory 'images/manifest.json') -Raw | ConvertFrom-Json
        $isometric = @($manifest.views | Where-Object { $_.viewType -eq 'saved' -and $_.viewName -eq 'Isometric' })
        if ($isometric.Count -ne 1) { throw 'Expected exactly one saved isometric camera.' }
        $views += $isometric[0]
        $bitmaps += [Drawing.Bitmap]::new((Join-Path $directory ('images/' + $isometric[0].file)))
    }
    for ($index = 1; $index -lt $bitmaps.Count; $index++) {
        if ($bitmaps[$index].Width -ne $bitmaps[0].Width -or $bitmaps[$index].Height -ne $bitmaps[0].Height) {
            throw 'Configuration comparison requires equal viewport dimensions.'
        }
        foreach ($field in @('orientation', 'origin', 'scale')) {
            $expected = @($views[0].$field)
            $actual = @($views[$index].$field)
            if ($expected.Count -ne $actual.Count) { throw 'Saved cameras differ across configuration captures.' }
            for ($coordinate = 0; $coordinate -lt $expected.Count; $coordinate++) {
                if ([Math]::Abs([double]$expected[$coordinate] - [double]$actual[$coordinate]) -gt 1e-8) {
                    throw 'Configuration export changed the saved camera framing.'
                }
            }
        }
    }
    # Compare real geometry against the same camera with an explicitly empty reference set.
    # Sample every fourth pixel and exclude the corner view triad; no image files are modified.
    $foreground = @(0, 0, 0)
    $serviceVsSubset = 0
    for ($y = 20; $y -lt $bitmaps[0].Height - 70; $y += 4) {
        for ($x = 150; $x -lt $bitmaps[0].Width - 20; $x += 4) {
            $background = $bitmaps[3].GetPixel($x, $y)
            $pixels = @($bitmaps[0].GetPixel($x, $y), $bitmaps[1].GetPixel($x, $y), $bitmaps[2].GetPixel($x, $y))
            for ($index = 0; $index -lt 3; $index++) {
                $pixel = $pixels[$index]
                $difference = [Math]::Abs([int]$pixel.R - $background.R) +
                    [Math]::Abs([int]$pixel.G - $background.G) + [Math]::Abs([int]$pixel.B - $background.B)
                if ($difference -gt 72) { $foreground[$index]++ }
            }
            $difference = [Math]::Abs([int]$pixels[1].R - $pixels[2].R) +
                [Math]::Abs([int]$pixels[1].G - $pixels[2].G) + [Math]::Abs([int]$pixels[1].B - $pixels[2].B)
            if ($difference -gt 72) { $serviceVsSubset++ }
        }
    }
    if ($foreground[2] -lt 200 -or $foreground[0] -lt $foreground[2] * 1.2) {
        throw "Reference-set export did not remove the other component: full=$($foreground[0]), subset=$($foreground[2])."
    }
    if ($foreground[1] -le $foreground[2] -or $serviceVsSubset -lt 10) {
        throw 'Arrangement capture did not retain the assembly-owned body excluded by the selected reference set.'
    }
    $result = @{fullForegroundSamples=$foreground[0]; arrangementForegroundSamples=$foreground[1];
        referenceSetForegroundSamples=$foreground[2]; arrangementVsReferenceSetDifferences=$serviceVsSubset;
        width=$bitmaps[0].Width; height=$bitmaps[0].Height; pixelStride=4; cameraPreserved=$true}
    $result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $FullEvidence 'verified-pixels.json')
    'PASS: rendered geometry respects arrangement and reference-set selection with unchanged saved cameras.'
} finally {
    foreach ($bitmap in $bitmaps) { $bitmap.Dispose() }
}

param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$root = (Resolve-Path $Directory).Path
[void][Reflection.Assembly]::LoadFrom("$root\ElevationScale.Core.dll")
[void][Reflection.Assembly]::LoadFrom("$root\ElevationScale.UI.dll")
$box = New-Object ElevationScale.UI.PreviewBox
$image = New-Object Drawing.Bitmap(420,360)
try {
    $box.Size = $image.Size
    $box.Show((New-Object ElevationScale.Core.RulerDefinition),1.0,$false)
    if (!$box.HasValidPreview) { throw 'Invalid fixture' }
    $center = New-Object Drawing.Point(210,180)
    $hash = (Get-FileHash "$root\ElevationScale.UI.dll").Hash
    for ($round=0; $round -le 9; $round++) {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        for ($i=0; $i -lt 100; $i++) {
            $box.ZoomAt($center,120)
            $box.DrawToBitmap($image,$box.ClientRectangle)
            $box.ZoomAt($center,-120)
            $box.DrawToBitmap($image,$box.ClientRectangle)
        }
        $timer.Stop()
        if (!$box.HasValidPreview -or [Math]::Abs($box.Zoom-1) -gt 1e-6) { throw 'Preview drift' }
        if ($round) {
            [pscustomobject]@{ UI=$hash; Round=$round; Frames=200; Milliseconds=$timer.Elapsed.TotalMilliseconds }
        }
    }
} finally {
    $box.Dispose()
    $image.Dispose()
}

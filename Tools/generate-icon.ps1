$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$outPath = Join-Path $repo 'icon.png'

Add-Type -AssemblyName System.Drawing

$size = 256
$bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($bmp)
try {
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic

    # Deep maritime night gradient backdrop
    $bgRect = New-Object System.Drawing.Rectangle(0, 0, $size, $size)
    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.Point(0, 0)),
        (New-Object System.Drawing.Point($size, $size)),
        [System.Drawing.Color]::FromArgb(255, 11, 24, 46),
        [System.Drawing.Color]::FromArgb(255, 22, 52, 84))
    $g.FillRectangle($bgBrush, $bgRect)
    $bgBrush.Dispose()

    # Warm candlelit vignette behind parchment
    $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glowPath.AddEllipse(24, 24, 208, 208)
    $pgb = New-Object System.Drawing.Drawing2D.PathGradientBrush($glowPath)
    $pgb.CenterColor = [System.Drawing.Color]::FromArgb(135, 246, 194, 112)
    $pgb.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 246, 174, 82))
    $g.FillEllipse($pgb, 24, 24, 208, 208)
    $pgb.Dispose()
    $glowPath.Dispose()

    # Drop shadow under unrolled Herald scroll
    $shadowBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(95, 4, 8, 16))
    $g.FillRectangle($shadowBrush, 52, 46, 146, 174)
    $shadowBrush.Dispose()

    # Top and bottom wooden scroll dowels + parchment body
    $woodBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 96, 56, 30))
    $woodOutline = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(235, 42, 22, 10), [float]2.0)

    $topRollRect = New-Object System.Drawing.RectangleF(38, 36, 166, 20)
    $botRollRect = New-Object System.Drawing.RectangleF(38, 200, 166, 20)
    $g.FillRectangle($woodBrush, 34, 41, 174, 10)
    $g.FillRectangle($woodBrush, 34, 205, 174, 10)
    $woodBrush.Dispose()

    # Unrolled warm parchment sheet
    $parchBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.Point(48, 46)),
        (New-Object System.Drawing.Point(194, 210)),
        [System.Drawing.Color]::FromArgb(255, 244, 228, 192),
        [System.Drawing.Color]::FromArgb(255, 216, 189, 142))
    $g.FillRectangle($parchBrush, 48, 46, 146, 164)
    $parchBrush.Dispose()

    # Curled scroll top/bottom rolls
    $curlBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.Point(42, 36)),
        (New-Object System.Drawing.Point(42, 56)),
        [System.Drawing.Color]::FromArgb(255, 232, 210, 168),
        [System.Drawing.Color]::FromArgb(255, 182, 148, 102))
    $g.FillRectangle($curlBrush, $topRollRect)
    $g.DrawRectangle($woodOutline, $topRollRect.X, $topRollRect.Y, $topRollRect.Width, $topRollRect.Height)
    $g.FillRectangle($curlBrush, $botRollRect)
    $g.DrawRectangle($woodOutline, $botRollRect.X, $botRollRect.Y, $botRollRect.Width, $botRollRect.Height)
    $curlBrush.Dispose()

    # Parchment border edges
    $parchOutline = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(230, 86, 56, 30), [float]2.0)
    $g.DrawLine($parchOutline, [float]48, [float]56, [float]48, [float]200)
    $g.DrawLine($parchOutline, [float]194, [float]56, [float]194, [float]200)
    $parchOutline.Dispose()
    $woodOutline.Dispose()

    # Sepia ink title bar & herald dispatch lines
    $titlePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(225, 92, 46, 24), [float]5.0)
    $titlePen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $titlePen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawLine($titlePen, [float]66, [float]76, [float]152, [float]76)
    $titlePen.Dispose()

    $inkPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(190, 58, 38, 22), [float]3.4)
    $inkPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $inkPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    foreach ($lineSpec in @(@(98, 174), @(114, 158), @(130, 168), @(146, 136), @(162, 146))) {
        [float]$ly = $lineSpec[0]
        [float]$lx2 = $lineSpec[1]
        $g.DrawLine($inkPen, [float]66, $ly, $lx2, $ly)
    }
    $inkPen.Dispose()

    # Crimson unread wax seal at lower right of parchment
    [float]$sx = 166.0
    [float]$sy = 178.0
    $sealShadow = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(80, 40, 12, 8))
    $g.FillEllipse($sealShadow, [float]($sx - 18), [float]($sy - 16), [float]38, [float]38)
    $sealShadow.Dispose()

    $sealBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 198, 38, 26))
    $g.FillEllipse($sealBrush, [float]($sx - 19), [float]($sy - 19), [float]38, [float]38)
    $sealBrush.Dispose()

    $sealInnerPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(220, 248, 128, 96), [float]2.0)
    $g.DrawEllipse($sealInnerPen, [float]($sx - 12), [float]($sy - 12), [float]24, [float]24)
    $sealInnerPen.Dispose()

    # Ivory feather quill resting diagonally across the right edge
    $quillPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $quillPath.AddBezier([float]174, [float]162, [float]204, [float]128, [float]226, [float]86, [float]230, [float]54)
    $quillPath.AddBezier([float]230, [float]54, [float]210, [float]68, [float]188, [float]104, [float]174, [float]162)
    $quillPath.CloseFigure()

    $quillBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(250, 248, 246, 238))
    $quillPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(230, 82, 54, 34), [float]1.6)
    $g.FillPath($quillBrush, $quillPath)
    $g.DrawPath($quillPen, $quillPath)
    $quillBrush.Dispose()
    $quillPen.Dispose()
    $quillPath.Dispose()

    $shaftPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(235, 126, 86, 46), [float]2.2)
    $shaftPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $shaftPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawLine($shaftPen, [float]168, [float]170, [float]228, [float]56)
    $shaftPen.Dispose()

    $bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
    Write-Host "Generated $outPath (${size}x${size})"
}
finally {
    $g.Dispose()
    $bmp.Dispose()
}

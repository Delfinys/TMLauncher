Add-Type -AssemblyName System.Drawing

$outDir = Join-Path $PSScriptRoot '..\src\Tmlauncher.App\Assets\Brand'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

function New-Background {
    param([string]$Path)
    $w = 1920; $h = 1080
    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias

    # base vertical gradient
    $rect = New-Object System.Drawing.Rectangle(0, 0, $w, $h)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect,
        [System.Drawing.ColorTranslator]::FromHtml('#090d0b'),
        [System.Drawing.ColorTranslator]::FromHtml('#151b18'), 90)
    $g.FillRectangle($grad, $rect)

    # distant golden glow (ember)
    $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glowPath.AddEllipse(1400, 700, 900, 500)
    $glowBrush = New-Object System.Drawing.Drawing2D.PathGradientBrush($glowPath)
    $glowBrush.CenterColor = [System.Drawing.Color]::FromArgb(38, 197, 137, 51)
    $glowBrush.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 197, 137, 51))
    $g.FillPath($glowBrush, $glowPath)

    # moon
    $moonPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $moonPath.AddEllipse(1480, 150, 180, 180)
    $moonBrush = New-Object System.Drawing.Drawing2D.PathGradientBrush($moonPath)
    $moonBrush.CenterColor = [System.Drawing.Color]::FromArgb(90, 242, 237, 224)
    $moonBrush.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 242, 237, 224))
    $g.FillPath($moonBrush, $moonPath)

    # fog bands
    for ($i = 0; $i -lt 4; $i++) {
        $y = 520 + $i * 70
        $fogRect = New-Object System.Drawing.Rectangle(-100, $y, $w + 200, 120)
        $fog = New-Object System.Drawing.Drawing2D.LinearGradientBrush($fogRect,
            [System.Drawing.Color]::FromArgb(0, 144, 158, 150),
            [System.Drawing.Color]::FromArgb(16, 144, 158, 150), 90)
        $fog.SetSigmaBellShape(0.5)
        $g.FillRectangle($fog, $fogRect)
        $fog.Dispose()
    }

    # tree silhouettes, three layers
    $rand = New-Object System.Random(42)
    $layers = @(
        @{ y = 880; maxH = 330; color = [System.Drawing.Color]::FromArgb(230, 8, 12, 10); step = 95 },
        @{ y = 960; maxH = 260; color = [System.Drawing.Color]::FromArgb(255, 10, 15, 12); step = 70 },
        @{ y = 1040; maxH = 200; color = [System.Drawing.Color]::FromArgb(255, 6, 9, 7); step = 52 }
    )

    foreach ($layer in $layers) {
        for ($x = -60; $x -lt ($w + 60); $x += $layer.step) {
            $hgt = $layer.maxH * (0.55 + $rand.NextDouble() * 0.5)
            $baseY = $layer.y
            $topY = $baseY - $hgt

            # trunk
            $trunkBrush = New-Object System.Drawing.SolidBrush($layer.color)
            $g.FillRectangle($trunkBrush, $x - 4, $topY + $hgt * 0.55, 8, $hgt * 0.5)

            # three tiers of needles
            for ($t = 0; $t -lt 3; $t++) {
                $tierTop = $topY + $t * ($hgt * 0.18)
                $tierW = 26 + $t * 26
                $tierH = $hgt * 0.42
                $pts = @(
                    (New-Object System.Drawing.PointF(($x), $tierTop)),
                    (New-Object System.Drawing.PointF(($x - $tierW), ($tierTop + $tierH))),
                    (New-Object System.Drawing.PointF(($x + $tierW), ($tierTop + $tierH)))
                )
                $g.FillPolygon($trunkBrush, $pts)
            }
            $trunkBrush.Dispose()
        }
    }

    # vignette
    $vignette = New-Object System.Drawing.Drawing2D.GraphicsPath
    $vignette.AddRectangle($rect)
    $vg = New-Object System.Drawing.Drawing2D.PathGradientBrush($vignette)
    $vg.CenterColor = [System.Drawing.Color]::FromArgb(0, 0, 0, 0)
    $vg.SurroundColors = @([System.Drawing.Color]::FromArgb(150, 0, 0, 0))
    $g.FillRectangle($vg, $rect)

    $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    Write-Host "background -> $Path"
}

function New-Logo {
    param([string]$Path)
    $size = 512
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::FromArgb(0, 0, 0, 0))

    $gold = [System.Drawing.ColorTranslator]::FromHtml('#c58933')
    $goldLight = [System.Drawing.ColorTranslator]::FromHtml('#e0a33e')
    $dark = [System.Drawing.ColorTranslator]::FromHtml('#0d110f')
    $subtle = [System.Drawing.ColorTranslator]::FromHtml('#232c28')

    # outer ring
    $ringPen = New-Object System.Drawing.Pen($gold, 14)
    $g.DrawEllipse($ringPen, 24, 24, 464, 464)
    $innerPen = New-Object System.Drawing.Pen($subtle, 3)
    $g.DrawEllipse($innerPen, 52, 52, 408, 408)

    # subtle inner disc
    $discBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(36, 13, 17, 15))
    $g.FillEllipse($discBrush, 54, 54, 404, 404)

    # star
    $starBrush = New-Object System.Drawing.SolidBrush($goldLight)
    $star = @(
        (New-Object System.Drawing.PointF(256, 90)),
        (New-Object System.Drawing.PointF(270, 128)),
        (New-Object System.Drawing.PointF(310, 128)),
        (New-Object System.Drawing.PointF(278, 152)),
        (New-Object System.Drawing.PointF(290, 192)),
        (New-Object System.Drawing.PointF(256, 168)),
        (New-Object System.Drawing.PointF(222, 192)),
        (New-Object System.Drawing.PointF(234, 152)),
        (New-Object System.Drawing.PointF(202, 128)),
        (New-Object System.Drawing.PointF(242, 128))
    )
    $g.FillPolygon($starBrush, $star)

    # three pines
    $treeBrush = New-Object System.Drawing.SolidBrush($gold)
    $treeDark = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 197, 137, 51))
    $trees = @(
        @{ x = 256; top = 205; w = 120; h = 250 },
        @{ x = 165; top = 285; w = 82; h = 170 },
        @{ x = 347; top = 285; w = 82; h = 170 }
    )
    foreach ($t in $trees) {
        $x = $t.x; $top = $t.top; $tw = $t.w; $th = $t.h
        for ($k = 0; $k -lt 3; $k++) {
            $ty = $top + $k * ($th * 0.20)
            $kw = $tw * (0.55 + $k * 0.22)
            $kh = $th * 0.46
            $pts = @(
                (New-Object System.Drawing.PointF($x, $ty)),
                (New-Object System.Drawing.PointF(($x - $kw / 2), ($ty + $kh))),
                (New-Object System.Drawing.PointF(($x + $kw / 2), ($ty + $kh)))
            )
            $g.FillPolygon($treeBrush, $pts)
        }
        $g.FillRectangle($treeBrush, $x - 7, $top + $th * 0.72, 14, $th * 0.36)
    }

    $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    Write-Host "logo -> $Path"
}

New-Background -Path (Join-Path $outDir 'background.png')
New-Logo -Path (Join-Path $outDir 'logo.png')

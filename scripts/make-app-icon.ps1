<#
.SYNOPSIS
    Собирает мультиразмерный app.ico из PNG-логотипа.

.DESCRIPTION
    Берёт исходный PNG (круглый медальон с прозрачным фоном), обрезает прозрачные
    поля по альфа-каналу, вписывает в квадрат по центру и сохраняет ICO с
    размерами 16, 32, 48 и 256 px. Каждый кадр хранится как PNG (Vista+),
    поэтому прозрачность за пределами круга сохраняется.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\make-app-icon.ps1 `
        -Source "E:\OSPanel\home\tm.local\public\img\main\LogoCat.png"
#>
param(
    [Parameter(Mandatory = $true)]
    [string]$Source,

    [string]$Destination = '',

    [int[]]$Sizes = @(16, 32, 48, 256)
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

if ([string]::IsNullOrWhiteSpace($Destination)) {
    $scriptDir = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
    $Destination = Join-Path $scriptDir '..\src\Tmlauncher.App\Assets\Brand\app.ico'
}

if (-not (Test-Path -LiteralPath $Source)) {
    throw "Не найден исходный файл: $Source"
}

function Get-AlphaBounds {
    param([System.Drawing.Bitmap]$Bitmap, [int]$Threshold = 8)

    $minX = $Bitmap.Width
    $minY = $Bitmap.Height
    $maxX = -1
    $maxY = -1

    $rect = New-Object System.Drawing.Rectangle 0, 0, $Bitmap.Width, $Bitmap.Height
    $data = $Bitmap.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
        [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        $stride = $data.Stride
        $bytes = New-Object byte[] ($stride * $Bitmap.Height)
        [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $bytes, 0, $bytes.Length)

        for ($y = 0; $y -lt $Bitmap.Height; $y++) {
            $row = $y * $stride
            for ($x = 0; $x -lt $Bitmap.Width; $x++) {
                if ($bytes[$row + $x * 4 + 3] -gt $Threshold) {
                    if ($x -lt $minX) { $minX = $x }
                    if ($x -gt $maxX) { $maxX = $x }
                    if ($y -lt $minY) { $minY = $y }
                    if ($y -gt $maxY) { $maxY = $y }
                }
            }
        }
    }
    finally {
        $Bitmap.UnlockBits($data)
    }

    if ($maxX -lt 0) {
        return New-Object System.Drawing.Rectangle 0, 0, $Bitmap.Width, $Bitmap.Height
    }

    return New-Object System.Drawing.Rectangle $minX, $minY, ($maxX - $minX + 1), ($maxY - $minY + 1)
}

function New-SquareBitmap {
    param([System.Drawing.Image]$Image, [System.Drawing.Rectangle]$Crop, [int]$Size)

    $bitmap = New-Object System.Drawing.Bitmap $Size, $Size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.Clear([System.Drawing.Color]::Transparent)
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $graphics.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality

        # Вписываем вырезанный квадрат в кадр, сохраняя пропорции.
        $scale = [Math]::Min($Size / $Crop.Width, $Size / $Crop.Height)
        $drawW = [int][Math]::Round($Crop.Width * $scale)
        $drawH = [int][Math]::Round($Crop.Height * $scale)
        $drawX = [int][Math]::Floor(($Size - $drawW) / 2)
        $drawY = [int][Math]::Floor(($Size - $drawH) / 2)

        $destRect = New-Object System.Drawing.Rectangle $drawX, $drawY, $drawW, $drawH
        $graphics.DrawImage($Image, $destRect, $Crop.X, $Crop.Y, $Crop.Width, $Crop.Height,
            [System.Drawing.GraphicsUnit]::Pixel)
    }
    finally {
        $graphics.Dispose()
    }

    return $bitmap
}

$sourceImage = [System.Drawing.Bitmap]::FromFile((Resolve-Path -LiteralPath $Source))
try {
    $bounds = Get-AlphaBounds -Bitmap $sourceImage
    Write-Host "Источник: $($sourceImage.Width)x$($sourceImage.Height), непрозрачная область: $($bounds.Width)x$($bounds.Height)"

    # Квадрат по большей стороне содержимого, по центру.
    $side = [Math]::Max($bounds.Width, $bounds.Height)
    $crop = New-Object System.Drawing.Rectangle `
        ($bounds.X - [int](($side - $bounds.Width) / 2)), `
        ($bounds.Y - [int](($side - $bounds.Height) / 2)), `
        $side, $side

    $frames = @()
    foreach ($size in ($Sizes | Sort-Object)) {
        $bitmap = New-SquareBitmap -Image $sourceImage -Crop $crop -Size $size
        try {
            $stream = New-Object System.IO.MemoryStream
            $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
            $frames += [pscustomobject]@{ Size = $size; Data = $stream.ToArray() }
            $stream.Dispose()
        }
        finally {
            $bitmap.Dispose()
        }
    }
}
finally {
    $sourceImage.Dispose()
}

$destinationPath = [System.IO.Path]::GetFullPath($Destination)
$destinationDir = [System.IO.Path]::GetDirectoryName($destinationPath)
if (-not (Test-Path -LiteralPath $destinationDir)) {
    New-Item -ItemType Directory -Path $destinationDir -Force | Out-Null
}

$file = [System.IO.File]::Create($destinationPath)
$writer = New-Object System.IO.BinaryWriter $file
try {
    # ICONDIR
    $writer.Write([uint16]0)              # reserved
    $writer.Write([uint16]1)              # type: icon
    $writer.Write([uint16]$frames.Count)  # image count

    $offset = 6 + 16 * $frames.Count
    foreach ($frame in $frames) {
        $dim = if ($frame.Size -ge 256) { 0 } else { $frame.Size }
        $writer.Write([byte]$dim)         # width
        $writer.Write([byte]$dim)         # height
        $writer.Write([byte]0)            # palette count
        $writer.Write([byte]0)            # reserved
        $writer.Write([uint16]1)          # color planes
        $writer.Write([uint16]32)         # bits per pixel
        $writer.Write([uint32]$frame.Data.Length)
        $writer.Write([uint32]$offset)
        $offset += $frame.Data.Length
    }

    foreach ($frame in $frames) {
        $writer.Write($frame.Data)
    }
}
finally {
    $writer.Dispose()
    $file.Dispose()
}

$info = Get-Item -LiteralPath $destinationPath
Write-Host "Готово: $destinationPath ($($info.Length) байт, размеры: $(($frames | ForEach-Object { $_.Size }) -join ', '))"

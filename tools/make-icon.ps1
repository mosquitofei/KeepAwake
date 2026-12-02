# Draw the KeepAwake application icon and write a multi-size .ico file.
# ASCII only (Windows PowerShell without a BOM reads .ps1 as ANSI).
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\make-icon.ps1
[CmdletBinding()]
param(
  [string]$Out = ''
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
if ($Out -eq '') { $Out = Join-Path $root 'assets\app.ico' }
$outDir = Split-Path -Parent $Out
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir | Out-Null }

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$pngs = @()
foreach ($size in $sizes) {
  $bitmap = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
  $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
  $graphics.Clear([System.Drawing.Color]::Transparent)

  $crescent = New-Object System.Drawing.Drawing2D.GraphicsPath
  $crescent.FillMode = [System.Drawing.Drawing2D.FillMode]::Alternate
  $crescent.AddEllipse([single]($size * 0.06), [single]($size * 0.14), [single]($size * 0.62), [single]($size * 0.62))
  $crescent.AddEllipse([single]($size * 0.24), [single]($size * 0.02), [single]($size * 0.56), [single]($size * 0.56))
  $moonBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(74, 111, 165))
  $graphics.FillPath($moonBrush, $crescent)

  $dotBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(227, 163, 58))
  $graphics.FillEllipse($dotBrush, [single]($size * 0.66), [single]($size * 0.66), [single]($size * 0.28), [single]($size * 0.28))

  $stream = New-Object System.IO.MemoryStream
  $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
  $pngs += , $stream.ToArray()

  $graphics.Dispose()
  $bitmap.Dispose()
  $stream.Dispose()
  $crescent.Dispose()
  $moonBrush.Dispose()
  $dotBrush.Dispose()
}

$iconStream = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter($iconStream)
$writer.Write([uint16]0)                 # reserved
$writer.Write([uint16]1)                 # type: icon
$writer.Write([uint16]$sizes.Count)      # image count

$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $size = $sizes[$i]
  $bytes = $pngs[$i]
  $dimension = if ($size -ge 256) { 0 } else { $size }
  $writer.Write([byte]$dimension)        # width
  $writer.Write([byte]$dimension)        # height
  $writer.Write([byte]0)                 # palette count
  $writer.Write([byte]0)                 # reserved
  $writer.Write([uint16]1)               # color planes
  $writer.Write([uint16]32)              # bits per pixel
  $writer.Write([uint32]$bytes.Length)   # image size
  $writer.Write([uint32]$offset)         # image offset
  $offset += $bytes.Length
}
foreach ($bytes in $pngs) { $writer.Write($bytes) }
$writer.Flush()

[System.IO.File]::WriteAllBytes($Out, $iconStream.ToArray())
$writer.Dispose()
$iconStream.Dispose()

$info = Get-Item $Out
Write-Output ("icon written: " + $info.FullName + " (" + $info.Length + " bytes, " + $sizes.Count + " sizes)")

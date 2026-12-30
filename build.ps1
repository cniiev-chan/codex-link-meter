$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$base = $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$target = Join-Path $base 'CodexLinkMeter.exe'
$icon = Join-Path $base 'meter.ico'
$bmp = [Drawing.Bitmap]::new(64,64)
$g = [Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
$background = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(21,58,61))
$g.FillEllipse($background,1,1,62,62)
$pen = [Drawing.Pen]::new([Drawing.Color]::FromArgb(83,225,187),4)
$pen.LineJoin = [Drawing.Drawing2D.LineJoin]::Round
$pen.StartCap = [Drawing.Drawing2D.LineCap]::Round
$pen.EndCap = [Drawing.Drawing2D.LineCap]::Round
$g.DrawLines($pen, [Drawing.Point[]]@(
  [Drawing.Point]::new(9,34),[Drawing.Point]::new(20,34),[Drawing.Point]::new(26,18),
  [Drawing.Point]::new(35,48),[Drawing.Point]::new(43,27),[Drawing.Point]::new(48,34),[Drawing.Point]::new(55,34)))
$stream = [IO.MemoryStream]::new()
$bmp.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
$writer = [IO.BinaryWriter]::new([IO.File]::Create($icon))
try {
  $writer.Write([byte[]](0,0,1,0,1,0,64,64,0,0,1,0,32,0))
  $writer.Write([int]$stream.Length)
  $writer.Write([int]22)
  $writer.Write($stream.ToArray())
} finally {
  $writer.Dispose()
  $stream.Dispose()
  $pen.Dispose()
  $background.Dispose()
  $g.Dispose()
  $bmp.Dispose()
}
& $compiler /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /r:System.Security.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll "/win32icon:$icon" "/out:$target" (Join-Path $base 'Network.cs') (Join-Path $base 'CodexStatus.cs') (Join-Path $base 'Repair.cs') (Join-Path $base 'Doctor.cs') (Join-Path $base 'Monitor.cs')
if($LASTEXITCODE -ne 0) { throw "Build failed" }
Get-Item -LiteralPath $target | Select-Object Name,Length,LastWriteTime

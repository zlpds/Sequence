param(
    [string]$OutputPath = (Join-Path $PSScriptRoot "..\src\Sequence.App\Assets\Sequence.ico"),
    [string]$PreviewPath = (Join-Path $PSScriptRoot "..\src\Sequence.App\Assets\Sequence.png")
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase

$Config = @{
    Sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
    Background = "#161618"
    Border = "#3C3C43"
    Accent = "#6CB8F0"
    Mark = "M 0,9 C 0,3 4,0 9,0 L 16,0 L 16,5 L 9,5 C 7,5 5,6.5 5,9 C 5,11.5 7,13 9,13 L 11,13 C 15,13 18,15.5 18,19.5 C 18,24 14.5,27 10,27 L 2,27 L 2,22 L 10,22 C 11.6,22 13,21 13,19.5 C 13,18 11.6,17 10,17 L 9,17 C 4,17 0,14 0,9 Z"
}

$Geometry = [Windows.Media.Geometry]::Parse($Config.Mark)
$Geometry.Freeze()
$BackgroundBrush = [Windows.Media.SolidColorBrush]::new([Windows.Media.ColorConverter]::ConvertFromString($Config.Background))
$BorderBrush = [Windows.Media.SolidColorBrush]::new([Windows.Media.ColorConverter]::ConvertFromString($Config.Border))
$AccentBrush = [Windows.Media.SolidColorBrush]::new([Windows.Media.ColorConverter]::ConvertFromString($Config.Accent))
$BackgroundBrush.Freeze()
$BorderBrush.Freeze()
$AccentBrush.Freeze()

function New-IconFrame([int]$Size) {
    $Visual = [Windows.Media.DrawingVisual]::new()
    $Context = $Visual.RenderOpen()
    $BorderWidth = [Math]::Max(1, $Size / 64)
    $Inset = $BorderWidth / 2
    $Bounds = [Windows.Rect]::new($Inset, $Inset, $Size - $BorderWidth, $Size - $BorderWidth)
    $Radius = $Size * 0.18
    $BorderPen = [Windows.Media.Pen]::new($BorderBrush, $BorderWidth)
    $Context.DrawRoundedRectangle($BackgroundBrush, $BorderPen, $Bounds, $Radius, $Radius)

    $Scale = $Size * 0.7 / 27
    $MarkWidth = 18 * $Scale
    $MarkHeight = 27 * $Scale
    $Context.PushTransform([Windows.Media.TranslateTransform]::new(($Size - $MarkWidth) / 2, ($Size - $MarkHeight) / 2))
    $Context.PushTransform([Windows.Media.ScaleTransform]::new($Scale, $Scale))
    $Context.DrawGeometry($AccentBrush, $null, $Geometry)
    $Context.Pop()
    $Context.Pop()
    $Context.Close()

    $Bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($Size, $Size, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $Bitmap.Render($Visual)
    $Encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $Encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($Bitmap))
    $Stream = [IO.MemoryStream]::new()
    $Encoder.Save($Stream)
    return ,$Stream.ToArray()
}

$OutputPath = [IO.Path]::GetFullPath($OutputPath)
$PreviewPath = [IO.Path]::GetFullPath($PreviewPath)
$OutputDirectory = [IO.Path]::GetDirectoryName($OutputPath)
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$Frames = [Collections.Generic.List[byte[]]]::new()
foreach ($Size in $Config.Sizes) {
    $Frames.Add((New-IconFrame $Size))
}
$Stream = [IO.File]::Create($OutputPath)
$Writer = [IO.BinaryWriter]::new($Stream)
try {
    $Writer.Write([uint16]0)
    $Writer.Write([uint16]1)
    $Writer.Write([uint16]$Config.Sizes.Count)
    $Offset = 6 + 16 * $Config.Sizes.Count
    for ($Index = 0; $Index -lt $Config.Sizes.Count; $Index++) {
        $Size = $Config.Sizes[$Index]
        $Writer.Write([byte]$(if ($Size -eq 256) { 0 } else { $Size }))
        $Writer.Write([byte]$(if ($Size -eq 256) { 0 } else { $Size }))
        $Writer.Write([byte]0)
        $Writer.Write([byte]0)
        $Writer.Write([uint16]1)
        $Writer.Write([uint16]32)
        $Writer.Write([uint32]$Frames[$Index].Length)
        $Writer.Write([uint32]$Offset)
        $Offset += $Frames[$Index].Length
    }

    foreach ($Frame in $Frames) {
        $Writer.Write($Frame)
    }
}
finally {
    $Writer.Dispose()
    $Stream.Dispose()
}

[IO.File]::WriteAllBytes($PreviewPath, $Frames[-1])

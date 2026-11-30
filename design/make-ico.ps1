# Packs the icon-<size>.png files in this folder into src\Povestitor\Assets\povestitor.ico.
# Re-run after re-exporting the PNGs from povestitor-icon.vectorcraft.
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$target = Join-Path $here '..\src\Povestitor\Assets\povestitor.ico'
$sizes = 16, 24, 32, 48, 64, 256

$images = foreach ($size in $sizes) {
    [pscustomobject]@{ Size = $size; Bytes = [IO.File]::ReadAllBytes((Join-Path $here "icon-$size.png")) }
}

$stream = New-Object IO.MemoryStream
$writer = New-Object IO.BinaryWriter($stream)
$writer.Write([uint16]0)                  # reserved
$writer.Write([uint16]1)                  # type: icon
$writer.Write([uint16]$images.Count)

$offset = 6 + 16 * $images.Count
foreach ($image in $images) {
    $dimension = if ($image.Size -ge 256) { 0 } else { $image.Size }
    $writer.Write([byte]$dimension)       # width  (0 means 256)
    $writer.Write([byte]$dimension)       # height
    $writer.Write([byte]0)                # palette colours
    $writer.Write([byte]0)                # reserved
    $writer.Write([uint16]1)              # colour planes
    $writer.Write([uint16]32)             # bits per pixel
    $writer.Write([uint32]$image.Bytes.Length)
    $writer.Write([uint32]$offset)
    $offset += $image.Bytes.Length
}
foreach ($image in $images) { $writer.Write($image.Bytes) }
$writer.Flush()

[IO.File]::WriteAllBytes($target, $stream.ToArray())
"Wrote $target ($($stream.Length) bytes, sizes: $($sizes -join ', '))"

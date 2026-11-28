# Writes icon.ico (the exe, the installer and the Settings window) from the tray icon's art:
# a white monitor with a green pulse line on a cyan-violet-pink tile, drawn by TrayArt in
# src\App.cs. Each size (16/24/32/48/64/256 px) is drawn at that size, so the small ones stay
# crisp. Builds PCManager.exe into a temp folder first and loads its TrayArt, so the art has one
# source. Run after changing TrayArt; the .ico is committed.
#   powershell -ExecutionPolicy Bypass -File make-icon.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("pcm-icon-" + [Guid]::NewGuid().ToString('N'))
& cmd /c "`"$PSScriptRoot\build.cmd`" `"$tmp`"" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "build failed" }
$asm = [System.Reflection.Assembly]::LoadFrom((Join-Path $tmp 'PCManager.exe'))
$draw = $asm.GetType('PCManager.TrayArt').GetMethod('Draw')

# One image: 256 px as PNG (as Windows expects), the others as 32-bit DIBs with an AND mask,
# which every reader of .ico files understands.
function Get-IconImage([int]$size) {
    $bmp = $draw.Invoke($null, @($size))
    try {
        if ($size -ge 256) {
            $ms = New-Object System.IO.MemoryStream
            $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
            return , $ms.ToArray()
        }
        $ms = New-Object System.IO.MemoryStream
        $bw = New-Object System.IO.BinaryWriter $ms
        $maskStride = [int]([Math]::Ceiling($size / 32.0) * 4)
        $bw.Write([int]40); $bw.Write([int]$size); $bw.Write([int]($size * 2))
        $bw.Write([int16]1); $bw.Write([int16]32); $bw.Write([int]0)
        $bw.Write([int]($size * $size * 4 + $maskStride * $size)); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0)
        $mask = New-Object byte[] ($maskStride * $size)
        for ($y = $size - 1; $y -ge 0; $y--) {     # bottom-up rows
            $row = $size - 1 - $y
            for ($x = 0; $x -lt $size; $x++) {
                $c = $bmp.GetPixel($x, $y)
                $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
                if ($c.A -eq 0) { $mask[$row * $maskStride + [int][Math]::Floor($x / 8)] = $mask[$row * $maskStride + [int][Math]::Floor($x / 8)] -bor (0x80 -shr ($x % 8)) }
            }
        }
        $bw.Write($mask)
        $bw.Flush()
        return , $ms.ToArray()
    }
    finally { $bmp.Dispose() }
}

$sizes = 16, 24, 32, 48, 64, 256
$images = foreach ($s in $sizes) { , (Get-IconImage $s) }

$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $images[$i].Length
    $b = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$b); $bw.Write([byte]$b)
    $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$len); $bw.Write([uint32]$offset)
    $offset += $len
}
foreach ($img in $images) { $bw.Write($img) }
$bw.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'icon.ico'), $out.ToArray())
"Wrote icon.ico ($($out.Length) bytes): $($sizes -join ', ') px"
# The temp build stays loaded in this PowerShell; it's removed when Windows clears the temp folder.

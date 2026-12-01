# 生成 DiskThinner 的应用图标：多尺寸 .ico（主程序和所有窗口用）和同样图形的 .svg（原型和文档用）。
# 图形：蓝色圆角方块上一个白色的磁盘占用环；右上角一段绿色的扇区向外移开，表示"腾出来的空间"。
# 小尺寸（24 像素及以下）环更粗、缺口更大、绿色扇区不移开，保证 16 像素下也认得出来。
# 用法：pwsh -File tools\icon\make-icon.ps1 [-Preview <预览图 png 的路径>]
#   输出 src\DiskThinner.App\Resources\DiskThinner.ico 和 DiskThinner.svg。
param([string] $Preview)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$outDir = Join-Path $root 'src\DiskThinner.App\Resources'
New-Item -ItemType Directory -Force $outDir | Out-Null

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$tileTop = '#2b88e6'
$tileBottom = '#0a56a6'
$ringColor = '#ffffff'
$freedColor = '#6fe3a5'
$freedCenter = -45.0   # 绿色扇区的中心角度（度，顺时针，0 = 向右），在右上角
$freedSpan = 70.0

function Geometry([int] $size) {
    $pad = [Math]::Max(1, [Math]::Round($size / 32.0))
    $t = $size - 2 * $pad
    $small = $size -le 24
    $explode = if ($small) { 0.0 } else { $t * 0.045 }
    $rad = [Math]::PI / 180
    [pscustomobject]@{
        Pad     = [double]$pad
        Tile    = [double]$t
        Radius  = $t * 0.22
        Outer   = $t * $(if ($small) { 0.39 } else { 0.36 })
        Inner   = $t * $(if ($small) { 0.18 } else { 0.20 })
        Gap     = $(if ($small) { 16.0 } else { 10.0 })
        # 绿色扇区沿中心方向移开的距离；整个环往反方向挪一半，看起来居中
        Dx      = $explode * [Math]::Cos($freedCenter * $rad)
        Dy      = $explode * [Math]::Sin($freedCenter * $rad)
        Cx      = $pad + $t / 2 - 0.5 * $explode * [Math]::Cos($freedCenter * $rad)
        Cy      = $pad + $t / 2 - 0.5 * $explode * [Math]::Sin($freedCenter * $rad)
    }
}

# 占用环（白色）和腾出来的扇区（绿色）的起止角度
function Arcs($geo) {
    $freedStart = $freedCenter - $freedSpan / 2
    $usedStart = $freedCenter + $freedSpan / 2 + $geo.Gap
    [pscustomobject]@{
        UsedStart = $usedStart; UsedSweep = 360 - $freedSpan - 2 * $geo.Gap
        FreedStart = $freedStart; FreedSweep = $freedSpan
    }
}

function Color([string] $html) { [System.Drawing.ColorTranslator]::FromHtml($html) }

function RoundRectPath([double] $x, [double] $y, [double] $w, [double] $h, [double] $r) {
    $p = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $d = [float](2 * $r)
    $p.AddArc([float]$x, [float]$y, $d, $d, 180, 90)
    $p.AddArc([float]($x + $w - 2 * $r), [float]$y, $d, $d, 270, 90)
    $p.AddArc([float]($x + $w - 2 * $r), [float]($y + $h - 2 * $r), $d, $d, 0, 90)
    $p.AddArc([float]$x, [float]($y + $h - 2 * $r), $d, $d, 90, 90)
    $p.CloseFigure()
    $p
}

function SegmentPath([double] $cx, [double] $cy, [double] $outer, [double] $inner, [double] $start, [double] $sweep) {
    $p = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $p.AddArc([float]($cx - $outer), [float]($cy - $outer), [float](2 * $outer), [float](2 * $outer), [float]$start, [float]$sweep)
    $p.AddArc([float]($cx - $inner), [float]($cy - $inner), [float](2 * $inner), [float](2 * $inner), [float]($start + $sweep), [float](-$sweep))
    $p.CloseFigure()
    $p
}

function Render([int] $size) {
    $geo = Geometry $size
    $arcs = Arcs $geo
    $bmp = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        $g.Clear([System.Drawing.Color]::Transparent)

        $tileRect = [System.Drawing.RectangleF]::new([float]$geo.Pad, [float]$geo.Pad, [float]$geo.Tile, [float]$geo.Tile)
        $brush = [System.Drawing.Drawing2D.LinearGradientBrush]::new($tileRect, (Color $tileTop), (Color $tileBottom), [float]90)
        $tile = RoundRectPath $geo.Pad $geo.Pad $geo.Tile $geo.Tile $geo.Radius
        $g.FillPath($brush, $tile)

        $white = [System.Drawing.SolidBrush]::new((Color $ringColor))
        $g.FillPath($white, (SegmentPath $geo.Cx $geo.Cy $geo.Outer $geo.Inner $arcs.UsedStart $arcs.UsedSweep))
        $green = [System.Drawing.SolidBrush]::new((Color $freedColor))
        $g.FillPath($green, (SegmentPath ($geo.Cx + $geo.Dx) ($geo.Cy + $geo.Dy) $geo.Outer $geo.Inner $arcs.FreedStart $arcs.FreedSweep))
        $brush.Dispose(); $white.Dispose(); $green.Dispose(); $tile.Dispose()
    }
    finally {
        $g.Dispose()
    }
    $bmp
}

# 一个 .ico 图像：256 用 PNG，其余用 32 位 DIB（BITMAPINFOHEADER，高度写两倍，自下而上；后面跟 1 位的 AND 掩码）
function IconImage([System.Drawing.Bitmap] $bmp) {
    $size = $bmp.Width
    $ms = [System.IO.MemoryStream]::new()
    if ($size -ge 256) {
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        return , $ms.ToArray()
    }

    $rect = [System.Drawing.Rectangle]::new(0, 0, $size, $size)
    $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = $data.Stride
    $pixels = [byte[]]::new($stride * $size)
    [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $pixels, 0, $pixels.Length)
    $bmp.UnlockBits($data)

    $maskRow = [int]([Math]::Floor(($size + 31) / 32)) * 4
    $w = [System.IO.BinaryWriter]::new($ms)
    $w.Write([uint32]40); $w.Write([int32]$size); $w.Write([int32]($size * 2)); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]0); $w.Write([uint32]($size * $size * 4 + $maskRow * $size)); $w.Write([int32]0); $w.Write([int32]0); $w.Write([uint32]0); $w.Write([uint32]0)
    for ($y = $size - 1; $y -ge 0; $y--) { $w.Write($pixels, $y * $stride, $size * 4) }
    for ($y = $size - 1; $y -ge 0; $y--) {
        $row = [byte[]]::new($maskRow)
        for ($x = 0; $x -lt $size; $x++) {
            if ($pixels[$y * $stride + $x * 4 + 3] -eq 0) { $row[$x -shr 3] = $row[$x -shr 3] -bor (0x80 -shr ($x -band 7)) }
        }
        $w.Write($row)
    }
    $w.Flush()
    , $ms.ToArray()
}

# ---- .ico ----
$bitmaps = @{}
foreach ($s in $sizes) { $bitmaps[$s] = Render $s }
$images = foreach ($s in $sizes) { , (IconImage $bitmaps[$s]) }
$ico = [System.IO.MemoryStream]::new()
$w = [System.IO.BinaryWriter]::new($ico)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $w.Write($img) }
$w.Flush()
$icoPath = Join-Path $outDir 'DiskThinner.ico'
[System.IO.File]::WriteAllBytes($icoPath, $ico.ToArray())

# ---- .svg（256 的图形）----
$inv = [System.Globalization.CultureInfo]::InvariantCulture
function N([double] $v) { $v.ToString('0.##', $inv) }
function SvgSegment([double] $cx, [double] $cy, [double] $outer, [double] $inner, [double] $start, [double] $sweep) {
    $rad = [Math]::PI / 180
    $a0 = $start * $rad; $a1 = ($start + $sweep) * $rad
    $large = if ($sweep -gt 180) { 1 } else { 0 }
    "M$(N ($cx + $outer * [Math]::Cos($a0))) $(N ($cy + $outer * [Math]::Sin($a0))) " +
    "A$(N $outer) $(N $outer) 0 $large 1 $(N ($cx + $outer * [Math]::Cos($a1))) $(N ($cy + $outer * [Math]::Sin($a1))) " +
    "L$(N ($cx + $inner * [Math]::Cos($a1))) $(N ($cy + $inner * [Math]::Sin($a1))) " +
    "A$(N $inner) $(N $inner) 0 $large 0 $(N ($cx + $inner * [Math]::Cos($a0))) $(N ($cy + $inner * [Math]::Sin($a0)))Z"
}
$geo = Geometry 256
$arcs = Arcs $geo
$svg = @"
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256" width="256" height="256">
  <!-- 由 tools/icon/make-icon.ps1 生成，和 DiskThinner.ico 是同一个图形 -->
  <defs><linearGradient id="dt-tile" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="$tileTop"/><stop offset="1" stop-color="$tileBottom"/></linearGradient></defs>
  <rect x="$(N $geo.Pad)" y="$(N $geo.Pad)" width="$(N $geo.Tile)" height="$(N $geo.Tile)" rx="$(N $geo.Radius)" fill="url(#dt-tile)"/>
  <path d="$(SvgSegment $geo.Cx $geo.Cy $geo.Outer $geo.Inner $arcs.UsedStart $arcs.UsedSweep)" fill="$ringColor"/>
  <path d="$(SvgSegment ($geo.Cx + $geo.Dx) ($geo.Cy + $geo.Dy) $geo.Outer $geo.Inner $arcs.FreedStart $arcs.FreedSweep)" fill="$freedColor"/>
</svg>
"@
[System.IO.File]::WriteAllText((Join-Path $outDir 'DiskThinner.svg'), $svg.Replace("`r`n", "`n") + "`n", [System.Text.UTF8Encoding]::new($false))

# ---- 预览：每个尺寸在浅色和深色背景上各一份，另外把 16、24、32 放大 6 倍看像素 ----
if ($Preview) {
    $sheet = [System.Drawing.Bitmap]::new(900, 520)
    $g = [System.Drawing.Graphics]::FromImage($sheet)
    $g.Clear((Color '#ffffff'))
    $g.FillRectangle([System.Drawing.SolidBrush]::new((Color '#202020')), 0, 300, 900, 220)
    $g.DrawImage($bitmaps[256], 10, 20, 256, 256)
    $x = 290
    foreach ($s in $sizes | Where-Object { $_ -lt 256 }) {
        $g.DrawImage($bitmaps[$s], $x, 40, $s, $s)
        $g.DrawImage($bitmaps[$s], $x, 340, $s, $s)
        $x += $s + 18
    }
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
    $x = 290
    foreach ($s in 16, 24, 32) {
        $g.DrawImage($bitmaps[$s], $x, 120, $s * 6, $s * 6)
        $g.DrawImage($bitmaps[$s], $x, 400, [Math]::Min($s * 3, 100), [Math]::Min($s * 3, 100))
        $x += $s * 6 + 20
    }
    $g.Dispose()
    New-Item -ItemType Directory -Force (Split-Path $Preview) | Out-Null
    $sheet.Save($Preview, [System.Drawing.Imaging.ImageFormat]::Png)
}

foreach ($b in $bitmaps.Values) { $b.Dispose() }
"{0}：{1:N0} 字节，{2} 个尺寸" -f (Resolve-Path $icoPath -Relative), (Get-Item $icoPath).Length, $sizes.Count

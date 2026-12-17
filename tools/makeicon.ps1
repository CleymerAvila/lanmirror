# Generates the LANMirror brand icon set from the master artwork:
#   src\NetMonitor.App\Assets\imported_assets\LANMirror-Master-1024.png
#   (1024x1024, diagonal gradient #6633BF -> #251343, white + #D7BDFF glyphs).
#
# Outputs (src\NetMonitor.App\Assets):
#   app.ico / app.png                     window + sidebar icon (rounded plate)
#   Square44x44Logo.scale-*.png           app-list logo (rounded, full glyph)
#   Square44x44Logo.targetsize-*          taskbar/Start: plate, dark, light variants
#   Square150x150Logo.scale-*.png         medium tile (full bleed)
#   StoreLogo.scale-*.png                 Microsoft Store logo (full bleed)
#   Wide310x150Logo.scale-*.png           wide tile (gradient + centered glyph)
#
# SplashScreen.scale-* are imported as-is (imported_assets) for Phase C.
Add-Type -AssemblyName System.Drawing

if (-not ("IconGen" -as [type])) {
    Add-Type -ReferencedAssemblies "System.Drawing" -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public static class IconGen
{
    public static Rectangle LastGlyphBBox;

    public static Bitmap Load(string path)
    {
        using (var tmp = new Bitmap(path)) return new Bitmap(tmp);
    }

    public static Bitmap Normalize(Bitmap src)
    {
        var bmp = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(src, 0, 0, src.Width, src.Height);
        }
        return bmp;
    }

    public static Bitmap Scale(Bitmap src, int w, int h)
    {
        var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(src, new Rectangle(0, 0, w, h));
        }
        return dst;
    }

    // Alpha = smoothstep coverage of glyph pixels by luminance (lo..hi); RGB kept.
    // Master separates cleanly: background <= 95, glyphs >= 192.
    public static Bitmap GlyphLayer(Bitmap src, int lo, int hi)
    {
        var srcBmp = Normalize(src);
        int w = srcBmp.Width, h = srcBmp.Height;
        var rect = new Rectangle(0, 0, w, h);
        var sd = srcBmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        int stride = sd.Stride;
        byte[] sbuf = new byte[stride * h];
        Marshal.Copy(sd.Scan0, sbuf, 0, sbuf.Length);
        srcBmp.UnlockBits(sd);
        srcBmp.Dispose();

        var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var dd = dst.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        byte[] dbuf = new byte[stride * h];
        int minX = w, minY = h, maxX = -1, maxY = -1;
        double range = hi - lo;
        for (int y = 0; y < h; y++)
        {
            int row = y * stride;
            for (int x = 0; x < w; x++)
            {
                int i = row + x * 4;
                byte b = sbuf[i], g = sbuf[i + 1], r = sbuf[i + 2];
                double lum = 0.299 * r + 0.587 * g + 0.114 * b;
                double t = (lum - lo) / range;
                if (t < 0) t = 0; if (t > 1) t = 1;
                int a = (int)Math.Round(t * t * (3 - 2 * t) * 255.0);
                dbuf[i] = b; dbuf[i + 1] = g; dbuf[i + 2] = r; dbuf[i + 3] = (byte)a;
                if (a > 100)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }
        Marshal.Copy(dbuf, 0, dd.Scan0, dbuf.Length);
        dst.UnlockBits(dd);
        LastGlyphBBox = (maxX >= minX)
            ? Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1)
            : Rectangle.Empty;
        return dst;
    }

    // Uniform RGB with the layer's existing alpha: scaling then cannot halo.
    public static Bitmap Tint(Bitmap layer, Color c)
    {
        var dst = Normalize(layer);
        int w = dst.Width, h = dst.Height;
        var rect = new Rectangle(0, 0, w, h);
        var d = dst.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        int stride = d.Stride;
        byte[] buf = new byte[stride * h];
        Marshal.Copy(d.Scan0, buf, 0, buf.Length);
        for (int i = 0; i < buf.Length; i += 4)
        {
            buf[i] = c.B; buf[i + 1] = c.G; buf[i + 2] = c.R;
        }
        Marshal.Copy(buf, 0, d.Scan0, buf.Length);
        dst.UnlockBits(d);
        return dst;
    }

    // Where alpha == 0 set RGB to c, so bicubic downscaling blends toward c
    // instead of black (keeps the light-glyph variant crisp on dark plates).
    public static void FillTransparent(Bitmap bmp, Color c)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var d = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        int stride = d.Stride;
        byte[] buf = new byte[stride * bmp.Height];
        Marshal.Copy(d.Scan0, buf, 0, buf.Length);
        for (int i = 0; i < buf.Length; i += 4)
        {
            if (buf[i + 3] == 0) { buf[i] = c.B; buf[i + 1] = c.G; buf[i + 2] = c.R; }
        }
        Marshal.Copy(buf, 0, d.Scan0, buf.Length);
        bmp.UnlockBits(d);
    }

    // Rounded-rect alpha mask (anti-aliased SDF), pct of the shorter side.
    public static void RoundCorners(Bitmap bmp, double pct)
    {
        int w = bmp.Width, h = bmp.Height;
        double r = Math.Min(w, h) * pct;
        double cx = w / 2.0, cy = h / 2.0;
        double hx = w / 2.0 - r, hy = h / 2.0 - r;
        var rect = new Rectangle(0, 0, w, h);
        var d = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        int stride = d.Stride;
        byte[] buf = new byte[stride * h];
        Marshal.Copy(d.Scan0, buf, 0, buf.Length);
        for (int y = 0; y < h; y++)
        {
            int row = y * stride;
            for (int x = 0; x < w; x++)
            {
                int i = row + x * 4;
                double px = x + 0.5 - cx, py = y + 0.5 - cy;
                double qx = Math.Abs(px) - hx, qy = Math.Abs(py) - hy;
                double ox = Math.Max(qx, 0), oy = Math.Max(qy, 0);
                double dist = Math.Sqrt(ox * ox + oy * oy) + Math.Min(Math.Max(qx, qy), 0) - r;
                double f = 0.5 - dist;
                if (f <= 0) buf[i + 3] = 0;
                else if (f < 1) buf[i + 3] = (byte)(buf[i + 3] * f);
            }
        }
        Marshal.Copy(buf, 0, d.Scan0, buf.Length);
        bmp.UnlockBits(d);
    }

    public static Bitmap Crop(Bitmap src, Rectangle r)
    {
        var dst = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(src, new Rectangle(0, 0, r.Width, r.Height), r, GraphicsUnit.Pixel);
        }
        return dst;
    }

    // Bilinear gradient across the four corners (matches the master's ramp).
    public static Bitmap WideBackground(int w, int h, Color tl, Color tr, Color bl, Color br)
    {
        var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var rect = new Rectangle(0, 0, w, h);
        var d = dst.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        int stride = d.Stride;
        byte[] buf = new byte[stride * h];
        for (int y = 0; y < h; y++)
        {
            double v = (y + 0.5) / h;
            int row = y * stride;
            for (int x = 0; x < w; x++)
            {
                double u = (x + 0.5) / w;
                int i = row + x * 4;
                buf[i]     = (byte)(bl.B + (br.B - bl.B) * u + (tl.B - bl.B) * v + (tr.B + tl.B - bl.B - br.B) * u * v);
                buf[i + 1] = (byte)(bl.G + (br.G - bl.G) * u + (tl.G - bl.G) * v + (tr.G + tl.G - bl.G - br.G) * u * v);
                buf[i + 2] = (byte)(bl.R + (br.R - bl.R) * u + (tl.R - bl.R) * v + (tr.R + tl.R - bl.R - br.R) * u * v);
                buf[i + 3] = 255;
            }
        }
        Marshal.Copy(buf, 0, d.Scan0, buf.Length);
        dst.UnlockBits(d);
        return dst;
    }

    public static void DrawCentered(Bitmap dest, Bitmap glyph)
    {
        using (var g = Graphics.FromImage(dest))
        {
            g.CompositingMode = CompositingMode.SourceOver;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.SmoothingMode = SmoothingMode.HighQuality;
            int x = (dest.Width - glyph.Width) / 2;
            int y = (dest.Height - glyph.Height) / 2;
            g.DrawImage(glyph, x, y, glyph.Width, glyph.Height);
        }
    }
}
'@
}

$root = Split-Path $PSScriptRoot -Parent
$assets = Join-Path $root "src\NetMonitor.App\Assets"
$masterPath = Join-Path $assets "imported_assets\LANMirror-Master-1024.png"
if (-not (Test-Path $masterPath)) { throw "master artwork not found: $masterPath" }

$master = [IconGen]::Load($masterPath)

function Save-Png([System.Drawing.Bitmap]$bmp, [string]$name) {
    $bmp.Save((Join-Path $assets $name), [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

# --- glyph layer (alpha = coverage) + its bounding box, computed once ---
$glyphLayer = [IconGen]::GlyphLayer($master, 120, 175)
$bbox = [IconGen]::LastGlyphBBox
if ($bbox -eq [System.Drawing.Rectangle]::Empty) { throw "glyph extraction failed" }

# --- app.ico: rounded plate, 16..256 ---
$icoSizes = @(16, 24, 32, 48, 64, 128, 256)
$icoImages = @{}
foreach ($sz in $icoSizes) {
    $b = [IconGen]::Scale($master, $sz, $sz)
    [IconGen]::RoundCorners($b, 0.22)
    $icoImages[$sz] = $b
}

# ICO container (32bpp XOR + AND mask, BMP-encoded entries incl. 256).
function Get-IcoImageBytes([System.Drawing.Bitmap]$bmp) {
    $w = $bmp.Width; $h = $bmp.Height
    $rect = New-Object System.Drawing.Rectangle 0, 0, $w, $h
    $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = $data.Stride
    $buf = New-Object byte[] ($stride * $h)
    [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $buf, 0, $buf.Length)
    $bmp.UnlockBits($data)

    $xorSize = $w * $h * 4
    $andStride = (($w + 31) -shr 5) * 4
    $andSize = $andStride * $h

    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $ms
    $bw.Write([uint32]40)
    $bw.Write([int32]$w)
    $bw.Write([int32]($h * 2))
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]0)
    $bw.Write([uint32]($xorSize + $andSize))
    $bw.Write([int32]0); $bw.Write([int32]0)
    $bw.Write([uint32]0); $bw.Write([uint32]0)
    for ($y = $h - 1; $y -ge 0; $y--) { $bw.Write($buf, $y * $stride, $w * 4) }
    for ($y = $h - 1; $y -ge 0; $y--) {
        $row = New-Object byte[] $andStride
        for ($x = 0; $x -lt $w; $x++) {
            if ($buf[$y * $stride + $x * 4 + 3] -lt 16) {
                $row[$x -shr 3] = $row[$x -shr 3] -bor (0x80 -shr ($x -band 7))
            }
        }
        $bw.Write($row)
    }
    $bw.Flush()
    $bytes = $ms.ToArray()
    $bw.Dispose(); $ms.Dispose()
    return $bytes
}

$ms = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $ms
$bw.Write([uint16]0)
$bw.Write([uint16]1)
$bw.Write([uint16]$icoSizes.Count)
$offset = 6 + 16 * $icoSizes.Count
foreach ($sz in $icoSizes) {
    $bytes = Get-IcoImageBytes $icoImages[$sz]
    # PowerShell vars are case-insensitive: never reuse $bw here.
    $widthByte = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }
    $bw.Write($widthByte)
    $bw.Write($widthByte)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]$bytes.Length)
    $bw.Write([uint32]$offset)
    $offset += $bytes.Length
}
# Get-IcoImageBytes returns Object[]; cast back to byte[] or Write() takes 1 byte.
foreach ($sz in $icoSizes) { $bw.Write([byte[]](Get-IcoImageBytes $icoImages[$sz])) }
$bw.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $assets "app.ico"), $ms.ToArray())
$bw.Dispose(); $ms.Dispose()
foreach ($sz in $icoSizes) { $icoImages[$sz].Dispose() }

# --- app.png: 256 sidebar logo (rounded plate) ---
$png = [IconGen]::Scale($master, 256, 256)
[IconGen]::RoundCorners($png, 0.22)
Save-Png $png "app.png"

# --- Square44x44Logo app-list: rounded at every scale ---
foreach ($s in 100, 125, 150, 200, 400) {
    $px = [int][Math]::Round(44 * $s / 100.0)
    $b = [IconGen]::Scale($master, $px, $px)
    [IconGen]::RoundCorners($b, 0.22)
    Save-Png $b "Square44x44Logo.scale-$s.png"
}

# --- targetsize set: plate + dark (unplated) + light (lightunplated) ---
$lightTint = [System.Drawing.Color]::FromArgb(255, 0x66, 0x33, 0xBF)  # brand accent #6633BF
foreach ($sz in 16, 24, 32, 48, 256) {
    # default: full-colour rounded plate (shown on a system plate)
    $plate = [IconGen]::Scale($master, $sz, $sz)
    [IconGen]::RoundCorners($plate, 0.22)
    Save-Png $plate "Square44x44Logo.targetsize-$sz.png"

    # dark theme: white/lavender glyphs, transparent background
    $dark = [IconGen]::Scale($glyphLayer, $sz, $sz)
    [IconGen]::FillTransparent($dark, [System.Drawing.Color]::White)
    Save-Png $dark "Square44x44Logo.targetsize-${sz}_altform-unplated.png"

    # light theme: brand-purple glyphs, transparent background
    $tinted = [IconGen]::Tint($glyphLayer, $lightTint)
    $light = [IconGen]::Scale($tinted, $sz, $sz)
    $tinted.Dispose()
    Save-Png $light "Square44x44Logo.targetsize-${sz}_altform-lightunplated.png"
}

# --- Square150x150Logo / StoreLogo: full bleed, no rounding ---
foreach ($s in 100, 125, 150, 200, 400) {
    $px = [int][Math]::Round(150 * $s / 100.0)
    Save-Png ([IconGen]::Scale($master, $px, $px)) "Square150x150Logo.scale-$s.png"
}
foreach ($s in 100, 125, 150, 200, 400) {
    $px = [int][Math]::Round(50 * $s / 100.0)
    Save-Png ([IconGen]::Scale($master, $px, $px)) "StoreLogo.scale-$s.png"
}

# --- Wide310x150Logo: master's 4-corner gradient + centered glyph ---
$corner = @{ }
foreach ($k in "tl", "tr", "bl", "br") { $corner[$k] = $null }
$corner["tl"] = $master.GetPixel(4, 4)
$corner["tr"] = $master.GetPixel($master.Width - 5, 4)
$corner["bl"] = $master.GetPixel(4, $master.Height - 5)
$corner["br"] = $master.GetPixel($master.Width - 5, $master.Height - 5)

# glyph crop with a 1% margin around the bbox
$pad = [int][Math]::Max(2, 0.01 * $master.Width)
$gx = [Math]::Max(0, $bbox.X - $pad)
$gy = [Math]::Max(0, $bbox.Y - $pad)
$gw = [Math]::Min($master.Width - $gx, $bbox.Width + 2 * $pad)
$gh = [Math]::Min($master.Height - $gy, $bbox.Height + 2 * $pad)
$glyphCrop = [IconGen]::Crop($glyphLayer, (New-Object System.Drawing.Rectangle $gx, $gy, $gw, $gh))

$wideSizes = @{
    100 = @(310, 150); 125 = @(388, 188); 150 = @(465, 225)
    200 = @(620, 300); 400 = @(1240, 600)
}
foreach ($s in 100, 125, 150, 200, 400) {
    $w = $wideSizes[$s][0]; $h = $wideSizes[$s][1]
    $bg = [IconGen]::WideBackground($w, $h, $corner["tl"], $corner["tr"], $corner["bl"], $corner["br"])
    # fit the glyph into 62% of the tile, preserving aspect
    $th = [int]($h * 0.62)
    $tgH = $th
    $tgW = [int]($gw * $th / [double]$gh)
    if ($tgW -gt $w * 0.62) {
        $tgW = [int]($w * 0.62)
        $tgH = [int]($gh * $tgW / [double]$gw)
    }
    $gScaled = [IconGen]::Scale($glyphCrop, $tgW, $tgH)
    [IconGen]::DrawCentered($bg, $gScaled)
    $gScaled.Dispose()
    Save-Png $bg "Wide310x150Logo.scale-$s.png"
}

$glyphCrop.Dispose()
$glyphLayer.Dispose()
$master.Dispose()

$generated = Get-ChildItem $assets -File | Where-Object { $_.Name -match '^(app\.(ico|png)|Square44x44Logo|Square150x150Logo|StoreLogo|Wide310x150Logo)' }
Write-Output ("generated {0} brand files in {1}" -f $generated.Count, $assets)

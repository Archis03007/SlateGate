<#
.SYNOPSIS
    Turns assets\logo-source.png (logo on a white background) into the images the build uses:
      logo.png (512, transparent), icon.png (128, VSIX icon), app.ico (16-256).
    Run again whenever the logo changes.
#>
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

public static class LogoTool
{
    // Makes the white background (connected to the image border) transparent, then crops to the content.
    public static Bitmap Cutout(string path)
    {
        using (var src = new Bitmap(path))
        {
            int w = src.Width, h = src.Height;
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp)) g.DrawImage(src, 0, 0, w, h);
            var rect = new Rectangle(0, 0, w, h);
            var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            var px = new byte[w * h * 4];
            Marshal.Copy(data.Scan0, px, 0, px.Length);
            const int T = 215;
            var seen = new bool[w * h];
            var q = new Queue<int>();
            for (int x = 0; x < w; x++) { q.Enqueue(x); q.Enqueue((h - 1) * w + x); }
            for (int y = 0; y < h; y++) { q.Enqueue(y * w); q.Enqueue(y * w + w - 1); }
            while (q.Count > 0)
            {
                int i = q.Dequeue();
                if (seen[i]) continue;
                int b = px[i * 4], gr = px[i * 4 + 1], r = px[i * 4 + 2];
                int min = Math.Min(r, Math.Min(gr, b));
                int max = Math.Max(r, Math.Max(gr, b));
                if (min < T || max - min > 30) continue;
                seen[i] = true;
                // 215..255 -> alpha 255..0 (soft edge, keeps the drop shadow faint)
                int a = (int)Math.Round(255.0 * (255 - min) / (255 - T));
                px[i * 4 + 3] = (byte)Math.Max(0, Math.Min(255, a));
                int x0 = i % w, y0 = i / w;
                if (x0 > 0) q.Enqueue(i - 1);
                if (x0 < w - 1) q.Enqueue(i + 1);
                if (y0 > 0) q.Enqueue(i - w);
                if (y0 < h - 1) q.Enqueue(i + w);
            }
            int minX = w, minY = h, maxX = 0, maxY = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (px[(y * w + x) * 4 + 3] > 24)
                    {
                        if (x < minX) minX = x; if (x > maxX) maxX = x;
                        if (y < minY) minY = y; if (y > maxY) maxY = y;
                    }
            Marshal.Copy(px, 0, data.Scan0, px.Length);
            bmp.UnlockBits(data);
            int side = Math.Max(maxX - minX + 1, maxY - minY + 1);
            var sq = new Bitmap(side, side, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(sq))
            {
                g.Clear(Color.Transparent);
                g.DrawImage(bmp, new Rectangle((side - (maxX - minX + 1)) / 2, (side - (maxY - minY + 1)) / 2, maxX - minX + 1, maxY - minY + 1),
                    new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1), GraphicsUnit.Pixel);
            }
            bmp.Dispose();
            return sq;
        }
    }

    public static Bitmap Resize(Image img, int size)
    {
        var b = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b))
        {
            g.Clear(Color.Transparent);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.DrawImage(img, new Rectangle(0, 0, size, size));
        }
        return b;
    }

    public static void SaveIco(Image img, string path, int[] sizes)
    {
        var pngs = new List<byte[]>();
        foreach (int s in sizes)
            using (var b = Resize(img, s))
            using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); pngs.Add(ms.ToArray()); }
        using (var fs = File.Create(path))
        using (var w = new BinaryWriter(fs))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                w.Write(pngs[i].Length); w.Write(offset);
                offset += pngs[i].Length;
            }
            foreach (var p in pngs) w.Write(p);
        }
    }
}
'@

$logo = [LogoTool]::Cutout((Join-Path $here 'logo-source.png'))
$b = [LogoTool]::Resize($logo, 512); $b.Save((Join-Path $here 'logo.png'), [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
$b = [LogoTool]::Resize($logo, 128); $b.Save((Join-Path $here 'icon.png'), [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
[LogoTool]::SaveIco($logo, (Join-Path $here 'app.ico'), [int[]](16, 20, 24, 32, 40, 48, 64, 128, 256))
$logo.Dispose()
Get-ChildItem $here -File | Select-Object Name, Length

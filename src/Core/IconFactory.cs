using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FolderPainter.Core;

/// <summary>Square image, 32-bit BGRA, straight alpha, top row first.</summary>
public sealed record IconImage(int Size, byte[] Bgra);

/// <summary>Reads the Windows folder icon from this PC and recolors it.</summary>
public sealed class IconFactory(string iconDirectory)
{
    public static readonly int[] Sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];

    private readonly Lazy<IReadOnlyList<IconImage>> _source = new(ReadSystemFolderIcon);
    private Shading? _shading;

    public string IconDirectory { get; } = Path.GetFullPath(iconDirectory);

    public IReadOnlyList<IconImage> Source => _source.Value;

    public IconImage Render(ColorValue color, int size)
    {
        var src = Source.First(i => i.Size == size);
        _shading ??= Shading.Measure(Source[^1]);
        return Recolor(src, color, _shading);
    }

    /// <summary>Writes the icon for a color (once) and returns its path. The name carries the color and a
    /// content hash, so a changed image can never be confused with an older cached one.</summary>
    public string GetOrCreateIcon(ColorValue color)
    {
        var bytes = EncodeIco(Sizes.Select(s => Render(color, s)).ToList());
        var hash = Convert.ToHexString(SHA256.HashData(bytes))[..8];
        var path = Path.Combine(IconDirectory, $"folder-{color.Hex[1..]}-{hash}.ico");
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) return path;
        Directory.CreateDirectory(IconDirectory);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
        return path;
    }

    // ---- reading -------------------------------------------------------------------------------

    private static IReadOnlyList<IconImage> ReadSystemFolderIcon()
    {
        var info = new Native.SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf<Native.SHSTOCKICONINFO>() };
        Marshal.ThrowExceptionForHR(Native.SHGetStockIconInfo(Native.SIID_FOLDER, 0, ref info));
        return Sizes.Select(s => Extract(info.szPath, info.iIcon, s)).ToList();
    }

    public static IconImage Extract(string file, int index, int size)
    {
        var n = Native.PrivateExtractIconsW(file, index, size, size, out var hIcon, out _, 1, 0);
        if (n is 0 or uint.MaxValue || hIcon == IntPtr.Zero)
            throw new IOException($"Could not read the Windows folder icon from {file}.");
        try
        {
            if (!Native.GetIconInfo(hIcon, out var ii)) throw new IOException("Could not read the Windows folder icon.");
            var dc = Native.GetDC(IntPtr.Zero);
            try
            {
                var bmi = new Native.BITMAPINFOHEADER { biSize = 40, biWidth = size, biHeight = -size, biPlanes = 1, biBitCount = 32 };
                var px = new byte[size * size * 4];
                if (Native.GetDIBits(dc, ii.hbmColor, 0, (uint)size, px, ref bmi, 0) != size)
                    throw new IOException("Could not read the Windows folder icon.");
                return new(size, px);
            }
            finally
            {
                Native.ReleaseDC(IntPtr.Zero, dc);
                Native.DeleteObject(ii.hbmColor);
                Native.DeleteObject(ii.hbmMask);
            }
        }
        finally { Native.DestroyIcon(hIcon); }
    }

    // ---- recoloring ----------------------------------------------------------------------------

    /// <summary>Typical lightness/chroma of the original icon, and how far shading strays from it.</summary>
    private sealed record Shading(double L, double C, double Down, double Up)
    {
        public static Shading Measure(IconImage img)
        {
            var ls = new List<double>(); var cs = new List<double>();
            for (var i = 0; i < img.Bgra.Length; i += 4)
            {
                if (img.Bgra[i + 3] < 250) continue;
                var (l, a, b) = Oklab.From(img.Bgra[i + 2], img.Bgra[i + 1], img.Bgra[i]);
                ls.Add(l); cs.Add(Math.Sqrt(a * a + b * b));
            }
            if (ls.Count == 0) throw new IOException("The Windows folder icon has no visible pixels.");
            ls.Sort(); cs.Sort();
            double P(List<double> v, double p) => v[(int)((v.Count - 1) * p)];
            var mid = P(ls, .5);
            return new(mid, Math.Max(P(cs, .5), 0.02), mid - P(ls, .03), P(ls, .97) - mid);
        }
    }

    private static IconImage Recolor(IconImage src, ColorValue color, Shading sh)
    {
        var (tl, ta, tb) = Oklab.From(color.R, color.G, color.B);
        // Leave headroom so highlights survive on white and shadows survive on black.
        tl = Math.Clamp(tl, Math.Max(sh.Down + 0.08, 0.28), 1 - Math.Min(sh.Up, 0.1));
        var px = (byte[])src.Bgra.Clone();
        for (var i = 0; i < px.Length; i += 4)
        {
            if (px[i + 3] == 0) continue;
            var (l, a, b) = Oklab.From(px[i + 2], px[i + 1], px[i]);
            var ratio = Math.Sqrt(a * a + b * b) / sh.C;
            // Neutral parts of the artwork (paper, soft shadow) keep their own look.
            var w = Math.Clamp((ratio - 0.08) / 0.25, 0, 1);
            w = w * w * (3 - 2 * w);
            var nl = Math.Clamp(l + w * (tl + (l - sh.L) - l), 0, 1);
            var k = w * Math.Clamp(Math.Sqrt(ratio), 0, 1.05);
            var (r, g, bl) = Oklab.ToRgbInGamut(nl, ta * k, tb * k);
            px[i + 2] = r; px[i + 1] = g; px[i] = bl;
        }
        return new(src.Size, px);
    }

    // ---- writing -------------------------------------------------------------------------------

    public static byte[] EncodeIco(IReadOnlyList<IconImage> images)
    {
        var blobs = images.Select(i => i.Size >= 256 ? EncodePng(i) : EncodeDib(i)).ToList();
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)images.Count);
        var offset = 6 + 16 * images.Count;
        for (var i = 0; i < images.Count; i++)
        {
            var d = (byte)(images[i].Size >= 256 ? 0 : images[i].Size);
            w.Write(d); w.Write(d); w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)32);
            w.Write(blobs[i].Length); w.Write(offset);
            offset += blobs[i].Length;
        }
        foreach (var b in blobs) w.Write(b);
        w.Flush();
        return ms.ToArray();
    }

    public static BitmapSource ToBitmap(IconImage img)
    {
        var bmp = BitmapSource.Create(img.Size, img.Size, 96, 96, PixelFormats.Bgra32, null, img.Bgra, img.Size * 4);
        bmp.Freeze();
        return bmp;
    }

    private static byte[] EncodePng(IconImage img)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(ToBitmap(img)));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static byte[] EncodeDib(IconImage img)
    {
        int n = img.Size, maskStride = (n + 31) / 32 * 4;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(40); w.Write(n); w.Write(n * 2); w.Write((ushort)1); w.Write((ushort)32);
        w.Write(0); w.Write(n * n * 4 + maskStride * n); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        for (var y = n - 1; y >= 0; y--) w.Write(img.Bgra, y * n * 4, n * 4);
        for (var y = n - 1; y >= 0; y--)
        {
            var row = new byte[maskStride];
            for (var x = 0; x < n; x++)
                if (img.Bgra[(y * n + x) * 4 + 3] == 0) row[x / 8] |= (byte)(0x80 >> (x % 8));
            w.Write(row);
        }
        w.Flush();
        return ms.ToArray();
    }
}

/// <summary>Oklab: a color space where changing hue does not change how light a color looks.</summary>
internal static class Oklab
{
    private static readonly double[] Lin = Enumerable.Range(0, 256)
        .Select(i => i / 255d).Select(c => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4)).ToArray();

    public static (double L, double A, double B) From(byte r8, byte g8, byte b8)
    {
        double r = Lin[r8], g = Lin[g8], b = Lin[b8];
        var l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        var m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        var s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        return (0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
                1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
                0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
    }

    private static (double, double, double) ToLinear(double L, double a, double b)
    {
        double l = L + 0.3963377774 * a + 0.2158037573 * b, m = L - 0.1055613458 * a - 0.0638541728 * b, s = L - 0.0894841775 * a - 1.2914855480 * b;
        l = l * l * l; m = m * m * m; s = s * s * s;
        return (4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
                -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
                -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s);
    }

    /// <summary>Converts to sRGB, easing saturation down when the exact color cannot be displayed.</summary>
    public static (byte, byte, byte) ToRgbInGamut(double L, double a, double b)
    {
        static bool Ok((double r, double g, double b) c) =>
            Math.Min(c.r, Math.Min(c.g, c.b)) >= -0.0005 && Math.Max(c.r, Math.Max(c.g, c.b)) <= 1.0005;
        var rgb = ToLinear(L, a, b);
        if (!Ok(rgb))
        {
            double lo = 0, hi = 1;
            for (var i = 0; i < 12; i++)
            {
                var k = (lo + hi) / 2;
                if (Ok(ToLinear(L, a * k, b * k))) lo = k; else hi = k;
            }
            rgb = ToLinear(L, a * lo, b * lo);
        }
        static byte Enc(double c)
        {
            c = Math.Clamp(c, 0, 1);
            c = c <= 0.0031308 ? c * 12.92 : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
            return (byte)Math.Round(c * 255);
        }
        return (Enc(rgb.Item1), Enc(rgb.Item2), Enc(rgb.Item3));
    }
}

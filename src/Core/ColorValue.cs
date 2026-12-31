using System.Globalization;

namespace FolderPainter.Core;

public readonly record struct ColorValue(byte R, byte G, byte B)
{
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";
    public override string ToString() => Hex;

    /// <summary>Accepts RRGGBB or RGB, with or without a leading #.</summary>
    public static bool TryParse(string? text, out ColorValue color)
    {
        color = default;
        var s = (text ?? "").Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length == 3) s = string.Concat(s.Select(c => new string(c, 2)));
        if (s.Length != 6 || !s.All(char.IsAsciiHexDigit)) return false;
        var v = int.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        color = new((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    public static ColorValue Parse(string text) =>
        TryParse(text, out var c) ? c : throw new FormatException($"'{text}' is not a hex color.");

    public static ColorValue FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360 / 60;
        double c = v * s, x = c * (1 - Math.Abs(h % 2 - 1)), m = v - c;
        var (r, g, b) = (int)h switch
        {
            0 => (c, x, 0d), 1 => (x, c, 0d), 2 => (0d, c, x),
            3 => (0d, x, c), 4 => (x, 0d, c), _ => (c, 0d, x),
        };
        static byte B8(double d) => (byte)Math.Round(Math.Clamp(d, 0, 1) * 255);
        return new(B8(r + m), B8(g + m), B8(b + m));
    }

    public (double H, double S, double V) ToHsv()
    {
        double r = R / 255d, g = G / 255d, b = B / 255d;
        double max = Math.Max(r, Math.Max(g, b)), d = max - Math.Min(r, Math.Min(g, b));
        double h = d == 0 ? 0 : max == r ? 60 * (((g - b) / d + 6) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        return (h, max == 0 ? 0 : d / max, max);
    }
}

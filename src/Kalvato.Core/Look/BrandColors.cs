using System.Globalization;

namespace Kalvato.Look;

/// <summary>Turns one brand color into the shades a panel needs, so that text always stays readable.</summary>
internal static class BrandColors
{
    private const double Readable = 4.5;

    /// <summary>Returns CSS variables, or null when the text is not a color such as "#0f766e".</summary>
    public static string? Css(string color)
    {
        if (Parse(color) is not { } brand)
        {
            return null;
        }

        var white = (255d, 255d, 255d);
        var black = (0d, 0d, 0d);
        var solid = Until(brand, black, shade => Contrast(shade, white) >= Readable);
        var hover = Mix(solid, black, 0.22);
        var dark = Until(brand, white, shade => Contrast(shade, (31, 31, 37)) >= Readable);

        // The light theme also shows links on a gray hover color.
        var light = Until(solid, black, shade => Contrast(shade, (241, 241, 243)) >= Readable);
        return $":root{{--kv-accent:light-dark({Hex(light)},{Hex(dark)});--kv-solid:{Hex(solid)};--kv-solid-hover:{Hex(hover)}}}";
    }

    internal static double Contrast((double R, double G, double B) a, (double R, double G, double B) b)
    {
        var (first, second) = (Light(a), Light(b));
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }

    internal static (double R, double G, double B)? Parse(string color)
    {
        var text = color.Trim().TrimStart('#');
        if (text.Length == 3)
        {
            text = string.Concat(text.Select(letter => new string(letter, 2)));
        }

        return text.Length == 6 && int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
            ? (value >> 16, (value >> 8) & 255, value & 255)
            : null;
    }

    private static (double, double, double) Until((double, double, double) from, (double, double, double) to, Func<(double, double, double), bool> isGood)
    {
        for (var part = 0d; part < 1; part += 0.02)
        {
            // Rounding to whole numbers must not undo the contrast.
            var shade = Round(Mix(from, to, part));
            if (isGood(shade))
            {
                return shade;
            }
        }

        return to;
    }

    private static (double, double, double) Mix((double R, double G, double B) a, (double R, double G, double B) b, double part) =>
        (a.R + ((b.R - a.R) * part), a.G + ((b.G - a.G) * part), a.B + ((b.B - a.B) * part));

    private static (double, double, double) Round((double R, double G, double B) color) => (Math.Round(color.R), Math.Round(color.G), Math.Round(color.B));

    private static double Light((double R, double G, double B) color)
    {
        return (0.2126 * Part(color.R)) + (0.7152 * Part(color.G)) + (0.0722 * Part(color.B));

        static double Part(double value) => value / 255 is var part && part <= 0.04045 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4);
    }

    private static string Hex((double R, double G, double B) color) =>
        string.Create(CultureInfo.InvariantCulture, $"#{(int)Math.Round(color.R):x2}{(int)Math.Round(color.G):x2}{(int)Math.Round(color.B):x2}");
}

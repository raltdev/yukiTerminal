using System.Globalization;

namespace YTerm.Core.Color;

/// <summary>
/// Immutable 24-bit RGB color with Kitty hex parsing and xterm 256-color palette support.
/// </summary>
public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public static readonly RgbColor Black = new(0, 0, 0);
    public static readonly RgbColor White = new(255, 255, 255);

    public string ToHex() => $"#{R:x2}{G:x2}{B:x2}";

    public RgbColor Dimmed(float factor = 0.65f)
        => new((byte)(R * factor), (byte)(G * factor), (byte)(B * factor));

    public static bool TryParseHex(ReadOnlySpan<char> input, out RgbColor color)
    {
        color = default;
        var span = input.Trim();
        if (span.Length > 0 && span[0] == '#')
        {
            span = span[1..];
        }

        if (span.Length == 3)
        {
            if (TryParseHexNibble(span[0], out var r) &&
                TryParseHexNibble(span[1], out var g) &&
                TryParseHexNibble(span[2], out var b))
            {
                color = new RgbColor((byte)((r << 4) | r), (byte)((g << 4) | g), (byte)((b << 4) | b));
                return true;
            }
            return false;
        }

        if (span.Length == 6)
        {
            if (byte.TryParse(span[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
                byte.TryParse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
                byte.TryParse(span[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                color = new RgbColor(r, g, b);
                return true;
            }
        }

        return false;
    }

    public static RgbColor ParseHex(string input)
        => TryParseHex(input, out var color)
            ? color
            : throw new FormatException($"Invalid hex color: '{input}'");

    /// <summary>
    /// Resolves an xterm 256-color index (0-255) using the provided 16-color theme palette for indices 0-15.
    /// </summary>
    public static RgbColor FromXterm256(int index, ReadOnlySpan<RgbColor> palette16)
    {
        index = Math.Clamp(index, 0, 255);
        if (index < 16)
        {
            return index < palette16.Length ? palette16[index] : DefaultAnsiPalette[index];
        }

        if (index < 232)
        {
            int cube = index - 16;
            int rIdx = cube / 36;
            int gIdx = (cube % 36) / 6;
            int bIdx = cube % 6;
            return new RgbColor(CubeChannel(rIdx), CubeChannel(gIdx), CubeChannel(bIdx));
        }

        byte gray = (byte)(8 + (index - 232) * 10);
        return new RgbColor(gray, gray, gray);
    }

    private static byte CubeChannel(int value) => value == 0 ? (byte)0 : (byte)(55 + value * 40);

    private static bool TryParseHexNibble(char c, out byte value)
    {
        if (c is >= '0' and <= '9') { value = (byte)(c - '0'); return true; }
        if (c is >= 'a' and <= 'f') { value = (byte)(c - 'a' + 10); return true; }
        if (c is >= 'A' and <= 'F') { value = (byte)(c - 'A' + 10); return true; }
        value = 0;
        return false;
    }

    /// <summary>
    /// Default Catppuccin Mocha 16-color ANSI palette.
    /// </summary>
    public static readonly RgbColor[] DefaultAnsiPalette =
    [
        ParseHex("#45475a"), // 0  Black
        ParseHex("#f38ba8"), // 1  Red
        ParseHex("#a6e3a1"), // 2  Green
        ParseHex("#f9e2af"), // 3  Yellow
        ParseHex("#89b4fa"), // 4  Blue
        ParseHex("#f5c2e7"), // 5  Magenta
        ParseHex("#94e2d5"), // 6  Cyan
        ParseHex("#bac2de"), // 7  White
        ParseHex("#585b70"), // 8  Bright Black
        ParseHex("#f38ba8"), // 9  Bright Red
        ParseHex("#a6e3a1"), // 10 Bright Green
        ParseHex("#f9e2af"), // 11 Bright Yellow
        ParseHex("#89b4fa"), // 12 Bright Blue
        ParseHex("#f5c2e7"), // 13 Bright Magenta
        ParseHex("#94e2d5"), // 14 Bright Cyan
        ParseHex("#a6adc8"), // 15 Bright White
    ];
}

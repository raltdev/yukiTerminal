using YTerm.Core.Color;

namespace YTerm.Core.Buffer;

[Flags]
public enum CellAttributes : ushort
{
    None = 0,
    Bold = 1 << 0,
    Dim = 1 << 1,
    Italic = 1 << 2,
    Underline = 1 << 3,
    Blink = 1 << 4,
    Inverse = 1 << 5,
    Hidden = 1 << 6,
    Strikethrough = 1 << 7,
}

public enum ColorKind : byte
{
    Default = 0,
    Indexed = 1,
    TrueColor = 2,
}

/// <summary>
/// Compact value-type color reference stored inside each terminal cell.
/// </summary>
public readonly record struct TerminalColor(ColorKind Kind, byte Index, RgbColor Rgb)
{
    public static readonly TerminalColor Default = new(ColorKind.Default, 0, default);

    public static TerminalColor FromIndex(int index)
        => new(ColorKind.Indexed, (byte)Math.Clamp(index, 0, 255), default);

    public static TerminalColor FromRgb(byte r, byte g, byte b)
        => new(ColorKind.TrueColor, 0, new RgbColor(r, g, b));

    public static TerminalColor FromRgb(RgbColor rgb)
        => new(ColorKind.TrueColor, 0, rgb);

    public RgbColor Resolve(RgbColor defaultColor, ReadOnlySpan<RgbColor> palette16) => Kind switch
    {
        ColorKind.Default => defaultColor,
        ColorKind.Indexed => RgbColor.FromXterm256(Index, palette16),
        ColorKind.TrueColor => Rgb,
        _ => defaultColor,
    };
}

/// <summary>
/// Compact struct representing a single terminal grid cell.
/// </summary>
public struct Cell
{
    public char Character;
    public TerminalColor Foreground;
    public TerminalColor Background;
    public CellAttributes Attributes;

    public static readonly Cell Empty = new()
    {
        Character = ' ',
        Foreground = TerminalColor.Default,
        Background = TerminalColor.Default,
        Attributes = CellAttributes.None,
    };

    public Cell(char ch, TerminalColor fg, TerminalColor bg, CellAttributes attrs)
    {
        Character = ch;
        Foreground = fg;
        Background = bg;
        Attributes = attrs;
    }

    public static Cell BlankWith(TerminalColor fg, TerminalColor bg) => new(' ', fg, bg, CellAttributes.None);
}

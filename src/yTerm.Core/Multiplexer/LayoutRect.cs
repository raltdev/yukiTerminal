namespace YTerm.Core.Multiplexer;

/// <summary>
/// Platform-independent floating-point rectangle used for BSP pane layout calculations.
/// </summary>
public readonly record struct LayoutRect(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public float CenterX => X + (Width * 0.5f);
    public float CenterY => Y + (Height * 0.5f);

    public bool Contains(float x, float y)
        => x >= X && x <= Right && y >= Y && y <= Bottom;
}

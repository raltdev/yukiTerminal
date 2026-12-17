namespace YTerm.Core.Buffer;

/// <summary>
/// A cell coordinate in absolute buffer space (row 0 = oldest scrollback line).
/// </summary>
public readonly record struct BufferPoint(int Row, int Col) : IComparable<BufferPoint>
{
    public int CompareTo(BufferPoint other)
    {
        int rowCmp = Row.CompareTo(other.Row);
        return rowCmp != 0 ? rowCmp : Col.CompareTo(other.Col);
    }
}

/// <summary>
/// Inclusive selection range between an anchor and an active endpoint.
/// </summary>
public readonly record struct SelectionRange(BufferPoint Anchor, BufferPoint Active)
{
    public BufferPoint Start => Anchor.CompareTo(Active) <= 0 ? Anchor : Active;
    public BufferPoint End => Anchor.CompareTo(Active) <= 0 ? Active : Anchor;

    public bool IsEmpty => Anchor == Active;

    public bool Contains(int absoluteRow, int col)
    {
        var start = Start;
        var end = End;
        if (absoluteRow < start.Row || absoluteRow > end.Row)
        {
            return false;
        }
        if (start.Row == end.Row)
        {
            return col >= start.Col && col <= end.Col;
        }
        if (absoluteRow == start.Row)
        {
            return col >= start.Col;
        }
        if (absoluteRow == end.Row)
        {
            return col <= end.Col;
        }
        return true;
    }
}

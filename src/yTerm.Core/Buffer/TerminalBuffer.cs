using System.Text;

namespace YTerm.Core.Buffer;

/// <summary>
/// Manages primary and alternate terminal screen grids, scrollback ring buffer,
/// cursor state, scroll regions, and text selection.
/// </summary>
public sealed class TerminalBuffer
{
    private TerminalLine[] _primaryGrid;
    private TerminalLine[] _altGrid;
    private TerminalLine[] _activeGrid;

    private int _savedCursorRow;
    private int _savedCursorCol;
    private TerminalColor _savedFg = TerminalColor.Default;
    private TerminalColor _savedBg = TerminalColor.Default;
    private CellAttributes _savedAttrs = CellAttributes.None;

    private int _primarySavedRow;
    private int _primarySavedCol;

    private bool _pendingWrap;

    public int Columns { get; private set; }
    public int Rows { get; private set; }

    public int CursorRow { get; private set; }
    public int CursorCol { get; private set; }
    public bool CursorVisible { get; set; } = true;

    public int ScrollTop { get; private set; }
    public int ScrollBottom { get; private set; }

    public bool IsAlternateScreen { get; private set; }

    public TerminalColor CurrentForeground { get; set; } = TerminalColor.Default;
    public TerminalColor CurrentBackground { get; set; } = TerminalColor.Default;
    public CellAttributes CurrentAttributes { get; set; } = CellAttributes.None;

    public ScrollbackBuffer Scrollback { get; }

    /// <summary>
    /// Lines scrolled up from the live bottom (0 = live view).
    /// </summary>
    public int ViewportOffset { get; private set; }

    public SelectionRange? Selection { get; set; }

    public TerminalBuffer(int columns, int rows, int scrollbackLines = 10_000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);

        Columns = columns;
        Rows = rows;
        ScrollTop = 0;
        ScrollBottom = rows - 1;
        Scrollback = new ScrollbackBuffer(scrollbackLines);

        _primaryGrid = CreateGrid(rows, columns);
        _altGrid = CreateGrid(rows, columns);
        _activeGrid = _primaryGrid;
    }

    private static TerminalLine[] CreateGrid(int rows, int columns)
    {
        var grid = new TerminalLine[rows];
        for (int i = 0; i < rows; i++)
        {
            grid[i] = new TerminalLine(columns);
        }
        return grid;
    }

    public Cell BlankCell => Cell.BlankWith(TerminalColor.Default, CurrentBackground);

    public TerminalLine GetScreenLine(int row) => _activeGrid[Math.Clamp(row, 0, Rows - 1)];

    /// <summary>
    /// Total rows in absolute space (scrollback + active screen when on primary screen).
    /// </summary>
    public int TotalLines => IsAlternateScreen ? Rows : Scrollback.Count + Rows;

    /// <summary>
    /// Returns the absolute row index corresponding to a visible viewport row (0..Rows-1).
    /// </summary>
    public int ViewportRowToAbsoluteRow(int viewportRow)
    {
        if (IsAlternateScreen)
        {
            return Math.Clamp(viewportRow, 0, Rows - 1);
        }

        int scrollbackCount = Scrollback.Count;
        int offset = Math.Clamp(ViewportOffset, 0, scrollbackCount);
        int topAbsoluteRow = scrollbackCount - offset;
        return Math.Clamp(topAbsoluteRow + viewportRow, 0, scrollbackCount + Rows - 1);
    }

    /// <summary>
    /// Gets the line displayed at a given viewport row (accounting for ViewportOffset).
    /// </summary>
    public TerminalLine GetViewportLine(int viewportRow)
    {
        if (IsAlternateScreen)
        {
            return _activeGrid[Math.Clamp(viewportRow, 0, Rows - 1)];
        }

        int absRow = ViewportRowToAbsoluteRow(viewportRow);
        return GetAbsoluteLine(absRow);
    }

    public TerminalLine GetAbsoluteLine(int absoluteRow)
    {
        if (IsAlternateScreen)
        {
            return _activeGrid[Math.Clamp(absoluteRow, 0, Rows - 1)];
        }

        int sbCount = Scrollback.Count;
        if (absoluteRow < sbCount)
        {
            return Scrollback[absoluteRow];
        }

        int screenRow = Math.Clamp(absoluteRow - sbCount, 0, Rows - 1);
        return _primaryGrid[screenRow];
    }

    public void ScrollViewport(int deltaLines)
    {
        if (IsAlternateScreen)
        {
            ViewportOffset = 0;
            return;
        }

        ViewportOffset = Math.Clamp(ViewportOffset + deltaLines, 0, Scrollback.Count);
    }

    public void ResetViewport() => ViewportOffset = 0;

    public void PutChar(char ch)
    {
        if (_pendingWrap)
        {
            _activeGrid[CursorRow].IsWrapped = true;
            CursorCol = 0;
            LineFeed();
            _pendingWrap = false;
        }

        var line = _activeGrid[CursorRow];
        line[CursorCol] = new Cell(ch, CurrentForeground, CurrentBackground, CurrentAttributes);
        line.IsDirty = true;

        if (CursorCol == Columns - 1)
        {
            _pendingWrap = true;
        }
        else
        {
            CursorCol++;
        }
    }

    public void CarriageReturn()
    {
        CursorCol = 0;
        _pendingWrap = false;
    }

    public void Backspace()
    {
        _pendingWrap = false;
        if (CursorCol > 0)
        {
            CursorCol--;
        }
    }

    public void Tab()
    {
        _pendingWrap = false;
        int nextTab = ((CursorCol / 8) + 1) * 8;
        CursorCol = Math.Min(nextTab, Columns - 1);
    }

    public void LineFeed()
    {
        _pendingWrap = false;
        if (CursorRow == ScrollBottom)
        {
            ScrollUp(1);
        }
        else if (CursorRow < Rows - 1)
        {
            CursorRow++;
        }
    }

    public void ReverseIndex()
    {
        _pendingWrap = false;
        if (CursorRow == ScrollTop)
        {
            ScrollDown(1);
        }
        else if (CursorRow > 0)
        {
            CursorRow--;
        }
    }

    public void SetCursorPosition(int row, int col)
    {
        _pendingWrap = false;
        CursorRow = Math.Clamp(row, 0, Rows - 1);
        CursorCol = Math.Clamp(col, 0, Columns - 1);
    }

    public void MoveCursor(int deltaRow, int deltaCol)
    {
        SetCursorPosition(CursorRow + deltaRow, CursorCol + deltaCol);
    }

    public void SaveCursor()
    {
        _savedCursorRow = CursorRow;
        _savedCursorCol = CursorCol;
        _savedFg = CurrentForeground;
        _savedBg = CurrentBackground;
        _savedAttrs = CurrentAttributes;
    }

    public void RestoreCursor()
    {
        _pendingWrap = false;
        CursorRow = Math.Clamp(_savedCursorRow, 0, Rows - 1);
        CursorCol = Math.Clamp(_savedCursorCol, 0, Columns - 1);
        CurrentForeground = _savedFg;
        CurrentBackground = _savedBg;
        CurrentAttributes = _savedAttrs;
    }

    public void SetScrollRegion(int top, int bottom)
    {
        top = Math.Clamp(top, 0, Rows - 1);
        bottom = Math.Clamp(bottom, 0, Rows - 1);
        if (top < bottom)
        {
            ScrollTop = top;
            ScrollBottom = bottom;
        }
        else
        {
            ScrollTop = 0;
            ScrollBottom = Rows - 1;
        }
        SetCursorPosition(0, 0);
    }

    public void ScrollUp(int count)
    {
        count = Math.Max(1, count);
        int regionHeight = ScrollBottom - ScrollTop + 1;
        count = Math.Min(count, regionHeight);

        bool pushToScrollback = !IsAlternateScreen && ScrollTop == 0 && ScrollBottom == Rows - 1;
        if (pushToScrollback)
        {
            for (int i = 0; i < count; i++)
            {
                Scrollback.Push(_activeGrid[i].Clone());
            }
            if (ViewportOffset > 0)
            {
                ViewportOffset = Math.Min(ViewportOffset + count, Scrollback.Count);
            }
        }

        for (int r = ScrollTop; r <= ScrollBottom - count; r++)
        {
            _activeGrid[r] = _activeGrid[r + count];
            _activeGrid[r].IsDirty = true;
        }

        var blank = BlankCell;
        for (int r = ScrollBottom - count + 1; r <= ScrollBottom; r++)
        {
            _activeGrid[r] = new TerminalLine(Columns, blank);
        }
    }

    public void ScrollDown(int count)
    {
        count = Math.Max(1, count);
        int regionHeight = ScrollBottom - ScrollTop + 1;
        count = Math.Min(count, regionHeight);

        for (int r = ScrollBottom; r >= ScrollTop + count; r--)
        {
            _activeGrid[r] = _activeGrid[r - count];
            _activeGrid[r].IsDirty = true;
        }

        var blank = BlankCell;
        for (int r = ScrollTop; r < ScrollTop + count; r++)
        {
            _activeGrid[r] = new TerminalLine(Columns, blank);
        }
    }

    public void InsertLines(int count)
    {
        if (CursorRow < ScrollTop || CursorRow > ScrollBottom)
        {
            return;
        }

        count = Math.Clamp(count, 1, ScrollBottom - CursorRow + 1);
        for (int r = ScrollBottom; r >= CursorRow + count; r--)
        {
            _activeGrid[r] = _activeGrid[r - count];
            _activeGrid[r].IsDirty = true;
        }

        var blank = BlankCell;
        for (int r = CursorRow; r < CursorRow + count; r++)
        {
            _activeGrid[r] = new TerminalLine(Columns, blank);
        }
    }

    public void DeleteLines(int count)
    {
        if (CursorRow < ScrollTop || CursorRow > ScrollBottom)
        {
            return;
        }

        count = Math.Clamp(count, 1, ScrollBottom - CursorRow + 1);
        for (int r = CursorRow; r <= ScrollBottom - count; r++)
        {
            _activeGrid[r] = _activeGrid[r + count];
            _activeGrid[r].IsDirty = true;
        }

        var blank = BlankCell;
        for (int r = ScrollBottom - count + 1; r <= ScrollBottom; r++)
        {
            _activeGrid[r] = new TerminalLine(Columns, blank);
        }
    }

    public void InsertCharacters(int count)
    {
        count = Math.Clamp(count, 1, Columns - CursorCol);
        var line = _activeGrid[CursorRow];
        for (int c = Columns - 1; c >= CursorCol + count; c--)
        {
            line[c] = line[c - count];
        }
        line.ClearRange(CursorCol, CursorCol + count, BlankCell);
    }

    public void DeleteCharacters(int count)
    {
        count = Math.Clamp(count, 1, Columns - CursorCol);
        var line = _activeGrid[CursorRow];
        for (int c = CursorCol; c < Columns - count; c++)
        {
            line[c] = line[c + count];
        }
        line.ClearRange(Columns - count, Columns, BlankCell);
    }

    public void EraseCharacters(int count)
    {
        count = Math.Clamp(count, 1, Columns - CursorCol);
        _activeGrid[CursorRow].ClearRange(CursorCol, CursorCol + count, BlankCell);
    }

    public void EraseInLine(int mode)
    {
        var line = _activeGrid[CursorRow];
        var blank = BlankCell;
        switch (mode)
        {
            case 0: // Cursor to end of line
                line.ClearRange(CursorCol, Columns, blank);
                break;
            case 1: // Start of line to cursor
                line.ClearRange(0, CursorCol + 1, blank);
                break;
            case 2: // Entire line
                line.Clear(blank);
                break;
        }
    }

    public void EraseInDisplay(int mode)
    {
        var blank = BlankCell;
        switch (mode)
        {
            case 0: // Cursor to end of display
                _activeGrid[CursorRow].ClearRange(CursorCol, Columns, blank);
                for (int r = CursorRow + 1; r < Rows; r++)
                {
                    _activeGrid[r].Clear(blank);
                }
                break;
            case 1: // Start of display to cursor
                for (int r = 0; r < CursorRow; r++)
                {
                    _activeGrid[r].Clear(blank);
                }
                _activeGrid[CursorRow].ClearRange(0, CursorCol + 1, blank);
                break;
            case 2: // Entire screen
                for (int r = 0; r < Rows; r++)
                {
                    _activeGrid[r].Clear(blank);
                }
                break;
            case 3: // Entire screen + scrollback
                for (int r = 0; r < Rows; r++)
                {
                    _activeGrid[r].Clear(blank);
                }
                Scrollback.Clear();
                ViewportOffset = 0;
                break;
        }
    }

    public void EnterAlternateScreen()
    {
        if (IsAlternateScreen)
        {
            return;
        }

        _primarySavedRow = CursorRow;
        _primarySavedCol = CursorCol;
        IsAlternateScreen = true;
        _activeGrid = _altGrid;
        for (int r = 0; r < Rows; r++)
        {
            _altGrid[r].Clear(Cell.Empty);
        }
        ScrollTop = 0;
        ScrollBottom = Rows - 1;
        CursorRow = 0;
        CursorCol = 0;
        _pendingWrap = false;
        ViewportOffset = 0;
        Selection = null;
    }

    public void ExitAlternateScreen()
    {
        if (!IsAlternateScreen)
        {
            return;
        }

        IsAlternateScreen = false;
        _activeGrid = _primaryGrid;
        ScrollTop = 0;
        ScrollBottom = Rows - 1;
        CursorRow = Math.Clamp(_primarySavedRow, 0, Rows - 1);
        CursorCol = Math.Clamp(_primarySavedCol, 0, Columns - 1);
        _pendingWrap = false;
        Selection = null;
    }

    public void ResetAttributes()
    {
        CurrentForeground = TerminalColor.Default;
        CurrentBackground = TerminalColor.Default;
        CurrentAttributes = CellAttributes.None;
    }

    public void Reset()
    {
        ExitAlternateScreen();
        ResetAttributes();
        CursorVisible = true;
        ScrollTop = 0;
        ScrollBottom = Rows - 1;
        CursorRow = 0;
        CursorCol = 0;
        _pendingWrap = false;
        for (int r = 0; r < Rows; r++)
        {
            _primaryGrid[r].Clear(Cell.Empty);
            _altGrid[r].Clear(Cell.Empty);
        }
        Selection = null;
    }

    public void Resize(int newColumns, int newRows)
    {
        newColumns = Math.Max(2, newColumns);
        newRows = Math.Max(1, newRows);

        if (newColumns == Columns && newRows == Rows)
        {
            return;
        }

        _primaryGrid = ResizeGrid(_primaryGrid, newColumns, newRows, pushOverflowToScrollback: !IsAlternateScreen);
        _altGrid = ResizeGrid(_altGrid, newColumns, newRows, pushOverflowToScrollback: false);
        _activeGrid = IsAlternateScreen ? _altGrid : _primaryGrid;

        Columns = newColumns;
        Rows = newRows;
        ScrollTop = 0;
        ScrollBottom = newRows - 1;
        CursorRow = Math.Clamp(CursorRow, 0, newRows - 1);
        CursorCol = Math.Clamp(CursorCol, 0, newColumns - 1);
        _pendingWrap = false;
        ViewportOffset = Math.Clamp(ViewportOffset, 0, Scrollback.Count);
        Selection = null;
    }

    private TerminalLine[] ResizeGrid(TerminalLine[] oldGrid, int newColumns, int newRows, bool pushOverflowToScrollback)
    {
        int oldRows = oldGrid.Length;
        var next = new TerminalLine[newRows];

        if (newRows >= oldRows)
        {
            for (int r = 0; r < oldRows; r++)
            {
                oldGrid[r].Resize(newColumns, Cell.Empty);
                next[r] = oldGrid[r];
            }
            for (int r = oldRows; r < newRows; r++)
            {
                next[r] = new TerminalLine(newColumns);
            }
        }
        else
        {
            // Keep the bottom lines visible if cursor is near the bottom; push top overflow into scrollback.
            int overflow = Math.Max(0, Math.Min(oldRows - newRows, CursorRow - newRows + 1));
            if (pushOverflowToScrollback)
            {
                for (int r = 0; r < overflow; r++)
                {
                    Scrollback.Push(oldGrid[r].Clone());
                }
            }

            for (int r = 0; r < newRows; r++)
            {
                var line = oldGrid[r + overflow];
                line.Resize(newColumns, Cell.Empty);
                next[r] = line;
            }

            if (pushOverflowToScrollback)
            {
                CursorRow = Math.Max(0, CursorRow - overflow);
            }
        }

        return next;
    }

    public string GetSelectedText()
    {
        if (Selection is not { } sel || sel.IsEmpty)
        {
            return string.Empty;
        }

        var start = sel.Start;
        var end = sel.End;
        var sb = new StringBuilder();

        int maxRow = TotalLines - 1;
        int startRow = Math.Clamp(start.Row, 0, maxRow);
        int endRow = Math.Clamp(end.Row, startRow, maxRow);

        for (int row = startRow; row <= endRow; row++)
        {
            var line = GetAbsoluteLine(row);
            int cStart = row == startRow ? Math.Clamp(start.Col, 0, line.Length - 1) : 0;
            int cEnd = row == endRow ? Math.Clamp(end.Col, 0, line.Length - 1) : line.Length - 1;

            int trimEnd = cEnd;
            if (row < endRow && !line.IsWrapped)
            {
                while (trimEnd >= cStart && (line[trimEnd].Character == ' ' || line[trimEnd].Character == '\0'))
                {
                    trimEnd--;
                }
            }

            for (int c = cStart; c <= trimEnd; c++)
            {
                char ch = line[c].Character;
                sb.Append(ch == '\0' ? ' ' : ch);
            }

            if (row < endRow && !line.IsWrapped)
            {
                sb.AppendLine();
            }
        }

        return sb.ToString();
    }
}

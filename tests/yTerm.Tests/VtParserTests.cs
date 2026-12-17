using Xunit;
using YTerm.Core;
using YTerm.Core.Buffer;
using YTerm.Core.Color;

namespace YTerm.Tests;

public sealed class VtParserTests
{
    [Fact]
    public void Sgr_TrueColor24Bit_ForegroundAndBackground()
    {
        var session = new TerminalSession(80, 24);
        session.FeedText("\x1b[38;2;12;34;56;48;2;200;150;100mA\x1b[0mB");

        var cellA = session.Buffer.GetScreenLine(0)[0];
        var cellB = session.Buffer.GetScreenLine(0)[1];

        Assert.Equal('A', cellA.Character);
        Assert.Equal(ColorKind.TrueColor, cellA.Foreground.Kind);
        Assert.Equal(new RgbColor(12, 34, 56), cellA.Foreground.Rgb);
        Assert.Equal(ColorKind.TrueColor, cellA.Background.Kind);
        Assert.Equal(new RgbColor(200, 150, 100), cellA.Background.Rgb);

        Assert.Equal('B', cellB.Character);
        Assert.Equal(ColorKind.Default, cellB.Foreground.Kind);
        Assert.Equal(ColorKind.Default, cellB.Background.Kind);
    }

    [Fact]
    public void Sgr_16And256Colors_AndTextAttributes()
    {
        var session = new TerminalSession(80, 24);
        session.FeedText("\x1b[1;2;3;4;7;38;5;196;42mX\x1b[22;23;24;27mY");

        var cellX = session.Buffer.GetScreenLine(0)[0];
        var cellY = session.Buffer.GetScreenLine(0)[1];

        Assert.True(cellX.Attributes.HasFlag(CellAttributes.Bold));
        Assert.True(cellX.Attributes.HasFlag(CellAttributes.Dim));
        Assert.True(cellX.Attributes.HasFlag(CellAttributes.Italic));
        Assert.True(cellX.Attributes.HasFlag(CellAttributes.Underline));
        Assert.True(cellX.Attributes.HasFlag(CellAttributes.Inverse));
        Assert.Equal(ColorKind.Indexed, cellX.Foreground.Kind);
        Assert.Equal(196, cellX.Foreground.Index);
        Assert.Equal(ColorKind.Indexed, cellX.Background.Kind);
        Assert.Equal(2, cellX.Background.Index);

        Assert.Equal(CellAttributes.None, cellY.Attributes);
    }

    [Fact]
    public void CursorMovement_AndEraseInLineAndDisplay()
    {
        var session = new TerminalSession(20, 5);
        session.FeedText("Hello World");
        session.FeedText("\x1b[1;7H\x1b[0K"); // Move to row 1 col 7, erase to end of line
        Assert.Equal("Hello", session.Buffer.GetScreenLine(0).GetText());

        session.FeedText("\x1b[3;5HX\x1b[1A\x1b[2CY");
        Assert.Equal('X', session.Buffer.GetScreenLine(2)[4].Character);
        Assert.Equal('Y', session.Buffer.GetScreenLine(1)[7].Character);

        session.FeedText("\x1b[2J"); // Clear entire screen
        Assert.Equal(string.Empty, session.Buffer.GetScreenLine(0).GetText());
        Assert.Equal(string.Empty, session.Buffer.GetScreenLine(1).GetText());
    }

    [Fact]
    public void AlternateScreenBuffer_PreservesPrimaryContentAndCursor()
    {
        var session = new TerminalSession(40, 10);
        session.FeedText("Primary Line 1\r\nPrimary Line 2");
        int savedRow = session.Buffer.CursorRow;
        int savedCol = session.Buffer.CursorCol;

        session.FeedText("\x1b[?1049h");
        Assert.True(session.Buffer.IsAlternateScreen);
        Assert.Equal(string.Empty, session.Buffer.GetScreenLine(0).GetText());

        session.FeedText("Alt Screen App");
        Assert.Equal("Alt Screen App", session.Buffer.GetScreenLine(0).GetText());

        session.FeedText("\x1b[?1049l");
        Assert.False(session.Buffer.IsAlternateScreen);
        Assert.Equal("Primary Line 1", session.Buffer.GetScreenLine(0).GetText());
        Assert.Equal("Primary Line 2", session.Buffer.GetScreenLine(1).GetText());
        Assert.Equal(savedRow, session.Buffer.CursorRow);
        Assert.Equal(savedCol, session.Buffer.CursorCol);
    }

    [Fact]
    public void ScrollRegion_ScrollsOnlyWithinMargins()
    {
        var session = new TerminalSession(20, 5);
        session.FeedText("Header\r\nRow1\r\nRow2\r\nRow3\r\nFooter");
        session.FeedText("\x1b[2;4r"); // Scroll region: rows 2..4 (1-based => indices 1..3)
        session.FeedText("\x1b[4;1H\nRow4");

        Assert.Equal("Header", session.Buffer.GetScreenLine(0).GetText());
        Assert.Equal("Row2", session.Buffer.GetScreenLine(1).GetText());
        Assert.Equal("Row3", session.Buffer.GetScreenLine(2).GetText());
        Assert.Equal("Row4", session.Buffer.GetScreenLine(3).GetText());
        Assert.Equal("Footer", session.Buffer.GetScreenLine(4).GetText());
    }

    [Fact]
    public void OscTitles_AndBracketedPasteMode()
    {
        var session = new TerminalSession(80, 24);
        string? observedTitle = null;
        session.TitleChanged += t => observedTitle = t;

        session.FeedText("\x1b]0;yTerm - pwsh\x07");
        Assert.Equal("yTerm - pwsh", session.Title);
        Assert.Equal("yTerm - pwsh", observedTitle);

        session.FeedText("\x1b]2;Vim Session\x1b\\");
        Assert.Equal("Vim Session", session.Title);

        session.FeedText("\x1b[?2004h");
        Assert.True(session.BracketedPasteMode);
        session.FeedText("\x1b[?2004l");
        Assert.False(session.BracketedPasteMode);
    }

    [Fact]
    public void ScrollbackRingBuffer_StoresAndExtractsSelection()
    {
        var session = new TerminalSession(20, 3, scrollbackLines: 4);
        for (int i = 1; i <= 8; i++)
        {
            session.FeedText(i == 1 ? $"Line {i}" : $"\r\nLine {i}");
        }

        // Visible rows: Line 6, Line 7, Line 8; Scrollback (capacity 4): Line 2, Line 3, Line 4, Line 5
        Assert.Equal(4, session.Buffer.Scrollback.Count);
        Assert.Equal("Line 2", session.Buffer.Scrollback[0].GetText());
        Assert.Equal("Line 5", session.Buffer.Scrollback[3].GetText());
        Assert.Equal("Line 6", session.Buffer.GetScreenLine(0).GetText());
        Assert.Equal("Line 8", session.Buffer.GetScreenLine(2).GetText());

        // Select "Line 6" and "Line 7"
        session.Buffer.Selection = new SelectionRange(new BufferPoint(4, 0), new BufferPoint(5, 5));
        string selected = session.Buffer.GetSelectedText();
        Assert.Equal($"Line 6{Environment.NewLine}Line 7", selected);
    }
}

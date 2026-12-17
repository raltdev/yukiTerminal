using YTerm.Core;
using YTerm.Pty;

namespace YTerm.App.Tabs;

/// <summary>
/// Represents a single leaf terminal pane pairing its own VT TerminalSession
/// and live Windows ConPTY process.
/// </summary>
public sealed class TerminalPane : IDisposable
{
    public Guid Id { get; } = Guid.NewGuid();
    public TerminalSession Session { get; }
    public ConPtySession Pty { get; }
    public string Title { get; private set; }
    public bool HasExited { get; private set; }

    public event Action<TerminalPane>? ContentUpdated;
    public event Action<TerminalPane, string>? TitleChanged;
    public event Action<TerminalPane, int>? Exited;

    public TerminalPane(string shellCommand, int columns, int rows, int scrollbackLines)
    {
        Title = Path.GetFileNameWithoutExtension(shellCommand);
        if (string.IsNullOrWhiteSpace(Title))
        {
            Title = "yTerm";
        }

        int safeCols = Math.Max(2, columns);
        int safeRows = Math.Max(1, rows);

        Session = new TerminalSession(safeCols, safeRows, scrollbackLines);
        Session.ContentUpdated += () => ContentUpdated?.Invoke(this);
        Session.TitleChanged += title =>
        {
            Title = title;
            TitleChanged?.Invoke(this, title);
        };

        Pty = ConPtySession.Start(
            shellCommand,
            (short)safeCols,
            (short)safeRows,
            onOutput: bytes => Session.FeedBytes(bytes),
            onExited: exitCode =>
            {
                HasExited = true;
                Exited?.Invoke(this, exitCode);
            });

        Session.DeviceResponse += response => Pty.Write(response);
    }

    public void Resize(int columns, int rows)
    {
        int safeCols = Math.Max(2, columns);
        int safeRows = Math.Max(1, rows);
        if (Session.Buffer.Columns == safeCols && Session.Buffer.Rows == safeRows)
        {
            return;
        }

        Session.Resize(safeCols, safeRows);
        Pty.Resize((short)safeCols, (short)safeRows);
    }

    public void SendText(string text) => Pty.Write(text);

    public void SendBytes(ReadOnlySpan<byte> bytes) => Pty.Write(bytes);

    public void Dispose()
    {
        Pty.Dispose();
    }
}

using System.Text;
using YTerm.Core.Buffer;
using YTerm.Core.Parser;

namespace YTerm.Core;

/// <summary>
/// Thread-safe terminal emulator session combining UTF-8 stream decoding,
/// VT100/ANSI/xterm parsing, and screen/scrollback buffer management.
/// </summary>
public sealed class TerminalSession
{
    private readonly Decoder _utf8Decoder = Encoding.UTF8.GetDecoder();
    private char[] _decodeBuffer = new char[4096];

    public Lock SyncRoot { get; } = new();
    public TerminalBuffer Buffer { get; }
    public VtParser Parser { get; }

    public string Title => Parser.WindowTitle;
    public bool BracketedPasteMode => Parser.BracketedPasteMode;
    public bool ApplicationCursorKeys => Parser.ApplicationCursorKeys;

    public event Action<string>? TitleChanged;
    public event Action? BellRang;
    public event Action<string>? DeviceResponse;
    public event Action? ContentUpdated;

    public TerminalSession(int columns = 120, int rows = 30, int scrollbackLines = 10_000)
    {
        Buffer = new TerminalBuffer(columns, rows, scrollbackLines);
        Parser = new VtParser(Buffer);
        Parser.TitleChanged += title => TitleChanged?.Invoke(title);
        Parser.BellRang += () => BellRang?.Invoke();
        Parser.DeviceResponse += resp => DeviceResponse?.Invoke(resp);
    }

    public void FeedBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return;
        }

        lock (SyncRoot)
        {
            int maxChars = Encoding.UTF8.GetMaxCharCount(bytes.Length);
            if (_decodeBuffer.Length < maxChars)
            {
                _decodeBuffer = new char[maxChars];
            }

            int charCount = _utf8Decoder.GetChars(bytes, _decodeBuffer, flush: false);
            if (charCount > 0)
            {
                Parser.Feed(_decodeBuffer.AsSpan(0, charCount));
            }
        }

        ContentUpdated?.Invoke();
    }

    public void FeedText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        lock (SyncRoot)
        {
            Parser.Feed(text);
        }

        ContentUpdated?.Invoke();
    }

    public void Resize(int columns, int rows)
    {
        lock (SyncRoot)
        {
            Buffer.Resize(columns, rows);
        }

        ContentUpdated?.Invoke();
    }

    public void UpdateScrollbackLimit(int scrollbackLines)
    {
        lock (SyncRoot)
        {
            Buffer.Scrollback.SetCapacity(scrollbackLines);
        }
    }
}

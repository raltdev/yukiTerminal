using System.Text;
using YTerm.Core.Buffer;

namespace YTerm.Core.Parser;

/// <summary>
/// VT100 / ANSI / xterm escape sequence state-machine parser.
/// Supports CSI cursor/erase/scroll/region commands, full SGR (16, 256, 24-bit TrueColor),
/// DEC private modes (?25, ?1049, ?2004, ?1), and OSC window titles (0, 2).
/// </summary>
public sealed class VtParser
{
    private enum State
    {
        Ground,
        Escape,
        EscapeIntermediate,
        CsiEntry,
        CsiParam,
        CsiIntermediate,
        OscString,
        OscEscape,
        DcsPassthrough,
        DcsEscape,
    }

    private readonly TerminalBuffer _buffer;
    private readonly List<int> _csiParams = new(16);
    private readonly StringBuilder _oscBuffer = new(128);

    private State _state = State.Ground;
    private char _csiPrefix;
    private int _currentParam = -1;
    private bool _hasParamDigits;

    public bool BracketedPasteMode { get; private set; }
    public bool ApplicationCursorKeys { get; private set; }
    public string WindowTitle { get; private set; } = "yTerm";

    public event Action<string>? TitleChanged;
    public event Action? BellRang;
    public event Action<string>? DeviceResponse;

    public VtParser(TerminalBuffer buffer)
    {
        _buffer = buffer;
    }

    public void Feed(ReadOnlySpan<char> text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            ProcessChar(text[i]);
        }
    }

    public void Feed(string text) => Feed(text.AsSpan());

    private void ProcessChar(char ch)
    {
        // C0 controls can interrupt most states (except OSC/DCS payloads which handle BEL/ESC specially).
        if (ch == '\x1b' && _state is not State.OscString and not State.DcsPassthrough)
        {
            _state = State.Escape;
            return;
        }

        switch (_state)
        {
            case State.Ground:
                HandleGround(ch);
                break;
            case State.Escape:
                HandleEscape(ch);
                break;
            case State.EscapeIntermediate:
                if (ch is >= '\x30' and <= '\x7e')
                {
                    _state = State.Ground;
                }
                break;
            case State.CsiEntry:
                HandleCsiEntry(ch);
                break;
            case State.CsiParam:
                HandleCsiParam(ch);
                break;
            case State.CsiIntermediate:
                if (ch is >= '\x40' and <= '\x7e')
                {
                    DispatchCsi(ch);
                    _state = State.Ground;
                }
                else if (ch < '\x20')
                {
                    ExecuteC0(ch);
                }
                break;
            case State.OscString:
                HandleOsc(ch);
                break;
            case State.OscEscape:
                if (ch == '\\')
                {
                    DispatchOsc();
                    _state = State.Ground;
                }
                else
                {
                    _state = State.Escape;
                    HandleEscape(ch);
                }
                break;
            case State.DcsPassthrough:
                if (ch == '\x1b')
                {
                    _state = State.DcsEscape;
                }
                break;
            case State.DcsEscape:
                if (ch == '\\')
                {
                    _state = State.Ground;
                }
                else
                {
                    _state = State.DcsPassthrough;
                }
                break;
        }
    }

    private void HandleGround(char ch)
    {
        if (ch < '\x20' || ch == '\x7f')
        {
            ExecuteC0(ch);
            return;
        }

        _buffer.PutChar(ch);
    }

    private void ExecuteC0(char ch)
    {
        switch (ch)
        {
            case '\x07': // BEL
                BellRang?.Invoke();
                break;
            case '\x08': // BS
                _buffer.Backspace();
                break;
            case '\x09': // HT
                _buffer.Tab();
                break;
            case '\x0a': // LF
            case '\x0b': // VT
            case '\x0c': // FF
                _buffer.LineFeed();
                break;
            case '\x0d': // CR
                _buffer.CarriageReturn();
                break;
        }
    }

    private void HandleEscape(char ch)
    {
        switch (ch)
        {
            case '[':
                ResetCsi();
                _state = State.CsiEntry;
                break;
            case ']':
                _oscBuffer.Clear();
                _state = State.OscString;
                break;
            case 'P': // DCS
                _state = State.DcsPassthrough;
                break;
            case '7': // DECSC
                _buffer.SaveCursor();
                _state = State.Ground;
                break;
            case '8': // DECRC
                _buffer.RestoreCursor();
                _state = State.Ground;
                break;
            case 'D': // IND
                _buffer.LineFeed();
                _state = State.Ground;
                break;
            case 'E': // NEL
                _buffer.CarriageReturn();
                _buffer.LineFeed();
                _state = State.Ground;
                break;
            case 'M': // RI
                _buffer.ReverseIndex();
                _state = State.Ground;
                break;
            case 'c': // RIS (Full reset)
                _buffer.Reset();
                BracketedPasteMode = false;
                ApplicationCursorKeys = false;
                _state = State.Ground;
                break;
            case >= '\x20' and <= '\x2f': // Charset selection etc. (e.g. ESC ( B)
                _state = State.EscapeIntermediate;
                break;
            default:
                _state = State.Ground;
                break;
        }
    }

    private void ResetCsi()
    {
        _csiParams.Clear();
        _csiPrefix = '\0';
        _currentParam = -1;
        _hasParamDigits = false;
    }

    private void HandleCsiEntry(char ch)
    {
        if (ch is '?' or '>' or '<' or '=')
        {
            _csiPrefix = ch;
            _state = State.CsiParam;
            return;
        }

        _state = State.CsiParam;
        HandleCsiParam(ch);
    }

    private void HandleCsiParam(char ch)
    {
        if (ch is >= '0' and <= '9')
        {
            int digit = ch - '0';
            _currentParam = _hasParamDigits ? (_currentParam * 10) + digit : digit;
            _hasParamDigits = true;
            return;
        }

        if (ch is ';' or ':')
        {
            _csiParams.Add(_hasParamDigits ? _currentParam : 0);
            _currentParam = -1;
            _hasParamDigits = false;
            return;
        }

        if (ch is >= '\x20' and <= '\x2f')
        {
            FinalizePendingParam();
            _state = State.CsiIntermediate;
            return;
        }

        if (ch is >= '\x40' and <= '\x7e')
        {
            FinalizePendingParam();
            DispatchCsi(ch);
            _state = State.Ground;
            return;
        }

        if (ch < '\x20')
        {
            ExecuteC0(ch);
        }
    }

    private void FinalizePendingParam()
    {
        if (_hasParamDigits || _csiParams.Count > 0)
        {
            _csiParams.Add(_hasParamDigits ? _currentParam : 0);
        }
    }

    private int Param(int index, int defaultValue)
    {
        if (index >= _csiParams.Count)
        {
            return defaultValue;
        }
        int val = _csiParams[index];
        return val <= 0 ? defaultValue : val;
    }

    private int RawParam(int index, int defaultValue = 0)
        => index < _csiParams.Count ? _csiParams[index] : defaultValue;

    private void DispatchCsi(char finalChar)
    {
        if (_csiPrefix == '?')
        {
            DispatchDecPrivateMode(finalChar);
            return;
        }

        if (_csiPrefix != '\0')
        {
            // Ignore secondary DA (>) or other private prefixes cleanly.
            return;
        }

        switch (finalChar)
        {
            case 'A': // CUU - Cursor Up
                _buffer.MoveCursor(-Param(0, 1), 0);
                break;
            case 'B': // CUD - Cursor Down
                _buffer.MoveCursor(Param(0, 1), 0);
                break;
            case 'C': // CUF - Cursor Forward
                _buffer.MoveCursor(0, Param(0, 1));
                break;
            case 'D': // CUB - Cursor Backward
                _buffer.MoveCursor(0, -Param(0, 1));
                break;
            case 'E': // CNL - Cursor Next Line
                _buffer.SetCursorPosition(_buffer.CursorRow + Param(0, 1), 0);
                break;
            case 'F': // CPL - Cursor Previous Line
                _buffer.SetCursorPosition(_buffer.CursorRow - Param(0, 1), 0);
                break;
            case 'G': // CHA - Cursor Horizontal Absolute
            case '`':
                _buffer.SetCursorPosition(_buffer.CursorRow, Param(0, 1) - 1);
                break;
            case 'H': // CUP - Cursor Position
            case 'f': // HVP
                _buffer.SetCursorPosition(Param(0, 1) - 1, Param(1, 1) - 1);
                break;
            case 'd': // VPA - Vertical Position Absolute
                _buffer.SetCursorPosition(Param(0, 1) - 1, _buffer.CursorCol);
                break;
            case 'J': // ED - Erase in Display
                _buffer.EraseInDisplay(RawParam(0, 0));
                break;
            case 'K': // EL - Erase in Line
                _buffer.EraseInLine(RawParam(0, 0));
                break;
            case 'X': // ECH - Erase Characters
                _buffer.EraseCharacters(Param(0, 1));
                break;
            case 'L': // IL - Insert Lines
                _buffer.InsertLines(Param(0, 1));
                break;
            case 'M': // DL - Delete Lines
                _buffer.DeleteLines(Param(0, 1));
                break;
            case '@': // ICH - Insert Characters
                _buffer.InsertCharacters(Param(0, 1));
                break;
            case 'P': // DCH - Delete Characters
                _buffer.DeleteCharacters(Param(0, 1));
                break;
            case 'S': // SU - Scroll Up
                _buffer.ScrollUp(Param(0, 1));
                break;
            case 'T': // SD - Scroll Down
                _buffer.ScrollDown(Param(0, 1));
                break;
            case 'r': // DECSTBM - Set Scrolling Region
                int top = Param(0, 1) - 1;
                int bottom = Param(1, _buffer.Rows) - 1;
                _buffer.SetScrollRegion(top, bottom);
                break;
            case 's': // SCP - Save Cursor Position
                _buffer.SaveCursor();
                break;
            case 'u': // RCP - Restore Cursor Position
                _buffer.RestoreCursor();
                break;
            case 'm': // SGR - Select Graphic Rendition
                ApplySgr();
                break;
            case 'n': // DSR - Device Status Report
                if (RawParam(0) == 6)
                {
                    DeviceResponse?.Invoke($"\x1b[{_buffer.CursorRow + 1};{_buffer.CursorCol + 1}R");
                }
                else if (RawParam(0) == 5)
                {
                    DeviceResponse?.Invoke("\x1b[0n");
                }
                break;
            case 'c': // DA - Primary Device Attributes
                DeviceResponse?.Invoke("\x1b[?62;c");
                break;
        }
    }

    private void DispatchDecPrivateMode(char finalChar)
    {
        if (finalChar is not ('h' or 'l'))
        {
            return;
        }

        bool enable = finalChar == 'h';
        foreach (int mode in _csiParams)
        {
            switch (mode)
            {
                case 1: // DECCKM - Application Cursor Keys
                    ApplicationCursorKeys = enable;
                    break;
                case 25: // DECTCEM - Cursor Visibility
                    _buffer.CursorVisible = enable;
                    break;
                case 47:
                case 1047:
                case 1049: // Alternate Screen Buffer
                    if (enable)
                    {
                        _buffer.EnterAlternateScreen();
                    }
                    else
                    {
                        _buffer.ExitAlternateScreen();
                    }
                    break;
                case 2004: // Bracketed Paste Mode
                    BracketedPasteMode = enable;
                    break;
            }
        }
    }

    private void ApplySgr()
    {
        if (_csiParams.Count == 0)
        {
            _buffer.ResetAttributes();
            return;
        }

        for (int i = 0; i < _csiParams.Count; i++)
        {
            int code = _csiParams[i];
            switch (code)
            {
                case 0:
                    _buffer.ResetAttributes();
                    break;
                case 1:
                    _buffer.CurrentAttributes |= CellAttributes.Bold;
                    break;
                case 2:
                    _buffer.CurrentAttributes |= CellAttributes.Dim;
                    break;
                case 3:
                    _buffer.CurrentAttributes |= CellAttributes.Italic;
                    break;
                case 4:
                    _buffer.CurrentAttributes |= CellAttributes.Underline;
                    break;
                case 5:
                case 6:
                    _buffer.CurrentAttributes |= CellAttributes.Blink;
                    break;
                case 7:
                    _buffer.CurrentAttributes |= CellAttributes.Inverse;
                    break;
                case 8:
                    _buffer.CurrentAttributes |= CellAttributes.Hidden;
                    break;
                case 9:
                    _buffer.CurrentAttributes |= CellAttributes.Strikethrough;
                    break;
                case 21:
                case 22:
                    _buffer.CurrentAttributes &= ~(CellAttributes.Bold | CellAttributes.Dim);
                    break;
                case 23:
                    _buffer.CurrentAttributes &= ~CellAttributes.Italic;
                    break;
                case 24:
                    _buffer.CurrentAttributes &= ~CellAttributes.Underline;
                    break;
                case 25:
                    _buffer.CurrentAttributes &= ~CellAttributes.Blink;
                    break;
                case 27:
                    _buffer.CurrentAttributes &= ~CellAttributes.Inverse;
                    break;
                case 28:
                    _buffer.CurrentAttributes &= ~CellAttributes.Hidden;
                    break;
                case 29:
                    _buffer.CurrentAttributes &= ~CellAttributes.Strikethrough;
                    break;
                case >= 30 and <= 37:
                    _buffer.CurrentForeground = TerminalColor.FromIndex(code - 30);
                    break;
                case 38:
                    if (TryParseExtendedColor(ref i, out var fg))
                    {
                        _buffer.CurrentForeground = fg;
                    }
                    break;
                case 39:
                    _buffer.CurrentForeground = TerminalColor.Default;
                    break;
                case >= 40 and <= 47:
                    _buffer.CurrentBackground = TerminalColor.FromIndex(code - 40);
                    break;
                case 48:
                    if (TryParseExtendedColor(ref i, out var bg))
                    {
                        _buffer.CurrentBackground = bg;
                    }
                    break;
                case 49:
                    _buffer.CurrentBackground = TerminalColor.Default;
                    break;
                case >= 90 and <= 97:
                    _buffer.CurrentForeground = TerminalColor.FromIndex(code - 90 + 8);
                    break;
                case >= 100 and <= 107:
                    _buffer.CurrentBackground = TerminalColor.FromIndex(code - 100 + 8);
                    break;
            }
        }
    }

    private bool TryParseExtendedColor(ref int index, out TerminalColor color)
    {
        color = TerminalColor.Default;
        if (index + 1 >= _csiParams.Count)
        {
            return false;
        }

        int mode = _csiParams[index + 1];
        if (mode == 5 && index + 2 < _csiParams.Count)
        {
            // 256-color: 38;5;n / 48;5;n
            int paletteIndex = _csiParams[index + 2];
            index += 2;
            color = TerminalColor.FromIndex(paletteIndex);
            return true;
        }

        if (mode == 2 && index + 4 < _csiParams.Count)
        {
            // 24-bit TrueColor: 38;2;r;g;b / 48;2;r;g;b
            byte r = (byte)Math.Clamp(_csiParams[index + 2], 0, 255);
            byte g = (byte)Math.Clamp(_csiParams[index + 3], 0, 255);
            byte b = (byte)Math.Clamp(_csiParams[index + 4], 0, 255);
            index += 4;
            color = TerminalColor.FromRgb(r, g, b);
            return true;
        }

        return false;
    }

    private void HandleOsc(char ch)
    {
        if (ch == '\x07') // BEL terminates OSC
        {
            DispatchOsc();
            _state = State.Ground;
            return;
        }

        if (ch == '\x1b') // ESC \ (ST) terminates OSC
        {
            _state = State.OscEscape;
            return;
        }

        if (_oscBuffer.Length < 4096)
        {
            _oscBuffer.Append(ch);
        }
    }

    private void DispatchOsc()
    {
        string payload = _oscBuffer.ToString();
        int sep = payload.IndexOf(';');
        if (sep < 0)
        {
            return;
        }

        string cmd = payload[..sep];
        string arg = payload[(sep + 1)..];

        if (cmd is "0" or "2")
        {
            WindowTitle = string.IsNullOrWhiteSpace(arg) ? "yTerm" : arg;
            TitleChanged?.Invoke(WindowTitle);
        }
    }
}

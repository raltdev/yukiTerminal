using System.Text;
using YTerm.Core.Config;

namespace YTerm.App.Input;

/// <summary>
/// Translates Windows keyboard events and clipboard paste payloads into VT100/xterm byte sequences.
/// </summary>
public static class VtInputEncoder
{
    public static string? EncodeKeyDown(Keys keyCode, KeyModifiers modifiers, bool appCursorKeys)
    {
        bool ctrl = modifiers.HasFlag(KeyModifiers.Ctrl);
        bool alt = modifiers.HasFlag(KeyModifiers.Alt);
        bool shift = modifiers.HasFlag(KeyModifiers.Shift);

        int xtermMod = 1 + (shift ? 1 : 0) + (alt ? 2 : 0) + (ctrl ? 4 : 0);

        switch (keyCode)
        {
            case Keys.Enter:
                return alt ? "\x1b\r" : "\r";
            case Keys.Back:
                if (ctrl) return "\x17"; // Ctrl+Backspace -> delete word
                return alt ? "\x1b\x7f" : "\x7f";
            case Keys.Tab:
                return shift ? "\x1b[Z" : "\t";
            case Keys.Escape:
                return "\x1b";

            case Keys.Up:
                return EncodeCursorKey('A', xtermMod, appCursorKeys);
            case Keys.Down:
                return EncodeCursorKey('B', xtermMod, appCursorKeys);
            case Keys.Right:
                return EncodeCursorKey('C', xtermMod, appCursorKeys);
            case Keys.Left:
                return EncodeCursorKey('D', xtermMod, appCursorKeys);
            case Keys.Home:
                return xtermMod > 1 ? $"\x1b[1;{xtermMod}H" : (appCursorKeys ? "\x1bOH" : "\x1b[H");
            case Keys.End:
                return xtermMod > 1 ? $"\x1b[1;{xtermMod}F" : (appCursorKeys ? "\x1bOF" : "\x1b[F");

            case Keys.Insert:
                return EncodeTildeKey(2, xtermMod);
            case Keys.Delete:
                return EncodeTildeKey(3, xtermMod);
            case Keys.PageUp:
                return EncodeTildeKey(5, xtermMod);
            case Keys.PageDown:
                return EncodeTildeKey(6, xtermMod);

            case Keys.F1: return xtermMod > 1 ? $"\x1b[1;{xtermMod}P" : "\x1bOP";
            case Keys.F2: return xtermMod > 1 ? $"\x1b[1;{xtermMod}Q" : "\x1bOQ";
            case Keys.F3: return xtermMod > 1 ? $"\x1b[1;{xtermMod}R" : "\x1bOR";
            case Keys.F4: return xtermMod > 1 ? $"\x1b[1;{xtermMod}S" : "\x1bOS";
            case Keys.F5: return EncodeTildeKey(15, xtermMod);
            case Keys.F6: return EncodeTildeKey(17, xtermMod);
            case Keys.F7: return EncodeTildeKey(18, xtermMod);
            case Keys.F8: return EncodeTildeKey(19, xtermMod);
            case Keys.F9: return EncodeTildeKey(20, xtermMod);
            case Keys.F10: return EncodeTildeKey(21, xtermMod);
            case Keys.F11: return EncodeTildeKey(23, xtermMod);
            case Keys.F12: return EncodeTildeKey(24, xtermMod);
        }

        // Ctrl+A..Z control codes when Shift/Alt are not creating a Kitty binding.
        if (ctrl && !alt && keyCode is >= Keys.A and <= Keys.Z)
        {
            char ctrlChar = (char)(keyCode - Keys.A + 1);
            return ctrlChar.ToString();
        }

        if (ctrl && !alt)
        {
            return keyCode switch
            {
                Keys.OemOpenBrackets => "\x1b",
                Keys.OemPipe or Keys.Oem5 => "\x1c",
                Keys.OemCloseBrackets => "\x1d",
                Keys.D6 => "\x1e",
                Keys.OemMinus => "\x1f",
                Keys.Space => "\0",
                _ => null,
            };
        }

        return null;
    }

    public static byte[] EncodePaste(string text, bool bracketedPasteMode)
    {
        string normalized = text.Replace("\r\n", "\r").Replace("\n", "\r");
        if (bracketedPasteMode)
        {
            normalized = $"\x1b[200~{normalized}\x1b[201~";
        }
        return Encoding.UTF8.GetBytes(normalized);
    }

    private static string EncodeCursorKey(char code, int xtermMod, bool appCursorKeys)
    {
        if (xtermMod > 1)
        {
            return $"\x1b[1;{xtermMod}{code}";
        }
        return appCursorKeys ? $"\x1bO{code}" : $"\x1b[{code}";
    }

    private static string EncodeTildeKey(int num, int xtermMod)
        => xtermMod > 1 ? $"\x1b[{num};{xtermMod}~": $"\x1b[{num}~";
}

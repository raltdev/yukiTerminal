using System.Globalization;
using YTerm.Core.Color;

namespace YTerm.Core.Config;

/// <summary>
/// Parses Kitty-compatible configuration files (yterm.conf / kitty.conf),
/// including `include`, 16-color palettes, hex colors, and `map` keybindings.
/// </summary>
public static class KittyConfigParser
{
    public static TerminalConfig LoadFromFile(string path)
    {
        var config = new TerminalConfig();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        LoadFileInternal(Path.GetFullPath(path), config, visited);
        return config;
    }

    public static TerminalConfig Parse(string content, string? baseDirectory = null)
    {
        var config = new TerminalConfig();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ParseLines(content.Split(["\r\n", "\n"], StringSplitOptions.None), baseDirectory, config, visited);
        return config;
    }

    private static void LoadFileInternal(string fullPath, TerminalConfig config, HashSet<string> visited)
    {
        if (!File.Exists(fullPath) || !visited.Add(fullPath))
        {
            return;
        }

        string[] lines;
        try
        {
            lines = File.ReadAllLines(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return;
        }

        config.LoadedFiles.Add(fullPath);
        string? dir = Path.GetDirectoryName(fullPath);
        ParseLines(lines, dir, config, visited);
    }

    private static void ParseLines(
        IEnumerable<string> lines,
        string? baseDirectory,
        TerminalConfig config,
        HashSet<string> visited)
    {
        foreach (string rawLine in lines)
        {
            string line = StripComment(rawLine).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            int splitIdx = FindFirstWhitespace(line);
            if (splitIdx < 0)
            {
                continue;
            }

            string key = line[..splitIdx].Trim().ToLowerInvariant();
            string value = line[(splitIdx + 1)..].Trim();
            if (value.Length == 0)
            {
                continue;
            }

            ApplyDirective(key, value, baseDirectory, config, visited);
        }
    }

    private static void ApplyDirective(
        string key,
        string value,
        string? baseDirectory,
        TerminalConfig config,
        HashSet<string> visited)
    {
        switch (key)
        {
            case "include":
                ResolveAndLoadInclude(value, baseDirectory, config, visited);
                break;

            case "font_family":
                config.FontFamily = Unquote(value);
                break;

            case "font_size":
                if (TryParseFloat(value, out float fontSize))
                {
                    config.FontSize = Math.Clamp(fontSize, 6f, 72f);
                }
                break;

            case "line_height":
                if (TryParseFloat(value, out float lineHeight))
                {
                    config.LineHeight = Math.Clamp(lineHeight, 0.8f, 3.0f);
                }
                break;

            case "background_opacity":
                if (TryParseFloat(value, out float opacity))
                {
                    config.BackgroundOpacity = Math.Clamp(opacity, 0.2f, 1.0f);
                }
                break;

            case "window_padding_width":
                // Kitty allows "8" or "8 12" (space or tab separated); use the first numeric value.
                string[] padTokens = value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (padTokens.Length > 0 && TryParseFloat(padTokens[0], out float padding))
                {
                    config.WindowPaddingWidth = Math.Clamp((int)MathF.Round(padding), 0, 64);
                }
                break;

            case "cursor_shape":
                config.CursorShape = value.ToLowerInvariant() switch
                {
                    "block" => CursorShape.Block,
                    "beam" => CursorShape.Beam,
                    "underline" => CursorShape.Underline,
                    _ => config.CursorShape,
                };
                break;

            case "cursor_blink_interval":
                if (TryParseFloat(value, out float blink))
                {
                    config.CursorBlinkInterval = Math.Max(0f, blink);
                }
                break;

            case "cursor_stop_blinking_after":
                if (TryParseFloat(value, out float stopBlink))
                {
                    config.CursorStopBlinkingAfter = Math.Max(0f, stopBlink);
                }
                break;

            case "scrollback_lines":
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sb))
                {
                    config.ScrollbackLines = Math.Clamp(sb, 0, 500_000);
                }
                break;

            case "shell":
                string shellVal = Unquote(value);
                config.Shell = string.Equals(shellVal, "auto", StringComparison.OrdinalIgnoreCase) || shellVal == "."
                    ? TerminalConfig.DetectDefaultShell()
                    : shellVal;
                break;

            case "foreground":
                if (RgbColor.TryParseHex(value, out var fg)) config.Foreground = fg;
                break;

            case "background":
                if (RgbColor.TryParseHex(value, out var bg)) config.Background = bg;
                break;

            case "cursor":
                if (RgbColor.TryParseHex(value, out var cursor)) config.Cursor = cursor;
                break;

            case "selection_foreground":
                if (RgbColor.TryParseHex(value, out var selFg)) config.SelectionForeground = selFg;
                break;

            case "selection_background":
                if (RgbColor.TryParseHex(value, out var selBg)) config.SelectionBackground = selBg;
                break;

            case "active_border_color":
                if (RgbColor.TryParseHex(value, out var activeBorder)) config.ActiveBorderColor = activeBorder;
                break;

            case "inactive_border_color":
                if (RgbColor.TryParseHex(value, out var inactiveBorder)) config.InactiveBorderColor = inactiveBorder;
                break;

            case "tmux_prefix":
                if (TryParseKeyCombo(value, out var prefixMods, out var prefixKey))
                {
                    config.TmuxPrefixModifiers = prefixMods;
                    config.TmuxPrefixKey = prefixKey;
                }
                break;

            case "map":
                if (TryParseMapDirective(value, out var binding))
                {
                    config.KeyBindings.RemoveAll(b =>
                        b.Modifiers == binding.Modifiers &&
                        string.Equals(b.Key, binding.Key, StringComparison.OrdinalIgnoreCase));
                    config.KeyBindings.Add(binding);
                }
                break;

            default:
                if (key.StartsWith("color", StringComparison.Ordinal) &&
                    int.TryParse(key.AsSpan(5), NumberStyles.Integer, CultureInfo.InvariantCulture, out int colorIdx) &&
                    colorIdx is >= 0 and < 16 &&
                    RgbColor.TryParseHex(value, out var palColor))
                {
                    config.Palette[colorIdx] = palColor;
                }
                break;
        }
    }

    private static void ResolveAndLoadInclude(
        string includeArg,
        string? baseDirectory,
        TerminalConfig config,
        HashSet<string> visited)
    {
        string cleanPath = Unquote(includeArg).Trim();
        if (string.IsNullOrEmpty(cleanPath))
        {
            return;
        }

        try
        {
            if (Path.IsPathRooted(cleanPath))
            {
                LoadFileInternal(Path.GetFullPath(cleanPath), config, visited);
                return;
            }

            if (string.IsNullOrEmpty(baseDirectory))
            {
                return;
            }

            string direct = Path.GetFullPath(Path.Combine(baseDirectory, cleanPath));
            if (File.Exists(direct))
            {
                LoadFileInternal(direct, config, visited);
                return;
            }

            // Also allow config/yterm.conf to reference repo-root themes/foo.conf cleanly.
            string? parent = Directory.GetParent(baseDirectory)?.FullName;
            if (!string.IsNullOrEmpty(parent))
            {
                string sibling = Path.GetFullPath(Path.Combine(parent, cleanPath));
                if (File.Exists(sibling))
                {
                    LoadFileInternal(sibling, config, visited);
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Safely ignore OS-specific, globbed, or malformed include paths (e.g. from Linux/macOS kitty.conf).
        }
    }

    private static bool TryParseMapDirective(string value, out KeyBinding binding)
    {
        binding = default;
        string[] parts = value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return false;
        }

        string combo = parts[0];
        string actionName = parts[1].ToLowerInvariant();

        if (!TryParseAction(actionName, out var action))
        {
            return false;
        }

        if (!TryParseKeyCombo(combo, out var modifiers, out var keyName))
        {
            return false;
        }

        binding = new KeyBinding(modifiers, keyName, action);
        return true;
    }

    public static bool TryParseKeyCombo(string combo, out KeyModifiers modifiers, out string keyName)
    {
        modifiers = KeyModifiers.None;
        keyName = string.Empty;

        string[] tokens = combo.Trim().Split('+', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i].Trim().ToLowerInvariant();
            bool isLast = i == tokens.Length - 1;

            if (!isLast)
            {
                switch (token)
                {
                    case "ctrl" or "control":
                        modifiers |= KeyModifiers.Ctrl;
                        continue;
                    case "shift":
                        modifiers |= KeyModifiers.Shift;
                        continue;
                    case "alt" or "opt" or "option":
                        modifiers |= KeyModifiers.Alt;
                        continue;
                    case "super" or "cmd" or "win" or "meta":
                        modifiers |= KeyModifiers.Super;
                        continue;
                }
            }

            keyName = TerminalConfig.NormalizeKeyName(token);
        }

        return !string.IsNullOrEmpty(keyName);
    }

    private static bool TryParseAction(string name, out TerminalAction action)
    {
        action = name switch
        {
            "copy_to_clipboard" => TerminalAction.CopyToClipboard,
            "paste_from_clipboard" => TerminalAction.PasteFromClipboard,
            "increase_font_size" => TerminalAction.IncreaseFontSize,
            "decrease_font_size" => TerminalAction.DecreaseFontSize,
            "reset_font_size" => TerminalAction.ResetFontSize,
            "reload_config" or "load_config_file" => TerminalAction.ReloadConfig,
            "new_tab" or "new_window" => TerminalAction.NewTab,
            "close_tab" or "close_window" => TerminalAction.CloseTab,
            "next_tab" or "next_window" => TerminalAction.NextTab,
            "prev_tab" or "previous_tab" or "prev_window" => TerminalAction.PrevTab,
            "split_vertical" => TerminalAction.SplitVertical,
            "split_horizontal" => TerminalAction.SplitHorizontal,
            "close_pane" => TerminalAction.ClosePane,
            "zoom_pane" => TerminalAction.ZoomPane,
            "focus_pane_left" => TerminalAction.FocusPaneLeft,
            "focus_pane_right" => TerminalAction.FocusPaneRight,
            "focus_pane_up" => TerminalAction.FocusPaneUp,
            "focus_pane_down" => TerminalAction.FocusPaneDown,
            "resize_pane_left" => TerminalAction.ResizePaneLeft,
            "resize_pane_right" => TerminalAction.ResizePaneRight,
            "resize_pane_up" => TerminalAction.ResizePaneUp,
            "resize_pane_down" => TerminalAction.ResizePaneDown,
            "new_session" => TerminalAction.NewSession,
            "next_session" => TerminalAction.NextSession,
            "prev_session" or "previous_session" => TerminalAction.PrevSession,
            "rename_window" => TerminalAction.RenameWindow,
            "rename_session" => TerminalAction.RenameSession,
            _ => TerminalAction.None,
        };
        return action != TerminalAction.None;
    }

    private static string StripComment(string line)
    {
        // Kitty treats `#` at start of line or preceded by whitespace as comment,
        // while preserving hex colors like `#cdd6f4`.
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] != '#')
            {
                continue;
            }

            if (i == 0)
            {
                return string.Empty;
            }

            if (char.IsWhiteSpace(line[i - 1]))
            {
                // Keep `#rrggbb` / `#rgb` hex color tokens intact.
                ReadOnlySpan<char> rest = line.AsSpan(i);
                int tokenEnd = 1;
                while (tokenEnd < rest.Length && !char.IsWhiteSpace(rest[tokenEnd]))
                {
                    tokenEnd++;
                }

                if (RgbColor.TryParseHex(rest[..tokenEnd], out _))
                {
                    continue;
                }

                return line[..i];
            }
        }

        return line;
    }

    private static int FindFirstWhitespace(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                return i;
            }
        }
        return -1;
    }

    private static bool TryParseFloat(string text, out float value)
        => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);

    private static string Unquote(string value)
    {
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1];
        }
        return value;
    }
}

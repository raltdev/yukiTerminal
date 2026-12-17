using YTerm.Core.Color;

namespace YTerm.Core.Config;

public enum CursorShape
{
    Block,
    Beam,
    Underline,
}

[Flags]
public enum KeyModifiers
{
    None = 0,
    Ctrl = 1 << 0,
    Shift = 1 << 1,
    Alt = 1 << 2,
    Super = 1 << 3,
}

public enum TerminalAction
{
    None,
    CopyToClipboard,
    PasteFromClipboard,
    IncreaseFontSize,
    DecreaseFontSize,
    ResetFontSize,
    ReloadConfig,
    NewTab,
    CloseTab,
    NextTab,
    PrevTab,
    SplitVertical,
    SplitHorizontal,
    ClosePane,
    ZoomPane,
    FocusPaneLeft,
    FocusPaneRight,
    FocusPaneUp,
    FocusPaneDown,
    ResizePaneLeft,
    ResizePaneRight,
    ResizePaneUp,
    ResizePaneDown,
    NewSession,
    NextSession,
    PrevSession,
    RenameWindow,
    RenameSession,
}

public readonly record struct KeyBinding(KeyModifiers Modifiers, string Key, TerminalAction Action);

/// <summary>
/// Complete Kitty-compatible terminal configuration model for yTerm.
/// </summary>
public sealed class TerminalConfig
{
    public string FontFamily { get; set; } = "Cascadia Mono";
    public float FontSize { get; set; } = 11.5f;
    public float LineHeight { get; set; } = 1.15f;

    public float BackgroundOpacity { get; set; } = 0.96f;
    public int WindowPaddingWidth { get; set; } = 8;

    public CursorShape CursorShape { get; set; } = CursorShape.Beam;
    public float CursorBlinkInterval { get; set; } = 0.55f;

    /// <summary>
    /// Seconds of keyboard/mouse inactivity after which the cursor stops blinking and stays solid
    /// (kitty's <c>cursor_stop_blinking_after</c>, default 15). 0 = blink forever.
    /// </summary>
    public float CursorStopBlinkingAfter { get; set; } = 15f;

    public int ScrollbackLines { get; set; } = 10_000;
    public string Shell { get; set; } = DetectDefaultShell();

    // Catppuccin Mocha defaults
    public RgbColor Foreground { get; set; } = RgbColor.ParseHex("#cdd6f4");
    public RgbColor Background { get; set; } = RgbColor.ParseHex("#1e1e2e");
    public RgbColor Cursor { get; set; } = RgbColor.ParseHex("#f5e0dc");
    public RgbColor SelectionForeground { get; set; } = RgbColor.ParseHex("#1e1e2e");
    public RgbColor SelectionBackground { get; set; } = RgbColor.ParseHex("#f5e0dc");

    // Native tmux-style multiplexer border colors (Catppuccin Mocha defaults)
    public RgbColor ActiveBorderColor { get; set; } = RgbColor.ParseHex("#89b4fa");
    public RgbColor InactiveBorderColor { get; set; } = RgbColor.ParseHex("#45475a");

    // Native tmux-style prefix key (default Ctrl+B)
    public KeyModifiers TmuxPrefixModifiers { get; set; } = KeyModifiers.Ctrl;
    public string TmuxPrefixKey { get; set; } = "b";

    public RgbColor[] Palette { get; } = (RgbColor[])RgbColor.DefaultAnsiPalette.Clone();

    public List<KeyBinding> KeyBindings { get; } = CreateDefaultKeyBindings();

    /// <summary>
    /// All config files (root + included themes) loaded to build this configuration.
    /// </summary>
    public List<string> LoadedFiles { get; } = [];

    public static List<KeyBinding> CreateDefaultKeyBindings() =>
    [
        new(KeyModifiers.Ctrl | KeyModifiers.Shift, "c", TerminalAction.CopyToClipboard),
        new(KeyModifiers.Ctrl | KeyModifiers.Shift, "v", TerminalAction.PasteFromClipboard),
        new(KeyModifiers.Ctrl | KeyModifiers.Shift, "equal", TerminalAction.IncreaseFontSize),
        new(KeyModifiers.Ctrl | KeyModifiers.Shift, "plus", TerminalAction.IncreaseFontSize),
        new(KeyModifiers.Ctrl | KeyModifiers.Shift, "minus", TerminalAction.DecreaseFontSize),
        new(KeyModifiers.Ctrl | KeyModifiers.Shift, "0", TerminalAction.ResetFontSize),
        new(KeyModifiers.Ctrl | KeyModifiers.Shift, "f5", TerminalAction.ReloadConfig),
        new(KeyModifiers.Ctrl | KeyModifiers.Shift, "t", TerminalAction.NewTab),
        new(KeyModifiers.Ctrl | KeyModifiers.Shift, "w", TerminalAction.CloseTab),
        new(KeyModifiers.Ctrl | KeyModifiers.Shift, "right", TerminalAction.NextTab),
        new(KeyModifiers.Ctrl | KeyModifiers.Shift, "left", TerminalAction.PrevTab),
        new(KeyModifiers.Ctrl, "tab", TerminalAction.NextTab),
        new(KeyModifiers.Ctrl | KeyModifiers.Shift, "tab", TerminalAction.PrevTab),
    ];

    public bool IsTmuxPrefix(KeyModifiers modifiers, string key)
        => modifiers == TmuxPrefixModifiers &&
           string.Equals(NormalizeKeyName(key), TmuxPrefixKey, StringComparison.OrdinalIgnoreCase);

    public bool TryMatchAction(KeyModifiers modifiers, string key, out TerminalAction action)
    {
        string normalizedKey = NormalizeKeyName(key);
        // Last mapping wins (matches Kitty behavior when user overrides defaults).
        for (int i = KeyBindings.Count - 1; i >= 0; i--)
        {
            var binding = KeyBindings[i];
            if (binding.Modifiers == modifiers &&
                string.Equals(binding.Key, normalizedKey, StringComparison.OrdinalIgnoreCase))
            {
                action = binding.Action;
                return true;
            }
        }

        action = TerminalAction.None;
        return false;
    }

    public static string NormalizeKeyName(string key) => key.Trim().ToLowerInvariant() switch
    {
        "oem_plus" or "oemplus" or "=" => "equal",
        "+" or "add" => "plus",
        "oem_minus" or "oemminus" or "-" or "subtract" => "minus",
        "d0" => "0",
        "d1" => "1",
        "d2" => "2",
        "d3" => "3",
        "d4" => "4",
        "d5" => "5",
        "d6" => "6",
        "d7" => "7",
        "d8" => "8",
        "d9" => "9",
        var other => other,
    };

    public static string DetectDefaultShell()
    {
        if (OperatingSystem.IsWindows())
        {
            if (FindInPath("pwsh.exe") is { } pwsh)
            {
                return pwsh;
            }

            if (FindInPath("powershell.exe") is { } ps)
            {
                return ps;
            }

            return "powershell.exe";
        }

        return Environment.GetEnvironmentVariable("SHELL") ?? "/bin/sh";
    }

    private static string? FindInPath(string executable)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim(), executable);
                if (File.Exists(candidate))
                {
                    return executable;
                }
            }
            catch
            {
                // Ignore malformed PATH entries.
            }
        }

        return null;
    }
}

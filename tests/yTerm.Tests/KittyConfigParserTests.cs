using Xunit;
using YTerm.Core.Color;
using YTerm.Core.Config;

namespace YTerm.Tests;

public sealed class KittyConfigParserTests
{
    [Fact]
    public void Parse_DirectivesColorsAndKeybindings()
    {
        const string conf = """
            # Sample yterm.conf
            font_family JetBrains Mono
            font_size 13.5
            line_height 1.25
            background_opacity 0.92
            window_padding_width 12
            cursor_shape underline
            cursor_blink_interval 0.4
            scrollback_lines 25000
            shell cmd.exe

            foreground #f8f8f2
            background #282a36
            cursor #ff79c6
            selection_foreground #fff
            selection_background #44475a
            color0 #21222c
            color15 #ffffff

            map ctrl+shift+k new_tab
            map ctrl+alt+r reload_config
            """;

        var cfg = KittyConfigParser.Parse(conf);

        Assert.Equal("JetBrains Mono", cfg.FontFamily);
        Assert.Equal(13.5f, cfg.FontSize);
        Assert.Equal(1.25f, cfg.LineHeight);
        Assert.Equal(0.92f, cfg.BackgroundOpacity);
        Assert.Equal(12, cfg.WindowPaddingWidth);
        Assert.Equal(CursorShape.Underline, cfg.CursorShape);
        Assert.Equal(0.4f, cfg.CursorBlinkInterval);
        Assert.Equal(25000, cfg.ScrollbackLines);
        Assert.Equal("cmd.exe", cfg.Shell);

        Assert.Equal(RgbColor.ParseHex("#f8f8f2"), cfg.Foreground);
        Assert.Equal(RgbColor.ParseHex("#282a36"), cfg.Background);
        Assert.Equal(RgbColor.ParseHex("#ff79c6"), cfg.Cursor);
        Assert.Equal(RgbColor.ParseHex("#ffffff"), cfg.SelectionForeground);
        Assert.Equal(RgbColor.ParseHex("#44475a"), cfg.SelectionBackground);
        Assert.Equal(RgbColor.ParseHex("#21222c"), cfg.Palette[0]);
        Assert.Equal(RgbColor.ParseHex("#ffffff"), cfg.Palette[15]);

        Assert.True(cfg.TryMatchAction(KeyModifiers.Ctrl | KeyModifiers.Shift, "k", out var newTab));
        Assert.Equal(TerminalAction.NewTab, newTab);
        Assert.True(cfg.TryMatchAction(KeyModifiers.Ctrl | KeyModifiers.Alt, "r", out var reload));
        Assert.Equal(TerminalAction.ReloadConfig, reload);
    }

    [Fact]
    public void LoadFromFile_ResolvesIncludeAndGuardsCycles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"yterm-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string themeFile = Path.Combine(tempDir, "theme.conf");
            string mainFile = Path.Combine(tempDir, "yterm.conf");

            // Mutual include to verify cycle protection
            File.WriteAllText(themeFile, """
                include yterm.conf
                background #1a1b26
                foreground #c0caf5
                color1 #f7768e
                """);

            File.WriteAllText(mainFile, """
                include theme.conf
                font_size 14
                """);

            var cfg = KittyConfigParser.LoadFromFile(mainFile);

            Assert.Equal(14f, cfg.FontSize);
            Assert.Equal(RgbColor.ParseHex("#1a1b26"), cfg.Background);
            Assert.Equal(RgbColor.ParseHex("#c0caf5"), cfg.Foreground);
            Assert.Equal(RgbColor.ParseHex("#f7768e"), cfg.Palette[1]);
            Assert.Equal(2, cfg.LoadedFiles.Count);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Defaults_ProvideCatppuccinMochaAndDetectedShell()
    {
        var cfg = new TerminalConfig();

        Assert.Equal(RgbColor.ParseHex("#1e1e2e"), cfg.Background);
        Assert.Equal(RgbColor.ParseHex("#cdd6f4"), cfg.Foreground);
        Assert.False(string.IsNullOrWhiteSpace(cfg.Shell));
        Assert.True(cfg.TryMatchAction(KeyModifiers.Ctrl | KeyModifiers.Shift, "f5", out var reload));
        Assert.Equal(TerminalAction.ReloadConfig, reload);
    }

    [Fact]
    public void Parse_RealWorldKittyConfWithUnsupportedDirectives_IgnoresSafely()
    {
        const string realKittyConf = """
            # Typical Linux/macOS kitty.conf with many unsupported directives
            font_family      FiraCode Nerd Font
            bold_font        auto
            italic_font      auto
            font_size        12.0
            enable_audio_bell no
            url_style        curly
            tab_bar_style    powerline
            confirm_os_window_close 0
            macos_option_as_alt yes
            symbol_map U+E0A0-U+E0A3 PowerlineSymbols
            globinclude conf.d/**/*.conf
            include themes/does-not-exist.conf
            include ""
            include C:\invalid:path*?.conf
            window_padding_width	10	14
            background_opacity NaN
            selection_foreground none
            color16 #ff0000
            color255 #eeeeee
            background #1a1b26
            foreground #c0caf5
            map kitty_mod+enter launch --cwd=current
            map ctrl+shift+f11 toggle_fullscreen
            clear_all_shortcuts yes
            """;

        var cfg = KittyConfigParser.Parse(realKittyConf, Path.GetTempPath());

        Assert.Equal("FiraCode Nerd Font", cfg.FontFamily);
        Assert.Equal(12.0f, cfg.FontSize);
        Assert.Equal(10, cfg.WindowPaddingWidth);
        Assert.Equal(0.96f, cfg.BackgroundOpacity); // NaN ignored, default retained
        Assert.Equal(RgbColor.ParseHex("#1a1b26"), cfg.Background);
        Assert.Equal(RgbColor.ParseHex("#c0caf5"), cfg.Foreground);
    }
}

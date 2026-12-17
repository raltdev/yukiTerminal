<div align="center">

<img src="assets/yterm-banner.png" alt="yTerm — GPU-Accelerated Terminal Emulator" width="100%" />

<br />
<br />

<img src="assets/yterm-icon.png" alt="yTerm Icon" width="96" height="96" />

# yTerm

**Bring your own `kitty.conf` & Kitty themes to Windows — a fast, GPU-accelerated terminal emulator in C# with a built-in native `tmux`-like multiplexer.**

[![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-89b4fa?style=flat-square&logo=windows&logoColor=11111b&labelColor=1e1e2e)](https://github.com/raltdev/yukiTerminal)
[![kitty.conf](https://img.shields.io/badge/kitty.conf-compatible-fab387?style=flat-square&labelColor=1e1e2e)](#already-using-kitty-bring-your-own-kittyconf)
[![.NET](https://img.shields.io/badge/.NET-10.0-cba6f7?style=flat-square&logo=dotnet&logoColor=11111b&labelColor=1e1e2e)](https://dotnet.microsoft.com/)
[![Renderer](https://img.shields.io/badge/GPU-Direct2D%20%2B%20DirectWrite-89dceb?style=flat-square&labelColor=1e1e2e)](https://github.com/amerkoleci/Vortice.Windows)
[![Theme](https://img.shields.io/badge/theme-Catppuccin%20Mocha-f5c2e7?style=flat-square&labelColor=1e1e2e)](themes/catppuccin-mocha.conf)
[![License: MIT](https://img.shields.io/badge/license-MIT-a6e3a1?style=flat-square&labelColor=1e1e2e)](LICENSE)

[Features](#features) · [Quick Start](#quick-start) · [Configuration](#configuration-kittyconf-style) · [Keybindings](#keybindings) · [Architecture](#architecture)

</div>

---

## Features

| | Feature | Details |
| :-: | :--- | :--- |
| **GPU** | **Hardware-Accelerated Rendering** | Powered by **Direct2D + DirectWrite** (`Vortice.Direct2D1`), ClearType text rendering, brush caching, and High-DPI Per-Monitor V2 support. |
| **MUX** | **Built-in Native Multiplexer** | Zero-dependency `tmux`-style workflow inside `yTerm`: nested BSP split panes, pane zoom (`[Z]`), named sessions, numbered windows, and configurable `Ctrl+B` prefix. |
| **PTY** | **Native Windows ConPTY** | Direct `kernel32.dll` `CreatePseudoConsole` P/Invoke for `pwsh`, `powershell`, `cmd`, and `wsl` with async I/O and live resizing. |
| **VT** | **Full Terminal Emulation** | VT100/ANSI/xterm parser supporting 16/256 colors, 24-bit TrueColor, SGR attributes, scroll regions (`DECSTBM`), alternate screen (`?1049h`), OSC titles, and bracketed paste. |
| **CFG** | **Kitty-Style Customization** | Drop-in readable `yterm.conf` (`font_family`, `background_opacity`, `cursor_shape`, `color0`..`color15`, `include`, `map`) with **live hot-reload** on save or `Ctrl+Shift+F5`. |
| **UI** | **Themes & Windows 11 Polish** | Dark Win11 titlebar (`DwmSetWindowAttribute`), per-pane Direct2D clipping, active/inactive pane borders, and bundled **Catppuccin Mocha**, **Tokyo Night**, and **Dracula** themes. |

---

## Quick Start

### Prerequisites
- Windows 10/11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download)

### Run from Source

```powershell
git clone https://github.com/raltdev/yukiTerminal.git
cd yukiTerminal
dotnet run --project src/yTerm.App
```

### Build & Run Tests

```powershell
dotnet build
dotnet test
```

### Publish Standalone Executable (`yTerm.exe`)

```powershell
dotnet publish src/yTerm.App -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

The generated `publish\yTerm.exe` includes the embedded `yTerm` icon and keeps `publish\config\yterm.conf` and `publish\themes\*.conf` editable beside the executable for live reloading.

---

## Already using Kitty? Bring your own `kitty.conf`!

> **Coming from Linux or macOS with Kitty?** You don't have to rewrite your setup for Windows. Drop in your existing `kitty.conf` and Kitty theme files directly — any directive `yTerm` doesn't implement yet is **safely ignored without crashing**.

1. **Use your `kitty.conf`:** Copy it to `%USERPROFILE%\.config\yterm\yterm.conf` (or replace `config\yterm.conf`), or pass it directly with:
   ```powershell
   .\yTerm.exe --config C:\path\to\kitty.conf
   ```
2. **Import any Kitty theme:** Download any `.conf` theme from [**kovidgoyal/kitty-themes**](https://github.com/kovidgoyal/kitty-themes) or [**catppuccin/kitty**](https://github.com/catppuccin/kitty) into `themes/` and add:
   ```ini
   include themes/your-theme.conf
   ```
   Save the file and `yTerm` **hot-reloads** it immediately (or press `Ctrl+Shift+F5`).

### Supported `kitty.conf` Directives

| Category | Supported Directives |
| :--- | :--- |
| **Typography** | `font_family`, `font_size`, `line_height` |
| **Window & Layout** | `background_opacity`, `window_padding_width` |
| **Cursor** | `cursor_shape` (`block`, `beam`, `underline`), `cursor_blink_interval` |
| **Scrollback & Shell** | `scrollback_lines`, `shell` (`auto` / `.` detects `pwsh.exe` → `powershell.exe`) |
| **Colors & Themes** | `foreground`, `background`, `cursor`, `selection_foreground`, `selection_background`, `color0`..`color15`, `active_border_color`, `inactive_border_color` |
| **Composition & Keys** | `include` (with cycle guard), `map` (supported `yTerm` actions), plus `tmux_prefix` |

*Note: Unsupported Kitty-specific directives (e.g., `tab_bar_style`, `symbol_map`, `macos_*`, `globinclude`, `color16`..`color255`, or unmapped `launch` actions), missing/invalid `include` paths, and `none` color keywords are cleanly ignored without error.*

---

## Configuration (`kitty.conf`-style)

Edit [`config/yterm.conf`](config/yterm.conf) and save — `yTerm` reloads it automatically (or press `Ctrl+Shift+F5`).

```ini
# Theme (bundled: catppuccin-mocha, tokyo-night, dracula)
include themes/catppuccin-mocha.conf

# Typography
font_family Cascadia Mono
font_size 11.5
line_height 1.15

# Appearance
background_opacity 0.96
window_padding_width 8
cursor_shape beam
cursor_blink_interval 0.55

# Native multiplexer
tmux_prefix ctrl+b
active_border_color #89b4fa
inactive_border_color #45475a

# Direct pane navigation (no conflict with Alt+HJKL window managers)
map ctrl+shift+h focus_pane_left
map ctrl+shift+j focus_pane_down
map ctrl+shift+k focus_pane_up
map ctrl+shift+l focus_pane_right
```

---

## Keybindings

### General & Tabs

| Shortcut | Action |
| :--- | :--- |
| `Ctrl+Shift+C` / `V` | Copy / Paste (with bracketed paste) |
| `Ctrl+Shift+T` / `W` | New tab / Close tab |
| `Ctrl+Tab` / `Ctrl+Shift+Tab` | Next / Previous tab |
| `Ctrl+Shift+=` / `-` / `0` | Increase / Decrease / Reset font size |
| `Ctrl+Shift+F5` | Reload `yterm.conf` live |
| `Alt+F4` | Close `yTerm` window |

### Native Multiplexer (`tmux`-style, default prefix `Ctrl+B`)

| Shortcut | Action |
| :--- | :--- |
| `Prefix` → `%` or `\|` | Split pane vertically (left / right) |
| `Prefix` → `"` or `-` | Split pane horizontally (top / bottom; supports `Shift+2` on ES/LATAM) |
| `Prefix` → `h` / `j` / `k` / `l` or Arrows | Focus pane *(also works if `Ctrl` stays held briefly)* |
| `Ctrl+Shift+H` / `J` / `K` / `L` | Direct pane focus *(no prefix needed)* |
| `Prefix` → `Ctrl+Arrows` | Resize active pane split ratio |
| `Prefix` → `z` | Toggle pane zoom (`[Z]`) |
| `Prefix` → `x` | Close active pane |
| `Prefix` → `c` | New window (tab) |
| `Prefix` → `n` / `p` / `0..9` | Switch window |
| `Prefix` → `s` / `S` | New session / Next session |
| `Prefix` → `,` / `$` | Rename window / Rename session |
| `Prefix` → `Prefix` | Send literal `Ctrl+B` to shell |

---

## Architecture

```text
yukiTerminal/
├── assets/                  # App icon (.png, multi-res .ico) & README banner
├── config/yterm.conf        # Default Kitty-compatible configuration
├── themes/                  # catppuccin-mocha, tokyo-night, dracula
├── src/
│   ├── yTerm.Core/          # Pure VT100/ANSI parser, buffer, scrollback, config, PaneTree & SessionManager
│   ├── yTerm.Pty/           # Native Windows ConPTY (CreatePseudoConsole) P/Invoke wrapper
│   └── yTerm.App/           # Win11 host window, Direct2D/DirectWrite GPU renderer & multiplexer UI
└── tests/yTerm.Tests/       # xUnit tests (VT parser, Kitty config, multiplexer, ConPTY integration)
```

---

## Contributing & License

Contributions are welcome! See [CONTRIBUTING.md](CONTRIBUTING.md) for guidelines.

Licensed under the **[MIT License](LICENSE)** — © 2026 Rodrigo (`raltdev`).

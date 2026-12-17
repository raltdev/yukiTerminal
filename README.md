# yTerm

**yTerm** is a GPU-accelerated terminal emulator for Windows written in C# (.NET 10), inspired by [Kitty](https://sw.kovidgoyal.net/kitty/) with a `kitty.conf`-compatible configuration system, native Windows ConPTY backend, and Direct2D + DirectWrite hardware-accelerated rendering.

## Features

- **GPU-Accelerated Rendering (Direct2D + DirectWrite):** Hardware-accelerated cell grid and ClearType text rendering via `Vortice.Direct2D1` + `Vortice.DirectWrite` + `Vortice.DXGI`, with Per-Monitor V2 High-DPI scaling and brush caching.
- **Full VT100 / ANSI / xterm Emulation:**
  - 16-color, 256-color (`38;5;n` / `48;5;n`), and 24-bit TrueColor (`38;2;r;g;b` / `48;2;r;g;b`)
  - SGR attributes: bold, dim, italic, underline, strikethrough, inverse, hidden
  - Cursor movement, erase in line/display, insert/delete lines & characters, scroll regions (`DECSTBM`)
  - Alternate screen buffer (`?1049h` / `?1049l`), bracketed paste (`?2004h` / `?2004l`), application cursor keys (`?1h` / `?1l`), OSC 0/2 window titles
  - Fixed-capacity scrollback ring buffer + mouse wheel scrolling + click-and-drag text selection
- **Native Windows ConPTY Backend:** Direct P/Invoke integration with `kernel32.dll` (`CreatePseudoConsole`, `ResizePseudoConsole`, `ClosePseudoConsole`, `CreateProcessW` with `EXTENDED_STARTUPINFO_PRESENT`) supporting `pwsh.exe`, `powershell.exe`, `cmd.exe`, and `wsl.exe`.
- **Kitty-Style Configuration (`yterm.conf`):**
  - Compatible with `kitty.conf` directives, hex colors, `include` themes, and `map` keybindings
  - Ships with **Catppuccin Mocha** (default), **Tokyo Night**, and **Dracula** themes in `themes/`
  - **Live reload** on save or via `Ctrl+Shift+F5`
- **Native `tmux`-Style Multiplexer (100% Pure C#, Zero External Dependencies):**
  - **BSP Split Panes:** Nestable vertical (left/right) and horizontal (top/bottom) splits inside every window/tab; each leaf pane has its own independent `ConPtySession`, `TerminalBuffer`, `VtParser`, and scrollback with automatic `ResizePseudoConsole`
  - **Per-Pane GPU Clipping & Borders:** Direct2D `PushAxisAlignedClip` / `PopAxisAlignedClip` isolation with configurable `active_border_color` and `inactive_border_color`
  - **Pane Zoom:** Maximize/restore the active pane (`[Z]` indicator in status bar)
  - **Named Sessions:** Multiple independent in-memory sessions (`[main]`, `session-1`, …) with numbered windows (`0:pwsh 1:bash`), status bar pills (`PREFIX`, `[Z]`, `pane 1/2`, `sess 1/2`), and inline rename
  - **Configurable Prefix Key:** Defaults to `Ctrl+B` (`tmux_prefix` in `yterm.conf`), plus direct `map` actions for all pane/session commands

## Architecture

```text
yTerm/
├── yTerm.sln
├── config/
│   └── yterm.conf                 # Default Kitty-style configuration
├── themes/
│   ├── catppuccin-mocha.conf      # Default theme
│   ├── tokyo-night.conf
│   └── dracula.conf
├── src/
│   ├── yTerm.Core/                # VT100/ANSI parser, Cell/Grid/Scrollback buffer, KittyConfigParser, ConfigWatcher
│   ├── yTerm.Pty/                 # Native Windows ConPTY P/Invoke backend
│   └── yTerm.App/                 # Direct2D + DirectWrite GPU renderer, Win32/WinForms host, Tabs, Input encoder
└── tests/
    └── yTerm.Tests/               # xUnit tests for VT parser, Kitty config parser, and ConPTY integration
```

## Quick Start

### Prerequisites
- Windows 10 (1809+) or Windows 11 (ConPTY support)
- .NET 10 SDK (`dotnet --version`)

### Build & Run

```powershell
# Build the entire solution
dotnet build

# Run unit & ConPTY integration tests
dotnet test

# Launch yTerm
dotnet run --project src/yTerm.App

# Publish self-contained single-file Windows x64 executable (publish/yTerm.exe)
dotnet publish src/yTerm.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

You can also pass a custom configuration file:

```powershell
dotnet run --project src/yTerm.App -- --config C:\path\to\yterm.conf
```

By default, `yTerm` loads `~/.config/yterm/yterm.conf` if present, otherwise `config/yterm.conf`.

## Configuration (`yterm.conf`)

`yTerm` uses `kitty.conf` syntax. Example:

```conf
# Load an external theme (Catppuccin Mocha, Tokyo Night, Dracula, or custom)
include themes/catppuccin-mocha.conf

# Typography
font_family Cascadia Mono
font_size 11.5
line_height 1.15

# Window
background_opacity 0.96
window_padding_width 8

# Cursor: block | beam | underline
cursor_shape beam
cursor_blink_interval 0.55

# Scrollback & Shell (auto-detects pwsh.exe -> powershell.exe)
scrollback_lines 10000
# shell pwsh.exe

# Custom keybindings
map ctrl+shift+c copy_to_clipboard
map ctrl+shift+v paste_from_clipboard
map ctrl+shift+f5 reload_config
```

To switch themes, change the `include` line to `themes/tokyo-night.conf` or `themes/dracula.conf` and save—`yTerm` reloads automatically.

## Default Keybindings

| Shortcut | Action |
| :--- | :--- |
| `Ctrl+Shift+C` | Copy selection to clipboard |
| `Ctrl+Shift+V` / Right-click | Paste from clipboard (with bracketed paste support) |
| `Ctrl+Shift+=` / `Ctrl+Shift++` | Increase font size |
| `Ctrl+Shift+-` | Decrease font size |
| `Ctrl+Shift+0` | Reset font size |
| `Ctrl+Shift+F5` | Reload `yterm.conf` |
| `Ctrl+Shift+T` | Open new tab |
| `Ctrl+Shift+W` | Close active tab |
| `Ctrl+Shift+Right` / `Ctrl+Tab` | Next tab |
| `Ctrl+Shift+Left` / `Ctrl+Shift+Tab` | Previous tab / window |

### Native Multiplexer (`tmux`-style Prefix: `Ctrl+B`)

Press `Ctrl+B` (configurable via `tmux_prefix` in `yterm.conf`) — a `PREFIX` pill appears in the status bar — then press:

| Key after Prefix | Action | `map` Action Name |
| :--- | :--- | :--- |
| `%` or `\|` | Split pane vertically (left / right) | `split_vertical` |
| `"` or `-` | Split pane horizontally (top / bottom) | `split_horizontal` |
| `h` / `j` / `k` / `l` or Arrows | Move focus to adjacent pane | `focus_pane_left` / `down` / `up` / `right` |
| `Ctrl+Arrows` | Resize active pane | `resize_pane_left` / `down` / `up` / `right` |
| `z` | Toggle pane zoom (`[Z]`) | `zoom_pane` |
| `x` | Close active pane | `close_pane` |
| `c` | New window (tab) | `new_tab` / `new_window` |
| `n` / `p` / `0..9` | Next / previous / select window by index | `next_tab` / `prev_tab` |
| `s` | Create new named session | `new_session` |
| `S` | Switch to next session | `next_session` (`prev_session`) |
| `,` | Rename current window | `rename_window` |
| `$` | Rename current session | `rename_session` |
| `Ctrl+B` (Prefix twice) | Send literal `Ctrl+B` to active PTY | — |


## Direct Pane Navigation

In addition to `Ctrl+B` prefix commands (which also accept holding `Ctrl` briefly on `h/j/k/l` and `Shift+2` for `"` on ES/LATAM keyboards), `yterm.conf` enables direct pane focus shortcuts that do not conflict with `Alt+H/J/K/L` window managers:

- `Ctrl+Shift+H` / `J` / `K` / `L` — Focus pane left / down / up / right

## License

This project is licensed under the [MIT License](LICENSE).

# Contributing to yTerm

Thank you for your interest in contributing to **yTerm**!

## Requirements

- Windows 10/11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download)

## Project Structure

- `src/yTerm.Core` — Pure terminal emulation (VT100/ANSI/TrueColor parser, screen & scrollback buffers), `kitty.conf`-compatible configuration parser, and native BSP multiplexer (`PaneTree`, `SessionManager`).
- `src/yTerm.Pty` — Native Windows ConPTY (`CreatePseudoConsole`) interop via P/Invoke.
- `src/yTerm.App` — Win11 window host, Direct2D + DirectWrite GPU renderer (`Vortice.Direct2D1`), input encoding, and multiplexer UI.
- `tests/yTerm.Tests` — xUnit tests covering VT parsing, config parsing, multiplexer logic, and ConPTY integration.
- `config/` & `themes/` — Default `yterm.conf` and Catppuccin Mocha / Tokyo Night / Dracula themes.

## Build, Test & Publish

```powershell
# Build
dotnet build

# Run tests
dotnet test

# Run in development
dotnet run --project src/yTerm.App

# Publish self-contained single-file Windows executable
dotnet publish src/yTerm.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

## Pull Requests

1. Fork the repository and create a feature branch (`feat/my-feature` or `fix/my-fix`).
2. Add or update unit tests in `tests/yTerm.Tests` when modifying core logic.
3. Ensure `dotnet build` and `dotnet test` pass with zero warnings and zero errors.
4. Open a Pull Request clearly describing your changes.

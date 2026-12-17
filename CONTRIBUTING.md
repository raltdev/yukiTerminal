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
4. Open a Pull Request toward `dev` clearly describing your changes.

## CI/CD & Release Flow

`yTerm` uses an automated GitHub Actions release pipeline under `.github/workflows/`:

1. **CI (`ci.yml`):** Runs automatically on `pull_request` and `push` to `dev` and `main` on `windows-latest` (`dotnet restore`, `dotnet build -c Release`, `dotnet test -c Release`).
2. **Release PR (`release-pr.yml`):** On every push to `dev`, calculates the next SemVer version from Conventional Commits (`feat:` → minor, `fix:`/`perf:` → patch, `!:`/`BREAKING CHANGE:` → major on `>=1.0` or minor on `0.x`) and opens or updates a single `dev` → `main` Pull Request (`chore(release): vX.Y.Z`) listing all new commits. **It never auto-merges** — promotions to `main` are always reviewed and merged manually (you can also edit the `vX.Y.Z` tag in the PR title before merging to force a specific version such as `v1.0.0`).
3. **Release (`release.yml`):** Triggered automatically on every push/merge to `main` (as well as manual `v*.*.*` tags or `workflow_dispatch`). Runs tests, publishes a self-contained single-file `yTerm.exe` stamped with `-p:Version`, creates and pushes the Git tag `vX.Y.Z`, packages `yTerm.exe`, `config/yterm.conf`, and `themes/*.conf` into `yTerm-<tag>-win-x64.zip` + `SHA256SUMS.txt`, publishes the GitHub Release (marked as `--prerelease` if the tag contains `-`), and automatically syncs `dev` back with `main` (even after Squash & Merge).

# yTerm — Project Map (AI & Developer Reference)

> **Propósito:** Índice completo de `yTerm` (`C:\Users\hime\code\yTerm`) para localizar cualquier lógica, tipo o configuración de inmediato **sin gastar tokens explorando el repositorio**.

---

## 1. Resumen Arquitectónico Rápido

- **Stack:** C# (`LangVersion: latest`), **.NET 10** (`net10.0` / `net10.0-windows`, SDK local en `C:\Users\hime\.dotnet\dotnet.exe`), WinForms como host de ventana Win32 + **Direct2D / DirectWrite** (`Vortice.Direct2D1` 3.6.2) para renderizado GPU + **ConPTY** nativo (`kernel32.dll` P/Invoke).
- **Grafo de dependencias:**
  - `yTerm.Core` (`net10.0`) → **Cero dependencias externas / sin referencias a Windows UI**. Contiene emulación VT100/ANSI, buffers, colores, parser `kitty.conf` y multiplexor BSP (`PaneTree`, `SessionManager`).
  - `yTerm.Pty` (`net10.0-windows`) → **Cero dependencias NuGet**. Wrapper P/Invoke puro sobre Windows Pseudo Console (`CreatePseudoConsole`) y procesos Win32.
  - `yTerm.App` (`net10.0-windows`, `WinExe`) → Referencia `yTerm.Core` + `yTerm.Pty` + `Vortice.Direct2D1`. Ventana principal, loop de renderizado bajo demanda, input VT y barra de estado tipo `tmux`.
  - `yTerm.Tests` (`net10.0-windows`, xUnit) → Referencia `yTerm.Core` + `yTerm.Pty`.
- **Invariantes clave:**
  - **Thread-safety del buffer:** Todo acceso a `TerminalSession.Buffer` desde la UI/renderer debe tomar `lock (pane.Session.SyncRoot)` porque `ConPtySession` alimenta bytes desde un hilo de lectura en background (`FeedBytes`).
  - **Renderizado en 2 capas (ahorro GPU):** `GpuTerminalRenderer` cachea toda la escena (barra de estado, grillas de texto, bordes, cursores inactivos) en un `ID2D1BitmapRenderTarget` offscreen (`_sceneTarget`) que solo se redibuja cuando `_sceneDirty == true`. El parpadeo del cursor activo y los toasts se componen encima (`DrawOverlays`) cuando `_overlayDirty == true`. El timer de 16 ms se detiene solo tras 4 ticks inactivos.
  - **Resolución de `yterm.conf` (`Program.ResolveConfigPath`):**
    1. CLI `--config <path>` / `-c <path>`
    2. `%USERPROFILE%\.config\yterm\yterm.conf` (`C:\Users\hime\.config\yterm\yterm.conf`)
    3. `<AppContext.BaseDirectory>\config\yterm.conf` (ej. `publish\config\yterm.conf` cuando corre `publish\yTerm.exe`)
  - **Git SHA-256:** El repositorio usa `--object-format=sha256` (`EnableSourceLink=false` en `Directory.Build.props` y `git init --object-format=sha256` manual en GitHub Actions).

---

## 2. Tabla de Enrutamiento Rápido ("¿Dónde toco si quiero cambiar X?")

| Tarea / Cambio | Archivo(s) exacto(s) a abrir |
| :--- | :--- |
| Agregar una opción nueva a `yterm.conf` | `src/yTerm.Core/Config/TerminalConfig.cs` (propiedad + default) → `src/yTerm.Core/Config/KittyConfigParser.cs` (`ApplyDirective`) → `config/yterm.conf` |
| Agregar una acción o atajo (`map` o prefijo `Ctrl+B`) | `src/yTerm.Core/Config/TerminalConfig.cs` (`enum TerminalAction` + `CreateDefaultKeyBindings`) → `src/yTerm.Core/Config/KittyConfigParser.cs` (`TryParseAction`) → `src/yTerm.App/MainWindow.cs` (`ExecuteAction` / `HandlePrefixCommand`) |
| Cambiar orden de búsqueda de `yterm.conf` o argumentos CLI | `src/yTerm.App/Program.cs` (`ResolveConfigPath`) |
| Hot-reload de configuración y temas incluidos | `src/yTerm.Core/Config/ConfigWatcher.cs` y `src/yTerm.App/MainWindow.cs` (`ReloadConfig`, `UpdateWatchedConfigFiles`) |
| Soportar una nueva secuencia escape ANSI / CSI / DEC / OSC / SGR | `src/yTerm.Core/Parser/VtParser.cs` (`DispatchCsi`, `DispatchDecPrivateMode`, `ApplySgr`, `DispatchOsc`) |
| Comportamiento de cursor, wrap, scroll regions, alt-screen (`?1049h`) o selección de texto | `src/yTerm.Core/Buffer/TerminalBuffer.cs` |
| Codificación de teclado (`Ctrl+...`, `F1..F12`, flechas, bracketed paste) hacia el shell | `src/yTerm.App/Input/VtInputEncoder.cs` y `src/yTerm.App/MainWindow.cs` (`OnKeyDown`, `OnKeyPress`) |
| Splits BSP, foco direccional (`h/j/k/l`), resize de paneles o zoom (`[Z]`) | `src/yTerm.Core/Multiplexer/PaneTree.cs` |
| Sesiones nombradas (`[main]`) y ventanas numeradas (`0:pwsh`) | `src/yTerm.Core/Multiplexer/SessionManager.cs` |
| Dibujo de celdas, fuentes DirectWrite, barra superior `tmux`, cursor o toasts | `src/yTerm.App/Rendering/GpuTerminalRenderer.cs` |
| Ciclo de vida del proceso shell (`pwsh`/`cmd`/`wsl`), pipes o resize de consola | `src/yTerm.Pty/ConPtySession.cs` y `src/yTerm.Pty/Native/ConPtyNative.cs` |
| Editar colores o crear un tema nuevo | `themes/*.conf` y `src/yTerm.Core/Color/RgbColor.cs` |

---

## 3. Árbol Completo del Proyecto

```text
C:\Users\hime\code\yTerm\
├── yTerm.sln                                   # Solución Visual Studio (4 proyectos)
├── Directory.Build.props                       # Props globales MSBuild (.NET, versión 0.1.0, SHA-256 SourceLink off)
├── .gitignore                                  # Ignora bin/, obj/, publish/, *.exe, *.pdb, etc.
├── README.md                                   # Documentación principal, features, comandos y atajos
├── CONTRIBUTING.md                             # Guía de desarrollo, build/test/publish y flujo CI/CD
├── LICENSE                                     # Licencia MIT
├── PROJECT_MAP.md                              # Este mapa del proyecto
├── assets/
│   ├── yterm.ico                               # Icono multi-resolución embebido en yTerm.exe
│   ├── yterm-icon.png                          # Icono PNG (96x96 en README)
│   └── yterm-banner.png                        # Banner principal del README
├── config/
│   └── yterm.conf                              # Configuración por defecto (sintaxis kitty.conf)
├── themes/
│   ├── catppuccin-mocha.conf                   # Tema por defecto (Catppuccin Mocha)
│   ├── dracula.conf                            # Tema Dracula
│   └── tokyo-night.conf                        # Tema Tokyo Night
├── publish/                                    # (Ignorado por Git) Build local standalone actualmente usado
│   ├── yTerm.exe                               # Ejecutable single-file win-x64 publicado localmente
│   ├── config/yterm.conf                       # Copia activa en runtime si no existe ~/.config/yterm/yterm.conf
│   └── themes/*.conf                           # Temas copiados junto al ejecutable publicado
├── .github/
│   ├── PULL_REQUEST_TEMPLATE.md                # Plantilla de PR
│   ├── ISSUE_TEMPLATE/
│   │   ├── bug_report.md                       # Plantilla de reporte de bug
│   │   └── feature_request.md                  # Plantilla de solicitud de feature
│   └── workflows/
│       ├── ci.yml                              # Build + Tests en Windows (push/PR a dev y main)
│       ├── release-pr.yml                      # Mantiene PR automático dev -> main (sin auto-merge)
│       └── release.yml                         # Compila single-file, empaqueta ZIP + SHA256SUMS y publica Release
├── src/
│   ├── yTerm.Core/
│   │   ├── yTerm.Core.csproj                   # Librería net10.0 pura
│   │   ├── TerminalSession.cs                  # Fachada thread-safe: UTF-8 Decoder + VtParser + TerminalBuffer
│   │   ├── Buffer/
│   │   │   ├── Cell.cs                         # Struct Cell, TerminalColor (Default/Indexed/TrueColor), CellAttributes
│   │   │   ├── TerminalLine.cs                 # Fila de celdas con IsWrapped, IsDirty, Resize, Clone, GetText
│   │   │   ├── ScrollbackBuffer.cs             # Ring buffer de capacidad fija para historial de líneas
│   │   │   ├── SelectionRange.cs               # Coordenadas absolutas BufferPoint y rango SelectionRange
│   │   │   └── TerminalBuffer.cs               # Grillas primary/alt, cursor, scroll regions, erase, resize, copy text
│   │   ├── Color/
│   │   │   └── RgbColor.cs                     # Struct RGB 24-bit, parser hex (#rgb/#rrggbb) y paleta xterm-256
│   │   ├── Config/
│   │   │   ├── TerminalConfig.cs               # Modelo completo de configuración, enums de acciones/teclas, detección de shell
│   │   │   ├── KittyConfigParser.cs            # Parser de yterm.conf/kitty.conf con soporte de `include` y `map`
│   │   │   └── ConfigWatcher.cs                # FileSystemWatcher con debounce (150 ms) para live-reload
│   │   ├── Multiplexer/
│   │   │   ├── LayoutRect.cs                   # Rectángulo float independiente de plataforma para layout BSP
│   │   │   ├── PaneTree.cs                     # Árbol BSP de paneles: splits, cierre con colapso, zoom, foco y resize
│   │   │   └── SessionManager.cs               # Jerarquía SessionManager -> MuxSession -> MuxWindow
│   │   └── Parser/
│   │       └── VtParser.cs                     # Máquina de estados VT100/ANSI/xterm (C0, ESC, CSI, DEC ?, SGR, OSC, DCS)
│   ├── yTerm.Pty/
│   │   ├── yTerm.Pty.csproj                    # Librería net10.0-windows (AllowUnsafeBlocks)
│   │   ├── ConPtySession.cs                    # Gestión de ciclo de vida ConPTY, pipes síncronos en hilos dedicados y proceso hijo
│   │   └── Native/
│   │       └── ConPtyNative.cs                 # Declaraciones P/Invoke kernel32.dll y structs Win32
│   └── yTerm.App/
│       ├── yTerm.App.csproj                    # Ejecutable WinExe net10.0-windows + Vortice.Direct2D1 + copia de config/themes
│       ├── Program.cs                          # Entrypoint STAThread y resolución de ruta de yterm.conf
│       ├── MainWindow.cs                       # Ventana WinForms/Win11, scheduler de frames, input, acciones mux y diálogos
│       ├── Input/
│       │   └── VtInputEncoder.cs               # Traducción de teclas WinForms y portapapeles a secuencias VT/xterm
│       ├── Rendering/
│       │   └── GpuTerminalRenderer.cs          # Renderer GPU Direct2D + DirectWrite con escena cacheada y hit-testing
│       └── Tabs/
│           └── TerminalPane.cs                 # Unión de 1 TerminalSession + 1 ConPtySession (hoja del árbol BSP)
└── tests/
    └── yTerm.Tests/
        ├── yTerm.Tests.csproj                  # Proyecto xUnit net10.0-windows
        ├── VtParserTests.cs                    # Tests de SGR (16/256/TrueColor), cursor/erase, alt-screen, DECSTBM, OSC, scrollback
        ├── KittyConfigParserTests.cs           # Tests de directivas, colores, keybindings, `include` con ciclos y defaults
        ├── MultiplexerTests.cs                 # Tests de PaneTree (splits, cierre, foco, resize, zoom) y SessionManager
        └── ConPtyIntegrationTests.cs           # Test real de integración ejecutando cmd.exe sobre ConPTY
```

---

## 4. Detalle Archivo por Archivo

### 4.1 Raíz, Configuración, Temas y CI/CD

- **`yTerm.sln`** (~36 líneas)
  - Solución Visual Studio con los 4 proyectos: `yTerm.Core`, `yTerm.Pty`, `yTerm.App` y `yTerm.Tests` (`Debug|Any CPU` y `Release|Any CPU`).
- **`Directory.Build.props`** (~14 líneas)
  - Propiedades globales: `Nullable=enable`, `ImplicitUsings=enable`, `LangVersion=latest`, `Deterministic=true`, `Version=0.1.0`. Desactiva `SourceLink` porque el repositorio Git usa hashes SHA-256.
- **`config/yterm.conf`** (~60 líneas)
  - Configuración predeterminada estilo `kitty.conf`: incluye `themes/catppuccin-mocha.conf`, define fuente (`Cascadia Mono` 11.5pt, `line_height 1.15`), opacidad `0.96`, padding `8`, prefijo `ctrl+b`, bordes activo/inactivo, cursor `beam` con `cursor_stop_blinking_after 15.0`, `scrollback_lines 10000` y atajos `map` (incluyendo `ctrl+shift+h/j/k/l` para navegar paneles sin chocar con `Alt+HJKL` de gestores de ventanas como `yuki-wm`).
- **`themes/catppuccin-mocha.conf`**, **`themes/dracula.conf`**, **`themes/tokyo-night.conf`** (~27 líneas c/u)
  - Archivos incluibles vía `include themes/<nombre>.conf`. Definen `foreground`, `background`, `selection_foreground`, `selection_background`, `cursor` y `color0`..`color15`.
- **`.github/workflows/ci.yml`** (~81 líneas)
  - Corre en `windows-latest` en `push`/`pull_request` hacia `dev` y `main`. Hace fetch manual inicializando Git con `--object-format=sha256`, instala .NET 10 SDK y ejecuta `dotnet restore`, `dotnet build -c Release` y `dotnet test -c Release`.
- **`.github/workflows/release-pr.yml`** (~142 líneas)
  - Al hacer push a `dev`, verifica que haya diferencias reales de archivos entre `origin/main` y `origin/dev`, calcula el próximo tag SemVer según Conventional Commits y crea/actualiza en `ubuntu-latest` el PR `dev` → `main` (`chore(release): vX.Y.Z`). Nunca hace auto-merge.
- **`.github/workflows/release.yml`** (~305 líneas)
  - Se dispara automáticamente al mergear/pushear a `main` (además de tags SemVer `v*.*.*` o `workflow_dispatch`). Resuelve o auto-calcula la versión SemVer, ejecuta tests, publica `yTerm.exe` single-file self-contained (`win-x64`) con `-p:Version` inyectado, crea y pushea el tag `vX.Y.Z`, arma `yTerm-<tag>-win-x64.zip` (`yTerm.exe`, `config/yterm.conf`, `themes/*.conf`) + `SHA256SUMS.txt`, publica/actualiza el GitHub Release y sincroniza `dev` con `main` (soportando Squash & Merge).

---

### 4.2 `src/yTerm.Core` — Emulación VT, Buffers, Config y Multiplexor

#### Raíz de `yTerm.Core`
- **`src/yTerm.Core/yTerm.Core.csproj`** (~7 líneas)
  - Librería `net10.0` sin paquetes externos (`RootNamespace: YTerm.Core`).
- **`src/yTerm.Core/TerminalSession.cs`** (~95 líneas)
  - **Clase:** `TerminalSession`.
  - **Rol:** Une un `System.Text.Decoder` UTF-8 stateful (soporta secuencias multibyte partidas entre lecturas del pipe), un `TerminalBuffer` y un `VtParser`, protegidos por `Lock SyncRoot`.
  - **API clave:** `FeedBytes(ReadOnlySpan<byte>)`, `FeedText(string)`, `Resize(cols, rows)`, `UpdateScrollbackLimit(lines)`.
  - **Eventos:** `TitleChanged`, `BellRang`, `DeviceResponse` (respuestas DSR/DA que deben escribirse de vuelta al PTY), `ContentUpdated`.

#### `src/yTerm.Core/Buffer/`
- **`Cell.cs`** (~78 líneas)
  - **Tipos:** `enum CellAttributes : ushort` (`Bold`, `Dim`, `Italic`, `Underline`, `Blink`, `Inverse`, `Hidden`, `Strikethrough`), `enum ColorKind : byte` (`Default`, `Indexed`, `TrueColor`), `readonly record struct TerminalColor`, `struct Cell`.
  - **Rol:** Representación compacta por celda (`Character`, `Foreground`, `Background`, `Attributes`) y resolución de `TerminalColor` a `RgbColor` usando la paleta de 16/256 colores.
- **`TerminalLine.cs`** (~97 líneas)
  - **Clase:** `TerminalLine`.
  - **Rol:** Array `Cell[]` de una fila con flags `IsWrapped` e `IsDirty`, indexador `ref Cell this[int column]`, `Clear`, `ClearRange`, `Resize`, `Clone` y `GetText(trimTrailingSpaces)`.
- **`ScrollbackBuffer.cs`** (~83 líneas)
  - **Clase:** `ScrollbackBuffer`.
  - **Rol:** Ring buffer circular (`TerminalLine[]`) de capacidad configurable. Soporta `Push`, indexación cronológica `this[int index]` (`0` = línea más antigua), `Clear` y `SetCapacity` en caliente preservando las líneas más recientes.
- **`SelectionRange.cs`** (~47 líneas)
  - **Tipos:** `readonly record struct BufferPoint(int Row, int Col)` (coordenada absoluta: `0` = inicio del scrollback), `readonly record struct SelectionRange(BufferPoint Anchor, BufferPoint Active)`.
  - **Rol:** Normaliza `Start`/`End` independientemente de la dirección de arrastre del mouse y evalúa `Contains(absoluteRow, col)` para resaltado y copia.
- **`TerminalBuffer.cs`** (~621 líneas)
  - **Clase:** `TerminalBuffer`.
  - **Rol:** Motor completo de estado de pantalla:
    - Doble grilla `_primaryGrid` y `_altGrid` (`EnterAlternateScreen` / `ExitAlternateScreen` guardando cursor primario).
    - Auto-wrap diferido (`_pendingWrap` estilo VT100 al escribir en la última columna).
    - Regiones de scroll (`DECSTBM`: `ScrollTop`, `ScrollBottom`, `ScrollUp`, `ScrollDown`) que solo empujan al `ScrollbackBuffer` cuando scrollea la pantalla primaria completa.
    - Edición: `PutChar`, `LineFeed`, `ReverseIndex`, `InsertLines`, `DeleteLines`, `InsertCharacters`, `DeleteCharacters`, `EraseCharacters`, `EraseInLine` (modos 0..2), `EraseInDisplay` (modos 0..3, donde `3` limpia también scrollback).
    - Viewport y selección: `ViewportOffset`, `ScrollViewport`, `ViewportRowToAbsoluteRow`, `GetViewportLine`, `Resize` (empuja overflow superior al scrollback si achica alto) y `GetSelectedText()` (respeta líneas envueltas `IsWrapped` sin insertar saltos falsos).

#### `src/yTerm.Core/Color/`
- **`RgbColor.cs`** (~115 líneas)
  - **Tipo:** `readonly record struct RgbColor(byte R, byte G, byte B)`.
  - **Rol:** Parsing hexadecimal (`#rgb` y `#rrggbb`), `ToHex()`, `Dimmed(factor)`, conversión de cubo `FromXterm256(index, palette16)` (0-15 tema, 16-231 cubo 6×6×6, 232-255 escala de grises) y `DefaultAnsiPalette` (Catppuccin Mocha).

#### `src/yTerm.Core/Config/`
- **`TerminalConfig.cs`** (~208 líneas)
  - **Tipos:** `enum CursorShape` (`Block`, `Beam`, `Underline`), `enum KeyModifiers`, `enum TerminalAction` (28 acciones de terminal y multiplexor), `readonly record struct KeyBinding`, `class TerminalConfig`.
  - **Rol:** Valores por defecto de configuración, lista `LoadedFiles` (archivos raíz + temas incluidos para el watcher), `CreateDefaultKeyBindings()`, `IsTmuxPrefix(...)`, `TryMatchAction(...)` (último `map` gana, igual que Kitty), `NormalizeKeyName(...)` y `DetectDefaultShell()` (busca `pwsh.exe` → `powershell.exe` en `PATH`).
- **`KittyConfigParser.cs`** (~412 líneas)
  - **Clase estática:** `KittyConfigParser`.
  - **Rol:** Parsea `yterm.conf` (`LoadFromFile` / `Parse`). Soporta comentarios con `#` sin romper tokens de color `#rrggbb` inline (`StripComment`), directivas tipográficas/visuales, `tmux_prefix`, `color0..color15`, `map <combo> <action>` y `include <path>` con protección contra ciclos (`HashSet<string> visited`) y búsqueda tanto relativa al archivo actual como al directorio padre del repo (`ResolveAndLoadInclude`).
- **`ConfigWatcher.cs`** (~98 líneas)
  - **Clase:** `ConfigWatcher : IDisposable`.
  - **Rol:** Crea instancias `FileSystemWatcher` sobre los directorios de todos los archivos en `TerminalConfig.LoadedFiles` (`yterm.conf` + temas incluidos) y dispara `ConfigChanged` con debounce de **150 ms**.

#### `src/yTerm.Core/Multiplexer/`
- **`LayoutRect.cs`** (~15 líneas)
  - **Tipo:** `readonly record struct LayoutRect(float X, float Y, float Width, float Height)` con `Right`, `Bottom`, `CenterX`, `CenterY` y `Contains(x, y)`.
- **`PaneTree.cs`** (~501 líneas)
  - **Tipos:** `enum SplitDirection` (`Vertical` = izq|der, `Horizontal` = arriba/abajo), `enum FocusDirection`, `class PaneNode<TPane>`, `readonly record struct PaneLayout<TPane>`, `readonly record struct SplitDivider`, `class PaneTree<TPane>`.
  - **Rol:** Árbol BSP genérico por ventana/tab:
    - `SplitActive(direction, newPane, ratio)`: divide la hoja activa en un nodo split (`MinRatio=0.15`, `MaxRatio=0.85`).
    - `ClosePane` / `CloseActive`: elimina hoja y colapsa el padre hacia el hermano sobreviviente; devuelve `false` cuando se cierra el último panel.
    - `ToggleZoom()`: expande temporalmente el panel activo al contenedor completo.
    - `ComputeLayout(container, gap)`: calcula `LayoutRect` exactos de cada panel visible y divisores.
    - `FocusInDirection(...)`: navegación geométrica 2D priorizando solapamiento de bordes adyacentes y cercanía al centro.
    - `ResizeActive(direction, delta)`: busca el ancestro split más cercano en el eje correspondiente y ajusta `Ratio`.
- **`SessionManager.cs`** (~231 líneas)
  - **Clases:** `MuxWindow<TPane>` (ventana/tab con `Name`, `HasCustomName` para no pisar renombres manuales con títulos OSC, y `PaneTree<TPane>`), `MuxSession<TPane>` (lista de `MuxWindow`, `AddWindow`, `SwitchWindow`, `NextWindow`, `PrevWindow`, `RemoveWindowAt`, `Rename`), `SessionManager<TPane>` (lista de `MuxSession`, autonumeración `main` / `session-N`, `FindPaneOwner(Guid)`, `GetAllPanes()`).

#### `src/yTerm.Core/Parser/`
- **`VtParser.cs`** (~607 líneas)
  - **Clase:** `VtParser`.
  - **Rol:** Máquina de estados (`Ground`, `Escape`, `EscapeIntermediate`, `CsiEntry`, `CsiParam`, `CsiIntermediate`, `OscString`, `OscEscape`, `DcsPassthrough`, `DcsEscape`).
  - **Soporte implementado:**
    - Controles C0: `BEL`, `BS`, `HT`, `LF`/`VT`/`FF`, `CR`.
    - Secuencias `ESC`: `7`/`8` (save/restore cursor), `D` (IND), `E` (NEL), `M` (RI), `c` (RIS full reset), `[` (CSI), `]` (OSC), `P` (DCS).
    - Secuencias `CSI`: movimiento de cursor (`A`..`H`, `d`, `f`, `` ` ``), borrado (`J`, `K`, `X`), inserción/borrado (`L`, `M`, `@`, `P`), scroll (`S`, `T`), márgenes `DECSTBM` (`r`), save/restore (`s`, `u`), reportes `DSR` (`5n`, `6n`) y `DA` (`c`).
    - Modos privados DEC (`CSI ? ... h/l`): `?1` (`ApplicationCursorKeys`), `?25` (`CursorVisible`), `?47`/`?1047`/`?1049` (Alternate Screen), `?2004` (`BracketedPasteMode`).
    - `SGR` (`m`): atributos `0..9`, resets `21..29`, ANSI 16 (`30..37`, `40..47`, `90..97`, `100..107`), 256 colores (`38;5;n`, `48;5;n`) y TrueColor 24-bit (`38;2;r;g;b`, `48;2;r;g;b`), aceptando separadores `;` y `:`.
    - `OSC`: `0;title` y `2;title` terminados por `BEL` (`\x07`) o `ST` (`ESC \`).

---

### 4.3 `src/yTerm.Pty` — Interop Nativo con Windows ConPTY

- **`src/yTerm.Pty/yTerm.Pty.csproj`** (~8 líneas)
  - Librería `net10.0-windows` con `AllowUnsafeBlocks=true`.
- **`src/yTerm.Pty/Native/ConPtyNative.cs`** (~148 líneas)
  - **Clase interna:** `ConPtyNative`.
  - **Rol:** Structs Win32 (`COORD`, `SECURITY_ATTRIBUTES`, `STARTUPINFOW`, `STARTUPINFOEXW`, `PROCESS_INFORMATION`) y P/Invoke a `kernel32.dll` (`CreatePseudoConsole`, `ResizePseudoConsole`, `ClosePseudoConsole`, `CreatePipe`, `InitializeProcThreadAttributeList`, `UpdateProcThreadAttribute`, `DeleteProcThreadAttributeList`, `CreateProcessW`, `WaitForSingleObject`, `GetExitCodeProcess`, `TerminateProcess`, `CloseHandle`).
- **`src/yTerm.Pty/ConPtySession.cs`** (~358 líneas)
  - **Clase:** `ConPtySession : IDisposable`.
  - **Rol:** Crea los dos pipes anónimos de entrada/salida, inicializa el PseudoConsole (`CreatePseudoConsole`), lanza el proceso hijo adjunto vía `PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE` (con directorio inicial `UserProfile` si no se especifica otro) y levanta dos tareas `LongRunning`:
    - `ReadLoop`: lee chunks de 8 KB del pipe de salida y emite `OutputReceived`.
    - `WaitForExitLoop`: espera al handle del proceso, cierra `_hPC` para drenar el EOF final y emite `ProcessExited(exitCode)`.
  - **API clave:** `ConPtySession.Start(..., onOutput, onExited)` (suscribe callbacks e inicia `ReadLoop` antes de lanzar el proceso hijo para no perder salida inicial en comandos efímeros), `Write(ReadOnlySpan<byte>)`, `Write(string)`, `WriteAsync(string)`, `Resize(short cols, short rows)`, `Dispose()`.

---

### 4.4 `src/yTerm.App` — Ventana Win11, Input y Renderer GPU

- **`src/yTerm.App/yTerm.App.csproj`** (~25 líneas)
  - Ejecutable `WinExe` (`net10.0-windows`, `UseWindowsForms=true`, `PerMonitorV2` High-DPI), icono `assets/yterm.ico`, paquete `Vortice.Direct2D1` y reglas `<None ... CopyToOutputDirectory / CopyToPublishDirectory ExcludeFromSingleFile="true">` para `config/yterm.conf` y `themes/*.conf`.
- **`src/yTerm.App/Program.cs`** (~50 líneas)
  - **Clase:** `Program`.
  - **Rol:** Inicializa WinForms, resuelve la ruta de configuración (`ResolveConfigPath`: `--config`/`-c` → `~/.config/yterm/yterm.conf` → `<BaseDirectory>/config/yterm.conf`), parsea `TerminalConfig` y ejecuta `MainWindow`.
- **`src/yTerm.App/Tabs/TerminalPane.cs`** (~73 líneas)
  - **Clase:** `TerminalPane : IDisposable`.
  - **Rol:** Nodo hoja real usado por `MainWindow` en `SessionManager<TerminalPane>`. Conecta `ConPtySession.OutputReceived` → `TerminalSession.FeedBytes`, `TerminalSession.DeviceResponse` → `ConPtySession.Write`, sincroniza `Resize(cols, rows)` en ambos y reexpone `ContentUpdated`, `TitleChanged` y `Exited`.
- **`src/yTerm.App/Input/VtInputEncoder.cs`** (~112 líneas)
  - **Clase estática:** `VtInputEncoder`.
  - **Rol:**
    - `EncodeKeyDown(keyCode, modifiers, appCursorKeys)`: codifica `Enter`, `Backspace` (`Ctrl+Backspace` → `\x17`), `Tab`/`Shift+Tab` (`\x1b[Z`), `Escape`, cursores/Home/End (respetando `DECCKM` y modificadores xterm `1;mod`), `Insert`/`Delete`/`PageUp`/`PageDown`, `F1..F12` y combinaciones `Ctrl+A..Z` / símbolos de control.
    - `EncodePaste(text, bracketedPasteMode)`: normaliza saltos de línea a `\r` y envuelve en `\x1b[200~...\x1b[201~` si `?2004h` está activo.
- **`src/yTerm.App/Rendering/GpuTerminalRenderer.cs`** (~971 líneas)
  - **Tipos:** `readonly record struct TabHitResult`, `class GpuTerminalRenderer : IDisposable`.
  - **Rol:** Motor gráfico Direct2D + DirectWrite:
    - Gestiona `ID2D1HwndRenderTarget` con ClearType, cache de brushes sólidos (`_brushCache`), 4 variantes de fuente monoespaciada (`Regular`, `Bold`, `Italic`, `BoldItalic`) + 2 fuentes UI (`Segoe UI`) y cálculo de métricas `CellWidth` / `CellHeight`.
    - `Render(...)`: detecta ventanas ocluidas (`WindowState.Occluded`), mantiene el bitmap offscreen `_sceneTarget` (`DrawScene`) y superpone overlays baratos (`DrawOverlays`: cursor activo en `Block`/`Beam`/`Underline` y toast).
    - `DrawStatusBar(...)`: dibuja barra superior de `30 DIP` con badge `[session]`, tabs numerados `0:pwsh` con botón `×`, botón `+` y pills a la derecha (`PREFIX`, `[Z]`, `pane i/N`, `sess i/N`).
    - `DrawTerminalGrid(...)`: agrupa celdas contiguas del mismo color/estilo en *runs* horizontales (Pass 1 fondos, Pass 2 texto + underline/strikethrough, Pass 3 cursor hueco en paneles inactivos, Pass 4 scrollbar sutil cuando `ViewportOffset > 0`), recortado por panel con `PushAxisAlignedClip`.
    - Hit-testing en DIPs: `HitTestStatusBar`, `HitTestPane`, `TryPixelToPaneCell`, `CalculatePaneGridSize`.
- **`src/yTerm.App/MainWindow.cs`** (~1440 líneas)
  - **Clase:** `MainWindow : Form`.
  - **Rol:** Orquestador principal de la aplicación:
    - Activa barra de título oscura nativa de Windows 11 (`DwmSetWindowAttribute` attr 20), opacidad de ventana y soporte High-DPI (`OnDpiChanged`).
    - **Scheduler de renderizado reactivo:** `MarkDirty()` (thread-safe, llamado desde el hilo del PTY con coalescing vía `Interlocked.Exchange`) vs `MarkOverlayDirty()` (parpadeo/toast). Pausa el parpadeo tras `CursorStopBlinkingAfter` segundos de inactividad, al perder foco o al minimizar.
    - **Manejo de teclado en 4 etapas (`OnKeyDown`):** (1) comando tras prefijo `tmux` (`HandlePrefixCommand`: `%`/`|` split vertical, `"`/`-` split horizontal con soporte ES/LATAM `Shift+2`, `h/j/k/l`/flechas foco, `Ctrl+Flechas` resize, `z` zoom, `x` cerrar panel, `c`/`n`/`p`/`0..9` ventanas, `s`/`S` sesiones, `,`/`$` renombrar, doble prefijo envía literal) → (2) activación de prefijo → (3) `map` directos de `yterm.conf` (`ExecuteAction`) → (4) envío VT al PTY (`VtInputEncoder`).
    - **Mouse:** click en barra de estado (cambiar/cerrar/crear ventana, rotar/renombrar sesión), click izquierdo + drag para selección de texto en coordenadas absolutas de buffer, click derecho para pegar, rueda del mouse para `ScrollViewport` sobre el panel bajo el cursor.
    - **Diálogos y recarga:** `PromptForName` (modal tematizado con colores del `TerminalConfig`), `ReloadConfig` (actualiza fuentes, opacidad, límite de scrollback, relayout y `ConfigWatcher`), cierre automático en cascada (panel → ventana → sesión → app).

---

### 4.5 `tests/yTerm.Tests` — Suite de Pruebas Automatizadas (xUnit)

- **`tests/yTerm.Tests/yTerm.Tests.csproj`** (~23 líneas)
  - Proyecto de tests `net10.0-windows` con `xunit` 2.9.3 y `Microsoft.NET.Test.Sdk`.
- **`VtParserTests.cs`** (~148 líneas)
  - Verifica colores TrueColor 24-bit, 16/256 colores + atributos SGR, movimiento de cursor + `EraseInLine`/`EraseInDisplay`, pantalla alternativa `?1049h`/`?1049l`, regiones de scroll `DECSTBM` (`\x1b[2;4r`), títulos OSC `0`/`2` + bracketed paste `?2004h`, y extracción de selección desde el `ScrollbackBuffer`.
- **`KittyConfigParserTests.cs`** (~111 líneas)
  - Verifica parseo completo de directivas, colores hex cortos/largos y `map`, resolución de `include` con protección contra includes circulares mutuos, y defaults Catppuccin Mocha + shell detectado.
- **`MultiplexerTests.cs`** (~206 líneas)
  - Verifica geometría exacta de splits anidados y divisores en `PaneTree`, cierre de paneles con colapso al hermano, navegación direccional 2D, `ResizeActive` con clamping `MinRatio`/`MaxRatio`, `ToggleZoom`, `SessionManager` multi-sesión/renombrado y directivas `tmux_prefix` / acciones mux en `KittyConfigParser`.
- **`ConPtyIntegrationTests.cs`** (~59 líneas)
  - Test end-to-end que lanza `cmd.exe /c echo yTerm_conpty_ok` en una `ConPtySession` real conectada a `TerminalSession` y comprueba código de salida `0` y texto recibido.

using System.Runtime.InteropServices;
using YTerm.App.Input;
using YTerm.App.Rendering;
using YTerm.App.Tabs;
using YTerm.Core.Buffer;
using YTerm.Core.Config;
using YTerm.Core.Multiplexer;

namespace YTerm.App;

/// <summary>
/// Main GPU-accelerated yTerm window featuring a native tmux-style multiplexer
/// (named sessions, numbered windows, BSP split panes, zoom, prefix key, and Direct2D rendering).
/// </summary>
public sealed class MainWindow : Form
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);

    private readonly string _configPath;
    private readonly ConfigWatcher _configWatcher = new();
    private readonly SessionManager<TerminalPane> _mux = new();
    private readonly System.Windows.Forms.Timer _renderTimer;
    private readonly System.Windows.Forms.Timer _blinkTimer;

    private TerminalConfig _config;
    private GpuTerminalRenderer? _renderer;
    private List<PaneLayout<TerminalPane>> _currentLayouts = [];
    private float _currentFontSize;
    private bool _cursorBlinkOn = true;
    private bool _prefixActive;
    private bool _isSelecting;
    private Guid _selectingPaneId;
    private LayoutRect _selectingPaneBounds;
    private BufferPoint _selectionAnchor;
    private bool _suppressNextKeyPress;
    private string? _toastMessage;
    private DateTime _toastExpiresAt;

    // Render scheduling: frames are produced only when something changed.
    //  - _sceneDirty: terminal content / layout / status bar changed -> re-rasterize cached scene.
    //  - _overlayDirty: only the blinking cursor or toast changed -> blit cached scene + overlays.
    // The 16 ms render timer runs only while there is pending work and stops itself when idle.
    private const int ActiveFrameIntervalMs = 16;
    private const int OccludedFrameIntervalMs = 100;
    private const int IdleTicksBeforeStop = 4;
    private volatile bool _sceneDirty = true;
    private bool _overlayDirty;
    private int _renderScheduled;
    private int _idleRenderTicks;
    private bool _windowActive = true;
    private DateTime _lastUserActivityUtc = DateTime.UtcNow;

    public MainWindow(TerminalConfig initialConfig, string configPath)
    {
        _config = initialConfig;
        _configPath = configPath;
        _currentFontSize = initialConfig.FontSize;

        Text = "yTerm";
        Width = 1180;
        Height = 740;
        MinimumSize = new Size(460, 300);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = false;

        try
        {
            string? exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
            {
                Icon = Icon.ExtractAssociatedIcon(exePath);
            }
        }
        catch
        {
            // Keep default WinForms icon if extraction fails.
        }

        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);
        Opacity = _config.BackgroundOpacity;

        _renderTimer = new System.Windows.Forms.Timer { Interval = ActiveFrameIntervalMs };
        _renderTimer.Tick += (_, _) => OnRenderTick();

        _blinkTimer = new System.Windows.Forms.Timer { Interval = ComputeBlinkIntervalMs(_config.CursorBlinkInterval) };
        _blinkTimer.Tick += (_, _) => OnBlinkTick();

        _configWatcher.ConfigChanged += () =>
        {
            if (IsHandleCreated && !IsDisposed)
            {
                BeginInvoke(() => ReloadConfig("Config live-reloaded"));
            }
        };
    }

    private MuxSession<TerminalPane>? ActiveSession => _mux.ActiveSession;
    private MuxWindow<TerminalPane>? ActiveWindow => _mux.ActiveWindow;
    private TerminalPane? ActivePane => ActiveWindow?.Panes.ActivePane;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);

        int dark = 1;
        _ = DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

        float dpiScale = DeviceDpi / 96f;
        _renderer = new GpuTerminalRenderer(Handle, _config, _currentFontSize, dpiScale);
        _renderer.Resize(ClientSize.Width, ClientSize.Height);

        UpdateWatchedConfigFiles();
        CreateNewSession("main", showToast: false);

        MarkDirty();
        UpdateBlinkTimer();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        _windowActive = true;
        NoteUserActivity();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        _windowActive = false;
        UpdateBlinkTimer();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        _renderer?.UpdateDpi(DeviceDpi / 96f);
        RelayoutActiveWindow();
        MarkDirty();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_renderer is null)
        {
            return;
        }

        if (WindowState == FormWindowState.Minimized)
        {
            // Nothing is visible: stop blinking; the render timer stops itself on its next tick.
            UpdateBlinkTimer();
            return;
        }

        UpdateBlinkTimer();

        _renderer.Resize(ClientSize.Width, ClientSize.Height);
        RelayoutActiveWindow();
        MarkDirty();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // Direct2D clears the entire client area on the GPU.
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // WM_PAINT (expose/restore): re-present the cached scene; only re-rasterize if it is stale.
        bool scene = _sceneDirty;
        _sceneDirty = false;
        if (!RenderFrame(scene))
        {
            if (scene)
            {
                _sceneDirty = true;
            }
            _overlayDirty = true;
            ScheduleRender();
        }
    }

    protected override bool IsInputKey(Keys keyData) => true;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        _suppressNextKeyPress = false;
        NoteUserActivity();

        if (IsBareModifierKey(e.KeyCode))
        {
            return;
        }

        var mods = ToKeyModifiers(e.Modifiers);
        string keyName = KeysToConfigName(e.KeyCode);

        // 1. Handle tmux-style prefix command mode
        if (_prefixActive)
        {
            HandlePrefixCommand(e.KeyCode, mods, keyName);
            e.Handled = true;
            e.SuppressKeyPress = true;
            _suppressNextKeyPress = true;
            return;
        }

        // 2. Enter prefix mode (default Ctrl+B, configurable via tmux_prefix)
        if (_config.IsTmuxPrefix(mods, keyName))
        {
            _prefixActive = true;
            MarkDirty();
            e.Handled = true;
            e.SuppressKeyPress = true;
            _suppressNextKeyPress = true;
            return;
        }

        // 3. Direct Kitty-style map keybindings
        if (_config.TryMatchAction(mods, keyName, out var action))
        {
            ExecuteAction(action);
            e.Handled = true;
            e.SuppressKeyPress = true;
            _suppressNextKeyPress = true;
            return;
        }

        // 4. Forward special/control keys to active pane PTY
        var pane = ActivePane;
        if (pane is null)
        {
            return;
        }

        string? encoded = VtInputEncoder.EncodeKeyDown(e.KeyCode, mods, pane.Session.ApplicationCursorKeys);
        if (encoded is not null)
        {
            ResetViewportAndBlink(pane);
            pane.SendText(encoded);
            e.Handled = true;
            e.SuppressKeyPress = true;
            _suppressNextKeyPress = true;
        }
    }

    private void HandlePrefixCommand(Keys keyCode, KeyModifiers mods, string keyName)
    {
        _prefixActive = false;
        MarkDirty();

        // Pressing Prefix twice sends the literal prefix key to the active PTY (e.g. Ctrl+B -> \x02).
        if (_config.IsTmuxPrefix(mods, keyName))
        {
            var pane = ActivePane;
            if (pane is not null)
            {
                string? literal = VtInputEncoder.EncodeKeyDown(keyCode, mods, pane.Session.ApplicationCursorKeys);
                if (literal is not null)
                {
                    pane.SendText(literal);
                }
            }
            return;
        }

        bool ctrl = mods.HasFlag(KeyModifiers.Ctrl);
        bool shift = mods.HasFlag(KeyModifiers.Shift);

        // Resize pane: Prefix + Ctrl+Arrows; also allow holding Ctrl on h/j/k/l
        if (ctrl)
        {
            switch (keyCode)
            {
                case Keys.Left: ExecuteAction(TerminalAction.ResizePaneLeft); return;
                case Keys.Right: ExecuteAction(TerminalAction.ResizePaneRight); return;
                case Keys.Up: ExecuteAction(TerminalAction.ResizePaneUp); return;
                case Keys.Down: ExecuteAction(TerminalAction.ResizePaneDown); return;
                case Keys.H: ExecuteAction(TerminalAction.FocusPaneLeft); return;
                case Keys.J: ExecuteAction(TerminalAction.FocusPaneDown); return;
                case Keys.K: ExecuteAction(TerminalAction.FocusPaneUp); return;
                case Keys.L: ExecuteAction(TerminalAction.FocusPaneRight); return;
            }
            return;
        }

        // Split vertical: % (Shift+5) or | (Shift+\ / OemPipe / Oem5)
        if ((shift && keyCode == Keys.D5) || (shift && keyCode is Keys.OemPipe or Keys.Oem5))
        {
            ExecuteAction(TerminalAction.SplitVertical);
            return;
        }

        // Split horizontal: " (Shift+' or Shift+2 on ES/LATAM) or -
        if ((shift && keyCode is Keys.OemQuotes or Keys.Oem7 or Keys.D2) || (!shift && keyCode is Keys.OemMinus or Keys.Subtract))
        {
            ExecuteAction(TerminalAction.SplitHorizontal);
            return;
        }

        // Rename session: $ (Shift+4)
        if (shift && keyCode == Keys.D4)
        {
            ExecuteAction(TerminalAction.RenameSession);
            return;
        }

        // Switch session: S (Shift+S) vs New session: s
        if (keyCode == Keys.S)
        {
            ExecuteAction(shift ? TerminalAction.NextSession : TerminalAction.NewSession);
            return;
        }

        // Switch window by number: 0..9
        if (!shift && keyCode is >= Keys.D0 and <= Keys.D9)
        {
            SwitchWindow(keyCode - Keys.D0);
            return;
        }

        switch (keyCode)
        {
            case Keys.Escape:
                break;
            case Keys.H or Keys.Left:
                ExecuteAction(TerminalAction.FocusPaneLeft);
                break;
            case Keys.J or Keys.Down:
                ExecuteAction(TerminalAction.FocusPaneDown);
                break;
            case Keys.K or Keys.Up:
                ExecuteAction(TerminalAction.FocusPaneUp);
                break;
            case Keys.L or Keys.Right:
                ExecuteAction(TerminalAction.FocusPaneRight);
                break;
            case Keys.Z:
                ExecuteAction(TerminalAction.ZoomPane);
                break;
            case Keys.X:
                ExecuteAction(TerminalAction.ClosePane);
                break;
            case Keys.C:
                ExecuteAction(TerminalAction.NewTab);
                break;
            case Keys.N:
                ExecuteAction(TerminalAction.NextTab);
                break;
            case Keys.P:
                ExecuteAction(TerminalAction.PrevTab);
                break;
            case Keys.Oemcomma:
                ExecuteAction(TerminalAction.RenameWindow);
                break;
        }
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        if (_suppressNextKeyPress || _prefixActive || e.KeyChar < 0x20)
        {
            _suppressNextKeyPress = false;
            return;
        }

        var pane = ActivePane;
        if (pane is null)
        {
            return;
        }

        ResetViewportAndBlink(pane);
        pane.SendText(e.KeyChar.ToString());
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        NoteUserActivity();
        if (_renderer is null)
        {
            return;
        }

        if (_prefixActive)
        {
            _prefixActive = false;
            MarkDirty();
        }

        if (e.Button == MouseButtons.Left)
        {
            var barHit = _renderer.HitTestStatusBar(e.X, e.Y);
            if (barHit is { } hit)
            {
                if (hit.IsSessionBadge)
                {
                    if (_mux.Sessions.Count > 1)
                    {
                        ExecuteAction(TerminalAction.NextSession);
                    }
                    else
                    {
                        ExecuteAction(TerminalAction.RenameSession);
                    }
                }
                else if (hit.IsNewWindowButton)
                {
                    OpenNewWindow();
                }
                else if (hit.IsCloseButton)
                {
                    CloseWindowAt(hit.WindowIndex);
                }
                else
                {
                    SwitchWindow(hit.WindowIndex);
                }
                return;
            }

            var paneHit = _renderer.HitTestPane(e.X, e.Y, _currentLayouts);
            if (paneHit is not { } layout)
            {
                return;
            }

            if (ActiveWindow is not null && !layout.IsActive)
            {
                ActiveWindow.Panes.FocusPane(layout.Id);
                RefreshLayoutCache();
                UpdateWindowTitle();
                _cursorBlinkOn = true;
                MarkDirty();
            }

            var pane = layout.Pane;
            lock (pane.Session.SyncRoot)
            {
                var buf = pane.Session.Buffer;
                if (_renderer.TryPixelToPaneCell(e.X, e.Y, layout.Bounds, _config, buf.Columns, buf.Rows, out int col, out int row))
                {
                    int absRow = buf.ViewportRowToAbsoluteRow(row);
                    _selectionAnchor = new BufferPoint(absRow, col);
                    _selectingPaneId = layout.Id;
                    _selectingPaneBounds = layout.Bounds;
                    buf.Selection = null;
                    _isSelecting = true;
                    MarkDirty();
                }
            }
        }
        else if (e.Button == MouseButtons.Right)
        {
            var paneHit = _renderer.HitTestPane(e.X, e.Y, _currentLayouts);
            if (paneHit is { } layout && ActiveWindow is not null && !layout.IsActive)
            {
                ActiveWindow.Panes.FocusPane(layout.Id);
                RefreshLayoutCache();
                UpdateWindowTitle();
                MarkDirty();
            }
            ExecuteAction(TerminalAction.PasteFromClipboard);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_isSelecting || _renderer is null || ActiveWindow is null)
        {
            return;
        }

        var layout = _currentLayouts.FirstOrDefault(l => l.Id == _selectingPaneId);
        if (layout.Id == Guid.Empty)
        {
            return;
        }

        lock (layout.Pane.Session.SyncRoot)
        {
            var buf = layout.Pane.Session.Buffer;
            if (_renderer.TryPixelToPaneCell(e.X, e.Y, _selectingPaneBounds, _config, buf.Columns, buf.Rows, out int col, out int row))
            {
                int absRow = buf.ViewportRowToAbsoluteRow(row);
                buf.Selection = new YTerm.Core.Buffer.SelectionRange(_selectionAnchor, new BufferPoint(absRow, col));
                MarkDirty();
            }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left)
        {
            _isSelecting = false;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        TerminalPane? target = _renderer?.HitTestPane(e.X, e.Y, _currentLayouts)?.Pane ?? ActivePane;
        if (target is null)
        {
            return;
        }

        int lines = (e.Delta / SystemInformation.MouseWheelScrollDelta) * 3;
        lock (target.Session.SyncRoot)
        {
            target.Session.Buffer.ScrollViewport(lines);
        }
        MarkDirty();
    }

    private void ExecuteAction(TerminalAction action)
    {
        switch (action)
        {
            case TerminalAction.CopyToClipboard:
                CopySelectionToClipboard();
                break;
            case TerminalAction.PasteFromClipboard:
                PasteFromClipboard();
                break;
            case TerminalAction.IncreaseFontSize:
                AdjustFontSize(+1f);
                break;
            case TerminalAction.DecreaseFontSize:
                AdjustFontSize(-1f);
                break;
            case TerminalAction.ResetFontSize:
                SetFontSize(_config.FontSize);
                break;
            case TerminalAction.ReloadConfig:
                ReloadConfig("Config reloaded");
                break;
            case TerminalAction.NewTab:
                OpenNewWindow();
                break;
            case TerminalAction.CloseTab:
                if (ActiveSession is not null)
                {
                    CloseWindowAt(ActiveSession.ActiveWindowIndex);
                }
                break;
            case TerminalAction.NextTab:
                if (ActiveSession is { Windows.Count: > 1 } sNext)
                {
                    sNext.NextWindow();
                    OnActiveWindowChanged();
                }
                break;
            case TerminalAction.PrevTab:
                if (ActiveSession is { Windows.Count: > 1 } sPrev)
                {
                    sPrev.PrevWindow();
                    OnActiveWindowChanged();
                }
                break;
            case TerminalAction.SplitVertical:
                SplitActivePane(SplitDirection.Vertical);
                break;
            case TerminalAction.SplitHorizontal:
                SplitActivePane(SplitDirection.Horizontal);
                break;
            case TerminalAction.ClosePane:
                CloseActivePane();
                break;
            case TerminalAction.ZoomPane:
                if (ActiveWindow is not null)
                {
                    bool zoomed = ActiveWindow.Panes.ToggleZoom();
                    RelayoutActiveWindow();
                    if (ActiveWindow.Panes.PaneCount > 1)
                    {
                        ShowToast(zoomed ? "Pane zoomed [Z]" : "Pane unzoomed");
                    }
                }
                break;
            case TerminalAction.FocusPaneLeft:
                FocusPaneDirection(FocusDirection.Left);
                break;
            case TerminalAction.FocusPaneRight:
                FocusPaneDirection(FocusDirection.Right);
                break;
            case TerminalAction.FocusPaneUp:
                FocusPaneDirection(FocusDirection.Up);
                break;
            case TerminalAction.FocusPaneDown:
                FocusPaneDirection(FocusDirection.Down);
                break;
            case TerminalAction.ResizePaneLeft:
                ResizeActivePane(FocusDirection.Left);
                break;
            case TerminalAction.ResizePaneRight:
                ResizeActivePane(FocusDirection.Right);
                break;
            case TerminalAction.ResizePaneUp:
                ResizeActivePane(FocusDirection.Up);
                break;
            case TerminalAction.ResizePaneDown:
                ResizeActivePane(FocusDirection.Down);
                break;
            case TerminalAction.NewSession:
                CreateNewSession(null, showToast: true);
                break;
            case TerminalAction.NextSession:
                if (_mux.Sessions.Count > 1)
                {
                    _mux.NextSession();
                    OnActiveWindowChanged();
                    ShowToast($"Session [{ActiveSession?.Name}]");
                }
                break;
            case TerminalAction.PrevSession:
                if (_mux.Sessions.Count > 1)
                {
                    _mux.PrevSession();
                    OnActiveWindowChanged();
                    ShowToast($"Session [{ActiveSession?.Name}]");
                }
                break;
            case TerminalAction.RenameWindow:
                RenameActiveWindow();
                break;
            case TerminalAction.RenameSession:
                RenameActiveSession();
                break;
        }
    }

    private TerminalPane? SpawnPane(int cols, int rows)
    {
        TerminalPane pane;
        try
        {
            pane = new TerminalPane(_config.Shell, cols, rows, _config.ScrollbackLines);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Failed to start shell '{_config.Shell}':\n{ex.Message}", "yTerm", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return null;
        }

        pane.ContentUpdated += _ => MarkDirty(); // PTY thread: cheap, coalesced into one frame per tick.
        pane.TitleChanged += (sender, title) =>
        {
            if (IsHandleCreated && !IsDisposed)
            {
                BeginInvoke(() =>
                {
                    var owner = _mux.FindPaneOwner(sender.Id);
                    if (owner is { } o && o.Window.Panes.ActivePaneId == sender.Id)
                    {
                        o.Window.UpdateAutoName(title);
                        if (o.Window == ActiveWindow)
                        {
                            UpdateWindowTitle();
                        }
                    }
                    MarkDirty();
                });
            }
        };
        pane.Exited += (sender, _) =>
        {
            if (IsHandleCreated && !IsDisposed)
            {
                BeginInvoke(() => HandlePaneExited(sender.Id));
            }
        };

        return pane;
    }

    private void CreateNewSession(string? name, bool showToast)
    {
        var (cols, rows) = GetFullContainerGridSize();
        var pane = SpawnPane(cols, rows);
        if (pane is null)
        {
            return;
        }

        var session = _mux.CreateSession(name, pane.Title, pane, pane.Id);
        OnActiveWindowChanged();
        if (showToast)
        {
            ShowToast($"New session [{session.Name}]");
        }
    }

    private void OpenNewWindow()
    {
        if (ActiveSession is null)
        {
            CreateNewSession("main", showToast: false);
            return;
        }

        var (cols, rows) = GetFullContainerGridSize();
        var pane = SpawnPane(cols, rows);
        if (pane is null)
        {
            return;
        }

        ActiveSession.AddWindow(pane.Title, pane, pane.Id);
        OnActiveWindowChanged();
    }

    private void SplitActivePane(SplitDirection direction)
    {
        var win = ActiveWindow;
        if (win is null || _renderer is null)
        {
            return;
        }

        var (cols, rows) = GetFullContainerGridSize();
        var activeLayout = _currentLayouts.FirstOrDefault(l => l.IsActive);
        if (activeLayout.Id != Guid.Empty)
        {
            var halfBounds = direction == SplitDirection.Vertical
                ? activeLayout.Bounds with { Width = activeLayout.Bounds.Width * 0.5f }
                : activeLayout.Bounds with { Height = activeLayout.Bounds.Height * 0.5f };
            (cols, rows) = _renderer.CalculatePaneGridSize(halfBounds, _config);
        }

        var newPane = SpawnPane(cols, rows);
        if (newPane is null)
        {
            return;
        }

        win.Panes.SplitActive(direction, newPane, initialRatio: 0.5f, newPaneId: newPane.Id);
        RelayoutActiveWindow();
        UpdateWindowTitle();
        _cursorBlinkOn = true;
        MarkDirty();
    }

    private void CloseActivePane()
    {
        var session = ActiveSession;
        var win = ActiveWindow;
        if (session is null || win is null)
        {
            return;
        }

        ClosePaneInWindow(session, win, win.Panes.ActivePaneId);
    }

    private void HandlePaneExited(Guid paneId)
    {
        var owner = _mux.FindPaneOwner(paneId);
        if (owner is { } o)
        {
            ClosePaneInWindow(o.Session, o.Window, paneId);
        }
    }

    private void ClosePaneInWindow(MuxSession<TerminalPane> session, MuxWindow<TerminalPane> win, Guid paneId)
    {
        bool kept = win.Panes.ClosePane(paneId, out var closedPane);
        closedPane?.Dispose();

        if (!kept)
        {
            int winIdx = session.Windows.IndexOf(win);
            if (winIdx >= 0)
            {
                session.RemoveWindowAt(winIdx);
            }

            if (session.Windows.Count == 0)
            {
                _mux.RemoveSession(session);
            }

            if (_mux.Sessions.Count == 0)
            {
                Close();
                return;
            }
        }

        if (win == ActiveWindow || _mux.ActiveWindow is not null)
        {
            OnActiveWindowChanged();
        }
        else
        {
            MarkDirty();
        }
    }

    private void CloseWindowAt(int index)
    {
        var session = ActiveSession;
        if (session is null)
        {
            return;
        }

        var removed = session.RemoveWindowAt(index);
        if (removed is null)
        {
            return;
        }

        foreach (var pane in removed.Panes.GetAllPanes())
        {
            pane.Dispose();
        }

        if (session.Windows.Count == 0)
        {
            _mux.RemoveSession(session);
        }

        if (_mux.Sessions.Count == 0)
        {
            Close();
            return;
        }

        OnActiveWindowChanged();
    }

    private void SwitchWindow(int index)
    {
        if (ActiveSession is not null && ActiveSession.SwitchWindow(index))
        {
            OnActiveWindowChanged();
        }
    }

    private void FocusPaneDirection(FocusDirection direction)
    {
        var win = ActiveWindow;
        if (win is null || _renderer is null)
        {
            return;
        }

        var container = _renderer.GetPaneContainerRect(ClientSize.Width, ClientSize.Height);
        if (win.Panes.FocusInDirection(direction, container, GpuTerminalRenderer.PaneGap))
        {
            RefreshLayoutCache();
            UpdateWindowTitle();
            _cursorBlinkOn = true;
            MarkDirty();
        }
    }

    private void ResizeActivePane(FocusDirection direction)
    {
        var win = ActiveWindow;
        if (win is null)
        {
            return;
        }

        if (win.Panes.ResizeActive(direction, 0.05f))
        {
            RelayoutActiveWindow();
            MarkDirty();
        }
    }

    private void RenameActiveWindow()
    {
        var win = ActiveWindow;
        if (win is null)
        {
            return;
        }

        string? result = PromptForName("Rename Window", win.Name);
        if (!string.IsNullOrWhiteSpace(result))
        {
            win.Rename(result);
            UpdateWindowTitle();
            MarkDirty();
        }
    }

    private void RenameActiveSession()
    {
        var session = ActiveSession;
        if (session is null)
        {
            return;
        }

        string? result = PromptForName("Rename Session", session.Name);
        if (!string.IsNullOrWhiteSpace(result))
        {
            session.Rename(result);
            UpdateWindowTitle();
            ShowToast($"Session [{session.Name}]");
        }
    }

    private string? PromptForName(string title, string currentValue)
    {
        var bg = Color.FromArgb(_config.Background.R, _config.Background.G, _config.Background.B);
        var fg = Color.FromArgb(_config.Foreground.R, _config.Foreground.G, _config.Foreground.B);
        var accent = Color.FromArgb(_config.ActiveBorderColor.R, _config.ActiveBorderColor.G, _config.ActiveBorderColor.B);

        using var dialog = new Form
        {
            Text = title,
            Width = 340,
            Height = 140,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = bg,
            ForeColor = fg,
        };

        var box = new TextBox
        {
            Text = currentValue,
            Left = 16,
            Top = 18,
            Width = 290,
            BackColor = ControlPaint.Light(bg, 0.1f),
            ForeColor = fg,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 10f),
        };
        box.SelectAll();

        var ok = new Button
        {
            Text = "OK",
            DialogResult = DialogResult.OK,
            Left = 150,
            Top = 58,
            Width = 74,
            FlatStyle = FlatStyle.Flat,
            BackColor = accent,
            ForeColor = bg,
        };
        ok.FlatAppearance.BorderSize = 0;

        var cancel = new Button
        {
            Text = "Cancel",
            DialogResult = DialogResult.Cancel,
            Left = 232,
            Top = 58,
            Width = 74,
            FlatStyle = FlatStyle.Flat,
            BackColor = ControlPaint.Light(bg, 0.15f),
            ForeColor = fg,
        };
        cancel.FlatAppearance.BorderSize = 0;

        dialog.Controls.Add(box);
        dialog.Controls.Add(ok);
        dialog.Controls.Add(cancel);
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;

        return dialog.ShowDialog(this) == DialogResult.OK ? box.Text.Trim() : null;
    }

    private void OnActiveWindowChanged()
    {
        RelayoutActiveWindow();
        UpdateWindowTitle();
        _cursorBlinkOn = true;
        MarkDirty();
    }

    private void RelayoutActiveWindow()
    {
        RefreshLayoutCache();
        if (_renderer is null)
        {
            return;
        }

        foreach (var layout in _currentLayouts)
        {
            var (cols, rows) = _renderer.CalculatePaneGridSize(layout.Bounds, _config);
            layout.Pane.Resize(cols, rows);
        }
    }

    private void RefreshLayoutCache()
    {
        if (_renderer is null || ActiveWindow is null)
        {
            _currentLayouts = [];
            return;
        }

        var container = _renderer.GetPaneContainerRect(ClientSize.Width, ClientSize.Height);
        var (panes, _) = ActiveWindow.Panes.ComputeLayout(container, GpuTerminalRenderer.PaneGap);
        _currentLayouts = panes;
    }

    private (int Columns, int Rows) GetFullContainerGridSize()
    {
        if (_renderer is null)
        {
            return (120, 30);
        }

        var container = _renderer.GetPaneContainerRect(ClientSize.Width, ClientSize.Height);
        return _renderer.CalculatePaneGridSize(container, _config);
    }

    private void UpdateWindowTitle()
    {
        var session = ActiveSession;
        var win = ActiveWindow;
        if (session is null || win is null)
        {
            Text = "yTerm";
            return;
        }

        string zoom = win.Panes.IsZoomed && win.Panes.PaneCount > 1 ? " [Z]" : string.Empty;
        Text = $"yTerm [{session.Name}] — {win.Name}{zoom}";
    }

    private void CopySelectionToClipboard()
    {
        var pane = ActivePane;
        if (pane is null)
        {
            return;
        }

        string selected;
        lock (pane.Session.SyncRoot)
        {
            selected = pane.Session.Buffer.GetSelectedText();
        }

        if (!string.IsNullOrEmpty(selected))
        {
            try
            {
                Clipboard.SetText(selected);
                ShowToast("Copied selection");
            }
            catch
            {
                // Ignore transient clipboard lock errors.
            }
        }
    }

    private void PasteFromClipboard()
    {
        var pane = ActivePane;
        if (pane is null)
        {
            return;
        }

        try
        {
            if (Clipboard.ContainsText())
            {
                string text = Clipboard.GetText();
                if (!string.IsNullOrEmpty(text))
                {
                    ResetViewportAndBlink(pane);
                    byte[] payload = VtInputEncoder.EncodePaste(text, pane.Session.BracketedPasteMode);
                    pane.SendBytes(payload);
                }
            }
        }
        catch
        {
            // Ignore transient clipboard lock errors.
        }
    }

    private void AdjustFontSize(float delta) => SetFontSize(_currentFontSize + delta);

    private void SetFontSize(float size)
    {
        _currentFontSize = Math.Clamp(size, 6f, 72f);
        _renderer?.RebuildFonts(_config, _currentFontSize);
        RelayoutActiveWindow();
        ShowToast($"Font {_currentFontSize:0.#}pt");
    }

    private void ReloadConfig(string toastText)
    {
        if (!File.Exists(_configPath))
        {
            ShowToast("Config file not found");
            return;
        }

        try
        {
            _config = KittyConfigParser.LoadFromFile(_configPath);
            _currentFontSize = _config.FontSize;
            Opacity = _config.BackgroundOpacity;

            _blinkTimer.Interval = ComputeBlinkIntervalMs(_config.CursorBlinkInterval);
            NoteUserActivity();

            foreach (var pane in _mux.GetAllPanes())
            {
                pane.Session.UpdateScrollbackLimit(_config.ScrollbackLines);
            }

            _renderer?.RebuildFonts(_config, _currentFontSize);
            RelayoutActiveWindow();
            UpdateWatchedConfigFiles();
            ShowToast(toastText);
        }
        catch
        {
            ShowToast("Config reload failed");
        }
    }

    private void UpdateWatchedConfigFiles()
    {
        var files = new List<string>(_config.LoadedFiles);
        if (File.Exists(_configPath) && !files.Contains(_configPath, StringComparer.OrdinalIgnoreCase))
        {
            files.Add(_configPath);
        }

        if (files.Count > 0)
        {
            _configWatcher.WatchFiles(files);
        }
    }

    private void ResetViewportAndBlink(TerminalPane pane)
    {
        lock (pane.Session.SyncRoot)
        {
            pane.Session.Buffer.ResetViewport();
            pane.Session.Buffer.Selection = null;
        }
        NoteUserActivity();
        MarkDirty();
    }

    private void ShowToast(string message)
    {
        _toastMessage = message;
        _toastExpiresAt = DateTime.UtcNow.AddSeconds(1.8);
        // Toasts usually accompany scene changes (font size, config reload, zoom...): full redraw.
        // Only the toast *expiry* is handled as a cheap overlay-only frame.
        MarkDirty();
    }

    /// <summary>Marks the cached scene stale and schedules a frame. Safe to call from any thread.</summary>
    private void MarkDirty()
    {
        _sceneDirty = true;
        ScheduleRender();
    }

    /// <summary>Only overlays (cursor blink / toast) changed. UI thread only.</summary>
    private void MarkOverlayDirty()
    {
        _overlayDirty = true;
        ScheduleRender();
    }

    /// <summary>
    /// Ensures the render timer is running. Coalesces concurrent requests (e.g. a burst of PTY output
    /// chunks) into a single BeginInvoke; frames are then capped at one per timer tick.
    /// </summary>
    private void ScheduleRender()
    {
        if (Interlocked.Exchange(ref _renderScheduled, 1) == 1)
        {
            return;
        }

        if (!IsHandleCreated || IsDisposed)
        {
            Volatile.Write(ref _renderScheduled, 0);
            return;
        }

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(StartRenderTimer);
            }
            catch (InvalidOperationException)
            {
                // Window handle is being destroyed.
                Volatile.Write(ref _renderScheduled, 0);
            }
        }
        else
        {
            StartRenderTimer();
        }
    }

    private void StartRenderTimer()
    {
        if (IsDisposed)
        {
            return;
        }

        _idleRenderTicks = 0;
        if (!_renderTimer.Enabled)
        {
            _renderTimer.Interval = ActiveFrameIntervalMs;
            _renderTimer.Start();
        }
    }

    private void StopRenderTimer()
    {
        _renderTimer.Stop();
        Volatile.Write(ref _renderScheduled, 0);

        // Close the race with a PTY thread that marked dirty while we were deciding to stop.
        if ((_sceneDirty || _overlayDirty) && WindowState != FormWindowState.Minimized)
        {
            ScheduleRender();
        }
    }

    private void OnRenderTick()
    {
        if (_toastMessage is not null && DateTime.UtcNow >= _toastExpiresAt)
        {
            _toastMessage = null;
            _overlayDirty = true;
        }

        if (WindowState == FormWindowState.Minimized)
        {
            // Keep dirty flags; OnResize (restore) / WM_PAINT will schedule a fresh frame.
            StopRenderTimer();
            return;
        }

        bool scene = _sceneDirty;
        if (scene || _overlayDirty)
        {
            _sceneDirty = false;
            _overlayDirty = false;
            _idleRenderTicks = 0;

            if (RenderFrame(scene))
            {
                _renderTimer.Interval = ActiveFrameIntervalMs;
            }
            else
            {
                // Occluded / device lost: keep the frame pending and poll slowly instead of spinning.
                if (scene)
                {
                    _sceneDirty = true;
                }
                _overlayDirty = true;
                _renderTimer.Interval = OccludedFrameIntervalMs;
            }
            return;
        }

        if (_toastMessage is not null)
        {
            return; // keep ticking (CPU only, no GPU work) until the toast expires
        }

        if (++_idleRenderTicks >= IdleTicksBeforeStop)
        {
            StopRenderTimer();
        }
    }

    private bool ShouldBlink()
        => _config.CursorBlinkInterval > 0f
           && _windowActive
           && WindowState != FormWindowState.Minimized
           && (_config.CursorStopBlinkingAfter <= 0f
               || (DateTime.UtcNow - _lastUserActivityUtc).TotalSeconds < _config.CursorStopBlinkingAfter);

    /// <summary>Starts/stops the blink timer; when blinking stops the cursor is left solid.</summary>
    private void UpdateBlinkTimer()
    {
        if (ShouldBlink())
        {
            if (!_blinkTimer.Enabled)
            {
                _blinkTimer.Start();
            }
            return;
        }

        _blinkTimer.Stop();
        if (!_cursorBlinkOn)
        {
            _cursorBlinkOn = true;
            MarkOverlayDirty();
        }
    }

    /// <summary>Keyboard/mouse/focus activity: show the cursor solid and restart the blink phase.</summary>
    private void NoteUserActivity()
    {
        _lastUserActivityUtc = DateTime.UtcNow;
        if (!_cursorBlinkOn)
        {
            _cursorBlinkOn = true;
            MarkOverlayDirty();
        }

        _blinkTimer.Stop();
        UpdateBlinkTimer();
    }

    private void OnBlinkTick()
    {
        if (!ShouldBlink())
        {
            UpdateBlinkTimer();
            return;
        }

        _cursorBlinkOn = !_cursorBlinkOn;

        // Hidden cursor (e.g. TUI apps) or scrolled-back viewport: the frame would be identical.
        if (GpuTerminalRenderer.IsActiveCursorDrawable(_currentLayouts))
        {
            MarkOverlayDirty();
        }
    }

    private bool RenderFrame(bool sceneDirty)
    {
        var session = ActiveSession;
        if (_renderer is null || session is null)
        {
            return true;
        }

        return _renderer.Render(
            session,
            _mux.ActiveSessionIndex,
            _mux.Sessions.Count,
            _currentLayouts,
            _config,
            _cursorBlinkOn,
            _prefixActive,
            _toastMessage,
            sceneDirty);
    }

    private static bool IsBareModifierKey(Keys key) => key is
        Keys.ControlKey or Keys.LControlKey or Keys.RControlKey or
        Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey or
        Keys.Menu or Keys.LMenu or Keys.RMenu or
        Keys.LWin or Keys.RWin;

    private static int ComputeBlinkIntervalMs(float seconds)
        => seconds <= 0f ? 500 : Math.Clamp((int)(seconds * 1000f), 100, 5000);

    private static KeyModifiers ToKeyModifiers(Keys mods)
    {
        var result = KeyModifiers.None;
        if (mods.HasFlag(Keys.Control)) result |= KeyModifiers.Ctrl;
        if (mods.HasFlag(Keys.Shift)) result |= KeyModifiers.Shift;
        if (mods.HasFlag(Keys.Alt)) result |= KeyModifiers.Alt;
        return result;
    }

    private static string KeysToConfigName(Keys key) => key switch
    {
        Keys.Oemplus => "equal",
        Keys.Add => "plus",
        Keys.OemMinus or Keys.Subtract => "minus",
        Keys.D0 => "0",
        Keys.D1 => "1",
        Keys.D2 => "2",
        Keys.D3 => "3",
        Keys.D4 => "4",
        Keys.D5 => "5",
        Keys.D6 => "6",
        Keys.D7 => "7",
        Keys.D8 => "8",
        Keys.D9 => "9",
        _ => key.ToString().ToLowerInvariant(),
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _renderTimer.Stop();
            _renderTimer.Dispose();
            _blinkTimer.Stop();
            _blinkTimer.Dispose();
            _configWatcher.Dispose();

            foreach (var pane in _mux.GetAllPanes())
            {
                pane.Dispose();
            }

            _renderer?.Dispose();
            _renderer = null;
        }

        base.Dispose(disposing);
    }
}

using System.Numerics;
using System.Text;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;
using YTerm.App.Tabs;
using YTerm.Core.Buffer;
using YTerm.Core.Color;
using YTerm.Core.Config;
using YTerm.Core.Multiplexer;
using D2DFactoryType = Vortice.Direct2D1.FactoryType;
using DWriteFactoryType = Vortice.DirectWrite.FactoryType;
using DWriteFontStyle = Vortice.DirectWrite.FontStyle;
using TermSelectionRange = YTerm.Core.Buffer.SelectionRange;

namespace YTerm.App.Rendering;

public readonly record struct TabHitResult(
    int WindowIndex,
    bool IsNewWindowButton,
    bool IsCloseButton,
    bool IsSessionBadge);

/// <summary>
/// Hardware-accelerated Direct2D + DirectWrite GPU renderer for yTerm.
/// Draws the tmux-style status/tab bar, BSP split panes with per-pane axis-aligned clipping,
/// active/inactive borders, terminal cell grids (TrueColor/256/16), selection highlights,
/// cursor shapes, scrollback indicators, and reload toasts.
/// </summary>
public sealed class GpuTerminalRenderer : IDisposable
{
    public const float StatusBarHeight = 30f;
    public const float PaneGap = 2f;

    private readonly nint _hwnd;
    private readonly ID2D1Factory _d2dFactory;
    private readonly IDWriteFactory _dwriteFactory;

    private ID2D1HwndRenderTarget? _renderTarget;

    // Cached offscreen scene (everything except blinking cursor + toast overlays).
    private ID2D1BitmapRenderTarget? _sceneTarget;
    private ID2D1Bitmap? _sceneBitmap;
    private bool _sceneValid;
    private readonly Dictionary<uint, ID2D1SolidColorBrush> _brushCache = new();

    private IDWriteTextFormat? _regularFont;
    private IDWriteTextFormat? _boldFont;
    private IDWriteTextFormat? _italicFont;
    private IDWriteTextFormat? _boldItalicFont;
    private IDWriteTextFormat? _uiFont;
    private IDWriteTextFormat? _uiBoldFont;

    private readonly List<Rect> _tabRects = [];
    private readonly List<Rect> _closeRects = [];
    private Rect _newTabRect;
    private Rect _sessionBadgeRect;

    private int _pixelWidth = 1;
    private int _pixelHeight = 1;
    private float _dpiScale = 1f;
    private bool _disposed;

    public float CellWidth { get; private set; } = 9f;
    public float CellHeight { get; private set; } = 18f;

    public GpuTerminalRenderer(nint hwnd, TerminalConfig config, float fontSizeOverride, float dpiScale)
    {
        _hwnd = hwnd;
        _dpiScale = Math.Max(1f, dpiScale);
        _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory>(D2DFactoryType.SingleThreaded);
        _dwriteFactory = DWrite.DWriteCreateFactory<IDWriteFactory>(DWriteFactoryType.Shared);

        RebuildFonts(config, fontSizeOverride);
        CreateRenderTarget(800, 600);
    }

    public void UpdateDpi(float dpiScale)
    {
        _dpiScale = Math.Max(1f, dpiScale);
        if (_renderTarget is not null)
        {
            float dpi = 96f * _dpiScale;
            _renderTarget.SetDpi(dpi, dpi);
        }
        DisposeScene();
    }

    public void Resize(int pixelWidth, int pixelHeight)
    {
        _pixelWidth = Math.Max(1, pixelWidth);
        _pixelHeight = Math.Max(1, pixelHeight);
        DisposeScene();

        if (_renderTarget is not null)
        {
            try
            {
                _renderTarget.Resize(new SizeI(_pixelWidth, _pixelHeight));
            }
            catch
            {
                RecreateRenderTarget();
            }
        }
        else
        {
            CreateRenderTarget(_pixelWidth, _pixelHeight);
        }
    }

    public void RebuildFonts(TerminalConfig config, float fontSizePoints)
    {
        DisposeFonts();

        float fontSizeDip = Math.Clamp(fontSizePoints, 6f, 72f) * (96f / 72f);
        string family = string.IsNullOrWhiteSpace(config.FontFamily) ? "Cascadia Mono" : config.FontFamily;

        _regularFont = CreateFont(family, FontWeight.Regular, DWriteFontStyle.Normal, fontSizeDip);
        _boldFont = CreateFont(family, FontWeight.Bold, DWriteFontStyle.Normal, fontSizeDip);
        _italicFont = CreateFont(family, FontWeight.Regular, DWriteFontStyle.Italic, fontSizeDip);
        _boldItalicFont = CreateFont(family, FontWeight.Bold, DWriteFontStyle.Italic, fontSizeDip);
        _uiFont = CreateFont("Segoe UI", FontWeight.SemiBold, DWriteFontStyle.Normal, 11.5f);
        _uiBoldFont = CreateFont("Segoe UI", FontWeight.Bold, DWriteFontStyle.Normal, 11f);

        using var layout = _dwriteFactory.CreateTextLayout("MMMMMMMMMM", _regularFont, 1000f, 200f);
        var metrics = layout.Metrics;
        CellWidth = MathF.Max(4f, metrics.WidthIncludingTrailingWhitespace / 10f);
        CellHeight = MathF.Max(8f, MathF.Ceiling(metrics.Height * config.LineHeight));
    }

    private IDWriteTextFormat CreateFont(string family, FontWeight weight, DWriteFontStyle style, float sizeDip)
    {
        var fmt = _dwriteFactory.CreateTextFormat(family, null, weight, style, FontStretch.Normal, sizeDip, "en-us");
        fmt.WordWrapping = WordWrapping.NoWrap;
        return fmt;
    }

    public LayoutRect GetPaneContainerRect(int pixelWidth, int pixelHeight)
    {
        float dipW = MathF.Max(1f, pixelWidth / _dpiScale);
        float dipH = MathF.Max(1f, (pixelHeight / _dpiScale) - StatusBarHeight);
        return new LayoutRect(0f, StatusBarHeight, dipW, dipH);
    }

    public (int Columns, int Rows) CalculatePaneGridSize(LayoutRect paneBounds, TerminalConfig config)
    {
        float pad = config.WindowPaddingWidth;
        float usableW = MathF.Max(CellWidth * 2, paneBounds.Width - (pad * 2));
        float usableH = MathF.Max(CellHeight, paneBounds.Height - (pad * 2));

        int cols = Math.Max(2, (int)MathF.Floor(usableW / CellWidth));
        int rows = Math.Max(1, (int)MathF.Floor(usableH / CellHeight));
        return (cols, rows);
    }

    public PaneLayout<TerminalPane>? HitTestPane(
        int pixelX,
        int pixelY,
        IReadOnlyList<PaneLayout<TerminalPane>> layouts)
    {
        float dipX = pixelX / _dpiScale;
        float dipY = pixelY / _dpiScale;

        for (int i = 0; i < layouts.Count; i++)
        {
            if (layouts[i].Bounds.Contains(dipX, dipY))
            {
                return layouts[i];
            }
        }

        return null;
    }

    public bool TryPixelToPaneCell(
        int pixelX,
        int pixelY,
        LayoutRect paneBounds,
        TerminalConfig config,
        int maxCols,
        int maxRows,
        out int col,
        out int row)
    {
        float dipX = pixelX / _dpiScale;
        float dipY = pixelY / _dpiScale;
        float pad = config.WindowPaddingWidth;

        if (!paneBounds.Contains(dipX, dipY))
        {
            col = 0;
            row = 0;
            return false;
        }

        col = Math.Clamp((int)MathF.Floor((dipX - paneBounds.X - pad) / CellWidth), 0, Math.Max(0, maxCols - 1));
        row = Math.Clamp((int)MathF.Floor((dipY - paneBounds.Y - pad) / CellHeight), 0, Math.Max(0, maxRows - 1));
        return true;
    }

    public TabHitResult? HitTestStatusBar(int pixelX, int pixelY)
    {
        float dipX = pixelX / _dpiScale;
        float dipY = pixelY / _dpiScale;

        if (dipY > StatusBarHeight)
        {
            return null;
        }

        if (_sessionBadgeRect.Contains(dipX, dipY))
        {
            return new TabHitResult(-1, IsNewWindowButton: false, IsCloseButton: false, IsSessionBadge: true);
        }

        if (_newTabRect.Contains(dipX, dipY))
        {
            return new TabHitResult(-1, IsNewWindowButton: true, IsCloseButton: false, IsSessionBadge: false);
        }

        for (int i = 0; i < _tabRects.Count; i++)
        {
            if (i < _closeRects.Count && _closeRects[i].Contains(dipX, dipY))
            {
                return new TabHitResult(i, IsNewWindowButton: false, IsCloseButton: true, IsSessionBadge: false);
            }
            if (_tabRects[i].Contains(dipX, dipY))
            {
                return new TabHitResult(i, IsNewWindowButton: false, IsCloseButton: false, IsSessionBadge: false);
            }
        }

        return null;
    }

    /// <summary>
    /// Presents a frame. The expensive part (status bar, every pane grid, borders, inactive cursors)
    /// is rendered into a cached offscreen "scene" bitmap only when <paramref name="sceneDirty"/> is set
    /// (or the cache was lost). Cheap overlays (blinking active cursor, toast) are composited on top of
    /// the cached bitmap every frame, so a cursor blink costs one bitmap blit + one rectangle instead of
    /// re-laying-out and re-rasterizing every glyph on screen.
    /// </summary>
    /// <returns>
    /// <c>true</c> if the frame was presented (or there was nothing to draw); <c>false</c> if presentation
    /// was skipped (window occluded / device lost) and the caller should keep the frame pending.
    /// </returns>
    public bool Render(
        MuxSession<TerminalPane> session,
        int sessionIndex,
        int sessionCount,
        IReadOnlyList<PaneLayout<TerminalPane>> layouts,
        TerminalConfig config,
        bool cursorBlinkVisible,
        bool prefixActive,
        string? toastMessage,
        bool sceneDirty = true)
    {
        if (_disposed || session.ActiveWindow is null)
        {
            return true;
        }

        if (_renderTarget is null)
        {
            CreateRenderTarget(_pixelWidth, _pixelHeight);
            if (_renderTarget is null)
            {
                return false;
            }
        }

        var rt = _renderTarget;

        // Fully covered or minimized: presenting would be pure wasted GPU work.
        if ((rt.CheckWindowState() & WindowState.Occluded) != 0)
        {
            return false;
        }

        float dipW = _pixelWidth / _dpiScale;

        if (!EnsureSceneTarget(rt))
        {
            // Offscreen cache unavailable: fall back to drawing everything straight to the window.
            rt.BeginDraw();
            DrawScene(rt, session, sessionIndex, sessionCount, layouts, config, prefixActive, dipW);
            DrawOverlays(rt, layouts, config, cursorBlinkVisible, toastMessage, dipW);
            return FinishWindowDraw(rt);
        }

        if (sceneDirty || !_sceneValid)
        {
            var scene = _sceneTarget!;
            scene.BeginDraw();
            DrawScene(scene, session, sessionIndex, sessionCount, layouts, config, prefixActive, dipW);
            var sceneResult = scene.EndDraw();
            if (sceneResult.Failure)
            {
                _sceneValid = false;
                if (sceneResult == ResultCode.RecreateTarget)
                {
                    RecreateRenderTarget();
                }
                return false;
            }
            _sceneValid = true;
        }

        rt.BeginDraw();
        rt.DrawBitmap(_sceneBitmap!, 1f, BitmapInterpolationMode.NearestNeighbor);
        DrawOverlays(rt, layouts, config, cursorBlinkVisible, toastMessage, dipW);
        return FinishWindowDraw(rt);
    }

    private bool FinishWindowDraw(ID2D1HwndRenderTarget rt)
    {
        var result = rt.EndDraw();
        if (result == ResultCode.RecreateTarget)
        {
            RecreateRenderTarget();
            return false;
        }
        return true;
    }

    private bool EnsureSceneTarget(ID2D1HwndRenderTarget rt)
    {
        if (_sceneTarget is not null && _sceneBitmap is not null)
        {
            return true;
        }

        DisposeScene();
        try
        {
            // Same DIP size / DPI as the window target, opaque format so ClearType keeps working.
            _sceneTarget = rt.CreateCompatibleRenderTarget(
                null,
                null,
                new PixelFormat(Vortice.DXGI.Format.B8G8R8A8_UNorm, AlphaMode.Ignore),
                CompatibleRenderTargetOptions.None);
            _sceneTarget.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Cleartype;
            _sceneBitmap = _sceneTarget.Bitmap;
            _sceneValid = false;
            return true;
        }
        catch
        {
            DisposeScene();
            return false;
        }
    }

    private void DisposeScene()
    {
        _sceneBitmap?.Dispose();
        _sceneBitmap = null;
        _sceneTarget?.Dispose();
        _sceneTarget = null;
        _sceneValid = false;
    }

    private void DrawOverlays(
        ID2D1RenderTarget rt,
        IReadOnlyList<PaneLayout<TerminalPane>> layouts,
        TerminalConfig config,
        bool cursorBlinkVisible,
        string? toastMessage,
        float dipW)
    {
        if (cursorBlinkVisible)
        {
            for (int i = 0; i < layouts.Count; i++)
            {
                var layout = layouts[i];
                if (!layout.IsActive)
                {
                    continue;
                }

                var b = layout.Bounds;
                rt.PushAxisAlignedClip(new Rect(b.X, b.Y, b.Width, b.Height), AntialiasMode.Aliased);
                lock (layout.Pane.Session.SyncRoot)
                {
                    var buffer = layout.Pane.Session.Buffer;
                    if (buffer.CursorVisible && buffer.ViewportOffset == 0)
                    {
                        float pad = config.WindowPaddingWidth;
                        DrawCursor(rt, buffer, config, b.X + pad, b.Y + pad);
                    }
                }
                rt.PopAxisAlignedClip();
            }
        }

        if (!string.IsNullOrEmpty(toastMessage))
        {
            DrawToast(rt, toastMessage, config, dipW);
        }
    }

    /// <summary>
    /// True when the active pane currently shows a cursor that a blink phase change would affect.
    /// Lets the window skip presenting blink frames that would be pixel-identical.
    /// </summary>
    public static bool IsActiveCursorDrawable(IReadOnlyList<PaneLayout<TerminalPane>> layouts)
    {
        for (int i = 0; i < layouts.Count; i++)
        {
            if (!layouts[i].IsActive)
            {
                continue;
            }

            var session = layouts[i].Pane.Session;
            lock (session.SyncRoot)
            {
                return session.Buffer.CursorVisible && session.Buffer.ViewportOffset == 0;
            }
        }
        return false;
    }

    private void DrawScene(
        ID2D1RenderTarget rt,
        MuxSession<TerminalPane> session,
        int sessionIndex,
        int sessionCount,
        IReadOnlyList<PaneLayout<TerminalPane>> layouts,
        TerminalConfig config,
        bool prefixActive,
        float dipW)
    {
        rt.Clear(ToColor4(config.Background));

        DrawStatusBar(rt, session, sessionIndex, sessionCount, config, prefixActive, dipW);

        // Draw each pane with strict GPU axis-aligned clipping so content never overflows borders.
        bool showBorders = layouts.Count > 1;
        for (int i = 0; i < layouts.Count; i++)
        {
            var layout = layouts[i];
            var b = layout.Bounds;
            var clipRect = new Rect(b.X, b.Y, b.Width, b.Height);

            rt.PushAxisAlignedClip(clipRect, AntialiasMode.Aliased);
            lock (layout.Pane.Session.SyncRoot)
            {
                DrawTerminalGrid(
                    rt,
                    layout.Pane.Session.Buffer,
                    b,
                    config,
                    isActivePane: layout.IsActive);
            }
            rt.PopAxisAlignedClip();

            if (showBorders)
            {
                var borderColor = layout.IsActive ? config.ActiveBorderColor : config.InactiveBorderColor;
                float stroke = layout.IsActive ? 1.5f : 1f;
                var borderRect = new Rect(b.X + 0.5f, b.Y + 0.5f, MathF.Max(0f, b.Width - 1f), MathF.Max(0f, b.Height - 1f));
                rt.DrawRectangle(borderRect, GetBrush(rt, borderColor), stroke);
            }
        }

        // Subtle accent top frame when zoomed so the user immediately knows other panes are hidden.
        if (session.ActiveWindow is { } activeWindow && activeWindow.Panes.IsZoomed && activeWindow.Panes.PaneCount > 1)
        {
            rt.DrawLine(
                new Vector2(0, StatusBarHeight + 1f),
                new Vector2(dipW, StatusBarHeight + 1f),
                GetBrush(rt, config.Palette[3]),
                2f);
        }
    }

    private void DrawStatusBar(
        ID2D1RenderTarget rt,
        MuxSession<TerminalPane> session,
        int sessionIndex,
        int sessionCount,
        TerminalConfig config,
        bool prefixActive,
        float dipW)
    {
        _tabRects.Clear();
        _closeRects.Clear();

        var barBg = ShiftColor(config.Background, -12);
        var activeBg = config.Background;
        var inactiveBg = ShiftColor(config.Background, -5);
        var borderCol = ShiftColor(config.Background, 24);
        var accentCol = prefixActive ? config.Palette[3] : config.ActiveBorderColor; // Yellow when PREFIX active

        rt.FillRectangle(new Rect(0, 0, dipW, StatusBarHeight), GetBrush(rt, barBg));
        rt.DrawLine(
            new Vector2(0, StatusBarHeight - 0.5f),
            new Vector2(dipW, StatusBarHeight - 0.5f),
            GetBrush(rt, borderCol),
            1f);

        float x = 6f;

        // 1. Session badge: [main]
        string sessionLabel = $"[{session.Name}]";
        float badgeW = MathF.Max(58f, sessionLabel.Length * 7.2f + 16f);
        _sessionBadgeRect = new Rect(x, 4f, badgeW, StatusBarHeight - 8f);
        rt.FillRectangle(_sessionBadgeRect, GetBrush(rt, accentCol));
        if (_uiBoldFont is not null)
        {
            rt.DrawText(
                sessionLabel,
                _uiBoldFont,
                new Rect(_sessionBadgeRect.X + 8f, _sessionBadgeRect.Y + 3f, badgeW - 12f, 18f),
                GetBrush(rt, config.Background));
        }
        x += badgeW + 6f;

        // 2. Reserve right-side status area
        var activeWin = session.ActiveWindow;
        int paneCount = activeWin?.Panes.PaneCount ?? 1;
        int paneIdx = activeWin?.Panes.GetActivePaneIndex() ?? 1;
        bool isZoomed = activeWin?.Panes.IsZoomed == true && paneCount > 1;

        var rightParts = new List<(string Text, RgbColor Bg, RgbColor Fg)>();
        if (prefixActive)
        {
            rightParts.Add(("PREFIX", config.Palette[3], config.Background));
        }
        if (isZoomed)
        {
            rightParts.Add(("[Z]", config.Palette[5], config.Background));
        }
        if (paneCount > 1)
        {
            rightParts.Add(($"pane {paneIdx}/{paneCount}", ShiftColor(config.Background, 14), config.Foreground.Dimmed(0.85f)));
        }
        if (sessionCount > 1)
        {
            rightParts.Add(($"sess {sessionIndex + 1}/{sessionCount}", ShiftColor(config.Background, 14), config.Foreground.Dimmed(0.85f)));
        }

        float rightReserved = 8f;
        foreach (var part in rightParts)
        {
            rightReserved += MathF.Max(42f, part.Text.Length * 6.8f + 16f) + 4f;
        }

        // 3. Numbered tmux-style windows: 0:pwsh 1:bash
        float availableForTabs = MathF.Max(120f, dipW - x - rightReserved - 32f);
        float maxTabWidth = MathF.Min(190f, MathF.Max(90f, availableForTabs / Math.Max(1, session.Windows.Count)));

        for (int i = 0; i < session.Windows.Count; i++)
        {
            var win = session.Windows[i];
            bool isActive = i == session.ActiveWindowIndex;
            var rect = new Rect(x, 3f, maxTabWidth - 4f, StatusBarHeight - 3f);
            _tabRects.Add(rect);

            rt.FillRectangle(rect, GetBrush(rt, isActive ? activeBg : inactiveBg));
            if (isActive)
            {
                rt.FillRectangle(new Rect(rect.X, rect.Y, rect.Width, 2f), GetBrush(rt, config.ActiveBorderColor));
            }

            string suffix = win.Panes.IsZoomed && win.Panes.PaneCount > 1 ? " [Z]" : string.Empty;
            string label = $"{i}:{win.Name}{suffix}";
            int maxChars = Math.Max(6, (int)((rect.Width - 28f) / 6.5f));
            if (label.Length > maxChars)
            {
                label = label[..(maxChars - 1)] + "…";
            }

            var textColor = isActive ? config.Foreground : config.Foreground.Dimmed(0.62f);
            if (_uiFont is not null)
            {
                rt.DrawText(
                    label,
                    _uiFont,
                    new Rect(rect.X + 8f, rect.Y + 5f, rect.Width - 26f, rect.Height - 6f),
                    GetBrush(rt, textColor));
            }

            var closeRect = new Rect(rect.Right - 20f, rect.Y + 4f, 16f, 18f);
            _closeRects.Add(closeRect);
            if (_uiFont is not null)
            {
                rt.DrawText("×", _uiFont, new Rect(closeRect.X + 3f, closeRect.Y, 14f, 18f), GetBrush(rt, textColor.Dimmed(0.8f)));
            }

            x += maxTabWidth;
        }

        // 4. New window (+) button
        _newTabRect = new Rect(x + 2f, 4f, 24f, StatusBarHeight - 8f);
        rt.FillRectangle(_newTabRect, GetBrush(rt, ShiftColor(config.Background, 14)));
        if (_uiFont is not null)
        {
            rt.DrawText("+", _uiFont, new Rect(_newTabRect.X + 7f, _newTabRect.Y + 2f, 16f, 18f), GetBrush(rt, config.Foreground));
        }

        // 5. Right-side status pills
        float rx = dipW - 6f;
        for (int i = rightParts.Count - 1; i >= 0; i--)
        {
            var (text, bg, fg) = rightParts[i];
            float pillW = MathF.Max(42f, text.Length * 6.8f + 16f);
            rx -= pillW;
            var pillRect = new Rect(rx, 4f, pillW, StatusBarHeight - 8f);
            rt.FillRectangle(pillRect, GetBrush(rt, bg));
            if (_uiBoldFont is not null)
            {
                rt.DrawText(text, _uiBoldFont, new Rect(pillRect.X + 8f, pillRect.Y + 3f, pillW - 10f, 18f), GetBrush(rt, fg));
            }
            rx -= 4f;
        }
    }

    private void DrawTerminalGrid(
        ID2D1RenderTarget rt,
        TerminalBuffer buffer,
        LayoutRect paneBounds,
        TerminalConfig config,
        bool isActivePane)
    {
        float pad = config.WindowPaddingWidth;
        float originX = paneBounds.X + pad;
        float originY = paneBounds.Y + pad;

        ReadOnlySpan<RgbColor> palette = config.Palette;
        var selection = buffer.Selection;
        var runBuilder = new StringBuilder(buffer.Columns);

        for (int row = 0; row < buffer.Rows; row++)
        {
            var line = buffer.GetViewportLine(row);
            int absRow = buffer.ViewportRowToAbsoluteRow(row);
            float y = originY + (row * CellHeight);
            int cols = Math.Min(buffer.Columns, line.Length);

            // Pass 1: Background runs
            int col = 0;
            while (col < cols)
            {
                var bg = ResolveCellBackground(line[col], absRow, col, selection, config, palette);
                int runStart = col;
                col++;
                while (col < cols && ResolveCellBackground(line[col], absRow, col, selection, config, palette) == bg)
                {
                    col++;
                }

                if (bg != config.Background)
                {
                    var rect = new Rect(
                        originX + (runStart * CellWidth),
                        y,
                        (col - runStart) * CellWidth + 0.5f,
                        CellHeight + 0.5f);
                    rt.FillRectangle(rect, GetBrush(rt, bg));
                }
            }

            // Pass 2: Text runs + underline/strikethrough
            col = 0;
            while (col < cols)
            {
                var firstCell = line[col];
                var fg = ResolveCellForeground(firstCell, absRow, col, selection, config, palette);
                var styleFlags = firstCell.Attributes & (CellAttributes.Bold | CellAttributes.Italic | CellAttributes.Underline | CellAttributes.Strikethrough | CellAttributes.Hidden);
                int runStart = col;

                runBuilder.Clear();
                runBuilder.Append(IsHidden(styleFlags) ? ' ' : SanitizeChar(firstCell.Character));
                col++;

                while (col < cols)
                {
                    var next = line[col];
                    var nextFg = ResolveCellForeground(next, absRow, col, selection, config, palette);
                    var nextStyle = next.Attributes & (CellAttributes.Bold | CellAttributes.Italic | CellAttributes.Underline | CellAttributes.Strikethrough | CellAttributes.Hidden);
                    if (nextFg != fg || nextStyle != styleFlags)
                    {
                        break;
                    }

                    runBuilder.Append(IsHidden(nextStyle) ? ' ' : SanitizeChar(next.Character));
                    col++;
                }

                string text = runBuilder.ToString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    var font = SelectFont(styleFlags);
                    if (font is not null)
                    {
                        var textRect = new Rect(
                            originX + (runStart * CellWidth),
                            y,
                            (col - runStart) * CellWidth + CellWidth,
                            CellHeight + 2f);
                        rt.DrawText(text, font, textRect, GetBrush(rt, fg));
                    }
                }

                if (styleFlags.HasFlag(CellAttributes.Underline))
                {
                    float ulY = y + CellHeight - 2f;
                    rt.DrawLine(
                        new Vector2(originX + (runStart * CellWidth), ulY),
                        new Vector2(originX + (col * CellWidth), ulY),
                        GetBrush(rt, fg),
                        1f);
                }

                if (styleFlags.HasFlag(CellAttributes.Strikethrough))
                {
                    float stY = y + (CellHeight * 0.52f);
                    rt.DrawLine(
                        new Vector2(originX + (runStart * CellWidth), stY),
                        new Vector2(originX + (col * CellWidth), stY),
                        GetBrush(rt, fg),
                        1f);
                }
            }
        }

        // Pass 3: Cursor. The active pane's (blinking) cursor is drawn as a per-frame overlay in
        // DrawOverlays so blinking never invalidates the cached scene; inactive panes get a static
        // subtle hollow outline baked into the scene.
        if (buffer.CursorVisible && buffer.ViewportOffset == 0)
        {
            if (!isActivePane)
            {
                float cx = originX + (buffer.CursorCol * CellWidth);
                float cy = originY + (buffer.CursorRow * CellHeight);
                rt.DrawRectangle(
                    new Rect(cx + 0.5f, cy + 0.5f, CellWidth - 1f, CellHeight - 1f),
                    GetBrush(rt, config.Cursor.Dimmed(0.55f)),
                    1f);
            }
        }

        // Pass 4: Subtle scrollback indicator inside pane right edge
        if (!buffer.IsAlternateScreen && buffer.Scrollback.Count > 0 && buffer.ViewportOffset > 0)
        {
            float trackTop = paneBounds.Y + 4f;
            float trackHeight = MathF.Max(20f, paneBounds.Height - 8f);
            float total = buffer.Scrollback.Count + buffer.Rows;
            float thumbH = MathF.Max(24f, trackHeight * (buffer.Rows / total));
            float scrollRatio = 1f - (buffer.ViewportOffset / (float)buffer.Scrollback.Count);
            float thumbY = trackTop + (trackHeight - thumbH) * scrollRatio;
            var thumbColor = ShiftColor(config.Foreground, -40);
            rt.FillRectangle(new Rect(paneBounds.Right - 6f, thumbY, 4f, thumbH), GetBrush(rt, thumbColor));
        }
    }

    private void DrawCursor(
        ID2D1RenderTarget rt,
        TerminalBuffer buffer,
        TerminalConfig config,
        float originX,
        float originY)
    {
        float cx = originX + (buffer.CursorCol * CellWidth);
        float cy = originY + (buffer.CursorRow * CellHeight);
        var brush = GetBrush(rt, config.Cursor);

        switch (config.CursorShape)
        {
            case CursorShape.Block:
                rt.FillRectangle(new Rect(cx, cy, CellWidth, CellHeight), brush);
                var ch = SanitizeChar(buffer.GetScreenLine(buffer.CursorRow)[buffer.CursorCol].Character);
                if (ch != ' ' && _regularFont is not null)
                {
                    rt.DrawText(ch.ToString(), _regularFont, new Rect(cx, cy, CellWidth + 2f, CellHeight + 2f), GetBrush(rt, config.Background));
                }
                break;

            case CursorShape.Beam:
                rt.FillRectangle(new Rect(cx, cy + 1f, 2f, CellHeight - 2f), brush);
                break;

            case CursorShape.Underline:
                rt.FillRectangle(new Rect(cx, cy + CellHeight - 2.5f, CellWidth, 2.5f), brush);
                break;
        }
    }

    private void DrawToast(ID2D1RenderTarget rt, string message, TerminalConfig config, float dipW)
    {
        if (_uiFont is null)
        {
            return;
        }

        float w = MathF.Max(140f, message.Length * 7.5f + 24f);
        var rect = new Rect(dipW - w - 14f, StatusBarHeight + 10f, w, 28f);
        rt.FillRectangle(rect, GetBrush(rt, ShiftColor(config.Background, 22)));
        rt.DrawRectangle(rect, GetBrush(rt, config.ActiveBorderColor), 1f);
        rt.DrawText(message, _uiFont, new Rect(rect.X + 10f, rect.Y + 6f, rect.Width - 16f, 20f), GetBrush(rt, config.Foreground));
    }

    private static RgbColor ResolveCellBackground(
        in Cell cell,
        int absRow,
        int col,
        TermSelectionRange? selection,
        TerminalConfig config,
        ReadOnlySpan<RgbColor> palette)
    {
        if (selection is { IsEmpty: false } sel && sel.Contains(absRow, col))
        {
            return config.SelectionBackground;
        }

        if (cell.Attributes.HasFlag(CellAttributes.Inverse))
        {
            return cell.Foreground.Resolve(config.Foreground, palette);
        }

        return cell.Background.Resolve(config.Background, palette);
    }

    private static RgbColor ResolveCellForeground(
        in Cell cell,
        int absRow,
        int col,
        TermSelectionRange? selection,
        TerminalConfig config,
        ReadOnlySpan<RgbColor> palette)
    {
        if (selection is { IsEmpty: false } sel && sel.Contains(absRow, col))
        {
            return config.SelectionForeground;
        }

        RgbColor color = cell.Attributes.HasFlag(CellAttributes.Inverse)
            ? cell.Background.Resolve(config.Background, palette)
            : cell.Foreground.Resolve(config.Foreground, palette);

        if (cell.Attributes.HasFlag(CellAttributes.Dim))
        {
            color = color.Dimmed(0.65f);
        }

        return color;
    }

    private IDWriteTextFormat? SelectFont(CellAttributes attrs)
    {
        bool bold = attrs.HasFlag(CellAttributes.Bold);
        bool italic = attrs.HasFlag(CellAttributes.Italic);
        return (bold, italic) switch
        {
            (true, true) => _boldItalicFont,
            (true, false) => _boldFont,
            (false, true) => _italicFont,
            _ => _regularFont,
        };
    }

    private static bool IsHidden(CellAttributes attrs) => attrs.HasFlag(CellAttributes.Hidden);

    private static char SanitizeChar(char ch) => ch == '\0' ? ' ' : ch;

    private ID2D1SolidColorBrush GetBrush(ID2D1RenderTarget rt, RgbColor color)
    {
        uint key = ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
        if (!_brushCache.TryGetValue(key, out var brush))
        {
            brush = rt.CreateSolidColorBrush(ToColor4(color));
            _brushCache[key] = brush;
        }
        return brush;
    }

    private static Color4 ToColor4(RgbColor color, float alpha = 1f)
        => new(color.R / 255f, color.G / 255f, color.B / 255f, alpha);

    private static RgbColor ShiftColor(RgbColor c, int delta)
        => new(
            (byte)Math.Clamp(c.R + delta, 0, 255),
            (byte)Math.Clamp(c.G + delta, 0, 255),
            (byte)Math.Clamp(c.B + delta, 0, 255));

    private void CreateRenderTarget(int pixelWidth, int pixelHeight)
    {
        _pixelWidth = Math.Max(1, pixelWidth);
        _pixelHeight = Math.Max(1, pixelHeight);

        var hwndProps = new HwndRenderTargetProperties
        {
            Hwnd = _hwnd,
            PixelSize = new SizeI(_pixelWidth, _pixelHeight),
            PresentOptions = PresentOptions.None,
        };

        try
        {
            var hwProps = new RenderTargetProperties(
                RenderTargetType.Hardware,
                new PixelFormat(Vortice.DXGI.Format.B8G8R8A8_UNorm, AlphaMode.Ignore),
                96f * _dpiScale,
                96f * _dpiScale,
                RenderTargetUsage.None,
                FeatureLevel.Default);
            _renderTarget = _d2dFactory.CreateHwndRenderTarget(hwProps, hwndProps);
        }
        catch
        {
            var defaultProps = new RenderTargetProperties(
                RenderTargetType.Default,
                new PixelFormat(Vortice.DXGI.Format.B8G8R8A8_UNorm, AlphaMode.Ignore),
                96f * _dpiScale,
                96f * _dpiScale,
                RenderTargetUsage.None,
                FeatureLevel.Default);
            _renderTarget = _d2dFactory.CreateHwndRenderTarget(defaultProps, hwndProps);
        }

        _renderTarget.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Cleartype;
    }

    private void RecreateRenderTarget()
    {
        DisposeScene();
        DisposeBrushes();
        _renderTarget?.Dispose();
        _renderTarget = null;
        CreateRenderTarget(_pixelWidth, _pixelHeight);
    }

    private void DisposeBrushes()
    {
        foreach (var brush in _brushCache.Values)
        {
            brush.Dispose();
        }
        _brushCache.Clear();
    }

    private void DisposeFonts()
    {
        _regularFont?.Dispose();
        _boldFont?.Dispose();
        _italicFont?.Dispose();
        _boldItalicFont?.Dispose();
        _uiFont?.Dispose();
        _uiBoldFont?.Dispose();
        _regularFont = _boldFont = _italicFont = _boldItalicFont = _uiFont = _uiBoldFont = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        DisposeScene();
        DisposeBrushes();
        DisposeFonts();
        _renderTarget?.Dispose();
        _dwriteFactory.Dispose();
        _d2dFactory.Dispose();
    }
}

using Xunit;
using YTerm.Core.Color;
using YTerm.Core.Config;
using YTerm.Core.Multiplexer;

namespace YTerm.Tests;

public sealed class MultiplexerTests
{
    private static readonly LayoutRect Container = new(0, 0, 1002, 602);

    [Fact]
    public void PaneTree_SplitVerticalAndHorizontal_ComputesExactRectsAndDividers()
    {
        var tree = new PaneTree<string>("p1");
        var p1Id = tree.ActivePaneId;

        var p2Id = tree.SplitActive(SplitDirection.Vertical, "p2", 0.5f);
        Assert.Equal(2, tree.PaneCount);
        Assert.Equal(p2Id, tree.ActivePaneId);

        var (panes, dividers) = tree.ComputeLayout(Container, gap: 2f);
        Assert.Equal(2, panes.Count);
        Assert.Single(dividers);

        var left = panes.Single(p => p.Id == p1Id);
        var right = panes.Single(p => p.Id == p2Id);

        Assert.Equal(0f, left.Bounds.X);
        Assert.Equal(500f, left.Bounds.Width);
        Assert.Equal(502f, right.Bounds.X);
        Assert.Equal(500f, right.Bounds.Width);
        Assert.False(left.IsActive);
        Assert.True(right.IsActive);

        // Nested horizontal split inside right pane
        var p3Id = tree.SplitActive(SplitDirection.Horizontal, "p3", 0.5f);
        Assert.Equal(3, tree.PaneCount);

        var (nested, nestedDividers) = tree.ComputeLayout(Container, gap: 2f);
        Assert.Equal(3, nested.Count);
        Assert.Equal(2, nestedDividers.Count);

        var topRight = nested.Single(p => p.Id == p2Id);
        var bottomRight = nested.Single(p => p.Id == p3Id);
        Assert.Equal(300f, topRight.Bounds.Height);
        Assert.Equal(302f, bottomRight.Bounds.Y);
        Assert.Equal(300f, bottomRight.Bounds.Height);
    }

    [Fact]
    public void PaneTree_ClosePane_CollapsesParentAndSignalsLastPane()
    {
        var tree = new PaneTree<string>("p1");
        var p1Id = tree.ActivePaneId;
        var p2Id = tree.SplitActive(SplitDirection.Vertical, "p2");
        tree.SplitActive(SplitDirection.Horizontal, "p3");

        bool kept = tree.CloseActive(out var closed);
        Assert.True(kept);
        Assert.Equal("p3", closed);
        Assert.Equal(2, tree.PaneCount);
        Assert.Equal(p2Id, tree.ActivePaneId);

        kept = tree.CloseActive(out closed);
        Assert.True(kept);
        Assert.Equal("p2", closed);
        Assert.Equal(1, tree.PaneCount);
        Assert.Equal(p1Id, tree.ActivePaneId);

        kept = tree.CloseActive(out closed);
        Assert.False(kept);
        Assert.Equal("p1", closed);
    }

    [Fact]
    public void PaneTree_DirectionalFocus_NavigatesNestedGrid()
    {
        var tree = new PaneTree<string>("left");
        var leftId = tree.ActivePaneId;
        var topRightId = tree.SplitActive(SplitDirection.Vertical, "top-right");
        var bottomRightId = tree.SplitActive(SplitDirection.Horizontal, "bottom-right");

        // Start at bottom-right -> Up -> top-right -> Left -> left -> Right -> top-right/bottom-right
        Assert.Equal(bottomRightId, tree.ActivePaneId);
        Assert.True(tree.FocusInDirection(FocusDirection.Up, Container, gap: 2f));
        Assert.Equal(topRightId, tree.ActivePaneId);

        Assert.True(tree.FocusInDirection(FocusDirection.Left, Container, gap: 2f));
        Assert.Equal(leftId, tree.ActivePaneId);

        Assert.False(tree.FocusInDirection(FocusDirection.Left, Container, gap: 2f));
        Assert.True(tree.FocusInDirection(FocusDirection.Right, Container, gap: 2f));
        Assert.Contains(tree.ActivePaneId, new[] { topRightId, bottomRightId });
    }

    [Fact]
    public void PaneTree_ResizeAndZoom_WorkAsExpected()
    {
        var tree = new PaneTree<string>("p1");
        var p2Id = tree.SplitActive(SplitDirection.Vertical, "p2", 0.5f);

        Assert.True(tree.ResizeActive(FocusDirection.Right, 0.1f));
        Assert.InRange(tree.Root.Ratio, 0.59f, 0.61f);

        // Clamp ratio at MinRatio
        for (int i = 0; i < 20; i++)
        {
            tree.ResizeActive(FocusDirection.Left, 0.1f);
        }
        Assert.Equal(PaneTree<string>.MinRatio, tree.Root.Ratio, precision: 4);

        // Toggle zoom
        Assert.True(tree.ToggleZoom());
        Assert.True(tree.IsZoomed);
        var (zoomedPanes, zoomedDividers) = tree.ComputeLayout(Container, gap: 2f);
        Assert.Single(zoomedPanes);
        Assert.Empty(zoomedDividers);
        Assert.Equal(p2Id, zoomedPanes[0].Id);
        Assert.Equal(Container, zoomedPanes[0].Bounds);

        // Unzoom restores both panes
        Assert.False(tree.ToggleZoom());
        var (restored, _) = tree.ComputeLayout(Container, gap: 2f);
        Assert.Equal(2, restored.Count);
    }

    [Fact]
    public void SessionManager_ManagesMultipleNamedSessionsAndWindows()
    {
        var mux = new SessionManager<string>();
        var main = mux.CreateSession(null, "pwsh", "pane-main-0");
        Assert.Equal("main", main.Name);
        Assert.Equal(0, mux.ActiveSessionIndex);

        var win1 = main.AddWindow("bash", "pane-main-1");
        Assert.Equal(2, main.Windows.Count);
        Assert.Equal(1, main.ActiveWindowIndex);

        // Auto-name updates until user renames explicitly
        win1.UpdateAutoName("vim");
        Assert.Equal("vim", win1.Name);
        win1.Rename("editor");
        win1.UpdateAutoName("ignored");
        Assert.Equal("editor", win1.Name);

        var work = mux.CreateSession("work", "cmd", "pane-work-0");
        Assert.Equal("work", work.Name);
        Assert.Equal(1, mux.ActiveSessionIndex);

        mux.NextSession();
        Assert.Equal("main", mux.ActiveSession!.Name);

        mux.PrevSession();
        Assert.Equal("work", mux.ActiveSession!.Name);

        work.Rename("dev");
        Assert.Equal("dev", work.Name);

        var owner = mux.FindPaneOwner(win1.Panes.ActivePaneId);
        Assert.NotNull(owner);
        Assert.Equal(main.Id, owner.Value.Session.Id);
        Assert.Equal(win1.Id, owner.Value.Window.Id);
    }

    [Fact]
    public void KittyConfigParser_ParsesTmuxPrefixBordersAndMuxActions()
    {
        const string conf = """
            tmux_prefix ctrl+a
            active_border_color #f38ba8
            inactive_border_color #313244
            map ctrl+shift+d split_vertical
            map ctrl+shift+e split_horizontal
            map ctrl+shift+z zoom_pane
            map ctrl+shift+x close_pane
            map alt+h focus_pane_left
            map alt+l focus_pane_right
            map ctrl+alt+n new_session
            map ctrl+alt+right next_session
            """;

        var cfg = KittyConfigParser.Parse(conf);

        Assert.Equal(KeyModifiers.Ctrl, cfg.TmuxPrefixModifiers);
        Assert.Equal("a", cfg.TmuxPrefixKey);
        Assert.True(cfg.IsTmuxPrefix(KeyModifiers.Ctrl, "a"));
        Assert.False(cfg.IsTmuxPrefix(KeyModifiers.Ctrl, "b"));

        Assert.Equal(RgbColor.ParseHex("#f38ba8"), cfg.ActiveBorderColor);
        Assert.Equal(RgbColor.ParseHex("#313244"), cfg.InactiveBorderColor);

        Assert.True(cfg.TryMatchAction(KeyModifiers.Ctrl | KeyModifiers.Shift, "d", out var sv));
        Assert.Equal(TerminalAction.SplitVertical, sv);
        Assert.True(cfg.TryMatchAction(KeyModifiers.Ctrl | KeyModifiers.Shift, "e", out var sh));
        Assert.Equal(TerminalAction.SplitHorizontal, sh);
        Assert.True(cfg.TryMatchAction(KeyModifiers.Ctrl | KeyModifiers.Shift, "z", out var zp));
        Assert.Equal(TerminalAction.ZoomPane, zp);
        Assert.True(cfg.TryMatchAction(KeyModifiers.Ctrl | KeyModifiers.Shift, "x", out var cp));
        Assert.Equal(TerminalAction.ClosePane, cp);
        Assert.True(cfg.TryMatchAction(KeyModifiers.Alt, "h", out var fl));
        Assert.Equal(TerminalAction.FocusPaneLeft, fl);
        Assert.True(cfg.TryMatchAction(KeyModifiers.Ctrl | KeyModifiers.Alt, "n", out var ns));
        Assert.Equal(TerminalAction.NewSession, ns);
    }
}

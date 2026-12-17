namespace YTerm.Core.Multiplexer;

/// <summary>
/// Split orientation matching tmux semantics:
/// Vertical = side-by-side (left | right), Horizontal = stacked (top / bottom).
/// </summary>
public enum SplitDirection
{
    Vertical,
    Horizontal,
}

public enum FocusDirection
{
    Left,
    Right,
    Up,
    Down,
}

/// <summary>
/// Binary Space Partitioning (BSP) tree node representing either a leaf pane or a split container.
/// </summary>
public sealed class PaneNode<TPane>
{
    public Guid Id { get; }
    public TPane? Pane { get; }
    public bool IsLeaf { get; }

    public SplitDirection Direction { get; set; }
    public float Ratio { get; set; } = 0.5f;
    public PaneNode<TPane>? First { get; set; }
    public PaneNode<TPane>? Second { get; set; }

    private PaneNode(Guid id, TPane pane)
    {
        Id = id;
        Pane = pane;
        IsLeaf = true;
    }

    private PaneNode(SplitDirection direction, float ratio, PaneNode<TPane> first, PaneNode<TPane> second)
    {
        Id = Guid.NewGuid();
        IsLeaf = false;
        Direction = direction;
        Ratio = Math.Clamp(ratio, 0.1f, 0.9f);
        First = first;
        Second = second;
    }

    public static PaneNode<TPane> CreateLeaf(TPane pane, Guid? id = null)
        => new(id ?? Guid.NewGuid(), pane);

    public static PaneNode<TPane> CreateSplit(SplitDirection direction, float ratio, PaneNode<TPane> first, PaneNode<TPane> second)
        => new(direction, ratio, first, second);
}

public readonly record struct PaneLayout<TPane>(Guid Id, TPane Pane, LayoutRect Bounds, bool IsActive);

public readonly record struct SplitDivider(LayoutRect Bounds, SplitDirection Direction);

/// <summary>
/// Manages a BSP split-pane tree inside a single terminal window/tab, supporting nested
/// vertical/horizontal splits, zoom, closing with sibling collapse, directional focus, and ratio resizing.
/// </summary>
public sealed class PaneTree<TPane>
{
    public const float MinRatio = 0.15f;
    public const float MaxRatio = 0.85f;

    public PaneNode<TPane> Root { get; private set; }
    public Guid ActivePaneId { get; private set; }
    public bool IsZoomed { get; private set; }

    public int PaneCount => CountLeaves(Root);

    public TPane ActivePane => FindLeaf(Root, ActivePaneId) is { } leaf
        ? leaf.Pane!
        : throw new InvalidOperationException("Active pane not found in tree.");

    public PaneTree(TPane initialPane, Guid? initialId = null)
    {
        var leaf = PaneNode<TPane>.CreateLeaf(initialPane, initialId);
        Root = leaf;
        ActivePaneId = leaf.Id;
    }

    public Guid SplitActive(SplitDirection direction, TPane newPane, float initialRatio = 0.5f, Guid? newPaneId = null)
    {
        var newLeaf = PaneNode<TPane>.CreateLeaf(newPane, newPaneId);
        float clamped = Math.Clamp(initialRatio, MinRatio, MaxRatio);
        Root = ReplaceLeafWithSplit(Root, ActivePaneId, direction, clamped, newLeaf);
        ActivePaneId = newLeaf.Id;
        IsZoomed = false;
        return newLeaf.Id;
    }

    /// <summary>
    /// Closes the active pane. Returns false if it was the last pane in the tree (caller should close the window).
    /// </summary>
    public bool CloseActive(out TPane? closedPane) => ClosePane(ActivePaneId, out closedPane);

    /// <summary>
    /// Closes a specific pane by ID, collapsing its parent split into the remaining sibling.
    /// Returns false if it was the last pane in the tree.
    /// </summary>
    public bool ClosePane(Guid paneId, out TPane? closedPane)
    {
        closedPane = default;
        if (Root.IsLeaf)
        {
            if (Root.Id == paneId)
            {
                closedPane = Root.Pane;
                return false;
            }
            return true;
        }

        Guid? replacementFocus = null;
        var updated = RemoveLeaf(Root, paneId, ref closedPane, ref replacementFocus);
        if (updated is null)
        {
            return false;
        }

        Root = updated;
        if (ActivePaneId == paneId || FindLeaf(Root, ActivePaneId) is null)
        {
            ActivePaneId = replacementFocus ?? GetFirstLeaf(Root).Id;
        }

        if (PaneCount <= 1)
        {
            IsZoomed = false;
        }

        return true;
    }

    public bool ToggleZoom()
    {
        if (PaneCount <= 1)
        {
            IsZoomed = false;
            return false;
        }

        IsZoomed = !IsZoomed;
        return IsZoomed;
    }

    public void ClearZoom() => IsZoomed = false;

    public bool FocusPane(Guid paneId)
    {
        if (FindLeaf(Root, paneId) is null)
        {
            return false;
        }

        ActivePaneId = paneId;
        return true;
    }

    public (List<PaneLayout<TPane>> Panes, List<SplitDivider> Dividers) ComputeLayout(LayoutRect container, float gap = 2f)
    {
        var panes = new List<PaneLayout<TPane>>();
        var dividers = new List<SplitDivider>();

        if (container.Width <= 0 || container.Height <= 0)
        {
            return (panes, dividers);
        }

        if (IsZoomed && PaneCount > 1)
        {
            var active = FindLeaf(Root, ActivePaneId) ?? GetFirstLeaf(Root);
            panes.Add(new PaneLayout<TPane>(active.Id, active.Pane!, container, IsActive: true));
            return (panes, dividers);
        }

        ComputeNodeLayout(Root, container, MathF.Max(0f, gap), panes, dividers);
        return (panes, dividers);
    }

    public bool FocusInDirection(FocusDirection direction, LayoutRect container, float gap = 2f)
    {
        if (IsZoomed || PaneCount <= 1)
        {
            return false;
        }

        var (panes, _) = ComputeLayout(container, gap);
        var current = panes.FirstOrDefault(p => p.IsActive);
        if (current.Id == Guid.Empty)
        {
            return false;
        }

        var cur = current.Bounds;
        Guid? bestId = null;
        float bestScore = float.MaxValue;

        foreach (var candidate in panes)
        {
            if (candidate.Id == current.Id)
            {
                continue;
            }

            var b = candidate.Bounds;
            bool inDirection;
            float primaryDist;
            float overlap;

            switch (direction)
            {
                case FocusDirection.Left:
                    inDirection = b.Right <= cur.X + 1f;
                    primaryDist = MathF.Max(0f, cur.X - b.Right);
                    overlap = OverlapLength(cur.Y, cur.Bottom, b.Y, b.Bottom);
                    break;
                case FocusDirection.Right:
                    inDirection = b.X >= cur.Right - 1f;
                    primaryDist = MathF.Max(0f, b.X - cur.Right);
                    overlap = OverlapLength(cur.Y, cur.Bottom, b.Y, b.Bottom);
                    break;
                case FocusDirection.Up:
                    inDirection = b.Bottom <= cur.Y + 1f;
                    primaryDist = MathF.Max(0f, cur.Y - b.Bottom);
                    overlap = OverlapLength(cur.X, cur.Right, b.X, b.Right);
                    break;
                case FocusDirection.Down:
                    inDirection = b.Y >= cur.Bottom - 1f;
                    primaryDist = MathF.Max(0f, b.Y - cur.Bottom);
                    overlap = OverlapLength(cur.X, cur.Right, b.X, b.Right);
                    break;
                default:
                    continue;
            }

            if (!inDirection)
            {
                continue;
            }

            // Strongly prefer directly adjacent panes sharing a perpendicular edge,
            // then break ties by closeness to active pane center.
            float secondaryDist = direction is FocusDirection.Left or FocusDirection.Right
                ? MathF.Abs(b.CenterY - cur.CenterY)
                : MathF.Abs(b.CenterX - cur.CenterX);

            float noOverlapPenalty = overlap > 0f ? 0f : 100_000f;
            float score = noOverlapPenalty + (primaryDist * 100f) + secondaryDist;

            if (score < bestScore)
            {
                bestScore = score;
                bestId = candidate.Id;
            }
        }

        if (bestId is { } target)
        {
            ActivePaneId = target;
            return true;
        }

        return false;
    }

    public bool ResizeActive(FocusDirection direction, float delta = 0.05f)
    {
        if (IsZoomed || Root.IsLeaf)
        {
            return false;
        }

        var path = new List<PaneNode<TPane>>();
        if (!FindPath(Root, ActivePaneId, path))
        {
            return false;
        }

        var requiredAxis = direction is FocusDirection.Left or FocusDirection.Right
            ? SplitDirection.Vertical
            : SplitDirection.Horizontal;

        float signedDelta = direction is FocusDirection.Right or FocusDirection.Down ? delta : -delta;

        for (int i = path.Count - 2; i >= 0; i--)
        {
            var ancestor = path[i];
            if (!ancestor.IsLeaf && ancestor.Direction == requiredAxis)
            {
                float next = Math.Clamp(ancestor.Ratio + signedDelta, MinRatio, MaxRatio);
                if (MathF.Abs(next - ancestor.Ratio) < 0.0001f)
                {
                    return false;
                }
                ancestor.Ratio = next;
                return true;
            }
        }

        return false;
    }

    public List<TPane> GetAllPanes()
    {
        var list = new List<TPane>();
        CollectLeaves(Root, list);
        return list;
    }

    public int GetActivePaneIndex()
    {
        int index = 0;
        foreach (var node in EnumerateLeaves(Root))
        {
            index++;
            if (node.Id == ActivePaneId)
            {
                return index;
            }
        }
        return 1;
    }

    private void ComputeNodeLayout(
        PaneNode<TPane> node,
        LayoutRect rect,
        float gap,
        List<PaneLayout<TPane>> panes,
        List<SplitDivider> dividers)
    {
        if (node.IsLeaf)
        {
            panes.Add(new PaneLayout<TPane>(node.Id, node.Pane!, rect, node.Id == ActivePaneId));
            return;
        }

        if (node.Direction == SplitDirection.Vertical)
        {
            float usableW = MathF.Max(0f, rect.Width - gap);
            float firstW = usableW * node.Ratio;
            float secondW = usableW - firstW;

            var firstRect = new LayoutRect(rect.X, rect.Y, firstW, rect.Height);
            var dividerRect = new LayoutRect(rect.X + firstW, rect.Y, gap, rect.Height);
            var secondRect = new LayoutRect(rect.X + firstW + gap, rect.Y, secondW, rect.Height);

            dividers.Add(new SplitDivider(dividerRect, SplitDirection.Vertical));
            ComputeNodeLayout(node.First!, firstRect, gap, panes, dividers);
            ComputeNodeLayout(node.Second!, secondRect, gap, panes, dividers);
        }
        else
        {
            float usableH = MathF.Max(0f, rect.Height - gap);
            float firstH = usableH * node.Ratio;
            float secondH = usableH - firstH;

            var firstRect = new LayoutRect(rect.X, rect.Y, rect.Width, firstH);
            var dividerRect = new LayoutRect(rect.X, rect.Y + firstH, rect.Width, gap);
            var secondRect = new LayoutRect(rect.X, rect.Y + firstH + gap, rect.Width, secondH);

            dividers.Add(new SplitDivider(dividerRect, SplitDirection.Horizontal));
            ComputeNodeLayout(node.First!, firstRect, gap, panes, dividers);
            ComputeNodeLayout(node.Second!, secondRect, gap, panes, dividers);
        }
    }

    private static PaneNode<TPane> ReplaceLeafWithSplit(
        PaneNode<TPane> node,
        Guid targetId,
        SplitDirection direction,
        float ratio,
        PaneNode<TPane> newLeaf)
    {
        if (node.IsLeaf)
        {
            return node.Id == targetId
                ? PaneNode<TPane>.CreateSplit(direction, ratio, node, newLeaf)
                : node;
        }

        node.First = ReplaceLeafWithSplit(node.First!, targetId, direction, ratio, newLeaf);
        node.Second = ReplaceLeafWithSplit(node.Second!, targetId, direction, ratio, newLeaf);
        return node;
    }

    private static PaneNode<TPane>? RemoveLeaf(
        PaneNode<TPane> node,
        Guid targetId,
        ref TPane? closedPane,
        ref Guid? replacementFocus)
    {
        if (node.IsLeaf)
        {
            if (node.Id == targetId)
            {
                closedPane = node.Pane;
                return null;
            }
            return node;
        }

        if (node.First!.IsLeaf && node.First.Id == targetId)
        {
            closedPane = node.First.Pane;
            replacementFocus = GetFirstLeaf(node.Second!).Id;
            return node.Second;
        }

        if (node.Second!.IsLeaf && node.Second.Id == targetId)
        {
            closedPane = node.Second.Pane;
            replacementFocus = GetLastLeaf(node.First).Id;
            return node.First;
        }

        var newFirst = RemoveLeaf(node.First, targetId, ref closedPane, ref replacementFocus);
        if (newFirst is null)
        {
            replacementFocus = GetFirstLeaf(node.Second).Id;
            return node.Second;
        }
        node.First = newFirst;

        var newSecond = RemoveLeaf(node.Second, targetId, ref closedPane, ref replacementFocus);
        if (newSecond is null)
        {
            replacementFocus = GetLastLeaf(node.First).Id;
            return node.First;
        }
        node.Second = newSecond;

        return node;
    }

    private static PaneNode<TPane>? FindLeaf(PaneNode<TPane> node, Guid id)
    {
        if (node.IsLeaf) return node.Id == id ? node : null;
        return FindLeaf(node.First!, id) ?? FindLeaf(node.Second!, id);
    }

    private static bool FindPath(PaneNode<TPane> node, Guid targetId, List<PaneNode<TPane>> path)
    {
        path.Add(node);
        if (node.IsLeaf)
        {
            if (node.Id == targetId) return true;
            path.RemoveAt(path.Count - 1);
            return false;
        }

        if (FindPath(node.First!, targetId, path) || FindPath(node.Second!, targetId, path))
        {
            return true;
        }

        path.RemoveAt(path.Count - 1);
        return false;
    }

    private static PaneNode<TPane> GetFirstLeaf(PaneNode<TPane> node)
        => node.IsLeaf ? node : GetFirstLeaf(node.First!);

    private static PaneNode<TPane> GetLastLeaf(PaneNode<TPane> node)
        => node.IsLeaf ? node : GetLastLeaf(node.Second!);

    private static int CountLeaves(PaneNode<TPane> node)
        => node.IsLeaf ? 1 : CountLeaves(node.First!) + CountLeaves(node.Second!);

    private static void CollectLeaves(PaneNode<TPane> node, List<TPane> result)
    {
        if (node.IsLeaf)
        {
            result.Add(node.Pane!);
            return;
        }
        CollectLeaves(node.First!, result);
        CollectLeaves(node.Second!, result);
    }

    private static IEnumerable<PaneNode<TPane>> EnumerateLeaves(PaneNode<TPane> node)
    {
        if (node.IsLeaf)
        {
            yield return node;
            yield break;
        }
        foreach (var l in EnumerateLeaves(node.First!)) yield return l;
        foreach (var r in EnumerateLeaves(node.Second!)) yield return r;
    }

    private static float OverlapLength(float aStart, float aEnd, float bStart, float bEnd)
        => MathF.Max(0f, MathF.Min(aEnd, bEnd) - MathF.Max(aStart, bStart));
}

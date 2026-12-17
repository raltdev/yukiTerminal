namespace YTerm.Core.Multiplexer;

/// <summary>
/// A tmux-style window (tab) containing a BSP tree of split panes.
/// </summary>
public sealed class MuxWindow<TPane>
{
    public Guid Id { get; } = Guid.NewGuid();
    public string Name { get; set; }
    public bool HasCustomName { get; set; }
    public PaneTree<TPane> Panes { get; }

    public MuxWindow(string name, TPane initialPane, Guid? initialPaneId = null)
    {
        Name = name;
        Panes = new PaneTree<TPane>(initialPane, initialPaneId);
    }

    public void UpdateAutoName(string title)
    {
        if (!HasCustomName && !string.IsNullOrWhiteSpace(title))
        {
            Name = title;
        }
    }

    public void Rename(string newName)
    {
        if (!string.IsNullOrWhiteSpace(newName))
        {
            Name = newName.Trim();
            HasCustomName = true;
        }
    }
}

/// <summary>
/// A named tmux-style session holding an ordered list of windows (tabs).
/// </summary>
public sealed class MuxSession<TPane>
{
    public Guid Id { get; } = Guid.NewGuid();
    public string Name { get; set; }
    public List<MuxWindow<TPane>> Windows { get; } = [];
    public int ActiveWindowIndex { get; private set; }

    public MuxWindow<TPane>? ActiveWindow
        => ActiveWindowIndex >= 0 && ActiveWindowIndex < Windows.Count ? Windows[ActiveWindowIndex] : null;

    public MuxSession(string name, MuxWindow<TPane> initialWindow)
    {
        Name = name;
        Windows.Add(initialWindow);
        ActiveWindowIndex = 0;
    }

    public MuxWindow<TPane> AddWindow(string name, TPane initialPane, Guid? initialPaneId = null)
    {
        var window = new MuxWindow<TPane>(name, initialPane, initialPaneId);
        Windows.Add(window);
        ActiveWindowIndex = Windows.Count - 1;
        return window;
    }

    public bool SwitchWindow(int index)
    {
        if (index < 0 || index >= Windows.Count)
        {
            return false;
        }
        ActiveWindowIndex = index;
        return true;
    }

    public void NextWindow()
    {
        if (Windows.Count > 1)
        {
            ActiveWindowIndex = (ActiveWindowIndex + 1) % Windows.Count;
        }
    }

    public void PrevWindow()
    {
        if (Windows.Count > 1)
        {
            ActiveWindowIndex = (ActiveWindowIndex - 1 + Windows.Count) % Windows.Count;
        }
    }

    public MuxWindow<TPane>? RemoveWindowAt(int index)
    {
        if (index < 0 || index >= Windows.Count)
        {
            return null;
        }

        var removed = Windows[index];
        Windows.RemoveAt(index);
        ActiveWindowIndex = Windows.Count == 0 ? -1 : Math.Clamp(ActiveWindowIndex, 0, Windows.Count - 1);
        return removed;
    }

    public void Rename(string newName)
    {
        if (!string.IsNullOrWhiteSpace(newName))
        {
            Name = newName.Trim();
        }
    }
}

/// <summary>
/// Manages multiple independent named multiplexer sessions in memory.
/// </summary>
public sealed class SessionManager<TPane>
{
    private int _nextSessionNumber = 1;

    public List<MuxSession<TPane>> Sessions { get; } = [];
    public int ActiveSessionIndex { get; private set; } = -1;

    public MuxSession<TPane>? ActiveSession
        => ActiveSessionIndex >= 0 && ActiveSessionIndex < Sessions.Count ? Sessions[ActiveSessionIndex] : null;

    public MuxWindow<TPane>? ActiveWindow => ActiveSession?.ActiveWindow;

    public MuxSession<TPane> CreateSession(string? name, string initialWindowName, TPane initialPane, Guid? initialPaneId = null)
    {
        string sessionName = !string.IsNullOrWhiteSpace(name)
            ? name.Trim()
            : GenerateDefaultSessionName();

        var window = new MuxWindow<TPane>(initialWindowName, initialPane, initialPaneId);
        var session = new MuxSession<TPane>(sessionName, window);
        Sessions.Add(session);
        ActiveSessionIndex = Sessions.Count - 1;
        return session;
    }

    public bool SwitchSession(int index)
    {
        if (index < 0 || index >= Sessions.Count)
        {
            return false;
        }
        ActiveSessionIndex = index;
        return true;
    }

    public void NextSession()
    {
        if (Sessions.Count > 1)
        {
            ActiveSessionIndex = (ActiveSessionIndex + 1) % Sessions.Count;
        }
    }

    public void PrevSession()
    {
        if (Sessions.Count > 1)
        {
            ActiveSessionIndex = (ActiveSessionIndex - 1 + Sessions.Count) % Sessions.Count;
        }
    }

    public bool RemoveSession(MuxSession<TPane> session)
    {
        int idx = Sessions.IndexOf(session);
        if (idx < 0)
        {
            return false;
        }

        Sessions.RemoveAt(idx);
        ActiveSessionIndex = Sessions.Count == 0 ? -1 : Math.Clamp(ActiveSessionIndex, 0, Sessions.Count - 1);
        return true;
    }

    public (MuxSession<TPane> Session, MuxWindow<TPane> Window)? FindPaneOwner(Guid paneId)
    {
        foreach (var session in Sessions)
        {
            foreach (var window in session.Windows)
            {
                if (window.Panes.GetAllPanes().Count > 0 && HasPane(window.Panes.Root, paneId))
                {
                    return (session, window);
                }
            }
        }
        return null;
    }

    public IEnumerable<TPane> GetAllPanes()
    {
        foreach (var session in Sessions)
        {
            foreach (var window in session.Windows)
            {
                foreach (var pane in window.Panes.GetAllPanes())
                {
                    yield return pane;
                }
            }
        }
    }

    private static bool HasPane(PaneNode<TPane> node, Guid paneId)
        => node.IsLeaf ? node.Id == paneId : HasPane(node.First!, paneId) || HasPane(node.Second!, paneId);

    private string GenerateDefaultSessionName()
    {
        if (Sessions.Count == 0 && !SessionNameExists("main"))
        {
            return "main";
        }

        while (true)
        {
            string candidate = $"session-{_nextSessionNumber++}";
            if (!SessionNameExists(candidate))
            {
                return candidate;
            }
        }
    }

    private bool SessionNameExists(string name)
        => Sessions.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
}

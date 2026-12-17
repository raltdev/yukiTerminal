namespace YTerm.Core.Config;

/// <summary>
/// Watches yterm.conf and any included theme files with debounced live-reload notifications.
/// </summary>
public sealed class ConfigWatcher : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly HashSet<string> _watchedFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();
    private Timer? _debounceTimer;
    private bool _disposed;

    public event Action? ConfigChanged;

    public void WatchFiles(IEnumerable<string> filePaths)
    {
        lock (_lock)
        {
            ClearWatchersLocked();

            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in filePaths)
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                string full = Path.GetFullPath(path);
                _watchedFiles.Add(full);
                string? dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    dirs.Add(dir);
                }
            }

            foreach (string dir in dirs)
            {
                var watcher = new FileSystemWatcher(dir)
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                    IncludeSubdirectories = false,
                    EnableRaisingEvents = true,
                };
                watcher.Changed += OnFsEvent;
                watcher.Created += OnFsEvent;
                watcher.Renamed += OnFsRenamed;
                _watchers.Add(watcher);
            }
        }
    }

    private void OnFsEvent(object sender, FileSystemEventArgs e) => HandlePath(e.FullPath);

    private void OnFsRenamed(object sender, RenamedEventArgs e) => HandlePath(e.FullPath);

    private void HandlePath(string fullPath)
    {
        lock (_lock)
        {
            if (_disposed || !_watchedFiles.Contains(Path.GetFullPath(fullPath)))
            {
                return;
            }

            _debounceTimer?.Dispose();
            _debounceTimer = new Timer(_ => ConfigChanged?.Invoke(), null, 150, Timeout.Infinite);
        }
    }

    private void ClearWatchersLocked()
    {
        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }
        _watchers.Clear();
        _watchedFiles.Clear();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
            ClearWatchersLocked();
        }
    }
}

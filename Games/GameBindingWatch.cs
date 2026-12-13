using System.IO;
using System.Windows.Threading;

namespace VisualControlsBinder.Games;

/// <summary>Watch only the selected game's save files. Coalesce temporary-file
/// replacements and paired saves before asking the UI to read a new snapshot.</summary>
internal sealed class GameBindingWatch : IDisposable
{
    private readonly List<FileSystemWatcher> watchers = [];
    private readonly DispatcherTimer timer;
    private readonly DispatcherTimer retryDirectories;
    private readonly HashSet<string> awaitingDirectory = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<Task<bool>> read;
    private readonly Dispatcher dispatcher;
    private readonly Func<bool>? busy;
    private bool disposed, reading;
    private int retries;
    private int pending;

    internal GameBindingWatch(Dispatcher dispatcher, Func<Task<bool>> read, Func<bool>? busy = null)
    {
        this.dispatcher = dispatcher;
        this.read = read;
        this.busy = busy;
        timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += OnTimer;
        retryDirectories = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        retryDirectories.Tick += OnDirectoryCheck;
    }

    internal void Add(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            Path.GetDirectoryName(path) is not { } directory || disposed)
            return;
        string filter = Path.GetFileName(path);
        if (filter.Length == 0 || watchers.Any(w => w.Path.Equals(directory, StringComparison.OrdinalIgnoreCase) &&
            w.Filter.Equals(filter, StringComparison.OrdinalIgnoreCase)))
            return;
        if (!Directory.Exists(directory))
        {
            // A new DCS aircraft, for example, gets its directory on first save.
            awaitingDirectory.Add(path);
            retryDirectories.Start();
            return;
        }
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(directory, filter)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
            };
            watcher.Created += Changed;
            watcher.Changed += Changed;
            watcher.Renamed += Changed;
            watcher.Deleted += Changed;
            watcher.Error += (_, _) => dispatcher.InvokeAsync(() =>
            {
                if (disposed || !watchers.Remove(watcher))
                    return;
                watcher.Dispose();
                Add(path);
                RequestRead();
            });
            watcher.EnableRaisingEvents = true;
            watchers.Add(watcher);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            watcher?.Dispose();
            awaitingDirectory.Add(path);
            retryDirectories.Start();
        }
    }

    private void OnDirectoryCheck(object? sender, EventArgs e)
    {
        foreach (var path in awaitingDirectory.ToArray())
        {
            if (!Directory.Exists(Path.GetDirectoryName(path)))
                continue;
            awaitingDirectory.Remove(path);
            Add(path);
            if (!awaitingDirectory.Contains(path))
                RequestRead();
        }
        if (awaitingDirectory.Count == 0)
            retryDirectories.Stop();
    }

    private void Changed(object? sender, FileSystemEventArgs? e) => RequestRead();

    internal void RequestRead()
    {
        if (Interlocked.Exchange(ref pending, 1) != 0 || dispatcher.HasShutdownStarted)
            return;
        dispatcher.InvokeAsync(() =>
        {
            Interlocked.Exchange(ref pending, 0);
            if (disposed)
                return;
            retries = 7;
            timer.Interval = TimeSpan.FromMilliseconds(400);
            timer.Stop();
            timer.Start();
        });
    }

    private async void OnTimer(object? sender, EventArgs e)
    {
        if (reading || disposed || busy?.Invoke() == true)
            return;
        timer.Stop();
        reading = true;
        try
        {
            if (!await read() && !disposed && !timer.IsEnabled && retries-- > 0)
            {
                // A cloud save can remain locked for several seconds.
                timer.Interval = TimeSpan.FromMilliseconds(Math.Min(5000, timer.Interval.TotalMilliseconds * 2));
                timer.Start();
            }
        }
        finally { reading = false; }
    }

    public void Dispose()
    {
        disposed = true;
        timer.Stop();
        timer.Tick -= OnTimer;
        retryDirectories.Stop();
        retryDirectories.Tick -= OnDirectoryCheck;
        awaitingDirectory.Clear();
        foreach (var watcher in watchers)
            watcher.Dispose();
        watchers.Clear();
    }
}

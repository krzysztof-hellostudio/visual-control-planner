using System.IO;
using System.Windows.Threading;

namespace VisualControlsBinder.Games;

/// <summary>Watch only the selected game's save files. Coalesce temporary-file
/// replacements and paired saves before asking the UI to read a new snapshot.</summary>
internal sealed class GameBindingWatch : IDisposable
{
    private readonly List<FileSystemWatcher> watchers = [];
    private readonly DispatcherTimer timer;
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
    }

    internal void Add(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            Path.GetDirectoryName(path) is not { } directory || !Directory.Exists(directory))
            return;
        string filter = Path.GetFileName(path);
        if (filter.Length == 0 || watchers.Any(w => w.Path.Equals(directory, StringComparison.OrdinalIgnoreCase) &&
            w.Filter.Equals(filter, StringComparison.OrdinalIgnoreCase)))
            return;
        try
        {
            var watcher = new FileSystemWatcher(directory, filter)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
            };
            watchers.Add(watcher);
            watcher.Created += Changed;
            watcher.Changed += Changed;
            watcher.Renamed += Changed;
            watcher.Deleted += Changed;
            watcher.Error += (_, _) => Changed(null, null);
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // An unavailable save folder must not prevent offline planning.
        }
    }

    private void Changed(object? sender, FileSystemEventArgs? e)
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
        foreach (var watcher in watchers)
            watcher.Dispose();
        watchers.Clear();
    }
}

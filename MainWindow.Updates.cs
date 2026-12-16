using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using VisualControlsBinder.Planner;

namespace VisualControlsBinder;

public partial class MainWindow
{
    private readonly ReleaseChecker _releaseChecker;
    private DateTime _nextUpdateCheck;
    private bool _checkingUpdates;
    private bool _manualUpdateRequested;
    private ReleaseResult? _pendingUpdate;
    private string? _releaseTag;

    private async void CheckForUpdates(object? sender, EventArgs e)
    {
        if (_closed || _checkingUpdates)
            return;
        if (_pendingUpdate != null)
            await Dispatcher.InvokeAsync(ShowPendingUpdate, DispatcherPriority.Background);
        else if (DateTime.UtcNow >= _nextUpdateCheck)
            await CheckUpdatesAsync(manual: false);
    }

    private async void CheckUpdatesNow(object sender, RoutedEventArgs e) =>
        await CheckUpdatesAsync(manual: true);

    private async void UpdateButtonClicked(object sender, RoutedEventArgs e)
    {
        if (_releaseTag is { } tag)
            OpenRelease(tag);
        else
            await CheckUpdatesAsync(manual: true);
    }

    private async Task CheckUpdatesAsync(bool manual)
    {
        if (_closed) return;
        if (manual)
        {
            _manualUpdateRequested = true;
            CheckUpdatesMenuItem.IsEnabled = false;
            CheckUpdatesMenuItem.Header = "Checking for updates…";
            Notify("Checking GitHub for VCP updates…");
        }

        // A manual request can join a startup check already in progress.
        if (_checkingUpdates) return;
        _checkingUpdates = true;
        var result = await _releaseChecker.CheckAsync();
        _checkingUpdates = false;
        if (_closed) return;

        bool requested = _manualUpdateRequested;
        _manualUpdateRequested = false;
        CheckUpdatesMenuItem.Header = "Check for updates…";
        CheckUpdatesMenuItem.IsEnabled = true;
        _nextUpdateCheck = DateTime.UtcNow + (result.Error == null ? TimeSpan.FromDays(1) : TimeSpan.FromMinutes(15));

        bool newlyAvailable = result.Tag != null && result.Tag != _releaseTag;
        if (result.Error == null)
            _releaseTag = result.Tag;
        UpdateAvailable.Visibility = _releaseTag != null || result.Error != null ? Visibility.Visible : Visibility.Collapsed;
        UpdateAvailable.Content = _releaseTag != null ? $"Update available · {_releaseTag} ↗" : "Retry update check";
        UpdateAvailable.ToolTip = _releaseTag != null ? "Open this release on GitHub to download the update." : result.Error;
        if (requested)
            Notify(result.Error ?? (result.Tag == null ? "VCP is up to date." : $"VCP {result.Tag} is available."));

        if (requested || newlyAvailable)
        {
            _pendingUpdate = result;
            ShowPendingUpdate();
        }
    }

    private async void ShowPendingUpdate()
    {
        // A hidden or inactive window will present the result on its next activation.
        if (_closed || !IsVisible || !IsActive || WindowState == WindowState.Minimized || _pendingUpdate is not { } result)
            return;
        _pendingUpdate = null;
        var prompt = new UpdateWindow(this, _releaseChecker.InstalledVersion, result);
        if (prompt.ShowDialog() != true || _closed)
            return;
        if (result.Tag != null)
            OpenRelease(result.Tag);
        else if (result.Error != null)
            await CheckUpdatesAsync(manual: true);
    }

    private void OpenRelease(string tag)
    {
        var link = ReleaseChecker.ReleaseUrl(tag);
        try { Process.Start(new ProcessStartInfo(link) { UseShellExecute = true }); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            Notify($"Could not open your browser. Visit {link}");
        }
    }
}

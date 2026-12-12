using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;

namespace VisualControlsBinder;

public partial class MainWindow
{
    private const string ReleaseRepository = "thetrufflegouda/visual-control-planner";
    private static readonly HttpClient Releases = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(6),
        MaxResponseContentBufferSize = 512 * 1024
    };
    private DateTime _nextUpdateCheck;
    private string? _releaseTag;

    private async void CheckForUpdates(object? sender, EventArgs e)
    {
        if (_closed || DateTime.UtcNow < _nextUpdateCheck)
            return;
        _nextUpdateCheck = DateTime.UtcNow.AddDays(1);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/{ReleaseRepository}/releases/latest");
            request.Headers.UserAgent.ParseAdd("VisualControlPlanner");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await Releases.SendAsync(request);
            if (!response.IsSuccessStatusCode || _closed)
                return;
            var current = typeof(MainWindow).Assembly.GetName().Version!;
            var tag = NewerRelease(await response.Content.ReadAsByteArrayAsync(), current);
            if (!_closed && tag is not null)
            {
                _releaseTag = tag;
                UpdateAvailable.Content = $"Update available · {tag} ↗";
                UpdateAvailable.Visibility = Visibility.Visible;
            }
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or JsonException)
        {
            // A network outage must not interrupt a plan.
            _nextUpdateCheck = DateTime.UtcNow.AddHours(1);
        }
    }

    internal static string? NewerRelease(byte[] payload, Version installed)
    {
        using var json = JsonDocument.Parse(payload);
        var release = json.RootElement;
        if (release.ValueKind != JsonValueKind.Object ||
            !release.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
            !release.TryGetProperty("prerelease", out var preview) || preview.ValueKind != JsonValueKind.False ||
            !release.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String ||
            tag.GetString() is not { Length: > 0 and <= 48 } value)
            return null;
        string number = value[0] is 'v' or 'V' ? value[1..] : value;
        if (number.Any(c => c != '.' && !char.IsAsciiDigit(c)) || !Version.TryParse(number, out var version))
            return null;
        static Version Full(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
        return Full(version) > Full(installed) ? value : null;
    }

    private void OpenRelease(object sender, RoutedEventArgs e)
    {
        if (_releaseTag is null)
            return;
        string link = $"https://github.com/{ReleaseRepository}/releases/tag/{_releaseTag}";
        try { Process.Start(new ProcessStartInfo(link) { UseShellExecute = true }); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            Notify($"Could not open your browser. Visit {link}");
        }
    }
}

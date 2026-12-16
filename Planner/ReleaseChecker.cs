using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace VisualControlsBinder.Planner;

internal sealed record ReleaseResult(string? Tag = null, string? Error = null);

internal sealed class ReleaseChecker(HttpClient client, Version installed)
{
    private const string Repository = "thetrufflegouda/visual-control-planner";
    private const string InvalidRelease = "GitHub returned incomplete release information. Try again in a few minutes.";

    internal static ReleaseChecker Default { get; } = new(
        new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(8),
            MaxResponseContentBufferSize = 512 * 1024
        }, typeof(MainWindow).Assembly.GetName().Version!);

    internal string InstalledVersion => installed.ToString(installed.Revision > 0 ? 4 : installed.Build > 0 ? 3 : 2);

    internal static string ReleaseUrl(string tag) => $"https://github.com/{Repository}/releases/tag/{tag}";

    internal async Task<ReleaseResult> CheckAsync()
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/{Repository}/releases/latest");
            request.Headers.UserAgent.ParseAdd("VisualControlPlanner");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.CacheControl = new() { NoCache = true };
            using var response = await client.SendAsync(request).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests ||
                response.StatusCode == HttpStatusCode.Forbidden &&
                response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0"))
                return new(Error: "GitHub has temporarily limited update checks. Please try again later.");
            if (!response.IsSuccessStatusCode)
                return new(Error: $"GitHub returned HTTP {(int)response.StatusCode}. Please try again later.");

            return ReadRelease(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false), installed);
        }
        catch (OperationCanceledException)
        {
            return new(Error: "GitHub took too long to respond. Check your connection and try again.");
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            return new(Error: "VCP couldn't reach GitHub. Check your internet connection and try again.");
        }
    }

    internal static ReleaseResult ReadRelease(byte[] payload, Version installed)
    {
        try
        {
            using var json = JsonDocument.Parse(payload);
            var release = json.RootElement;
            if (release.ValueKind != JsonValueKind.Object ||
                !release.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
                !release.TryGetProperty("prerelease", out var preview) || preview.ValueKind != JsonValueKind.False ||
                !release.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String ||
                tag.GetString() is not { Length: > 0 and <= 48 } value)
                return new(Error: InvalidRelease);

            string number = value[0] is 'v' or 'V' ? value[1..] : value;
            if (number.Any(c => c != '.' && !char.IsAsciiDigit(c)) || !Version.TryParse(number, out var version))
                return new(Error: InvalidRelease);

            static Version Full(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
            return new(Full(version) > Full(installed) ? value : null);
        }
        catch (JsonException) { return new(Error: InvalidRelease); }
    }
}

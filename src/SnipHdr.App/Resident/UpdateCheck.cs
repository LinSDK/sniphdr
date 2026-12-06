using System.Net.Http.Headers;
using System.Text.Json;
using SnipHdr.Core;

namespace SnipHdr.App.Resident;

/// <summary>A newer SnipHDR release on GitHub.</summary>
internal sealed record AvailableUpdate(Version Version, string Page);

/// <summary>
/// Asks GitHub for SnipHDR's latest release (GitHub's public API: no account, no data sent beyond the request itself).
/// Drafts and pre-releases never count. Nothing is downloaded: an update is offered as a link to its release page,
/// where the installer is, and installing it updates SnipHDR in place.
/// </summary>
internal static class UpdateCheck
{
    public const string ReleasesPage = "https://github.com/LinSDK/sniphdr/releases";
    private const string LatestRelease = "https://api.github.com/repos/LinSDK/sniphdr/releases/latest";

    public static Version Current { get; } = ReleaseVersion.Normalize(typeof(UpdateCheck).Assembly.GetName().Version ?? new Version(0, 0, 0));

    /// <summary>The latest release if it's newer than this one, else null. Throws when GitHub can't be reached.</summary>
    public static async Task<AvailableUpdate?> NewerReleaseAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SnipHDR", Current.ToString()));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using HttpResponseMessage response = await http.GetAsync(LatestRelease).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null; // no releases yet
        response.EnsureSuccessStatusCode();

        using JsonDocument release = JsonDocument.Parse(await response.Content.ReadAsStreamAsync().ConfigureAwait(false));
        JsonElement root = release.RootElement;
        string? tag = root.TryGetProperty("tag_name", out JsonElement t) ? t.GetString() : null;
        Version? latest = ReleaseVersion.Parse(tag);
        if (latest is null || !ReleaseVersion.IsNewer(latest, Current))
            return null;

        // Only ever open a page on GitHub, whatever the reply says.
        string? page = root.TryGetProperty("html_url", out JsonElement u) ? u.GetString() : null;
        if (page is null || !page.StartsWith("https://github.com/LinSDK/sniphdr/", StringComparison.OrdinalIgnoreCase))
            page = ReleasesPage;
        return new AvailableUpdate(latest, page);
    }
}

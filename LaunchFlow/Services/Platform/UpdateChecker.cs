using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace LaunchFlow.Services;

/// <summary>
/// Optional check against a GitHub Releases "latest" JSON endpoint.
/// Configure <see cref="Models.Configuration.UpdateFeedUrl"/>; empty uses the default release feed.
/// </summary>
public static class UpdateChecker
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    public sealed record UpdateInfo(bool UpdateAvailable, string LatestVersion, string? ReleaseUrl, string Message);

    /// <summary>
    /// Absolute HTTPS release page only. Rejects file/UNC/custom schemes,
    /// user-info, control characters and relative targets before shell open.
    /// </summary>
    public static bool TryValidateReleasePageUrl(string? candidate, out Uri? safeUri)
    {
        safeUri = null;
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        foreach (var ch in candidate)
        {
            if (char.IsControl(ch)) return false;
        }
        if (!Uri.TryCreate(candidate.Trim(), UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (string.IsNullOrWhiteSpace(uri.Host)) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
        if (uri.IsFile || uri.IsUnc) return false;
        safeUri = uri;
        return true;
    }

    public static async Task<UpdateInfo> CheckAsync(string? feedUrl, CancellationToken ct = default,
        bool diagnosticsLogEnabled = false)
    {
        var current = Assembly.GetExecutingAssembly().GetName().Version;
        var currentText = current is null ? AppInfo.VersionString : $"{current.Major}.{current.Minor}.{current.Build}";

        feedUrl = string.IsNullOrWhiteSpace(feedUrl) ? AppInfo.DefaultUpdateFeedUrl : feedUrl;
        if (string.IsNullOrWhiteSpace(feedUrl))
        {
            return new UpdateInfo(false, currentText, null,
                "Automatic update checks are off. Publish a LaunchFlow GitHub Release to enable update checks, or configure a custom feed under Settings → Security.");
        }

        try
        {
            if (!TryValidateReleasePageUrl(feedUrl, out _) &&
                !(Uri.TryCreate(feedUrl, UriKind.Absolute, out var local) && local.Scheme == "http" && local.IsLoopback))
                return new UpdateInfo(false, currentText, null, "The update feed requires an HTTPS URL.");
            using var req = new HttpRequestMessage(HttpMethod.Get, feedUrl.Trim());
            req.Headers.UserAgent.ParseAdd("LaunchFlow-UpdateCheck/" + currentText);
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateInfo(false, currentText, null,
                    $"Update check returned HTTP {(int)resp.StatusCode}.");
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
            var htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() : null;
            var releaseUrl = TryValidateReleasePageUrl(htmlUrl, out var safe) ? safe!.AbsoluteUri : null;
            var latest = tag.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? tag[1..] : tag;
            if (string.IsNullOrWhiteSpace(latest))
                return new UpdateInfo(false, currentText, releaseUrl, "No release tag found.");

            if (!TryStableVersion(latest, out var candidate) || !TryStableVersion(currentText, out var installed))
                return new UpdateInfo(false, currentText, null, "The release tag is unsupported. Check the stable release page.");
            var newer = candidate > installed;
            var message = newer
                ? $"LaunchFlow {latest} is available (you have {currentText})."
                : $"You're on the latest version ({currentText}).";
            if (newer && releaseUrl is null && !string.IsNullOrWhiteSpace(htmlUrl))
                message += " The release link was not a valid HTTPS page, so it was not opened.";
            return new UpdateInfo(newer, latest, releaseUrl, message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or UriFormatException)
        {
            if (diagnosticsLogEnabled) CrashLog.Write("UpdateCheck", ex);
            return new UpdateInfo(false, currentText, null, "Could not check for updates. Check your connection and retry.");
        }
    }

    private static bool TryStableVersion(string text, out Version? version)
    {
        version = null;
        return System.Text.RegularExpressions.Regex.IsMatch(text, @"\A[0-9]+\.[0-9]+\.[0-9]+\z")
            && Version.TryParse(text, out version);
    }
}

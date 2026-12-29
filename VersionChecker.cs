using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Monana;

public enum UpdateStatus
{
    Checking,
    UpToDate,
    UpdateAvailable,
    NoPublicRelease,
    Failed
}

public sealed record UpdateCheckResult(
    UpdateStatus Status,
    string CurrentVersion,
    string? LatestVersion,
    string TagName,
    string ReleaseUrl,
    string Message);

public static class VersionChecker
{
    public const string RepoUrl = "https://github.com/NotMonk1/Monana";
    public const string ApiBaseUrl = "https://api.github.com/repos/NotMonk1/Monana";

    public static string GetCurrentVersion()
    {
        var assembly = typeof(VersionChecker).Assembly;
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(info))
            info = assembly.GetName().Version?.ToString() ?? "1.0.0";

        // Strip build metadata such as "+abcdef" appended by SourceLink/SDK.
        var plus = info.IndexOf('+');
        return plus >= 0 ? info[..plus] : info;
    }

    /// <summary>
    /// Checks GitHub for the newest release (falling back to the newest tag).
    /// Never throws — network or API problems return a Failed result.
    /// </summary>
    public static async Task<UpdateCheckResult> CheckAsync(
        HttpClient http,
        string currentVersion,
        string apiBaseUrl = ApiBaseUrl,
        string repoUrl = RepoUrl,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var releaseResponse = await SendGetAsync(http, apiBaseUrl.TrimEnd('/') + "/releases/latest", cancellationToken).ConfigureAwait(false);
            if (releaseResponse.StatusCode == HttpStatusCode.OK)
            {
                using var doc = JsonDocument.Parse(await releaseResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                var tag = doc.RootElement.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
                tag ??= doc.RootElement.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                tag ??= "0.0.0";
                var htmlUrl = doc.RootElement.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() : null;
                htmlUrl = string.IsNullOrWhiteSpace(htmlUrl) ? repoUrl + "/releases" : htmlUrl;
                return BuildCompareResult(currentVersion, tag, htmlUrl);
            }

            if (releaseResponse.StatusCode == HttpStatusCode.NotFound)
            {
                // No formal GitHub Releases (or repo private/missing): try git tags.
                using var tagsResponse = await SendGetAsync(http, apiBaseUrl.TrimEnd('/') + "/tags?per_page=1", cancellationToken).ConfigureAwait(false);
                if (tagsResponse.StatusCode == HttpStatusCode.OK)
                {
                    using var tagsDoc = JsonDocument.Parse(await tagsResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                    if (tagsDoc.RootElement.ValueKind == JsonValueKind.Array && tagsDoc.RootElement.GetArrayLength() > 0)
                    {
                        var tag = tagsDoc.RootElement[0].TryGetProperty("name", out var nameProp)
                            ? nameProp.GetString()
                            : null;
                        if (!string.IsNullOrWhiteSpace(tag))
                        {
                            var url = $"{repoUrl.TrimEnd('/')}/releases/tag/{Uri.EscapeDataString(tag)}";
                            return BuildCompareResult(currentVersion, tag, url);
                        }
                    }

                    return new UpdateCheckResult(UpdateStatus.NoPublicRelease, currentVersion, null, "",
                        repoUrl.TrimEnd('/') + "/releases",
                        $"v{currentVersion} · No releases published yet");
                }

                if (tagsResponse.StatusCode == HttpStatusCode.NotFound)
                {
                    return new UpdateCheckResult(UpdateStatus.NoPublicRelease, currentVersion, null, "",
                        repoUrl.TrimEnd('/'),
                        $"v{currentVersion} · Repo not public yet");
                }
            }

            return new UpdateCheckResult(UpdateStatus.Failed, currentVersion, null, "",
                repoUrl.TrimEnd('/') + "/releases",
                $"v{currentVersion} · Update check failed (HTTP {(int)releaseResponse.StatusCode})");
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult(UpdateStatus.Failed, currentVersion, null, "",
                repoUrl.TrimEnd('/') + "/releases",
                $"v{currentVersion} · Update check timed out");
        }
        catch (Exception)
        {
            return new UpdateCheckResult(UpdateStatus.Failed, currentVersion, null, "",
                repoUrl.TrimEnd('/') + "/releases",
                $"v{currentVersion} · Couldn't reach GitHub");
        }
    }

    private static async Task<HttpResponseMessage> SendGetAsync(HttpClient http, string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Monana-App", GetCurrentVersion()));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
    }

    private static UpdateCheckResult BuildCompareResult(string currentVersion, string tag, string url)
    {
        var comparison = CompareVersions(tag, currentVersion);
        if (comparison > 0)
        {
            return new UpdateCheckResult(UpdateStatus.UpdateAvailable, currentVersion, NormalizeDisplay(tag),
                tag, url, $"Update available: {tag}");
        }

        return new UpdateCheckResult(UpdateStatus.UpToDate, currentVersion, NormalizeDisplay(tag),
            tag, url, $"v{currentVersion} · Up to date");
    }

    private static string NormalizeDisplay(string tag) =>
        tag.TrimStart('v', 'V');

    /// <summary>
    /// Compares version strings such as "v1.2.0" and "1.1.9". Positive means latest is newer.
    /// </summary>
    public static int CompareVersions(string latestTag, string currentVersion)
    {
        var latestParts = ParseParts(latestTag);
        var currentParts = ParseParts(currentVersion);
        var length = Math.Max(latestParts.Length, currentParts.Length);

        for (var i = 0; i < length; i++)
        {
            var l = i < latestParts.Length ? latestParts[i] : 0;
            var c = i < currentParts.Length ? currentParts[i] : 0;
            if (l != c) return l.CompareTo(c);
        }
        return 0;
    }

    private static int[] ParseParts(string version)
    {
        var s = (version ?? "").Trim();
        while (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];

        var digits = new System.Text.StringBuilder();
        foreach (var ch in s)
        {
            if (char.IsDigit(ch) || ch == '.') digits.Append(ch);
            else break;
        }

        var segments = digits.ToString().Trim('.').Split('.', StringSplitOptions.RemoveEmptyEntries);
        var parts = new int[segments.Length];
        for (var i = 0; i < segments.Length; i++)
            int.TryParse(segments[i], out parts[i]);
        return parts;
    }
}

using System.Net.Http.Headers;
using System.Text.Json;

namespace Monica.Platform.Services;

public sealed record AppUpdateCheckResult(
    bool UpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string ReleaseNotes,
    bool IsSkipped);

/// <summary>
/// Checks GitHub Releases for newer versions of Monica Desktop with SemVer comparison
/// and skip-version support.
/// </summary>
public sealed class AppUpdateCheckerService(HttpClient httpClient)
{
    public const string DefaultReleasesApiUrl = "https://api.github.com/repos/Monica-Pass/Monica-by-Avalonia/releases/latest";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<AppUpdateCheckResult> CheckLatestAsync(
        string currentVersion,
        string? skippedVersion = null,
        string? releasesApiUrl = null,
        CancellationToken cancellationToken = default)
    {
        var url = string.IsNullOrWhiteSpace(releasesApiUrl) ? DefaultReleasesApiUrl : releasesApiUrl.Trim();
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.ParseAdd("Monica-Desktop-Updater/1.0");

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var dto = JsonSerializer.Deserialize<GitHubReleaseDto>(body, JsonOptions)
                  ?? throw new InvalidDataException("GitHub release payload was empty.");

        var latest = NormalizeVersion(dto.TagName ?? "");
        var current = NormalizeVersion(currentVersion);
        var skipped = !string.IsNullOrWhiteSpace(skippedVersion) &&
                      string.Equals(latest, NormalizeVersion(skippedVersion), StringComparison.OrdinalIgnoreCase);
        var isNewer = !skipped && CompareSemVer(latest, current) > 0;
        return new AppUpdateCheckResult(
            isNewer,
            current,
            latest,
            dto.HtmlUrl ?? "",
            dto.Body ?? "",
            skipped);
    }

    public static int CompareSemVer(string left, string right)
    {
        var a = ParseParts(left);
        var b = ParseParts(right);
        for (var i = 0; i < 3; i++)
        {
            var cmp = a.Numbers[i].CompareTo(b.Numbers[i]);
            if (cmp != 0)
            {
                return cmp;
            }
        }

        if (string.IsNullOrEmpty(a.PreRelease) && string.IsNullOrEmpty(b.PreRelease))
        {
            return 0;
        }

        if (string.IsNullOrEmpty(a.PreRelease))
        {
            return 1;
        }

        if (string.IsNullOrEmpty(b.PreRelease))
        {
            return -1;
        }

        return string.Compare(a.PreRelease, b.PreRelease, StringComparison.OrdinalIgnoreCase);
    }

    public static string NormalizeVersion(string raw)
    {
        var trimmed = (raw ?? "").Trim();
        return trimmed.StartsWith('v') || trimmed.StartsWith('V') ? trimmed[1..] : trimmed;
    }

    private static (int[] Numbers, string PreRelease) ParseParts(string version)
    {
        var normalized = NormalizeVersion(version);
        var dashIndex = normalized.IndexOf('-');
        var core = dashIndex >= 0 ? normalized[..dashIndex] : normalized;
        var pre = dashIndex >= 0 ? normalized[(dashIndex + 1)..] : "";
        var parts = core.Split('.');
        var nums = new int[3];
        for (var i = 0; i < Math.Min(3, parts.Length); i++)
        {
            _ = int.TryParse(parts[i], out nums[i]);
        }

        return (nums, pre);
    }

    private sealed record GitHubReleaseDto(string? TagName, string? HtmlUrl, string? Body);
}

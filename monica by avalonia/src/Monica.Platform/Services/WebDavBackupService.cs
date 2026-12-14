using System.Net;
using System.Text;
using Monica.Core.Models;
using WebDav;

namespace Monica.Platform.Services;

public static class WebDavEndpointPolicy
{
    public static void EnsureSecure(Uri baseUri)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        if (!string.Equals(baseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("WebDAV endpoints must use HTTPS.");
        }

        if (!string.IsNullOrEmpty(baseUri.UserInfo))
        {
            throw new InvalidOperationException("WebDAV credentials must not be embedded in the endpoint URI.");
        }
    }
}

public sealed partial class WebDavBackupService : IWebDavBackupService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly WebDavBackupTransferLimits _transferLimits;

    public WebDavBackupService(IHttpClientFactory httpClientFactory)
        : this(httpClientFactory, new WebDavBackupTransferLimits())
    {
    }

    public WebDavBackupService(
        IHttpClientFactory httpClientFactory,
        WebDavBackupTransferLimits transferLimits)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(transferLimits);
        if (transferLimits.MaximumTextBackupBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(transferLimits));
        }

        _httpClientFactory = httpClientFactory;
        _transferLimits = transferLimits;
    }

    public string NormalizeRemotePath(string rootPath, string relativePath)
    {
        var root = string.IsNullOrWhiteSpace(rootPath) ? "/" : rootPath.Trim();
        root = "/" + root.Trim('/');
        var normalizedRelative = string.IsNullOrWhiteSpace(relativePath)
            ? "/"
            : "/" + relativePath.Trim('/');
        EnsureSafeRemotePath(root, nameof(rootPath));
        EnsureSafeRemotePath(normalizedRelative, nameof(relativePath));
        if (root == "/")
        {
            return normalizedRelative;
        }

        if (normalizedRelative.Equals(root, StringComparison.Ordinal) ||
            normalizedRelative.StartsWith(root + "/", StringComparison.Ordinal))
        {
            return normalizedRelative;
        }

        return normalizedRelative == "/"
            ? root
            : $"{root}/{normalizedRelative.TrimStart('/')}";
    }

    public async Task<IReadOnlyList<RemoteFileEntry>> ListAsync(WebDavProfile profile, string relativePath, CancellationToken cancellationToken = default)
    {
        using var client = CreateClient(profile);
        var webDavClient = new WebDavClient(client);
        var path = NormalizeRemotePath(profile.RootPath, relativePath);
        var response = await webDavClient.Propfind(ToRequestPath(path)).ConfigureAwait(false);
        if (!response.IsSuccessful)
        {
            if (response.StatusCode == (int)HttpStatusCode.NotFound)
            {
                return [];
            }

            throw new InvalidOperationException($"WebDAV PROPFIND failed for '{path}' with status {(int)response.StatusCode}.");
        }

        return response.Resources
            .Select(resource => new RemoteFileEntry(resource.Uri ?? "", resource.IsCollection, resource.ContentLength, resource.LastModifiedDate))
            .ToList();
    }

    public async Task UploadTextAsync(WebDavProfile profile, string relativePath, string content, CancellationToken cancellationToken = default)
    {
        var contentLength = Encoding.UTF8.GetByteCount(content);
        if (contentLength > _transferLimits.MaximumTextBackupBytes)
        {
            throw new WebDavTextPayloadTooLargeException(
                _transferLimits.MaximumTextBackupBytes,
                contentLength);
        }

        using var client = CreateClient(profile);
        var path = NormalizeRemotePath(profile.RootPath, relativePath);
        await EnsureCollectionAsync(client, path, cancellationToken).ConfigureAwait(false);
        using var response = await SendWithRetryAsync(
            client,
            () => new HttpRequestMessage(HttpMethod.Put, ToRequestPath(path))
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            },
            cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"WebDAV PUT failed for '{path}' with status {(int)response.StatusCode}.");
        }
    }

    public async Task<string> DownloadTextAsync(WebDavProfile profile, string relativePath, CancellationToken cancellationToken = default)
    {
        using var client = CreateClient(profile);
        var path = NormalizeRemotePath(profile.RootPath, relativePath);
        using var response = await SendWithRetryAsync(
            client,
            () => new HttpRequestMessage(HttpMethod.Get, ToRequestPath(path)),
            cancellationToken,
            HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"WebDAV GET failed for '{path}' with status {(int)response.StatusCode}.");
        }

        var declaredLength = response.Content.Headers.ContentLength;
        if (declaredLength > _transferLimits.MaximumTextBackupBytes)
        {
            throw new WebDavTextPayloadTooLargeException(
                _transferLimits.MaximumTextBackupBytes,
                declaredLength);
        }

        return await ReadTextWithinLimitAsync(response.Content, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(WebDavProfile profile, string relativePath, CancellationToken cancellationToken = default)
    {
        using var client = CreateClient(profile);
        var webDavClient = new WebDavClient(client);
        var path = NormalizeRemotePath(profile.RootPath, relativePath);
        var response = await webDavClient.Delete(ToRequestPath(path)).ConfigureAwait(false);
        if (!response.IsSuccessful && response.StatusCode != (int)HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException($"WebDAV DELETE failed for '{path}' with status {(int)response.StatusCode}.");
        }
    }

    private HttpClient CreateClient(WebDavProfile profile)
    {
        WebDavEndpointPolicy.EnsureSecure(profile.BaseUri);
        var client = _httpClientFactory.CreateClient("webdav");
        client.BaseAddress = new Uri(profile.BaseUri.ToString().TrimEnd('/') + "/", UriKind.Absolute);
        if (!string.IsNullOrEmpty(profile.Username))
        {
            var credentials = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{profile.Username}:{profile.Password}"));
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", credentials);
        }

        return client;
    }

    private async Task EnsureCollectionAsync(HttpClient client, string normalizedPath, CancellationToken cancellationToken)
    {
        var slashIndex = normalizedPath.LastIndexOf('/');
        if (slashIndex <= 0)
        {
            return;
        }

        var segments = normalizedPath[..slashIndex]
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var collectionPath = "";
        for (var i = 0; i < segments.Length; i++)
        {
            collectionPath += "/" + segments[i];
            var isParentSegment = i < segments.Length - 1;
            using var response = await SendWithRetryAsync(
                client,
                () => new HttpRequestMessage(new HttpMethod("MKCOL"), ToRequestPath(collectionPath)),
                cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode ||
                response.StatusCode == HttpStatusCode.MethodNotAllowed ||
                response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect ||
                (isParentSegment && response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Conflict))
            {
                continue;
            }

            throw new InvalidOperationException($"WebDAV MKCOL failed for '{collectionPath}' with status {(int)response.StatusCode}.");
        }
    }

    private static async Task<HttpResponseMessage> SendWithRetryAsync(
        HttpClient client,
        Func<HttpRequestMessage> requestFactory,
        CancellationToken cancellationToken,
        HttpCompletionOption completionOption = HttpCompletionOption.ResponseContentRead)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            using var request = requestFactory();
            HttpResponseMessage? response = null;
            try
            {
                response = await client.SendAsync(request, completionOption, cancellationToken).ConfigureAwait(false);
                if (attempt >= maxAttempts || !IsTransientStatus(response.StatusCode))
                {
                    return response;
                }

                var delay = ResolveRetryDelay(response, attempt);
                response.Dispose();
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException) when (attempt < maxAttempts)
            {
                response?.Dispose();
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static bool IsTransientStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway or
            HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    private static TimeSpan ResolveRetryDelay(HttpResponseMessage response, int attempt)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
        {
            return delta <= TimeSpan.FromSeconds(5) ? delta : TimeSpan.FromSeconds(5);
        }

        if (retryAfter?.Date is { } date)
        {
            var remaining = date - DateTimeOffset.UtcNow;
            if (remaining > TimeSpan.Zero)
            {
                return remaining <= TimeSpan.FromSeconds(5) ? remaining : TimeSpan.FromSeconds(5);
            }
        }

        return TimeSpan.FromMilliseconds(250 * attempt);
    }

    private static string ToRequestPath(string normalizedPath) => normalizedPath.TrimStart('/');

    private static void EnsureSafeRemotePath(string path, string parameterName)
    {
        if (path.Contains('\\'))
        {
            throw new ArgumentException("WebDAV paths must use forward slashes.", parameterName);
        }

        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var decoded = segment;
            for (var pass = 0; pass < 3; pass++)
            {
                var next = Uri.UnescapeDataString(decoded);
                if (string.Equals(next, decoded, StringComparison.Ordinal))
                {
                    break;
                }

                decoded = next;
            }

            if (decoded is "." or ".." ||
                decoded.Contains('/') ||
                decoded.Contains('\\') ||
                decoded.Any(char.IsControl))
            {
                throw new ArgumentException("WebDAV paths cannot contain escaping or control segments.", parameterName);
            }
        }
    }
}

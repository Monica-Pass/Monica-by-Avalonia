using System.Net.Http.Headers;
using System.Text.Json;

namespace Monica.Platform.Services;

/// <summary>
/// Microsoft OneDrive full encrypted backup client using Microsoft Graph DriveItem APIs
/// under the dedicated Monica backup folder.
/// </summary>
public sealed class OneDriveFullBackupService(HttpClient httpClient)
{
    private const string GraphRoot = "https://graph.microsoft.com/v1.0/me/drive/root:";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<CloudBackupFileEntry> UploadBackupAsync(
        string accessToken,
        string fileName,
        byte[] encryptedPayload,
        string folderPath = "/Apps/Monica/Backups",
        CancellationToken cancellationToken = default)
    {
        EnsureToken(accessToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(encryptedPayload);

        var normalizedFolder = NormalizeFolderPath(folderPath);
        var url = $"{GraphRoot}{normalizedFolder}/{Uri.EscapeDataString(fileName.Trim())}:/content";
        using var request = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = new ByteArrayContent(encryptedPayload)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken.Trim());

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var dto = JsonSerializer.Deserialize<OneDriveItemDto>(body, JsonOptions)
                  ?? throw new InvalidDataException("OneDrive upload returned an empty response.");
        return ToEntry(dto);
    }

    public async Task<IReadOnlyList<CloudBackupFileEntry>> ListBackupsAsync(
        string accessToken,
        string folderPath = "/Apps/Monica/Backups",
        CancellationToken cancellationToken = default)
    {
        EnsureToken(accessToken);
        var normalizedFolder = NormalizeFolderPath(folderPath);
        var url = $"{GraphRoot}{normalizedFolder}:/children?$select=id,name,size,lastModifiedDateTime&$orderby=lastModifiedDateTime%20desc";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken.Trim());

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return [];
        }

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var list = JsonSerializer.Deserialize<OneDriveItemListDto>(body, JsonOptions);
        return list?.Value?.Select(ToEntry).ToArray() ?? [];
    }

    public async Task<byte[]> DownloadBackupAsync(
        string accessToken,
        string itemId,
        CancellationToken cancellationToken = default)
    {
        EnsureToken(accessToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        var url = $"https://graph.microsoft.com/v1.0/me/drive/items/{Uri.EscapeDataString(itemId.Trim())}/content";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken.Trim());

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteBackupAsync(
        string accessToken,
        string itemId,
        CancellationToken cancellationToken = default)
    {
        EnsureToken(accessToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        var url = $"https://graph.microsoft.com/v1.0/me/drive/items/{Uri.EscapeDataString(itemId.Trim())}";
        using var request = new HttpRequestMessage(HttpMethod.Delete, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken.Trim());

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    private static string NormalizeFolderPath(string folderPath)
    {
        var trimmed = (folderPath ?? "").Trim().Replace('\\', '/').Trim('/');
        return string.IsNullOrEmpty(trimmed) ? "/Apps/Monica/Backups" : "/" + trimmed;
    }

    private static void EnsureToken(string accessToken)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            throw new ArgumentException("OneDrive OAuth access token is required.", nameof(accessToken));
        }
    }

    private static CloudBackupFileEntry ToEntry(OneDriveItemDto dto)
    {
        DateTimeOffset? modified = DateTimeOffset.TryParse(dto.LastModifiedDateTime, out var parsed) ? parsed : null;
        return new CloudBackupFileEntry(dto.Id ?? "", dto.Name ?? "", dto.Size, modified);
    }

    private sealed record OneDriveItemListDto(List<OneDriveItemDto>? Value);
    private sealed record OneDriveItemDto(string? Id, string? Name, long Size, string? LastModifiedDateTime);
}

using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Monica.Platform.Services;

public sealed record CloudBackupFileEntry(
    string Id,
    string Name,
    long SizeBytes,
    DateTimeOffset? ModifiedAtUtc);

/// <summary>
/// Google Drive per-file OAuth backup client for uploading, listing, downloading, and pruning
/// encrypted Monica backups in a dedicated Drive folder.
/// </summary>
public sealed class GoogleDriveBackupService(HttpClient httpClient)
{
    private const string FilesEndpoint = "https://www.googleapis.com/drive/v3/files";
    private const string UploadEndpoint = "https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart&fields=id,name,size,modifiedTime";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<CloudBackupFileEntry> UploadBackupAsync(
        string accessToken,
        string fileName,
        byte[] encryptedPayload,
        string? parentFolderId = null,
        CancellationToken cancellationToken = default)
    {
        EnsureToken(accessToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(encryptedPayload);

        var metadata = parentFolderId is { Length: > 0 }
            ? JsonSerializer.Serialize(new { name = fileName.Trim(), parents = new[] { parentFolderId.Trim() } }, JsonOptions)
            : JsonSerializer.Serialize(new { name = fileName.Trim() }, JsonOptions);

        using var multipart = new MultipartContent("related");
        var metadataContent = new StringContent(metadata, Encoding.UTF8, "application/json");
        var fileContent = new ByteArrayContent(encryptedPayload);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        multipart.Add(metadataContent);
        multipart.Add(fileContent);

        using var request = new HttpRequestMessage(HttpMethod.Post, UploadEndpoint) { Content = multipart };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken.Trim());

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var dto = JsonSerializer.Deserialize<DriveFileDto>(body, JsonOptions)
                  ?? throw new InvalidDataException("Google Drive upload returned an empty response.");
        return ToEntry(dto);
    }

    public async Task<IReadOnlyList<CloudBackupFileEntry>> ListBackupsAsync(
        string accessToken,
        string? parentFolderId = null,
        string namePrefix = "monica_",
        CancellationToken cancellationToken = default)
    {
        EnsureToken(accessToken);
        var clauses = new List<string> { "trashed = false" };
        if (!string.IsNullOrWhiteSpace(parentFolderId))
        {
            clauses.Add($"'{EscapeQueryLiteral(parentFolderId.Trim())}' in parents");
        }

        if (!string.IsNullOrWhiteSpace(namePrefix))
        {
            clauses.Add($"name contains '{EscapeQueryLiteral(namePrefix.Trim())}'");
        }

        var query = Uri.EscapeDataString(string.Join(" and ", clauses));
        var url = $"{FilesEndpoint}?q={query}&orderBy=modifiedTime%20desc&fields=files(id,name,size,modifiedTime)";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken.Trim());

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var list = JsonSerializer.Deserialize<DriveFileListDto>(body, JsonOptions);
        return list?.Files?.Select(ToEntry).ToArray() ?? [];
    }

    public async Task<byte[]> DownloadBackupAsync(
        string accessToken,
        string fileId,
        CancellationToken cancellationToken = default)
    {
        EnsureToken(accessToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);
        var url = $"{FilesEndpoint}/{Uri.EscapeDataString(fileId.Trim())}?alt=media";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken.Trim());

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteBackupAsync(
        string accessToken,
        string fileId,
        CancellationToken cancellationToken = default)
    {
        EnsureToken(accessToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);
        var url = $"{FilesEndpoint}/{Uri.EscapeDataString(fileId.Trim())}";
        using var request = new HttpRequestMessage(HttpMethod.Delete, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken.Trim());

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    private static void EnsureToken(string accessToken)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            throw new ArgumentException("Google Drive OAuth access token is required.", nameof(accessToken));
        }
    }

    private static string EscapeQueryLiteral(string value) => value.Replace("\\", "\\\\").Replace("'", "\\'");

    private static CloudBackupFileEntry ToEntry(DriveFileDto dto)
    {
        _ = long.TryParse(dto.Size, out var size);
        DateTimeOffset? modified = DateTimeOffset.TryParse(dto.ModifiedTime, out var parsed) ? parsed : null;
        return new CloudBackupFileEntry(dto.Id ?? "", dto.Name ?? "", size, modified);
    }

    private sealed record DriveFileListDto(List<DriveFileDto>? Files);
    private sealed record DriveFileDto(string? Id, string? Name, string? Size, string? ModifiedTime);
}

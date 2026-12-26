using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Monica.Core.MonicaCloud;

namespace Monica.Platform.MonicaCloud;

public sealed class MonicaCloudAuthState
{
    public MonicaCloudAuthState(string accessToken, string refreshToken)
    {
        AccessToken = accessToken;
        RefreshToken = refreshToken;
    }

    public string AccessToken { get; }
    public string RefreshToken { get; }
}

public sealed class MonicaCloudLoginResult : IDisposable
{
    private bool _disposed;

    public MonicaCloudLoginResult(MonicaCloudTokenResponse tokenResponse, byte[] userKey)
    {
        TokenResponse = tokenResponse;
        UserKey = userKey;
    }

    public MonicaCloudTokenResponse TokenResponse { get; }
    public byte[] UserKey { get; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        System.Security.Cryptography.CryptographicOperations.ZeroMemory(UserKey);
        _disposed = true;
    }
}

public sealed class MonicaCloudApiClient : IDisposable
{
    private const long MaxJsonBytes = 32 * 1024 * 1024;
    private const string ApiPrefix = "api/v1/";

    private readonly Uri _baseUri;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly Action<MonicaCloudTokenResponse?>? _onSessionUpdated;
    private MonicaCloudAuthState? _auth;

    public MonicaCloudApiClient(
        string serverUrl,
        HttpMessageHandler? handler = null,
        Action<MonicaCloudTokenResponse?>? onSessionUpdated = null)
    {
        _baseUri = MonicaCloudEndpointPolicy.ValidateBaseAddress(serverUrl);
        _onSessionUpdated = onSessionUpdated;
        if (handler is not null)
        {
            _httpClient = new HttpClient(handler, disposeHandler: false)
            {
                Timeout = TimeSpan.FromSeconds(60),
                MaxResponseContentBufferSize = MaxJsonBytes
            };
            _ownsHttpClient = true;
        }
        else
        {
            var sockets = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.Brotli | DecompressionMethods.Deflate | DecompressionMethods.GZip,
                ConnectTimeout = TimeSpan.FromSeconds(15),
                PooledConnectionLifetime = TimeSpan.FromMinutes(10)
            };
            _httpClient = new HttpClient(sockets, disposeHandler: true)
            {
                Timeout = TimeSpan.FromSeconds(60),
                MaxResponseContentBufferSize = MaxJsonBytes
            };
            _ownsHttpClient = true;
        }
    }

    public Uri BaseUri => _baseUri;
    public MonicaCloudAuthState? CurrentAuth => Volatile.Read(ref _auth);

    public void SetSession(string accessToken, string refreshToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);
        Volatile.Write(ref _auth, new MonicaCloudAuthState(accessToken, refreshToken));
    }

    public void ClearSession() => Volatile.Write(ref _auth, null);

    public Task<MonicaCloudServerConfig> GetConfigAsync(CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Get, "config", MonicaCloudJsonContext.Default.MonicaCloudServerConfig, authenticated: false, ct);

    public async Task<MonicaCloudKdfParameters> PreloginAsync(string email, CancellationToken ct = default)
    {
        var response = await SendJsonAsync(
            HttpMethod.Post,
            "accounts/prelogin",
            new MonicaCloudPreloginRequest(MonicaCloudCrypto.NormalizeEmail(email)),
            MonicaCloudJsonContext.Default.MonicaCloudPreloginRequest,
            MonicaCloudJsonContext.Default.MonicaCloudKdfResponse,
            authenticated: false,
            ct);
        return response.ToParameters();
    }

    public async Task<MonicaCloudRegisterResponse> RegisterAsync(
        string email,
        string name,
        string masterPassword,
        MonicaCloudKdfParameters kdf,
        CancellationToken ct = default)
    {
        var validated = MonicaCloudKdfPolicy.Validate(kdf);
        var normalizedEmail = MonicaCloudCrypto.NormalizeEmail(email);
        using var masterKeys = MonicaCloudCrypto.DeriveMasterKeys(normalizedEmail, masterPassword, validated);
        var userKey = MonicaCloudCrypto.GenerateKey();
        string protectedUserKey;
        try
        {
            protectedUserKey = MonicaCloudCrypto.WrapUserKey(masterKeys.WrapKey, userKey);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(userKey);
        }

        return await SendJsonAsync(
            HttpMethod.Post,
            "accounts/register",
            new MonicaCloudRegisterRequest(
                normalizedEmail,
                name.Trim(),
                masterKeys.AuthHash,
                (int)validated.Type,
                validated.Iterations,
                validated.MemoryKib,
                validated.Parallelism,
                protectedUserKey),
            MonicaCloudJsonContext.Default.MonicaCloudRegisterRequest,
            MonicaCloudJsonContext.Default.MonicaCloudRegisterResponse,
            authenticated: false,
            ct);
    }

    public async Task<MonicaCloudLoginResult> LoginAsync(
        string email,
        string masterPassword,
        MonicaCloudDeviceInfo device,
        string? twoFactorToken = null,
        CancellationToken ct = default)
    {
        var normalizedEmail = MonicaCloudCrypto.NormalizeEmail(email);
        var kdf = await PreloginAsync(normalizedEmail, ct);
        using var masterKeys = MonicaCloudCrypto.DeriveMasterKeys(normalizedEmail, masterPassword, kdf);
        var tokenResponse = await SendJsonAsync(
            HttpMethod.Post,
            "auth/token",
            new MonicaCloudPasswordTokenRequest("password", normalizedEmail, masterKeys.AuthHash, device, twoFactorToken),
            MonicaCloudJsonContext.Default.MonicaCloudPasswordTokenRequest,
            MonicaCloudJsonContext.Default.MonicaCloudTokenResponse,
            authenticated: false,
            ct);

        var userKey = MonicaCloudCrypto.UnwrapUserKey(masterKeys.WrapKey, tokenResponse.ProtectedUserKey);
        SetSession(tokenResponse.AccessToken, tokenResponse.RefreshToken);
        _onSessionUpdated?.Invoke(tokenResponse);
        return new MonicaCloudLoginResult(tokenResponse, userKey);
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        try
        {
            if (CurrentAuth is not null)
            {
                await SendJsonAsync(
                    HttpMethod.Post,
                    "auth/logout",
                    new MonicaCloudEmptyRequest(),
                    MonicaCloudJsonContext.Default.MonicaCloudEmptyRequest,
                    MonicaCloudJsonContext.Default.MonicaCloudEmptyRequest,
                    authenticated: true,
                    ct);
            }
        }
        finally
        {
            ClearSession();
            _onSessionUpdated?.Invoke(null);
        }
    }

    public Task<MonicaCloudProfile> GetProfileAsync(CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Get, "accounts/profile", MonicaCloudJsonContext.Default.MonicaCloudProfile, authenticated: true, ct);

    public Task<MonicaCloudRevisionDateResponse> GetRevisionDateAsync(CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Get, "accounts/revision-date", MonicaCloudJsonContext.Default.MonicaCloudRevisionDateResponse, authenticated: true, ct);

    public Task<MonicaCloudSyncResponse> SyncAsync(string? since = null, CancellationToken ct = default)
    {
        var path = string.IsNullOrEmpty(since)
            ? "sync"
            : $"sync?since={Uri.EscapeDataString(since)}";
        return SendJsonAsync(HttpMethod.Get, path, MonicaCloudJsonContext.Default.MonicaCloudSyncResponse, authenticated: true, ct);
    }

    public Task<MonicaCloudItemRecord> CreateItemAsync(MonicaCloudItemWriteRequest request, CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Post, "items", request, MonicaCloudJsonContext.Default.MonicaCloudItemWriteRequest, MonicaCloudJsonContext.Default.MonicaCloudItemRecord, authenticated: true, ct);

    public Task<MonicaCloudItemRecord> UpdateItemAsync(string id, MonicaCloudItemWriteRequest request, CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Put, $"items/{Uri.EscapeDataString(id)}", request, MonicaCloudJsonContext.Default.MonicaCloudItemWriteRequest, MonicaCloudJsonContext.Default.MonicaCloudItemRecord, authenticated: true, ct);

    public Task<MonicaCloudItemRecord> TrashItemAsync(string id, CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Post, $"items/{Uri.EscapeDataString(id)}/trash", new MonicaCloudEmptyRequest(), MonicaCloudJsonContext.Default.MonicaCloudEmptyRequest, MonicaCloudJsonContext.Default.MonicaCloudItemRecord, authenticated: true, ct);

    public Task<MonicaCloudItemRecord> RestoreItemAsync(string id, CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Post, $"items/{Uri.EscapeDataString(id)}/restore", new MonicaCloudEmptyRequest(), MonicaCloudJsonContext.Default.MonicaCloudEmptyRequest, MonicaCloudJsonContext.Default.MonicaCloudItemRecord, authenticated: true, ct);

    public async Task DeleteItemAsync(string id, CancellationToken ct = default) =>
        await SendJsonAsync(HttpMethod.Delete, $"items/{Uri.EscapeDataString(id)}", MonicaCloudJsonContext.Default.MonicaCloudEmptyRequest, authenticated: true, ct);

    public Task<MonicaCloudImportResponse> ImportItemsAsync(MonicaCloudImportRequest request, CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Post, "items/import", request, MonicaCloudJsonContext.Default.MonicaCloudImportRequest, MonicaCloudJsonContext.Default.MonicaCloudImportResponse, authenticated: true, ct);

    public Task<MonicaCloudBulkResponse> BulkActionAsync(MonicaCloudBulkRequest request, CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Post, "items/bulk", request, MonicaCloudJsonContext.Default.MonicaCloudBulkRequest, MonicaCloudJsonContext.Default.MonicaCloudBulkResponse, authenticated: true, ct);

    public Task<MonicaCloudFolderRecord> CreateFolderAsync(string encryptedName, CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Post, "folders", new MonicaCloudFolderWriteRequest(encryptedName), MonicaCloudJsonContext.Default.MonicaCloudFolderWriteRequest, MonicaCloudJsonContext.Default.MonicaCloudFolderRecord, authenticated: true, ct);

    public Task<MonicaCloudFolderRecord> UpdateFolderAsync(string id, string encryptedName, CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Put, $"folders/{Uri.EscapeDataString(id)}", new MonicaCloudFolderWriteRequest(encryptedName), MonicaCloudJsonContext.Default.MonicaCloudFolderWriteRequest, MonicaCloudJsonContext.Default.MonicaCloudFolderRecord, authenticated: true, ct);

    public async Task DeleteFolderAsync(string id, CancellationToken ct = default) =>
        await SendJsonAsync(HttpMethod.Delete, $"folders/{Uri.EscapeDataString(id)}", MonicaCloudJsonContext.Default.MonicaCloudEmptyRequest, authenticated: true, ct);

    public Task<MonicaCloudAttachmentRegisterResponse> RegisterAttachmentAsync(
        string itemId,
        MonicaCloudAttachmentRegisterRequest request,
        CancellationToken ct = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            $"items/{Uri.EscapeDataString(itemId)}/attachments",
            request,
            MonicaCloudJsonContext.Default.MonicaCloudAttachmentRegisterRequest,
            MonicaCloudJsonContext.Default.MonicaCloudAttachmentRegisterResponse,
            authenticated: true,
            ct);

    public async Task<MonicaCloudItemRecord> UploadAttachmentAsync(
        string itemId,
        string attachmentId,
        Stream encryptedStream,
        long contentLength,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(encryptedStream);
        return await SendWithAuthRetryAsync(
            async token =>
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Put,
                    BuildUri($"items/{Uri.EscapeDataString(itemId)}/attachments/{Uri.EscapeDataString(attachmentId)}"));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                var content = new StreamContent(encryptedStream);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                content.Headers.ContentLength = contentLength;
                request.Content = content;
                return await _httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
            },
            MonicaCloudJsonContext.Default.MonicaCloudItemRecord,
            ct);
    }

    public async Task<Stream> DownloadAttachmentAsync(string itemId, string attachmentId, CancellationToken ct = default)
    {
        var response = await SendRawWithAuthRetryAsync(
            async token =>
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Get,
                    BuildUri($"items/{Uri.EscapeDataString(itemId)}/attachments/{Uri.EscapeDataString(attachmentId)}"));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                return await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            },
            ct);
        return new ResponseOwningStream(response, await response.Content.ReadAsStreamAsync(ct));
    }

    public async Task DeleteAttachmentAsync(string itemId, string attachmentId, CancellationToken ct = default) =>
        await SendJsonAsync(
            HttpMethod.Delete,
            $"items/{Uri.EscapeDataString(itemId)}/attachments/{Uri.EscapeDataString(attachmentId)}",
            MonicaCloudJsonContext.Default.MonicaCloudEmptyRequest,
            authenticated: true,
            ct);

    public async Task RefreshAsync(string staleAccessToken, CancellationToken ct = default)
    {
        await _refreshLock.WaitAsync(ct);
        try
        {
            var current = CurrentAuth;
            if (current is null)
            {
                throw new MonicaCloudApiException(401, "unauthorized", "Not logged in.");
            }

            if (!string.Equals(current.AccessToken, staleAccessToken, StringComparison.Ordinal))
            {
                return;
            }

            try
            {
                var next = await SendJsonAsync(
                    HttpMethod.Post,
                    "auth/token",
                    new MonicaCloudRefreshTokenRequest("refresh_token", current.RefreshToken),
                    MonicaCloudJsonContext.Default.MonicaCloudRefreshTokenRequest,
                    MonicaCloudJsonContext.Default.MonicaCloudTokenResponse,
                    authenticated: false,
                    ct);
                SetSession(next.AccessToken, next.RefreshToken);
                _onSessionUpdated?.Invoke(next);
            }
            catch (MonicaCloudApiException ex) when (ex.StatusCode is 401 or 403)
            {
                if (ReferenceEquals(CurrentAuth, current))
                {
                    ClearSession();
                    _onSessionUpdated?.Invoke(null);
                }

                throw;
            }
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public void Dispose()
    {
        _refreshLock.Dispose();
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private Uri BuildUri(string relativePath) => new(_baseUri, $"{ApiPrefix}{relativePath}");

    private Task<TResponse> SendJsonAsync<TResponse>(
        HttpMethod method,
        string path,
        JsonTypeInfo<TResponse> responseTypeInfo,
        bool authenticated,
        CancellationToken ct) =>
        SendJsonAsync<MonicaCloudEmptyRequest, TResponse>(method, path, null, null, responseTypeInfo, authenticated, ct);

    private async Task<TResponse> SendJsonAsync<TRequest, TResponse>(
        HttpMethod method,
        string path,
        TRequest? body,
        JsonTypeInfo<TRequest>? requestTypeInfo,
        JsonTypeInfo<TResponse> responseTypeInfo,
        bool authenticated,
        CancellationToken ct)
    {
        if (!authenticated)
        {
            using var request = BuildJsonRequest(method, path, body, requestTypeInfo, accessToken: null);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
            return await ReadJsonResponseAsync(response, responseTypeInfo, ct);
        }

        return await SendWithAuthRetryAsync(
            async token =>
            {
                using var request = BuildJsonRequest(method, path, body, requestTypeInfo, token);
                return await _httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
            },
            responseTypeInfo,
            ct);
    }

    private async Task<TResponse> SendWithAuthRetryAsync<TResponse>(
        Func<string, Task<HttpResponseMessage>> send,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken ct)
    {
        using var response = await SendRawWithAuthRetryAsync(send, ct);
        return await ReadJsonResponseAsync(response, responseTypeInfo, ct);
    }

    private async Task<HttpResponseMessage> SendRawWithAuthRetryAsync(
        Func<string, Task<HttpResponseMessage>> send,
        CancellationToken ct)
    {
        var auth = CurrentAuth ?? throw new MonicaCloudApiException(401, "unauthorized", "Not logged in.");
        var response = await send(auth.AccessToken);
        if (response.StatusCode != HttpStatusCode.Unauthorized)
        {
            if (!response.IsSuccessStatusCode)
            {
                using (response)
                {
                    throw await ReadErrorAsync(response, ct);
                }
            }

            return response;
        }

        response.Dispose();
        await RefreshAsync(auth.AccessToken, ct);
        var refreshed = CurrentAuth ?? throw new MonicaCloudApiException(401, "unauthorized", "Session expired.");
        var retry = await send(refreshed.AccessToken);
        if (!retry.IsSuccessStatusCode)
        {
            using (retry)
            {
                throw await ReadErrorAsync(retry, ct);
            }
        }

        return retry;
    }

    private HttpRequestMessage BuildJsonRequest<TRequest>(
        HttpMethod method,
        string path,
        TRequest? body,
        JsonTypeInfo<TRequest>? requestTypeInfo,
        string? accessToken)
    {
        var request = new HttpRequestMessage(method, BuildUri(path));
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        if (body is not null && requestTypeInfo is not null)
        {
            var json = JsonSerializer.Serialize(body, requestTypeInfo);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return request;
    }

    private static async Task<TResponse> ReadJsonResponseAsync<TResponse>(
        HttpResponseMessage response,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw await ReadErrorAsync(response, ct);
        }

        var text = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(text))
        {
            text = "{}";
        }

        return JsonSerializer.Deserialize(text, responseTypeInfo)
            ?? throw new MonicaCloudProtocolException("Server returned an empty JSON payload.");
    }

    private static async Task<MonicaCloudApiException> ReadErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        var text = await response.Content.ReadAsStringAsync(ct);
        MonicaCloudErrorResponse? error = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            try
            {
                error = JsonSerializer.Deserialize(text, MonicaCloudJsonContext.Default.MonicaCloudErrorResponse);
            }
            catch (JsonException)
            {
                // Fall back to HTTP status text when a reverse proxy emits HTML/plain text.
            }
        }

        var code = error?.Error ?? "http";
        var message = error?.Message ?? response.ReasonPhrase ?? $"HTTP {status}";
        if (status == 401 && string.Equals(code, "two_factor_required", StringComparison.Ordinal))
        {
            return new MonicaCloudTwoFactorRequiredException(message);
        }

        if (status == 403 && string.Equals(code, "email_not_verified", StringComparison.Ordinal))
        {
            return new MonicaCloudEmailNotVerifiedException(message);
        }

        if (status == 409 && string.Equals(code, "conflict", StringComparison.Ordinal))
        {
            MonicaCloudItemRecord? current = null;
            if (error?.Current is { ValueKind: JsonValueKind.Object } currentElement)
            {
                current = currentElement.Deserialize(MonicaCloudJsonContext.Default.MonicaCloudItemRecord);
            }

            return new MonicaCloudConflictException(message, current);
        }

        return new MonicaCloudApiException(status, code, message);
    }

    private sealed class ResponseOwningStream(HttpResponseMessage response, Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                response.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

using System.Net;
using System.Text;
using System.Text.Json;
using Monica.Core.MonicaCloud;
using Monica.Core.Services;
using Monica.Platform.MonicaCloud;

namespace Monica.Tests;

public sealed class MonicaCloudApiClientTests
{
    [Fact]
    public async Task Login_HandlesTwoFactorEmailVerificationAndSingleFlightRefresh()
    {
        const string email = "user@example.com";
        const string password = "correct-horse-battery";
        var kdf = new MonicaCloudKdfParameters(MonicaCloudKdfType.Pbkdf2Sha256, 100_000);
        using var keys = MonicaCloudCrypto.DeriveMasterKeys(email, password, kdf);
        var userKey = MonicaCloudCrypto.GenerateKey();
        var protectedUserKey = MonicaCloudCrypto.WrapUserKey(keys.WrapKey, userKey);

        var refreshCalls = 0;
        var handler = new StubHandler(async (request, ct) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/accounts/prelogin", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, """{"kdf":0,"kdfIterations":100000,"kdfMemoryKib":null,"kdfParallelism":null}""");
            }

            if (path.EndsWith("/auth/token", StringComparison.Ordinal))
            {
                var body = await request.Content!.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.GetProperty("grantType").GetString() == "password")
                {
                    if (!doc.RootElement.TryGetProperty("twoFactorToken", out _))
                    {
                        return Json(HttpStatusCode.Unauthorized, """{"error":"two_factor_required","message":"2FA required"}""");
                    }

                    return Json(HttpStatusCode.OK, $$"""
                        {"accessToken":"access-1","expiresIn":7200,"tokenType":"Bearer","refreshToken":"refresh-1","protectedUserKey":"{{protectedUserKey}}","kdf":0,"kdfIterations":100000,"kdfMemoryKib":null,"kdfParallelism":null,"account":{"id":"u1","email":"{{email}}","name":"User","role":"user"},"deviceId":"d1"}
                        """);
                }

                Interlocked.Increment(ref refreshCalls);
                await Task.Delay(50);
                return Json(HttpStatusCode.OK, $$"""
                    {"accessToken":"access-2","expiresIn":7200,"tokenType":"Bearer","refreshToken":"refresh-2","protectedUserKey":"{{protectedUserKey}}","kdf":0,"kdfIterations":100000,"kdfMemoryKib":null,"kdfParallelism":null,"account":{"id":"u1","email":"{{email}}","name":"User","role":"user"},"deviceId":"d1"}
                    """);
            }

            if (path.EndsWith("/accounts/revision-date", StringComparison.Ordinal))
            {
                return request.Headers.Authorization?.Parameter == "access-1"
                    ? Json(HttpStatusCode.Unauthorized, """{"error":"unauthorized","message":"expired"}""")
                    : Json(HttpStatusCode.OK, """{"revisionDate":"2026-12-26T05:00:00.123456Z"}""");
            }

            return Json(HttpStatusCode.NotFound, """{"error":"not_found","message":"missing"}""");
        });

        var updatedTokens = new List<string?>();
        using var client = new MonicaCloudApiClient("https://cloud.example.com", handler, token => updatedTokens.Add(token?.AccessToken));
        var device = new MonicaCloudDeviceInfo("dev-1", "Desktop", "desktop", "0.5.2");

        await Assert.ThrowsAsync<MonicaCloudTwoFactorRequiredException>(() => client.LoginAsync(email, password, device));

        using var login = await client.LoginAsync(email, password, device, twoFactorToken: "123456");
        Assert.Equal(userKey, login.UserKey);

        // Two concurrent 401 calls must trigger exactly one refresh rotation.
        var results = await Task.WhenAll(client.GetRevisionDateAsync(), client.GetRevisionDateAsync());
        Assert.All(results, r => Assert.Equal("2026-12-26T05:00:00.123456Z", r.RevisionDate));
        Assert.Equal(1, refreshCalls);
        Assert.Equal(["access-1", "access-2"], updatedTokens);
    }

    [Fact]
    public async Task ConflictAndEmailVerificationErrors_PreserveTypedDetails()
    {
        var handler = new StubHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/items/item-1", StringComparison.Ordinal))
            {
                return Task.FromResult(Json(HttpStatusCode.Conflict, """
                    {"error":"conflict","message":"modified elsewhere","current":{"id":"item-1","type":1,"folderId":null,"favorite":false,"key":"1.k","data":"1.d","attachments":[],"creationDate":"2026-12-26T00:00:00.000000Z","revisionDate":"2026-12-26T01:00:00.654321Z","deletedDate":null,"archivedDate":null}}
                    """));
            }

            return Task.FromResult(Json(HttpStatusCode.Forbidden, """{"error":"email_not_verified","message":"verify email"}"""));
        });

        using var client = new MonicaCloudApiClient("https://cloud.example.com", handler);
        client.SetSession("access-1", "refresh-1");

        var conflict = await Assert.ThrowsAsync<MonicaCloudConflictException>(() =>
            client.UpdateItemAsync("item-1", new MonicaCloudItemWriteRequest(1, null, false, "1.k", "1.d", false, "2026-12-26T00:00:00.000000Z")));
        Assert.Equal(409, conflict.StatusCode);
        Assert.Equal("2026-12-26T01:00:00.654321Z", conflict.CurrentItem?.RevisionDate);

        await Assert.ThrowsAsync<MonicaCloudEmailNotVerifiedException>(() => client.GetProfileAsync());
    }

    [Fact]
    public async Task AttachmentUploadAndDownload_RoundTripMcb1Streams()
    {
        byte[]? storedBlob = null;
        var blobKey = MonicaCloudCrypto.GenerateKey();
        var plaintext = Encoding.UTF8.GetBytes("monica-cloud-desktop-attachment");
        var encrypted = MonicaCloudCrypto.EncryptBlob(blobKey, plaintext);

        var handler = new StubHandler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Put)
            {
                storedBlob = await request.Content!.ReadAsByteArrayAsync(ct);
                Assert.Equal(encrypted.Length, request.Content.Headers.ContentLength);
                return Json(HttpStatusCode.OK, """
                    {"id":"item-1","type":1,"folderId":null,"favorite":false,"key":"1.k","data":"1.d","attachments":[],"creationDate":"2026-12-26T00:00:00.000000Z","revisionDate":"2026-12-26T01:00:00.000000Z","deletedDate":null,"archivedDate":null}
                    """);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(storedBlob!)
            };
        });

        using var client = new MonicaCloudApiClient("https://cloud.example.com", handler);
        client.SetSession("access-1", "refresh-1");

        using var uploadStream = new MemoryStream(encrypted);
        var updated = await client.UploadAttachmentAsync("item-1", "att-1", uploadStream, encrypted.Length);
        Assert.Equal("item-1", updated.Id);

        using var downloaded = await client.DownloadAttachmentAsync("item-1", "att-1");
        using var decrypted = new MemoryStream();
        MonicaCloudCrypto.DecryptBlob(blobKey, downloaded, decrypted);
        Assert.Equal(plaintext, decrypted.ToArray());
    }

    [Fact]
    public void SessionManager_ClearsLeasesOnVaultLock()
    {
        var vault = new VaultSessionService();
        vault.MarkUnlocked();
        using var manager = new MonicaCloudSessionManager(vault);
        using var secrets = new MonicaCloudAccountSecrets("a1", "r1", Enumerable.Repeat((byte)0x22, 32).ToArray(), "u1", "user@example.com");

        manager.Open(secrets, DateTimeOffset.UtcNow.AddHours(2));
        Assert.True(manager.HasSession);
        Assert.True(manager.TryCreateLease(out var lease));
        Assert.NotNull(lease);
        Assert.Equal("a1", lease!.Secrets.AccessToken);

        vault.MarkLocked();
        Assert.False(manager.HasSession);
        Assert.Throws<ObjectDisposedException>(() => lease.Secrets);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }
}

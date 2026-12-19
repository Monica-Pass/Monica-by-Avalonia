using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Monica.Platform.Services;

namespace Monica.Tests;

public sealed class BrowserBridgeServiceTests
{
    private const string OfficialExtensionOrigin = "chrome-extension://lebnfedmijifofonogjdphpojihgohmc";

    [Fact]
    public async Task Authenticated_extension_request_returns_origin_scoped_credentials()
    {
        if (!OperatingSystem.IsWindows()) return;
        var port = ReservePort();
        using var service = new WindowsBrowserBridgeService(new PlatformIntegrationService());
        var requestedOrigins = new List<Uri>();
        Assert.True(service.TryStart(port, (origin, _) =>
        {
            requestedOrigins.Add(origin);
            IReadOnlyList<BrowserBridgeCredential> items =
            [new(7, "Example", "person@example.com", "secret", "https://example.com")];
            return Task.FromResult(items);
        }), service.LastError);

        using var sessionCheck = await SendRequestAsync(port, service.SessionToken, "/v1/session/check");

        using var response = await SendQueryAsync(port, service.SessionToken, "https://accounts.example.com");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, sessionCheck.StatusCode);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(OfficialExtensionOrigin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal(OfficialExtensionOrigin, sessionCheck.Headers.GetValues("Access-Control-Allow-Origin").Single());
        using var sessionDocument = JsonDocument.Parse(await sessionCheck.Content.ReadAsStringAsync());
        Assert.True(sessionDocument.RootElement.GetProperty("ready").GetBoolean());
        Assert.Equal(1, sessionDocument.RootElement.GetProperty("protocolVersion").GetInt32());
        Assert.Single(requestedOrigins);
        Assert.Equal("accounts.example.com", requestedOrigins[0].DnsSafeHost);
        using var document = JsonDocument.Parse(body);
        Assert.Equal("person@example.com", document.RootElement.GetProperty("items")[0].GetProperty("username").GetString());
    }

    [Fact]
    public async Task Bridge_rejects_invalid_token_extension_origin_and_insecure_target()
    {
        if (!OperatingSystem.IsWindows()) return;
        var port = ReservePort();
        using var service = new WindowsBrowserBridgeService(new PlatformIntegrationService());
        Assert.True(service.TryStart(port, (_, _) => Task.FromResult<IReadOnlyList<BrowserBridgeCredential>>([])));

        using var wrongToken = await SendQueryAsync(port, "wrong-token", "https://example.com");
        using var webCaller = await SendQueryAsync(port, service.SessionToken, "https://example.com", "https://attacker.example");
        using var insecureTarget = await SendQueryAsync(port, service.SessionToken, "http://example.com");

        Assert.Equal(HttpStatusCode.Unauthorized, wrongToken.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, webCaller.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, insecureTarget.StatusCode);
        Assert.Equal(OfficialExtensionOrigin, wrongToken.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal(OfficialExtensionOrigin, insecureTarget.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.False(webCaller.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("moz-extension://lebnfedmijifofonogjdphpojihgohmc")]
    [InlineData("ms-browser-extension://lebnfedmijifofonogjdphpojihgohmc")]
    [InlineData("chrome-extension://lebnfedmijifofonogjdphpojihgohmc/")]
    [InlineData("chrome-extension://lebnfedmijifofonogjdphpojihgohmc:1234")]
    [InlineData("chrome-extension://lebnfedmijifofonogjdphpojihgohmc.attacker.example")]
    public async Task Unofficial_origins_are_forbidden_without_cors(string? extensionOrigin)
    {
        if (!OperatingSystem.IsWindows()) return;
        var port = ReservePort();
        using var service = new WindowsBrowserBridgeService(new PlatformIntegrationService());
        var queryInvoked = false;
        Assert.True(service.TryStart(port, (_, _) =>
        {
            queryInvoked = true;
            return Task.FromResult<IReadOnlyList<BrowserBridgeCredential>>([]);
        }));

        using var response = await SendQueryAsync(port, service.SessionToken, "https://example.com", extensionOrigin);
        using var preflight = await SendRequestAsync(port, "", "/v1/credentials/query", HttpMethod.Options, extensionOrigin);

        foreach (var rejected in new[] { response, preflight })
        {
            Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
            Assert.False(rejected.Headers.Contains("Access-Control-Allow-Origin"));
            Assert.Equal("no-store", rejected.Headers.CacheControl?.ToString());
            Assert.Equal("{\"error\":\"extension_origin_required\"}", await rejected.Content.ReadAsStringAsync());
        }
        Assert.False(queryInvoked);
    }

    [Theory]
    [InlineData("/v1/session/check")]
    [InlineData("/v1/credentials/query")]
    public async Task Official_origin_preflight_preserves_cors(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        var port = ReservePort();
        using var service = new WindowsBrowserBridgeService(new PlatformIntegrationService());
        Assert.True(service.TryStart(port, (_, _) => Task.FromResult<IReadOnlyList<BrowserBridgeCredential>>([])));

        using var response = await SendRequestAsync(port, "", path, HttpMethod.Options);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(OfficialExtensionOrigin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("POST, OPTIONS", response.Headers.GetValues("Access-Control-Allow-Methods").Single());
        Assert.Equal("Authorization, Content-Type", response.Headers.GetValues("Access-Control-Allow-Headers").Single());
        Assert.Contains("Origin", response.Headers.Vary);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData(65535)]
    [InlineData(65536)]
    [InlineData(65537)]
    public async Task Credential_response_respects_serialized_byte_budget(int serializedBytes)
    {
        if (!OperatingSystem.IsWindows()) return;
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var credential = new BrowserBridgeCredential(7, "Example", "person@example.com", "", "https://example.com");
        var overhead = JsonSerializer.SerializeToUtf8Bytes(new { items = new[] { credential } }, options).Length;
        credential = credential with { Password = new string('s', serializedBytes - overhead) };
        var expectedBody = JsonSerializer.SerializeToUtf8Bytes(new { items = new[] { credential } }, options);
        Assert.Equal(serializedBytes, expectedBody.Length);
        var port = ReservePort();
        using var service = new WindowsBrowserBridgeService(new PlatformIntegrationService());
        Assert.True(service.TryStart(port, (_, _) => Task.FromResult<IReadOnlyList<BrowserBridgeCredential>>([credential])));

        using var response = await SendQueryAsync(port, service.SessionToken, "https://example.com");
        var body = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(OfficialExtensionOrigin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        if (serializedBytes <= 65536)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(expectedBody, body);
        }
        else
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
            Assert.Equal("Payload Too Large", response.ReasonPhrase);
            Assert.Equal("{\"error\":\"credential_response_too_large\"}", Encoding.UTF8.GetString(body));
            using var document = JsonDocument.Parse(body);
            Assert.False(document.RootElement.TryGetProperty("items", out _));
        }
    }

    [Fact]
    public async Task Stopping_bridge_revokes_session_and_closes_listener()
    {
        if (!OperatingSystem.IsWindows()) return;
        var port = ReservePort();
        using var service = new WindowsBrowserBridgeService(new PlatformIntegrationService());
        Assert.True(service.TryStart(port, (_, _) => Task.FromResult<IReadOnlyList<BrowserBridgeCredential>>([])));
        Assert.True(service.SessionToken.Length >= 43);

        service.Stop();

        Assert.False(service.IsRunning);
        Assert.Empty(service.SessionToken);
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var exception = await Record.ExceptionAsync(() => client.GetAsync($"http://127.0.0.1:{port}/"));
        Assert.True(exception is HttpRequestException or TaskCanceledException, exception?.ToString());
    }

    private static async Task<HttpResponseMessage> SendQueryAsync(
        int port,
        string token,
        string targetOrigin,
        string? extensionOrigin = OfficialExtensionOrigin)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/v1/credentials/query");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (extensionOrigin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", extensionOrigin);
        }
        request.Content = new StringContent(JsonSerializer.Serialize(new { origin = targetOrigin }), Encoding.UTF8, "application/json");
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendRequestAsync(
        int port,
        string token,
        string path,
        HttpMethod? method = null,
        string? extensionOrigin = OfficialExtensionOrigin)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, $"http://127.0.0.1:{port}{path}");
        if (token.Length > 0)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        if (extensionOrigin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", extensionOrigin);
        }
        return await client.SendAsync(request);
    }

    private static int ReservePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

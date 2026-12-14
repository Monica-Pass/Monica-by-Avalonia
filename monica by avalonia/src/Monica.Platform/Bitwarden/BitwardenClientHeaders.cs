namespace Monica.Platform.Bitwarden;

/// <summary>
/// Standard Bitwarden desktop client headers required by Bitwarden and Vaultwarden servers
/// (resolves Issue #89: Vaultwarden rejecting /api/sync when Bitwarden-Client-Version is omitted).
/// </summary>
public static class BitwardenClientHeaders
{
    public const string ClientName = "desktop";
    public const string ClientVersion = "2025.9.1";
    public const string DeviceType = "8";

    public static void ApplyDefaultHeaders(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Bitwarden-Client-Name", ClientName);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Bitwarden-Client-Version", ClientVersion);
        client.DefaultRequestHeaders.TryAddWithoutValidation("device-type", DeviceType);
    }

    public static void Apply(HttpRequestMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Headers.Contains("Bitwarden-Client-Name"))
        {
            request.Headers.TryAddWithoutValidation("Bitwarden-Client-Name", ClientName);
        }

        if (!request.Headers.Contains("Bitwarden-Client-Version"))
        {
            request.Headers.TryAddWithoutValidation("Bitwarden-Client-Version", ClientVersion);
        }

        if (!request.Headers.Contains("device-type"))
        {
            request.Headers.TryAddWithoutValidation("device-type", DeviceType);
        }
    }
}

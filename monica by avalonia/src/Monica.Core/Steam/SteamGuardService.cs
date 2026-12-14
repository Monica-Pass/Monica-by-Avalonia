using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monica.Core.Steam;

public sealed record SteamMaFileAccount
{
    [JsonPropertyName("account_name")]
    public string AccountName { get; init; } = "";

    [JsonPropertyName("shared_secret")]
    public string SharedSecret { get; init; } = "";

    [JsonPropertyName("identity_secret")]
    public string IdentitySecret { get; init; } = "";

    [JsonPropertyName("revocation_code")]
    public string RevocationCode { get; init; } = "";

    [JsonPropertyName("device_id")]
    public string DeviceId { get; init; } = "";

    [JsonPropertyName("uri")]
    public string Uri { get; init; } = "";

    [JsonPropertyName("steamid")]
    public string SteamId { get; init; } = "";
}

/// <summary>
/// Steam Authenticator (.maFile) codec, 5-character Steam Guard code generator, and HMAC-SHA1
/// trade/market confirmation key generator (Android SteamAccount workspace parity).
/// </summary>
public static class SteamGuardService
{
    private const string SteamAlphabet = "23456789BCDFGHJKMNPQRTVWXY";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static SteamMaFileAccount ParseMaFile(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new FormatException("Steam .maFile content is empty.");
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("Steam .maFile must be a JSON object.");
        }

        var sharedSecret = ReadString(root, "shared_secret");
        if (string.IsNullOrWhiteSpace(sharedSecret))
        {
            throw new FormatException("Steam .maFile is missing shared_secret.");
        }

        var steamId = ReadString(root, "steamid");
        if (string.IsNullOrEmpty(steamId) &&
            root.TryGetProperty("Session", out var session) &&
            session.ValueKind == JsonValueKind.Object)
        {
            steamId = ReadString(session, "SteamID");
        }

        return new SteamMaFileAccount
        {
            AccountName = ReadString(root, "account_name"),
            SharedSecret = sharedSecret,
            IdentitySecret = ReadString(root, "identity_secret"),
            RevocationCode = ReadString(root, "revocation_code"),
            DeviceId = ReadString(root, "device_id"),
            Uri = ReadString(root, "uri"),
            SteamId = steamId
        };
    }

    public static string SerializeMaFile(SteamMaFileAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return JsonSerializer.Serialize(account, JsonOptions);
    }

    /// <summary>
    /// Replaces a Steam account's shared secret while clearing any stale revocation code so old
    /// R-codes are never displayed for a rotated authenticator.
    /// </summary>
    public static SteamMaFileAccount UpdateSharedSecret(SteamMaFileAccount existing, string newSharedSecret)
    {
        ArgumentNullException.ThrowIfNull(existing);
        var trimmed = (newSharedSecret ?? "").Trim();
        var secretChanged = !string.Equals(existing.SharedSecret.Trim(), trimmed, StringComparison.Ordinal);
        return existing with
        {
            SharedSecret = trimmed,
            RevocationCode = secretChanged ? "" : existing.RevocationCode
        };
    }

    public static string GenerateSteamGuardCode(string sharedSecretBase64, DateTimeOffset? utcNow = null)
    {
        var secret = Convert.FromBase64String(sharedSecretBase64.Trim());
        var unixSeconds = (utcNow ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        var timeStep = unixSeconds / 30L;
        Span<byte> timeBytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(timeBytes, timeStep);

        byte[]? hmac = null;
        try
        {
            hmac = HMACSHA1.HashData(secret, timeBytes);
            var offset = hmac[^1] & 0x0F;
            var codePoint =
                ((hmac[offset] & 0x7F) << 24) |
                ((hmac[offset + 1] & 0xFF) << 16) |
                ((hmac[offset + 2] & 0xFF) << 8) |
                (hmac[offset + 3] & 0xFF);

            Span<char> code = stackalloc char[5];
            for (var i = 0; i < 5; i++)
            {
                code[i] = SteamAlphabet[codePoint % SteamAlphabet.Length];
                codePoint /= SteamAlphabet.Length;
            }

            return new string(code);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            if (hmac is not null)
            {
                CryptographicOperations.ZeroMemory(hmac);
            }
        }
    }

    public static string GenerateConfirmationKey(string identitySecretBase64, long unixSeconds, string tag)
    {
        if (string.IsNullOrWhiteSpace(identitySecretBase64))
        {
            throw new ArgumentException("Steam identity_secret is required for confirmations.", nameof(identitySecretBase64));
        }

        var secret = Convert.FromBase64String(identitySecretBase64.Trim());
        var tagBytes = string.IsNullOrEmpty(tag) ? [] : Encoding.UTF8.GetBytes(tag.Trim());
        var data = new byte[8 + Math.Min(tagBytes.Length, 32)];
        BinaryPrimitives.WriteInt64BigEndian(data.AsSpan(0, 8), unixSeconds);
        if (tagBytes.Length > 0)
        {
            Buffer.BlockCopy(tagBytes, 0, data, 8, Math.Min(tagBytes.Length, 32));
        }

        try
        {
            return Convert.ToBase64String(HMACSHA1.HashData(secret, data));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    private static string ReadString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop))
        {
            return "";
        }

        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString()?.Trim() ?? "",
            JsonValueKind.Number => prop.GetRawText(),
            _ => ""
        };
    }
}

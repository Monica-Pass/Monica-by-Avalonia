using System.Security.Cryptography;
using System.Text;

namespace Monica.Core.Bitwarden;

public enum BitwardenSendType
{
    Text = 0,
    File = 1
}

public sealed record BitwardenSendCreatePayload(
    BitwardenSendType Type,
    string EncryptedKey,
    string EncryptedName,
    string? EncryptedNotes,
    string? EncryptedText,
    bool TextHidden,
    string? EncryptedFileName,
    string ShareUrlKeyBase64Url);

public sealed record BitwardenParsedSendLink(
    string BaseVaultUrl,
    string AccessId,
    byte[] KeyMaterial);

/// <summary>
/// Implements Bitwarden Send key derivation (16-byte random key -> HKDF-SHA256 -> 64-byte symmetric key),
/// Type 2 field encryption/decryption, and share URL construction/parsing.
/// </summary>
public static class BitwardenSendCrypto
{
    public const int SendKeyBytes = 16;
    private static readonly byte[] HkdfSalt = Encoding.UTF8.GetBytes("bitwarden-send");
    private static readonly byte[] HkdfInfo = Encoding.UTF8.GetBytes("send");

    public static byte[] GenerateKeyMaterial() => RandomNumberGenerator.GetBytes(SendKeyBytes);

    public static BitwardenSymmetricKey DeriveSendSymmetricKey(ReadOnlySpan<byte> sendKeyMaterial)
    {
        if (sendKeyMaterial.Length != SendKeyBytes)
        {
            throw new ArgumentException($"Bitwarden Send key must be {SendKeyBytes} bytes.", nameof(sendKeyMaterial));
        }

        var derived = new byte[BitwardenSymmetricKey.CombinedSize];
        try
        {
            HKDF.DeriveKey(HashAlgorithmName.SHA256, sendKeyMaterial, derived, HkdfSalt, HkdfInfo);
            return new BitwardenSymmetricKey(
                derived.AsSpan(0, BitwardenSymmetricKey.ComponentSize),
                derived.AsSpan(BitwardenSymmetricKey.ComponentSize, BitwardenSymmetricKey.ComponentSize));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(derived);
        }
    }

    public static BitwardenSendCreatePayload EncryptTextSend(
        string name,
        string text,
        BitwardenSymmetricKey vaultKey,
        string? notes = null,
        bool hidden = false)
    {
        ArgumentNullException.ThrowIfNull(vaultKey);
        var keyMaterial = GenerateKeyMaterial();
        try
        {
            using var sendKey = DeriveSendSymmetricKey(keyMaterial);
            return new BitwardenSendCreatePayload(
                BitwardenSendType.Text,
                BitwardenCipherStringCrypto.Encrypt(keyMaterial, vaultKey),
                BitwardenCipherStringCrypto.EncryptString(name ?? "", sendKey),
                string.IsNullOrEmpty(notes) ? null : BitwardenCipherStringCrypto.EncryptString(notes, sendKey),
                BitwardenCipherStringCrypto.EncryptString(text ?? "", sendKey),
                hidden,
                null,
                ToBase64Url(keyMaterial));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyMaterial);
        }
    }

    public static string DecryptSendField(string cipherString, ReadOnlySpan<byte> sendKeyMaterial)
    {
        using var sendKey = DeriveSendSymmetricKey(sendKeyMaterial);
        return BitwardenCipherStringCrypto.DecryptToString(cipherString, sendKey);
    }

    public static string BuildShareUrl(string webVaultBaseUrl, string accessId, ReadOnlySpan<byte> sendKeyMaterial)
    {
        var baseUrl = (webVaultBaseUrl ?? "https://vault.bitwarden.com").Trim().TrimEnd('/');
        return $"{baseUrl}/#/send/{Uri.EscapeDataString(accessId.Trim())}/{ToBase64Url(sendKeyMaterial)}";
    }

    public static bool TryParseShareUrl(string rawUrl, out BitwardenParsedSendLink? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(rawUrl) || !Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        var fragment = uri.Fragment.TrimStart('#').Trim('/');
        if (!fragment.StartsWith("send/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var parts = fragment.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
        {
            return false;
        }

        var keyBytes = TryFromBase64Url(parts[2]);
        if (keyBytes is null || keyBytes.Length != SendKeyBytes)
        {
            return false;
        }

        var origin = $"{uri.Scheme}://{uri.Authority}";
        parsed = new BitwardenParsedSendLink(origin, Uri.UnescapeDataString(parts[1]), keyBytes);
        return true;
    }

    private static string ToBase64Url(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[]? TryFromBase64Url(string value)
    {
        try
        {
            var padded = value.Replace('-', '+').Replace('_', '/');
            var mod = padded.Length % 4;
            if (mod == 2) padded += "==";
            else if (mod == 3) padded += "=";
            else if (mod != 0) return null;
            return Convert.FromBase64String(padded);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

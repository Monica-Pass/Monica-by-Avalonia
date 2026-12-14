using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Monica.Core.Bitwarden;

namespace Monica.Core.ImportExport;

/// <summary>
/// Encrypts and decrypts password-protected Bitwarden JSON exports matching Android
/// <c>BitwardenJsonCodec</c> (PBKDF2-SHA256 or Argon2id over the Base64 salt text, HKDF stretch,
/// and authenticated Type 2 AES-256-CBC + HMAC-SHA256 envelopes).
/// </summary>
internal static partial class BitwardenJsonCrypto
{
    private const int MaximumPlaintextBytes = 8 * 1024 * 1024;
    private const int MaximumPasswordLength = 4096;
    private const int DefaultPbkdf2Iterations = 600_000;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private static readonly HashSet<string> AllowedEnvelopeFields = new(StringComparer.Ordinal)
    {
        "encrypted", "passwordProtected", "salt", "kdfType", "kdfIterations",
        "kdfMemory", "kdfParallelism", "encKeyValidation_DO_NOT_EDIT", "data"
    };

    [GeneratedRegex("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")]
    private static partial Regex UuidPattern();

    internal static bool IsPasswordProtectedEnvelope(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object &&
        TryGetBool(root, "encrypted") &&
        TryGetBool(root, "passwordProtected");

    internal static string DecryptPasswordProtectedJson(JsonElement root, string password)
    {
        if (string.IsNullOrEmpty(password) || password.Length > MaximumPasswordLength)
        {
            throw new BitwardenJsonImportException(
                BitwardenJsonImportError.EncryptedExport,
                "A valid password is required to decrypt the password-protected Bitwarden JSON export.");
        }

        if (!TryGetBool(root, "passwordProtected"))
        {
            throw new BitwardenJsonImportException(
                BitwardenJsonImportError.EncryptedExport,
                "Account-encrypted Bitwarden JSON exports cannot be decrypted without the Bitwarden account key; export a password-protected JSON instead.");
        }

        foreach (var property in root.EnumerateObject())
        {
            if (!AllowedEnvelopeFields.Contains(property.Name))
            {
                throw new BitwardenJsonImportException(
                    BitwardenJsonImportError.InvalidExport,
                    "The encrypted Bitwarden export contains an unsupported envelope field.");
            }
        }

        var salt = RequireString(root, "salt");
        ValidateSalt(salt);
        var kdfType = RequireInt32(root, "kdfType");
        var iterations = RequireInt32(root, "kdfIterations");
        var memory = OptionalInt32(root, "kdfMemory");
        var parallelism = OptionalInt32(root, "kdfParallelism");
        var keyValidation = RequireString(root, "encKeyValidation_DO_NOT_EDIT");
        var encryptedData = RequireString(root, "data");

        using var key = DeriveExportKey(password, salt, kdfType, iterations, memory, parallelism);
        byte[]? validationBytes = null;
        byte[]? plaintextBytes = null;
        try
        {
            validationBytes = DecryptEnvelope(keyValidation, key, 128);
            var validationText = StrictUtf8.GetString(validationBytes);
            if (!UuidPattern().IsMatch(validationText))
            {
                throw InvalidPasswordOrExport();
            }

            plaintextBytes = DecryptEnvelope(encryptedData, key, MaximumPlaintextBytes);
            return StrictUtf8.GetString(plaintextBytes);
        }
        catch (BitwardenJsonImportException)
        {
            throw;
        }
        catch (Exception)
        {
            throw InvalidPasswordOrExport();
        }
        finally
        {
            if (validationBytes is not null)
            {
                CryptographicOperations.ZeroMemory(validationBytes);
            }

            if (plaintextBytes is not null)
            {
                CryptographicOperations.ZeroMemory(plaintextBytes);
            }
        }
    }

    internal static string EncryptPasswordProtectedJson(string plaintextJson, string password, int iterations = DefaultPbkdf2Iterations)
    {
        if (string.IsNullOrEmpty(password) || password.Length > MaximumPasswordLength)
        {
            throw new ArgumentException("Export password must be non-empty and within 4096 characters.", nameof(password));
        }

        var plaintextBytes = StrictUtf8.GetBytes(plaintextJson);
        if (plaintextBytes.Length > MaximumPlaintextBytes)
        {
            CryptographicOperations.ZeroMemory(plaintextBytes);
            throw new BitwardenJsonImportException(
                BitwardenJsonImportError.ResourceLimitExceeded,
                "The Bitwarden JSON export exceeds the safe 8 MiB limit.");
        }

        var saltBytes = RandomNumberGenerator.GetBytes(16);
        var saltText = Convert.ToBase64String(saltBytes);
        CryptographicOperations.ZeroMemory(saltBytes);

        using var key = DeriveExportKey(password, saltText, 0, iterations, null, null);
        try
        {
            var envelope = new
            {
                encrypted = true,
                passwordProtected = true,
                salt = saltText,
                kdfType = 0,
                kdfIterations = iterations,
                kdfMemory = (int?)null,
                kdfParallelism = (int?)null,
                encKeyValidation_DO_NOT_EDIT = BitwardenCipherStringCrypto.EncryptString(Guid.NewGuid().ToString("D"), key),
                data = BitwardenCipherStringCrypto.Encrypt(plaintextBytes, key)
            };
            return JsonSerializer.Serialize(envelope);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintextBytes);
        }
    }
}

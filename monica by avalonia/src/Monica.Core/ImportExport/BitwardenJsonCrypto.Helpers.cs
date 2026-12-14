using System.Security.Cryptography;
using System.Text.Json;
using Monica.Core.Bitwarden;
using Monica.Core.Native;

namespace Monica.Core.ImportExport;

internal static partial class BitwardenJsonCrypto
{
    private static BitwardenSymmetricKey DeriveExportKey(
        string password,
        string saltText,
        int kdfType,
        int iterations,
        int? memory,
        int? parallelism)
    {
        ValidateKdf(kdfType, iterations, memory, parallelism);
        var passwordBytes = StrictUtf8.GetBytes(password);
        var saltTextBytes = StrictUtf8.GetBytes(saltText);
        byte[]? masterKey = null;
        try
        {
            if (kdfType == 0)
            {
                masterKey = Rfc2898DeriveBytes.Pbkdf2(passwordBytes, saltTextBytes, iterations, HashAlgorithmName.SHA256, 32);
            }
            else
            {
                var saltHash = SHA256.HashData(saltTextBytes);
                masterKey = new byte[32];
                try
                {
                    MonicaCryptoNative.DeriveArgon2id(
                        passwordBytes,
                        saltHash,
                        (uint)iterations,
                        checked((uint)(memory!.Value * 1024)),
                        (uint)parallelism!.Value,
                        masterKey);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(saltHash);
                }
            }

            return BitwardenKeyDerivation.StretchMasterKey(masterKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(saltTextBytes);
            if (masterKey is not null)
            {
                CryptographicOperations.ZeroMemory(masterKey);
            }
        }
    }

    private static byte[] DecryptEnvelope(string cipherString, BitwardenSymmetricKey key, int maxPlaintextBytes)
    {
        var maxCipherChars = ((long)maxPlaintextBytes + 32L) * 4L / 3L + 128L;
        if (cipherString.Length > maxCipherChars || !cipherString.StartsWith("2.", StringComparison.Ordinal))
        {
            throw InvalidPasswordOrExport();
        }

        var parts = cipherString[2..].Split('|');
        if (parts.Length != 3)
        {
            throw InvalidPasswordOrExport();
        }

        var iv = Convert.FromBase64String(parts[0]);
        var ciphertext = Convert.FromBase64String(parts[1]);
        var mac = Convert.FromBase64String(parts[2]);
        try
        {
            if (iv.Length != 16 || mac.Length != 32 || ciphertext.Length == 0 ||
                ciphertext.Length % 16 != 0 || ciphertext.Length > maxPlaintextBytes + 16)
            {
                throw InvalidPasswordOrExport();
            }

            var authData = new byte[iv.Length + ciphertext.Length];
            iv.CopyTo(authData, 0);
            ciphertext.CopyTo(authData, iv.Length);
            var computedMac = HMACSHA256.HashData(key.MacKey, authData);
            CryptographicOperations.ZeroMemory(authData);
            try
            {
                if (!CryptographicOperations.FixedTimeEquals(computedMac, mac))
                {
                    throw InvalidPasswordOrExport();
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(computedMac);
            }

            var aesKey = key.EncryptionKey.ToArray();
            try
            {
                using var aes = Aes.Create();
                aes.Key = aesKey;
                var plaintext = aes.DecryptCbc(ciphertext, iv, PaddingMode.PKCS7);
                if (plaintext.Length > maxPlaintextBytes)
                {
                    CryptographicOperations.ZeroMemory(plaintext);
                    throw new BitwardenJsonImportException(
                        BitwardenJsonImportError.ResourceLimitExceeded,
                        "The decrypted Bitwarden export exceeds the safe size limit.");
                }

                return plaintext;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(aesKey);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(iv);
            CryptographicOperations.ZeroMemory(ciphertext);
            CryptographicOperations.ZeroMemory(mac);
        }
    }

    private static void ValidateKdf(int kdfType, int iterations, int? memory, int? parallelism)
    {
        var valid = kdfType switch
        {
            0 => iterations is >= 1 and <= 2_000_000 && memory is null && parallelism is null,
            1 => iterations is >= 1 and <= 10 &&
                 memory is >= 8 and <= 128 &&
                 parallelism is >= 1 and <= 8 &&
                 (long)memory.Value * iterations <= 512 &&
                 memory.Value * 1024 >= parallelism.Value * 8,
            _ => false
        };
        if (!valid)
        {
            throw new BitwardenJsonImportException(
                BitwardenJsonImportError.InvalidExport,
                "The encrypted Bitwarden export has unsupported or unsafe KDF parameters.");
        }
    }

    private static void ValidateSalt(string salt)
    {
        if (salt.Length is < 16 or > 128)
        {
            throw InvalidPasswordOrExport();
        }

        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(salt);
        }
        catch (FormatException)
        {
            throw InvalidPasswordOrExport();
        }

        var length = decoded.Length;
        CryptographicOperations.ZeroMemory(decoded);
        if (length is < 8 or > 64)
        {
            throw InvalidPasswordOrExport();
        }
    }

    private static bool TryGetBool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string RequireString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : throw InvalidPasswordOrExport();

    private static int RequireInt32(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var result)
            ? result
            : throw InvalidPasswordOrExport();

    private static int? OptionalInt32(JsonElement root, string name) =>
        !root.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null
            ? null
            : value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var result)
                ? result
                : throw InvalidPasswordOrExport();

    private static BitwardenJsonImportException InvalidPasswordOrExport() =>
        new(BitwardenJsonImportError.EncryptedExport, "The Bitwarden export password is incorrect or the encrypted export is damaged.");
}

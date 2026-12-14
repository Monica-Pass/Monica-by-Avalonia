using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Monica.Core.ImportExport;

public enum MonicaBackupEncryptionFormat
{
    CompatibleV1 = 1,
    EnhancedV2 = 2
}

/// <summary>
/// Interoperable Monica portable archive envelope matching Android <c>PortableBackupCrypto</c>:
/// V1: [MONICA_ENC_V1][32-byte salt][12-byte nonce][AES-256-GCM ciphertext][16-byte tag] (100k PBKDF2-SHA256).
/// V2: [MONICA_ENC_V2][1][1][0][600000 BE int32][32 BE int16][12 BE int16][32-byte salt][12-byte nonce]
///     [AES-256-GCM ciphertext with 68-byte header as AAD][16-byte tag] (600k PBKDF2-SHA256).
/// </summary>
public static class MonicaEncryptedArchive
{
    private const int SaltLength = 32;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int KeyLength = 32;
    private const int V1Iterations = 100_000;
    private const int V2Iterations = 600_000;
    private const int V2ProfileLength = 11;
    private const byte V2VersionId = 1;
    private const byte V2CipherId = 1;
    private const byte V2Reserved = 0;
    private const long MaximumArchiveBytes = 256L * 1024 * 1024;

    private static ReadOnlySpan<byte> V1Magic => "MONICA_ENC_V1"u8;
    private static ReadOnlySpan<byte> V2Magic => "MONICA_ENC_V2"u8;
    private static int V1HeaderLength => V1Magic.Length + SaltLength + NonceLength;
    private static int V2HeaderLength => V2Magic.Length + V2ProfileLength + SaltLength + NonceLength;

    public static bool IsEncrypted(ReadOnlySpan<byte> archive) =>
        archive.StartsWith(V1Magic) || archive.StartsWith(V2Magic);

    public static byte[] Encrypt(
        ReadOnlySpan<byte> plaintext,
        string password,
        MonicaBackupEncryptionFormat format = MonicaBackupEncryptionFormat.CompatibleV1)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        var nonce = RandomNumberGenerator.GetBytes(NonceLength);
        try
        {
            return EncryptWithParameters(plaintext, password, format, salt, nonce);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(salt);
            CryptographicOperations.ZeroMemory(nonce);
        }
    }

    internal static byte[] EncryptWithParameters(
        ReadOnlySpan<byte> plaintext,
        string password,
        MonicaBackupEncryptionFormat format,
        ReadOnlySpan<byte> salt,
        ReadOnlySpan<byte> nonce)
    {
        if (string.IsNullOrEmpty(password))
        {
            throw new MonicaJsonImportException(
                MonicaJsonImportError.PasswordRequired,
                "An export password is required to encrypt the Monica backup.");
        }

        if (salt.Length != SaltLength || nonce.Length != NonceLength)
        {
            throw new ArgumentException("Invalid Monica archive salt or nonce length.");
        }

        if (plaintext.Length > MaximumArchiveBytes - V2HeaderLength - TagLength)
        {
            throw new MonicaJsonImportException(
                MonicaJsonImportError.ResourceLimitExceeded,
                "The Monica backup exceeds the safe encryption size limit.");
        }

        var enhanced = format == MonicaBackupEncryptionFormat.EnhancedV2;
        if (enhanced)
        {
            EnsureWellFormedPassword(password);
        }

        var headerLength = enhanced ? V2HeaderLength : V1HeaderLength;
        var output = new byte[headerLength + plaintext.Length + TagLength];
        var header = output.AsSpan(0, headerLength);
        if (enhanced)
        {
            V2Magic.CopyTo(header);
            var profile = header.Slice(V2Magic.Length, V2ProfileLength);
            profile[0] = V2VersionId;
            profile[1] = V2CipherId;
            profile[2] = V2Reserved;
            BinaryPrimitives.WriteInt32BigEndian(profile.Slice(3, 4), V2Iterations);
            BinaryPrimitives.WriteInt16BigEndian(profile.Slice(7, 2), SaltLength);
            BinaryPrimitives.WriteInt16BigEndian(profile.Slice(9, 2), NonceLength);
            salt.CopyTo(header.Slice(V2Magic.Length + V2ProfileLength, SaltLength));
            nonce.CopyTo(header.Slice(V2Magic.Length + V2ProfileLength + SaltLength, NonceLength));
        }
        else
        {
            V1Magic.CopyTo(header);
            salt.CopyTo(header.Slice(V1Magic.Length, SaltLength));
            nonce.CopyTo(header.Slice(V1Magic.Length + SaltLength, NonceLength));
        }

        var passwordBytes = Encoding.UTF8.GetBytes(password);
        var saltCopy = salt.ToArray();
        byte[]? key = null;
        try
        {
            var iterations = enhanced ? V2Iterations : V1Iterations;
            key = Rfc2898DeriveBytes.Pbkdf2(passwordBytes, saltCopy, iterations, HashAlgorithmName.SHA256, KeyLength);
            using var aes = new AesGcm(key, TagLength);
            var ciphertext = output.AsSpan(headerLength, plaintext.Length);
            var tag = output.AsSpan(headerLength + plaintext.Length, TagLength);
            if (enhanced)
            {
                aes.Encrypt(nonce, plaintext, ciphertext, tag, header);
            }
            else
            {
                aes.Encrypt(nonce, plaintext, ciphertext, tag);
            }

            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(saltCopy);
            if (key is not null)
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    public static byte[] Decrypt(ReadOnlyMemory<byte> archive, string password)
    {
        if (string.IsNullOrEmpty(password))
        {
            throw new MonicaJsonImportException(
                MonicaJsonImportError.PasswordRequired,
                "The Monica backup is encrypted and requires its export password.");
        }

        var source = archive.Span;
        bool enhanced;
        if (source.StartsWith(V2Magic))
        {
            enhanced = true;
        }
        else if (source.StartsWith(V1Magic))
        {
            enhanced = false;
        }
        else
        {
            throw new MonicaJsonImportException(
                MonicaJsonImportError.DecryptionFailed,
                "The encrypted Monica backup header is unsupported.");
        }

        var headerLength = enhanced ? V2HeaderLength : V1HeaderLength;
        if (source.Length < headerLength + TagLength || source.Length > MaximumArchiveBytes)
        {
            throw new MonicaJsonImportException(
                MonicaJsonImportError.DecryptionFailed,
                "The encrypted Monica backup is truncated or too large to decrypt.");
        }

        var offset = V1Magic.Length;
        if (enhanced)
        {
            var profile = source.Slice(offset, V2ProfileLength);
            var validProfile =
                profile[0] == V2VersionId &&
                profile[1] == V2CipherId &&
                profile[2] == V2Reserved &&
                BinaryPrimitives.ReadInt32BigEndian(profile.Slice(3, 4)) == V2Iterations &&
                BinaryPrimitives.ReadInt16BigEndian(profile.Slice(7, 2)) == SaltLength &&
                BinaryPrimitives.ReadInt16BigEndian(profile.Slice(9, 2)) == NonceLength;
            if (!validProfile)
            {
                throw new MonicaJsonImportException(
                    MonicaJsonImportError.DecryptionFailed,
                    "The encrypted Monica V2 backup parameters are unsupported.");
            }

            EnsureWellFormedPassword(password);
            offset += V2ProfileLength;
        }

        var salt = source.Slice(offset, SaltLength).ToArray();
        var nonce = source.Slice(offset + SaltLength, NonceLength);
        var tag = source.Slice(source.Length - TagLength, TagLength);
        var ciphertext = source.Slice(headerLength, source.Length - headerLength - TagLength);
        var plaintext = new byte[ciphertext.Length];
        var passwordBytes = Encoding.UTF8.GetBytes(password);
        byte[]? key = null;

        try
        {
            var iterations = enhanced ? V2Iterations : V1Iterations;
            key = Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, iterations, HashAlgorithmName.SHA256, KeyLength);
            using var aes = new AesGcm(key, TagLength);
            if (enhanced)
            {
                aes.Decrypt(nonce, ciphertext, tag, plaintext, source[..headerLength]);
            }
            else
            {
                aes.Decrypt(nonce, ciphertext, tag, plaintext);
            }

            return plaintext;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new MonicaJsonImportException(
                MonicaJsonImportError.DecryptionFailed,
                "The Monica backup password is incorrect or the archive is damaged.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(salt);
            if (key is not null)
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    private static void EnsureWellFormedPassword(string password)
    {
        for (var i = 0; i < password.Length; i++)
        {
            if (char.IsHighSurrogate(password[i]))
            {
                if (i + 1 >= password.Length || !char.IsLowSurrogate(password[++i]))
                {
                    throw new MonicaJsonImportException(
                        MonicaJsonImportError.DecryptionFailed,
                        "The Monica backup password contains invalid UTF-16 encoding.");
                }
            }
            else if (char.IsLowSurrogate(password[i]))
            {
                throw new MonicaJsonImportException(
                    MonicaJsonImportError.DecryptionFailed,
                    "The Monica backup password contains invalid UTF-16 encoding.");
            }
        }
    }
}

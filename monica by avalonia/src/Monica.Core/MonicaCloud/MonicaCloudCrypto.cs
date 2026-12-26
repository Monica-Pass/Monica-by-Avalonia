using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Monica.Core.Native;

namespace Monica.Core.MonicaCloud;

public sealed class MonicaCloudMasterKeys : IDisposable
{
    private bool _disposed;

    public MonicaCloudMasterKeys(byte[] masterKey, string authHash, byte[] wrapKey)
    {
        MasterKey = masterKey;
        AuthHash = authHash;
        WrapKey = wrapKey;
    }

    public byte[] MasterKey { get; }
    public string AuthHash { get; }
    public byte[] WrapKey { get; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        CryptographicOperations.ZeroMemory(MasterKey);
        CryptographicOperations.ZeroMemory(WrapKey);
        _disposed = true;
    }
}

public sealed record MonicaCloudSendKeys(byte[] SendKey, string SendKeyUrl, byte[] ContentKey) : IDisposable
{
    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(SendKey);
        CryptographicOperations.ZeroMemory(ContentKey);
    }
}

public sealed record MonicaCloudEncryptedItem(string Key, string Data);

/// <summary>
/// Implements Monica Cloud sync protocol v1 cryptography (see Monica-Cloud/docs/protocol.zh-CN.md §1).
/// </summary>
public static class MonicaCloudCrypto
{
    public const int KeyBytes = 32;
    public const int NonceBytes = 12;
    public const int TagBytes = 16;
    public const int SendKeyBytes = 16;
    public const int DefaultBlobChunkSize = 65_536;
    public const int MaxBlobChunkSize = 16 * 1024 * 1024;
    public const int BlobHeaderBytes = 8;
    public const int SendPasswordHashIterations = 100_000;

    private const string EncStringVersionPrefix = "1.";
    private static readonly byte[] BlobMagic = "MCB1"u8.ToArray();
    private static readonly byte[] WrapKeyInfo = "monica-cloud/v1/wrap"u8.ToArray();
    private static readonly byte[] SendKeyInfo = "monica-cloud/v1/send"u8.ToArray();

    public static string NormalizeEmail(string email)
    {
        ArgumentNullException.ThrowIfNull(email);
        return email.Trim().ToLowerInvariant();
    }

    public static string NormalizePassword(string masterPassword)
    {
        ArgumentNullException.ThrowIfNull(masterPassword);
        return masterPassword.Normalize(NormalizationForm.FormC);
    }

    public static byte[] GenerateKey(int length = KeyBytes)
    {
        if (length <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length), "Key length must be positive.");
        }

        return RandomNumberGenerator.GetBytes(length);
    }

    public static byte[] DeriveMasterKey(string email, string masterPassword, MonicaCloudKdfParameters kdf)
    {
        var validated = MonicaCloudKdfPolicy.Validate(kdf);
        var saltBytes = Encoding.UTF8.GetBytes(NormalizeEmail(email));
        var passwordBytes = Encoding.UTF8.GetBytes(NormalizePassword(masterPassword));

        try
        {
            return validated.Type switch
            {
                MonicaCloudKdfType.Pbkdf2Sha256 =>
                    Rfc2898DeriveBytes.Pbkdf2(passwordBytes, saltBytes, validated.Iterations, HashAlgorithmName.SHA256, KeyBytes),
                MonicaCloudKdfType.Argon2id => DeriveArgon2id(passwordBytes, saltBytes, validated),
                _ => throw new MonicaCloudProtocolException($"Unsupported KDF type {(int)validated.Type}.")
            };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    public static string DeriveAuthHash(ReadOnlySpan<byte> masterKey, string masterPassword)
    {
        EnsureKeyLength(masterKey, KeyBytes, nameof(masterKey));
        var passwordBytes = Encoding.UTF8.GetBytes(NormalizePassword(masterPassword));
        Span<byte> derived = stackalloc byte[KeyBytes];

        try
        {
            Rfc2898DeriveBytes.Pbkdf2(masterKey, passwordBytes, derived, 1, HashAlgorithmName.SHA256);
            return Convert.ToBase64String(derived);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(derived);
        }
    }

    public static byte[] DeriveWrapKey(ReadOnlySpan<byte> masterKey)
    {
        EnsureKeyLength(masterKey, KeyBytes, nameof(masterKey));
        var wrapKey = new byte[KeyBytes];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, wrapKey, ReadOnlySpan<byte>.Empty, WrapKeyInfo);
        return wrapKey;
    }

    public static MonicaCloudMasterKeys DeriveMasterKeys(
        string email,
        string masterPassword,
        MonicaCloudKdfParameters kdf)
    {
        var masterKey = DeriveMasterKey(email, masterPassword, kdf);
        try
        {
            var authHash = DeriveAuthHash(masterKey, masterPassword);
            var wrapKey = DeriveWrapKey(masterKey);
            return new MonicaCloudMasterKeys(masterKey, authHash, wrapKey);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(masterKey);
            throw;
        }
    }

    public static string EncryptBytes(ReadOnlySpan<byte> key, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> nonceOverride = default)
    {
        EnsureKeyLength(key, KeyBytes, nameof(key));
        byte[] nonce = nonceOverride.IsEmpty ? RandomNumberGenerator.GetBytes(NonceBytes) : nonceOverride.ToArray();
        if (nonce.Length != NonceBytes)
        {
            throw new ArgumentException($"AES-256-GCM nonce must be exactly {NonceBytes} bytes.", nameof(nonceOverride));
        }

        var combined = new byte[plaintext.Length + TagBytes];
        using var aes = new AesGcm(key, TagBytes);
        aes.Encrypt(
            nonce,
            plaintext,
            combined.AsSpan(0, plaintext.Length),
            combined.AsSpan(plaintext.Length, TagBytes));

        return $"{EncStringVersionPrefix}{Convert.ToBase64String(nonce)}.{Convert.ToBase64String(combined)}";
    }

    public static byte[] DecryptBytes(ReadOnlySpan<byte> key, string encString)
    {
        EnsureKeyLength(key, KeyBytes, nameof(key));
        if (string.IsNullOrEmpty(encString) || !encString.StartsWith(EncStringVersionPrefix, StringComparison.Ordinal))
        {
            throw new MonicaCloudProtocolException(
                "Unsupported Monica Cloud ciphertext version; please upgrade Monica.");
        }

        var remainder = encString.AsSpan(EncStringVersionPrefix.Length);
        var separator = remainder.IndexOf('.');
        if (separator <= 0 || separator == remainder.Length - 1 || remainder[(separator + 1)..].Contains('.'))
        {
            throw new MonicaCloudProtocolException("Invalid Monica Cloud EncString format.");
        }

        var nonce = DecodeStandardBase64(remainder[..separator], "nonce");
        var combined = DecodeStandardBase64(remainder[(separator + 1)..], "ciphertext");
        if (nonce.Length != NonceBytes || combined.Length < TagBytes)
        {
            throw new MonicaCloudProtocolException("Invalid Monica Cloud EncString component length.");
        }

        var plaintextLength = combined.Length - TagBytes;
        var plaintext = new byte[plaintextLength];
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(
                nonce,
                combined.AsSpan(0, plaintextLength),
                combined.AsSpan(plaintextLength, TagBytes),
                plaintext);
            return plaintext;
        }
        catch (CryptographicException ex)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new MonicaCloudProtocolException("Failed to decrypt Monica Cloud ciphertext.", ex);
        }
    }

    public static string EncryptString(ReadOnlySpan<byte> key, string plaintext, ReadOnlySpan<byte> nonceOverride = default)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        var bytes = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            return EncryptBytes(key, bytes, nonceOverride);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public static string DecryptString(ReadOnlySpan<byte> key, string encString)
    {
        var bytes = DecryptBytes(key, encString);
        try
        {
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public static string WrapUserKey(ReadOnlySpan<byte> wrapKey, ReadOnlySpan<byte> userKey, ReadOnlySpan<byte> nonceOverride = default)
    {
        EnsureKeyLength(userKey, KeyBytes, nameof(userKey));
        return EncryptBytes(wrapKey, userKey, nonceOverride);
    }

    public static byte[] UnwrapUserKey(ReadOnlySpan<byte> wrapKey, string protectedUserKey)
    {
        var userKey = DecryptBytes(wrapKey, protectedUserKey);
        if (userKey.Length != KeyBytes)
        {
            CryptographicOperations.ZeroMemory(userKey);
            throw new MonicaCloudProtocolException($"Unwrapped userKey must be {KeyBytes} bytes.");
        }

        return userKey;
    }

    public static MonicaCloudEncryptedItem EncryptItemPayload(
        ReadOnlySpan<byte> userKey,
        string payloadJson,
        ReadOnlySpan<byte> itemKeyOverride = default,
        ReadOnlySpan<byte> keyNonceOverride = default,
        ReadOnlySpan<byte> dataNonceOverride = default)
    {
        EnsureKeyLength(userKey, KeyBytes, nameof(userKey));
        ArgumentNullException.ThrowIfNull(payloadJson);

        var itemKey = itemKeyOverride.IsEmpty ? GenerateKey(KeyBytes) : itemKeyOverride.ToArray();
        try
        {
            EnsureKeyLength(itemKey, KeyBytes, nameof(itemKeyOverride));
            var encryptedKey = EncryptBytes(userKey, itemKey, keyNonceOverride);
            var encryptedData = EncryptString(itemKey, payloadJson, dataNonceOverride);
            return new MonicaCloudEncryptedItem(encryptedKey, encryptedData);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(itemKey);
        }
    }

    public static (string PayloadJson, byte[] ItemKey) DecryptItemPayload(
        ReadOnlySpan<byte> userKey,
        string encryptedItemKey,
        string encryptedData)
    {
        EnsureKeyLength(userKey, KeyBytes, nameof(userKey));
        var itemKey = DecryptBytes(userKey, encryptedItemKey);
        if (itemKey.Length != KeyBytes)
        {
            CryptographicOperations.ZeroMemory(itemKey);
            throw new MonicaCloudProtocolException($"Decrypted itemKey must be {KeyBytes} bytes.");
        }

        try
        {
            var payloadJson = DecryptString(itemKey, encryptedData);
            return (payloadJson, itemKey);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(itemKey);
            throw;
        }
    }

    public static long CalculateEncryptedBlobSize(long plaintextLength, int chunkSize = DefaultBlobChunkSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(plaintextLength);
        ValidateChunkSize(chunkSize);

        var chunkCount = plaintextLength == 0 ? 1 : (plaintextLength + chunkSize - 1) / chunkSize;
        checked
        {
            return BlobHeaderBytes + (chunkCount * (NonceBytes + TagBytes)) + plaintextLength;
        }
    }

    public static byte[] EncryptBlob(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> plaintext,
        int chunkSize = DefaultBlobChunkSize,
        Func<ulong, byte[]>? nonceFactory = null)
    {
        using var input = new MemoryStream(plaintext.ToArray(), writable: false);
        using var output = new MemoryStream((int)CalculateEncryptedBlobSize(plaintext.Length, chunkSize));
        EncryptBlob(key, input, output, chunkSize, nonceFactory);
        return output.ToArray();
    }

    public static void EncryptBlob(
        ReadOnlySpan<byte> key,
        Stream plaintext,
        Stream ciphertext,
        int chunkSize = DefaultBlobChunkSize,
        Func<ulong, byte[]>? nonceFactory = null)
    {
        EnsureKeyLength(key, KeyBytes, nameof(key));
        ArgumentNullException.ThrowIfNull(plaintext);
        ArgumentNullException.ThrowIfNull(ciphertext);
        ValidateChunkSize(chunkSize);

        Span<byte> header = stackalloc byte[BlobHeaderBytes];
        BlobMagic.CopyTo(header);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)chunkSize);
        ciphertext.Write(header);

        var plainBuffer = new byte[chunkSize];
        var nextBuffer = new byte[1];
        var cipherBuffer = new byte[chunkSize];
        Span<byte> tag = stackalloc byte[TagBytes];
        Span<byte> aad = stackalloc byte[9];
        using var aes = new AesGcm(key, TagBytes);

        // Read one lookahead byte so exact multiples of chunkSize mark the final chunk cleanly
        // without emitting a spurious trailing empty chunk.
        var hasLookahead = false;
        ulong chunkIndex = 0;

        try
        {
            while (true)
            {
                var offset = 0;
                if (hasLookahead)
                {
                    plainBuffer[0] = nextBuffer[0];
                    offset = 1;
                    hasLookahead = false;
                }

                while (offset < chunkSize)
                {
                    var read = plaintext.Read(plainBuffer, offset, chunkSize - offset);
                    if (read == 0)
                    {
                        break;
                    }

                    offset += read;
                }

                bool isFinal;
                if (offset < chunkSize)
                {
                    isFinal = true;
                }
                else
                {
                    var peek = plaintext.Read(nextBuffer, 0, 1);
                    if (peek == 0)
                    {
                        isFinal = true;
                    }
                    else
                    {
                        hasLookahead = true;
                        isFinal = false;
                    }
                }

                var nonce = nonceFactory is null ? RandomNumberGenerator.GetBytes(NonceBytes) : nonceFactory(chunkIndex);
                if (nonce.Length != NonceBytes)
                {
                    throw new MonicaCloudProtocolException($"Blob chunk nonce must be exactly {NonceBytes} bytes.");
                }

                BinaryPrimitives.WriteUInt64BigEndian(aad[..8], chunkIndex);
                aad[8] = isFinal ? (byte)0x01 : (byte)0x00;

                aes.Encrypt(
                    nonce,
                    plainBuffer.AsSpan(0, offset),
                    cipherBuffer.AsSpan(0, offset),
                    tag,
                    aad);

                ciphertext.Write(nonce);
                ciphertext.Write(cipherBuffer, 0, offset);
                ciphertext.Write(tag);

                if (isFinal)
                {
                    break;
                }

                chunkIndex++;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBuffer);
            CryptographicOperations.ZeroMemory(nextBuffer);
        }
    }

    public static byte[] DecryptBlob(ReadOnlySpan<byte> key, ReadOnlySpan<byte> ciphertext)
    {
        using var input = new MemoryStream(ciphertext.ToArray(), writable: false);
        using var output = new MemoryStream();
        DecryptBlob(key, input, output);
        return output.ToArray();
    }

    public static void DecryptBlob(ReadOnlySpan<byte> key, Stream ciphertext, Stream plaintext)
    {
        EnsureKeyLength(key, KeyBytes, nameof(key));
        ArgumentNullException.ThrowIfNull(ciphertext);
        ArgumentNullException.ThrowIfNull(plaintext);

        var header = new byte[BlobHeaderBytes];
        if (!TryReadExact(ciphertext, header))
        {
            throw new MonicaCloudProtocolException("Monica Cloud blob header is truncated.");
        }

        if (!header.AsSpan(0, 4).SequenceEqual(BlobMagic))
        {
            throw new MonicaCloudProtocolException("Unsupported Monica Cloud blob header.");
        }

        var chunkSizeU32 = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4, 4));
        if (chunkSizeU32 == 0 || chunkSizeU32 > MaxBlobChunkSize)
        {
            throw new MonicaCloudProtocolException($"Invalid Monica Cloud blob chunk size: {chunkSizeU32}.");
        }

        var chunkSize = (int)chunkSizeU32;
        var fullChunkCipherBytes = checked(NonceBytes + chunkSize + TagBytes);
        var chunkBuffer = new byte[fullChunkCipherBytes];
        var plainBuffer = new byte[chunkSize];
        Span<byte> aad = stackalloc byte[9];
        using var aes = new AesGcm(key, TagBytes);

        ulong chunkIndex = 0;
        try
        {
            while (true)
            {
                var bytesRead = ReadUpTo(ciphertext, chunkBuffer);
                if (bytesRead == 0)
                {
                    throw new MonicaCloudProtocolException("Monica Cloud blob is truncated before the final chunk.");
                }

                if (bytesRead < NonceBytes + TagBytes)
                {
                    throw new MonicaCloudProtocolException("Monica Cloud blob chunk is truncated.");
                }

                var isFullChunk = bytesRead == fullChunkCipherBytes;
                var plainLength = bytesRead - NonceBytes - TagBytes;
                var nonce = chunkBuffer.AsSpan(0, NonceBytes);
                var cipher = chunkBuffer.AsSpan(NonceBytes, plainLength);
                var tag = chunkBuffer.AsSpan(NonceBytes + plainLength, TagBytes);

                var isFinal = false;
                if (!isFullChunk)
                {
                    isFinal = true;
                }
                else
                {
                    // Check whether any bytes follow; if EOF, this full-sized chunk must carry finalFlag = 0x01.
                    var probe = ciphertext.ReadByte();
                    if (probe < 0)
                    {
                        isFinal = true;
                    }
                    else
                    {
                        isFinal = false;
                        // Defer the peeked byte by decrypting this chunk first, then seeding the next iteration.
                        DecryptChunk(aes, nonce, cipher, tag, plainBuffer.AsSpan(0, plainLength), chunkIndex, isFinal, aad);
                        plaintext.Write(plainBuffer, 0, plainLength);
                        chunkIndex++;
                        chunkBuffer[0] = (byte)probe;
                        var rest = ReadUpTo(ciphertext, chunkBuffer.AsSpan(1));
                        bytesRead = 1 + rest;
                        if (bytesRead < NonceBytes + TagBytes)
                        {
                            throw new MonicaCloudProtocolException("Monica Cloud blob chunk is truncated.");
                        }

                        var carryState = bytesRead;
                        while (true)
                        {
                            var nextIsFull = carryState == fullChunkCipherBytes;
                            var nextPlainLen = carryState - NonceBytes - TagBytes;
                            var nextNonce = chunkBuffer.AsSpan(0, NonceBytes);
                            var nextCipher = chunkBuffer.AsSpan(NonceBytes, nextPlainLen);
                            var nextTag = chunkBuffer.AsSpan(NonceBytes + nextPlainLen, TagBytes);
                            var nextProbe = nextIsFull ? ciphertext.ReadByte() : -1;
                            var nextIsFinal = !nextIsFull || nextProbe < 0;

                            DecryptChunk(aes, nextNonce, nextCipher, nextTag, plainBuffer.AsSpan(0, nextPlainLen), chunkIndex, nextIsFinal, aad);
                            plaintext.Write(plainBuffer, 0, nextPlainLen);

                            if (nextIsFinal)
                            {
                                if (!nextIsFull && ciphertext.ReadByte() >= 0)
                                {
                                    throw new MonicaCloudProtocolException("Unexpected trailing bytes after final blob chunk.");
                                }

                                return;
                            }

                            chunkIndex++;
                            chunkBuffer[0] = (byte)nextProbe;
                            carryState = 1 + ReadUpTo(ciphertext, chunkBuffer.AsSpan(1));
                            if (carryState < NonceBytes + TagBytes)
                            {
                                throw new MonicaCloudProtocolException("Monica Cloud blob chunk is truncated.");
                            }
                        }
                    }
                }

                DecryptChunk(aes, nonce, cipher, tag, plainBuffer.AsSpan(0, plainLength), chunkIndex, isFinal, aad);
                plaintext.Write(plainBuffer, 0, plainLength);

                if (isFinal)
                {
                    if (ciphertext.ReadByte() >= 0)
                    {
                        throw new MonicaCloudProtocolException("Unexpected trailing bytes after final blob chunk.");
                    }

                    return;
                }

                chunkIndex++;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBuffer);
        }
    }

    public static MonicaCloudSendKeys DeriveSendKeys(ReadOnlySpan<byte> sendKey)
    {
        EnsureKeyLength(sendKey, SendKeyBytes, nameof(sendKey));
        var raw = sendKey.ToArray();
        var contentKey = new byte[KeyBytes];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, raw, contentKey, ReadOnlySpan<byte>.Empty, SendKeyInfo);
        var url = EncodeBase64UrlUnpadded(raw);
        return new MonicaCloudSendKeys(raw, url, contentKey);
    }

    public static MonicaCloudSendKeys GenerateSendKeys()
    {
        var sendKey = GenerateKey(SendKeyBytes);
        try
        {
            return DeriveSendKeys(sendKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sendKey);
        }
    }

    public static byte[] DecodeSendKeyUrl(string sendKeyUrl)
    {
        if (string.IsNullOrEmpty(sendKeyUrl) || sendKeyUrl.Contains('=') || sendKeyUrl.Any(char.IsWhiteSpace))
        {
            throw new MonicaCloudProtocolException("Invalid Monica Cloud Send key encoding.");
        }

        foreach (var ch in sendKeyUrl)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not '-' and not '_')
            {
                throw new MonicaCloudProtocolException("Invalid character in Monica Cloud Send key.");
            }
        }

        var padded = sendKeyUrl.Replace('-', '+').Replace('_', '/');
        padded += (padded.Length % 4) switch
        {
            0 => string.Empty,
            2 => "==",
            3 => "=",
            _ => throw new MonicaCloudProtocolException("Invalid Monica Cloud Send key length.")
        };

        var bytes = DecodeStandardBase64(padded, "sendKey");
        if (bytes.Length != SendKeyBytes)
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw new MonicaCloudProtocolException($"Send key must be {SendKeyBytes} bytes.");
        }

        return bytes;
    }

    public static string DeriveSendPasswordHash(string sendPassword, ReadOnlySpan<byte> sendKey)
    {
        ArgumentNullException.ThrowIfNull(sendPassword);
        EnsureKeyLength(sendKey, SendKeyBytes, nameof(sendKey));
        var passwordBytes = Encoding.UTF8.GetBytes(NormalizePassword(sendPassword));
        Span<byte> derived = stackalloc byte[KeyBytes];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(passwordBytes, sendKey, derived, SendPasswordHashIterations, HashAlgorithmName.SHA256);
            return Convert.ToBase64String(derived);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(derived);
        }
    }

    private static byte[] DeriveArgon2id(byte[] passwordBytes, byte[] saltBytes, MonicaCloudKdfParameters parameters)
    {
        if (!MonicaCryptoNative.IsAvailable)
        {
            throw new MonicaCloudProtocolException(
                $"Argon2id is unavailable: {MonicaCryptoNative.AvailabilityError}");
        }

        var output = new byte[KeyBytes];
        MonicaCryptoNative.DeriveArgon2id(
            passwordBytes,
            saltBytes,
            (uint)parameters.Iterations,
            (uint)parameters.MemoryKib!.Value,
            (uint)parameters.Parallelism!.Value,
            output);
        return output;
    }

    private static void DecryptChunk(
        AesGcm aes,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> cipher,
        ReadOnlySpan<byte> tag,
        Span<byte> plain,
        ulong chunkIndex,
        bool isFinal,
        Span<byte> aad)
    {
        BinaryPrimitives.WriteUInt64BigEndian(aad[..8], chunkIndex);
        aad[8] = isFinal ? (byte)0x01 : (byte)0x00;

        try
        {
            aes.Decrypt(nonce, cipher, tag, plain, aad);
        }
        catch (CryptographicException ex)
        {
            CryptographicOperations.ZeroMemory(plain);
            throw new MonicaCloudProtocolException($"Failed to decrypt Monica Cloud blob chunk {chunkIndex}.", ex);
        }
    }

    private static void ValidateChunkSize(int chunkSize)
    {
        if (chunkSize is <= 0 or > MaxBlobChunkSize)
        {
            throw new MonicaCloudProtocolException($"Blob chunk size must be between 1 and {MaxBlobChunkSize} bytes.");
        }
    }

    private static void EnsureKeyLength(ReadOnlySpan<byte> key, int expected, string paramName)
    {
        if (key.Length != expected)
        {
            throw new ArgumentException($"Key must be exactly {expected} bytes.", paramName);
        }
    }

    private static byte[] DecodeStandardBase64(ReadOnlySpan<char> input, string component)
    {
        if (input.IsEmpty || input.Length % 4 != 0)
        {
            throw new MonicaCloudProtocolException($"Invalid Base64 {component} length.");
        }

        foreach (var ch in input)
        {
            if (char.IsWhiteSpace(ch) || ch is '-' or '_')
            {
                throw new MonicaCloudProtocolException($"Invalid Base64 {component} characters.");
            }
        }

        try
        {
            var decoded = Convert.FromBase64String(input.ToString());
            if (!string.Equals(Convert.ToBase64String(decoded), input.ToString(), StringComparison.Ordinal))
            {
                throw new MonicaCloudProtocolException($"Non-canonical Base64 {component}.");
            }

            return decoded;
        }
        catch (FormatException ex)
        {
            throw new MonicaCloudProtocolException($"Invalid Base64 {component}.", ex);
        }
    }

    private static string EncodeBase64UrlUnpadded(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool TryReadExact(Stream stream, Span<byte> destination)
    {
        var total = 0;
        while (total < destination.Length)
        {
            var read = stream.Read(destination[total..]);
            if (read == 0)
            {
                return false;
            }

            total += read;
        }

        return true;
    }

    private static int ReadUpTo(Stream stream, Span<byte> destination)
    {
        var total = 0;
        while (total < destination.Length)
        {
            var read = stream.Read(destination[total..]);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }
}

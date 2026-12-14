using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace Monica.Core.Bitwarden;

/// <summary>
/// Bitwarden Type 7 COSE Encrypt0 cryptography aligned with Android <c>BitwardenCose</c>:
/// supports XChaCha20-Poly1305 (-70000), C2SP XAES-256-GCM (-70010), AES-256-GCM (3),
/// and legacy AES-256-CBC-HMAC-SHA256-AEAD (-70011).
/// </summary>
public static class BitwardenCoseCrypto
{
    public const int CipherTypeCose = 7;
    public const long AlgXChaCha20Poly1305 = -70000L;
    public const long AlgXAes256Gcm = -70010L;
    public const long AlgAes256Gcm = 3L;
    public const long AlgCbcAead = -70011L;

    public const string ContentTypeUtf8Padded = "application/x.bitwarden.utf8-padded";
    public const string ContentTypeLegacyKey = "application/x.bitwarden.legacy-key";
    public const string ContentTypeCborPadded = "application/x.bitwarden.cbor-padded";

    private const int MaximumCborBytes = 1024 * 1024;
    private static readonly byte[] CbcAeadDomain = "bitwarden.aes256-cbc-hmac-sha256-aead.v1"u8.ToArray();

    public sealed class TypedSymmetricKey : IDisposable
    {
        private readonly byte[] _encryptionKey;
        private readonly byte[] _macKey;
        private readonly byte[] _keyId;

        public TypedSymmetricKey(
            ReadOnlySpan<byte> encryptionKey,
            long algorithm,
            ReadOnlySpan<byte> keyId,
            ReadOnlySpan<byte> macKey = default)
        {
            if (encryptionKey.Length != 32)
            {
                throw new ArgumentException("Bitwarden COSE encryption key must be 32 bytes.", nameof(encryptionKey));
            }

            if (algorithm == 2L)
            {
                if (macKey.Length != 32 || !keyId.IsEmpty)
                {
                    throw new ArgumentException("Legacy COSE key requires 32-byte MAC key and empty keyId.");
                }
            }
            else if (algorithm is not (AlgXChaCha20Poly1305 or AlgXAes256Gcm or AlgAes256Gcm) ||
                     keyId.Length != 16 || !macKey.IsEmpty)
            {
                throw new ArgumentException("Typed COSE key requires supported algorithm, 16-byte keyId, and empty MAC key.");
            }

            _encryptionKey = encryptionKey.ToArray();
            _macKey = macKey.ToArray();
            _keyId = keyId.ToArray();
            Algorithm = algorithm;
        }

        public long Algorithm { get; }
        public bool IsLegacy => Algorithm == 2L;
        public ReadOnlySpan<byte> EncryptionKey => _encryptionKey;
        public ReadOnlySpan<byte> MacKey => _macKey;
        public ReadOnlySpan<byte> KeyId => _keyId;

        public byte[] ComputeIdentifier()
        {
            if (!IsLegacy)
            {
                return _keyId.ToArray();
            }

            var combined = new byte[64];
            _encryptionKey.CopyTo(combined, 0);
            _macKey.CopyTo(combined, 32);
            try
            {
                return SHA256.HashData(combined)[..16];
            }
            finally
            {
                CryptographicOperations.ZeroMemory(combined);
            }
        }

        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(_encryptionKey);
            CryptographicOperations.ZeroMemory(_macKey);
            CryptographicOperations.ZeroMemory(_keyId);
        }
    }

    public static bool IsType7CipherString(string? cipherString) =>
        !string.IsNullOrWhiteSpace(cipherString) && cipherString.StartsWith("7.", StringComparison.Ordinal);

    public static string EncryptString(string plaintext, TypedSymmetricKey key)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        ArgumentNullException.ThrowIfNull(key);
        var bytes = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            var cose = Seal(bytes, key, ContentTypeUtf8Padded);
            return $"7.{ToBase64Url(cose)}";
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public static string DecryptToString(string cipherString, TypedSymmetricKey key)
    {
        var bytes = Decrypt(cipherString, key);
        try
        {
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public static byte[] Decrypt(string cipherString, TypedSymmetricKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!IsType7CipherString(cipherString) || cipherString.Length > BitwardenCipherStringCrypto.MaximumCipherStringLength)
        {
            throw new BitwardenProtocolException("Invalid Bitwarden Type 7 cipher string.");
        }

        var encoded = FromBase64Url(cipherString[2..]);
        try
        {
            return Open(encoded, key);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encoded);
        }
    }

    public static byte[] Seal(ReadOnlySpan<byte> plaintext, TypedSymmetricKey key, object contentType, bool document = false)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (plaintext.Length > MaximumCborBytes - 512)
        {
            throw new BitwardenProtocolException("Bitwarden COSE plaintext exceeds maximum size.");
        }

        if (key.Algorithm is not (AlgXChaCha20Poly1305 or AlgXAes256Gcm) && !(document && key.Algorithm == AlgAes256Gcm))
        {
            throw new BitwardenProtocolException("Unsupported COSE key algorithm for encryption.");
        }

        var protectedEntries = new List<(object Key, object Value)>
        {
            (1L, key.Algorithm),
            (3L, contentType),
            (4L, key.KeyId.ToArray())
        };
        if (document)
        {
            protectedEntries.Add((-80002L, 2L));
            protectedEntries.Add((-80001L, 1L));
        }

        var protectedBytes = EncodeCborMap(protectedEntries);
        var aad = EncodeCborArray(["Encrypt0", protectedBytes, Array.Empty<byte>()]);
        var padded = contentType is string ct && ct == ContentTypeUtf8Padded
            ? Pad(plaintext, 32 * (plaintext.Length / 32 + 1))
            : document
                ? Pad(plaintext, 64)
                : plaintext.ToArray();
        var nonceLength = key.Algorithm == AlgAes256Gcm ? 12 : 24;
        var nonce = RandomNumberGenerator.GetBytes(nonceLength);
        byte[]? ciphertext = null;
        try
        {
            ciphertext = EncryptAead(key.Algorithm, key.EncryptionKey, nonce, padded, aad);
            var unprotected = new List<(object Key, object Value)> { (5L, nonce) };
            return EncodeCborArray([protectedBytes, unprotected, ciphertext]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(padded);
            CryptographicOperations.ZeroMemory(aad);
            CryptographicOperations.ZeroMemory(nonce);
            if (ciphertext is not null)
            {
                CryptographicOperations.ZeroMemory(ciphertext);
            }
        }
    }

    public static byte[] Open(ReadOnlySpan<byte> encoded, TypedSymmetricKey key, bool document = false)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (encoded.Length == 0 || encoded.Length > MaximumCborBytes)
        {
            throw new BitwardenProtocolException("COSE payload size is invalid.");
        }

        var offset = 0;
        var outer = ReadCborArray(encoded, ref offset);
        if (offset != encoded.Length || outer.Count != 3 ||
            outer[0] is not byte[] protectedBytes ||
            outer[1] is not Dictionary<long, object> unprotected ||
            outer[2] is not byte[] ciphertext)
        {
            throw new BitwardenProtocolException("Malformed COSE Encrypt0 structure.");
        }

        var headerOffset = 0;
        var header = ReadCborMap(protectedBytes, ref headerOffset);
        if (headerOffset != protectedBytes.Length)
        {
            throw new BitwardenProtocolException("Trailing bytes in COSE protected header.");
        }

        var expectedAlg = key.IsLegacy ? AlgCbcAead : key.Algorithm;
        if (!header.TryGetValue(1L, out var algObj) || algObj is not long alg || alg != expectedAlg)
        {
            throw new BitwardenProtocolException("COSE algorithm mismatch.");
        }

        if (!header.TryGetValue(4L, out var keyIdObj) || keyIdObj is not byte[] suppliedKeyId)
        {
            throw new BitwardenProtocolException("Missing COSE key identifier.");
        }

        var expectedKeyId = key.ComputeIdentifier();
        try
        {
            if (!CryptographicOperations.FixedTimeEquals(suppliedKeyId, expectedKeyId))
            {
                throw new CryptographicException("COSE key identifier mismatch.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(expectedKeyId);
        }

        if (!header.TryGetValue(3L, out var contentType))
        {
            throw new BitwardenProtocolException("Missing COSE content type.");
        }

        if (document)
        {
            if (contentType is not string docCt || docCt != ContentTypeCborPadded ||
                !header.TryGetValue(-80002L, out var ns) || ns is not long nsVal || nsVal != 2L ||
                !header.TryGetValue(-80001L, out var ver) || ver is not long verVal || verVal != 1L)
            {
                throw new BitwardenProtocolException("Invalid COSE vault document header.");
            }
        }

        if (unprotected.Count != 1 || !unprotected.TryGetValue(5L, out var nonceObj) || nonceObj is not byte[] nonce)
        {
            throw new BitwardenProtocolException("Missing COSE nonce.");
        }

        var aad = EncodeCborArray(["Encrypt0", protectedBytes, Array.Empty<byte>()]);
        byte[] plaintext;
        try
        {
            plaintext = key.IsLegacy
                ? DecryptCbcAead(key, nonce, ciphertext, aad)
                : DecryptAead(key.Algorithm, key.EncryptionKey, nonce, ciphertext, aad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(aad);
        }

        if ((contentType is string ct && ct == ContentTypeUtf8Padded) || document)
        {
            try
            {
                return Unpad(plaintext);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }

        return plaintext;
    }

    internal static byte[] EncryptAead(
        long algorithm,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> plaintext,
        ReadOnlySpan<byte> aad)
    {
        return algorithm switch
        {
            AlgXChaCha20Poly1305 => CryptXChaCha20Poly1305(true, key, nonce, plaintext, aad),
            AlgXAes256Gcm => CryptXAes256Gcm(true, key, nonce, plaintext, aad),
            AlgAes256Gcm => CryptAes256Gcm(true, key, nonce, plaintext, aad),
            _ => throw new BitwardenProtocolException($"Unsupported COSE AEAD algorithm: {algorithm}.")
        };
    }

    internal static byte[] DecryptAead(
        long algorithm,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> ciphertext,
        ReadOnlySpan<byte> aad)
    {
        if (ciphertext.Length < 16)
        {
            throw new CryptographicException("COSE ciphertext is truncated.");
        }

        return algorithm switch
        {
            AlgXChaCha20Poly1305 => CryptXChaCha20Poly1305(false, key, nonce, ciphertext, aad),
            AlgXAes256Gcm => CryptXAes256Gcm(false, key, nonce, ciphertext, aad),
            AlgAes256Gcm => CryptAes256Gcm(false, key, nonce, ciphertext, aad),
            _ => throw new BitwardenProtocolException($"Unsupported COSE AEAD algorithm: {algorithm}.")
        };
    }

    private static byte[] CryptXAes256Gcm(
        bool encrypt,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> input,
        ReadOnlySpan<byte> aad)
    {
        if (key.Length != 32 || nonce.Length != 24)
        {
            throw new CryptographicException("Invalid XAES-256-GCM key or nonce length.");
        }

        var derived = new byte[32];
        var block = new byte[16];
        block[2] = 0x58; // 'X'
        nonce[..12].CopyTo(block.AsSpan(4, 12));
        var keyCopy = key.ToArray();
        try
        {
            var cmac = new CMac(new AesEngine());
            cmac.Init(new KeyParameter(keyCopy));
            for (var counter = 1; counter <= 2; counter++)
            {
                block[1] = (byte)counter;
                cmac.BlockUpdate(block, 0, block.Length);
                cmac.DoFinal(derived, (counter - 1) * 16);
            }

            return CryptAes256Gcm(encrypt, derived, nonce[12..24], input, aad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(derived);
            CryptographicOperations.ZeroMemory(block);
            CryptographicOperations.ZeroMemory(keyCopy);
        }
    }

    private static byte[] CryptAes256Gcm(
        bool encrypt,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> iv,
        ReadOnlySpan<byte> input,
        ReadOnlySpan<byte> aad)
    {
        if (key.Length != 32 || iv.Length != 12)
        {
            throw new CryptographicException("Invalid AES-256-GCM key or IV length.");
        }

        using var aes = new AesGcm(key, 16);
        if (encrypt)
        {
            var output = new byte[input.Length + 16];
            aes.Encrypt(iv, input, output.AsSpan(0, input.Length), output.AsSpan(input.Length, 16), aad);
            return output;
        }

        var plaintext = new byte[input.Length - 16];
        try
        {
            aes.Decrypt(iv, input[..^16], input[^16..], plaintext, aad);
            return plaintext;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
    }

    private static byte[] CryptXChaCha20Poly1305(
        bool encrypt,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> input,
        ReadOnlySpan<byte> aad)
    {
        if (key.Length != 32 || nonce.Length != 24)
        {
            throw new CryptographicException("Invalid XChaCha20-Poly1305 key or nonce length.");
        }

        var subKey = HChaCha20(key, nonce[..16]);
        var ietfNonce = new byte[12];
        nonce[16..24].CopyTo(ietfNonce.AsSpan(4, 8));
        try
        {
            var cipher = new Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305();
            cipher.Init(encrypt, new AeadParameters(new KeyParameter(subKey), 128, ietfNonce, aad.ToArray()));
            var output = new byte[cipher.GetOutputSize(input.Length)];
            var inputCopy = input.ToArray();
            try
            {
                var written = cipher.ProcessBytes(inputCopy, 0, inputCopy.Length, output, 0);
                written += cipher.DoFinal(output, written);
                return written == output.Length ? output : output[..written];
            }
            catch
            {
                CryptographicOperations.ZeroMemory(output);
                throw;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(inputCopy);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(subKey);
            CryptographicOperations.ZeroMemory(ietfNonce);
        }
    }

    private static byte[] HChaCha20(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce16)
    {
        Span<uint> s = stackalloc uint[16];
        s[0] = 0x61707865;
        s[1] = 0x3320646e;
        s[2] = 0x79622d32;
        s[3] = 0x6b206574;
        for (var i = 0; i < 8; i++)
        {
            s[4 + i] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(i * 4, 4));
        }

        for (var i = 0; i < 4; i++)
        {
            s[12 + i] = BinaryPrimitives.ReadUInt32LittleEndian(nonce16.Slice(i * 4, 4));
        }

        for (var round = 0; round < 10; round++)
        {
            QuarterRound(ref s[0], ref s[4], ref s[8], ref s[12]);
            QuarterRound(ref s[1], ref s[5], ref s[9], ref s[13]);
            QuarterRound(ref s[2], ref s[6], ref s[10], ref s[14]);
            QuarterRound(ref s[3], ref s[7], ref s[11], ref s[15]);
            QuarterRound(ref s[0], ref s[5], ref s[10], ref s[15]);
            QuarterRound(ref s[1], ref s[6], ref s[11], ref s[12]);
            QuarterRound(ref s[2], ref s[7], ref s[8], ref s[13]);
            QuarterRound(ref s[3], ref s[4], ref s[9], ref s[14]);
        }

        var output = new byte[32];
        for (var i = 0; i < 4; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(i * 4, 4), s[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan((i + 4) * 4, 4), s[12 + i]);
        }

        s.Clear();
        return output;
    }

    private static void QuarterRound(ref uint a, ref uint b, ref uint c, ref uint d)
    {
        a += b; d ^= a; d = (d << 16) | (d >> 16);
        c += d; b ^= c; b = (b << 12) | (b >> 20);
        a += b; d ^= a; d = (d << 8) | (d >> 24);
        c += d; b ^= c; b = (b << 7) | (b >> 25);
    }

    private static byte[] DecryptCbcAead(
        TypedSymmetricKey key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> ciphertext,
        ReadOnlySpan<byte> aad)
    {
        if (nonce.Length != 16 || ciphertext.Length < 48 || (ciphertext.Length - 32) % 16 != 0)
        {
            throw new CryptographicException("Invalid COSE CBC-AEAD payload.");
        }

        var dataLen = ciphertext.Length - 32;
        using var hmac = new IncrementalHashWrapper(key.MacKey);
        hmac.Append(CbcAeadDomain);
        hmac.Append(nonce);
        Span<byte> lenBuf = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(lenBuf, dataLen);
        hmac.Append(lenBuf);
        hmac.Append(ciphertext[..dataLen]);
        BinaryPrimitives.WriteInt64BigEndian(lenBuf, aad.Length);
        hmac.Append(lenBuf);
        hmac.Append(aad);
        var computed = hmac.Finish();
        try
        {
            if (!CryptographicOperations.FixedTimeEquals(computed, ciphertext[dataLen..]))
            {
                throw new CryptographicException("COSE CBC-AEAD authentication failed.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(computed);
        }

        var aesKey = key.EncryptionKey.ToArray();
        try
        {
            using var aes = Aes.Create();
            aes.Key = aesKey;
            return aes.DecryptCbc(ciphertext[..dataLen], nonce, PaddingMode.PKCS7);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(aesKey);
        }
    }

    private static byte[] Pad(ReadOnlySpan<byte> bytes, int minimum)
    {
        var count = Math.Max(1, minimum - bytes.Length);
        if (count > 255)
        {
            throw new BitwardenProtocolException("Invalid COSE padding length.");
        }

        var result = new byte[bytes.Length + count];
        bytes.CopyTo(result);
        result.AsSpan(bytes.Length).Fill((byte)count);
        return result;
    }

    private static byte[] Unpad(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0)
        {
            throw new CryptographicException("Missing COSE padding.");
        }

        var count = bytes[^1];
        if (count == 0 || count > bytes.Length)
        {
            throw new CryptographicException("Invalid COSE padding.");
        }

        for (var i = bytes.Length - count; i < bytes.Length; i++)
        {
            if (bytes[i] != count)
            {
                throw new CryptographicException("Invalid COSE padding.");
            }
        }

        return bytes[..^count].ToArray();
    }

    private static byte[] EncodeCborArray(IReadOnlyList<object> items)
    {
        using var ms = new MemoryStream();
        WriteHeader(ms, 4, (ulong)items.Count);
        foreach (var item in items)
        {
            WriteValue(ms, item);
        }

        return ms.ToArray();
    }

    private static byte[] EncodeCborMap(IReadOnlyList<(object Key, object Value)> entries)
    {
        using var ms = new MemoryStream();
        WriteHeader(ms, 5, (ulong)entries.Count);
        foreach (var (key, value) in entries)
        {
            WriteValue(ms, key);
            WriteValue(ms, value);
        }

        return ms.ToArray();
    }

    private static void WriteValue(MemoryStream ms, object value)
    {
        switch (value)
        {
            case long number when number >= 0:
                WriteHeader(ms, 0, (ulong)number);
                break;
            case long number:
                WriteHeader(ms, 1, (ulong)(-1L - number));
                break;
            case byte[] bytes:
                WriteHeader(ms, 2, (ulong)bytes.Length);
                ms.Write(bytes);
                break;
            case string text:
                var utf8 = Encoding.UTF8.GetBytes(text);
                WriteHeader(ms, 3, (ulong)utf8.Length);
                ms.Write(utf8);
                break;
            case IReadOnlyList<(object Key, object Value)> map:
                WriteHeader(ms, 5, (ulong)map.Count);
                foreach (var (k, v) in map)
                {
                    WriteValue(ms, k);
                    WriteValue(ms, v);
                }

                break;
            default:
                throw new BitwardenProtocolException("Unsupported CBOR type in COSE encoding.");
        }
    }

    private static void WriteHeader(MemoryStream ms, int majorType, ulong value)
    {
        var prefix = (byte)(majorType << 5);
        if (value < 24)
        {
            ms.WriteByte((byte)(prefix | value));
        }
        else if (value <= byte.MaxValue)
        {
            ms.WriteByte((byte)(prefix | 24));
            ms.WriteByte((byte)value);
        }
        else if (value <= ushort.MaxValue)
        {
            ms.WriteByte((byte)(prefix | 25));
            Span<byte> buf = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(buf, (ushort)value);
            ms.Write(buf);
        }
        else if (value <= uint.MaxValue)
        {
            ms.WriteByte((byte)(prefix | 26));
            Span<byte> buf = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(buf, (uint)value);
            ms.Write(buf);
        }
        else
        {
            ms.WriteByte((byte)(prefix | 27));
            Span<byte> buf = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(buf, value);
            ms.Write(buf);
        }
    }

    private static List<object> ReadCborArray(ReadOnlySpan<byte> data, ref int offset)
    {
        var (major, len) = ReadHeader(data, ref offset);
        if (major != 4 || len > 1024)
        {
            throw new BitwardenProtocolException("Expected CBOR array.");
        }

        var list = new List<object>((int)len);
        for (ulong i = 0; i < len; i++)
        {
            list.Add(ReadValue(data, ref offset));
        }

        return list;
    }

    private static Dictionary<long, object> ReadCborMap(ReadOnlySpan<byte> data, ref int offset)
    {
        var (major, len) = ReadHeader(data, ref offset);
        if (major != 5 || len > 1024)
        {
            throw new BitwardenProtocolException("Expected CBOR map.");
        }

        var dict = new Dictionary<long, object>((int)len);
        for (ulong i = 0; i < len; i++)
        {
            if (ReadValue(data, ref offset) is not long key)
            {
                throw new BitwardenProtocolException("Expected integer CBOR map key in COSE header.");
            }

            dict[key] = ReadValue(data, ref offset);
        }

        return dict;
    }

    private static object ReadValue(ReadOnlySpan<byte> data, ref int offset)
    {
        var (major, val) = ReadHeader(data, ref offset);
        return major switch
        {
            0 => checked((long)val),
            1 => -1L - checked((long)val),
            2 => ReadSlice(data, ref offset, val),
            3 => Encoding.UTF8.GetString(ReadSlice(data, ref offset, val)),
            4 => ReadArrayBody(data, ref offset, val),
            5 => ReadMapBody(data, ref offset, val),
            _ => throw new BitwardenProtocolException($"Unsupported CBOR major type {major}.")
        };
    }

    private static List<object> ReadArrayBody(ReadOnlySpan<byte> data, ref int offset, ulong len)
    {
        if (len > 1024)
        {
            throw new BitwardenProtocolException("CBOR array exceeds limit.");
        }

        var list = new List<object>((int)len);
        for (ulong i = 0; i < len; i++)
        {
            list.Add(ReadValue(data, ref offset));
        }

        return list;
    }

    private static Dictionary<long, object> ReadMapBody(ReadOnlySpan<byte> data, ref int offset, ulong len)
    {
        if (len > 1024)
        {
            throw new BitwardenProtocolException("CBOR map exceeds limit.");
        }

        var dict = new Dictionary<long, object>((int)len);
        for (ulong i = 0; i < len; i++)
        {
            if (ReadValue(data, ref offset) is not long key)
            {
                throw new BitwardenProtocolException("Expected integer CBOR map key.");
            }

            dict[key] = ReadValue(data, ref offset);
        }

        return dict;
    }

    private static byte[] ReadSlice(ReadOnlySpan<byte> data, ref int offset, ulong len)
    {
        if (len > (ulong)(data.Length - offset))
        {
            throw new BitwardenProtocolException("Truncated CBOR byte/text string.");
        }

        var result = data.Slice(offset, (int)len).ToArray();
        offset += (int)len;
        return result;
    }

    private static (int Major, ulong Value) ReadHeader(ReadOnlySpan<byte> data, ref int offset)
    {
        if (offset >= data.Length)
        {
            throw new BitwardenProtocolException("Unexpected end of CBOR data.");
        }

        var initial = data[offset++];
        var major = initial >> 5;
        var info = initial & 0x1F;
        if (info < 24)
        {
            return (major, (ulong)info);
        }

        if (info == 24 && offset + 1 <= data.Length)
        {
            return (major, data[offset++]);
        }

        if (info == 25 && offset + 2 <= data.Length)
        {
            var val = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));
            offset += 2;
            return (major, val);
        }

        if (info == 26 && offset + 4 <= data.Length)
        {
            var val = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));
            offset += 4;
            return (major, val);
        }

        if (info == 27 && offset + 8 <= data.Length)
        {
            var val = BinaryPrimitives.ReadUInt64BigEndian(data.Slice(offset, 8));
            offset += 8;
            return (major, val);
        }

        throw new BitwardenProtocolException("Malformed CBOR length encoding.");
    }

    private static string ToBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string value)
    {
        var normalized = value.Replace('-', '+').Replace('_', '/');
        normalized = normalized.PadRight(normalized.Length + ((4 - normalized.Length % 4) % 4), '=');
        return Convert.FromBase64String(normalized);
    }

    private sealed class IncrementalHashWrapper(ReadOnlySpan<byte> key) : IDisposable
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);

        public void Append(ReadOnlySpan<byte> data) => _hash.AppendData(data);
        public byte[] Finish() => _hash.GetHashAndReset();
        public void Dispose() => _hash.Dispose();
    }
}

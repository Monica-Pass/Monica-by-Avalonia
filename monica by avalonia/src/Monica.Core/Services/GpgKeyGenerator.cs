using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Monica.Core.Services;

public enum GpgKeyAlgorithm
{
    Rsa2048 = 0,
    Rsa4096 = 1
}

public sealed record GeneratedGpgKeyPair(
    GpgKeyAlgorithm Algorithm,
    string UserId,
    string FingerprintHex,
    string KeyIdHex,
    DateTimeOffset CreatedAtUtc,
    string PublicKeyArmor,
    string PrivateKeyArmor);

/// <summary>
/// Generates RFC 4880 OpenPGP v4 RSA key pairs with deterministic v4 SHA-1 fingerprints,
/// 64-bit key IDs, and CRC24-checksummed ASCII-armored public/private key blocks.
/// </summary>
public static class GpgKeyGenerator
{
    public static GeneratedGpgKeyPair Generate(
        string userName,
        string email,
        GpgKeyAlgorithm algorithm = GpgKeyAlgorithm.Rsa2048,
        DateTimeOffset? createdAtUtc = null)
    {
        var name = string.IsNullOrWhiteSpace(userName) ? "Monica User" : userName.Trim();
        var userId = string.IsNullOrWhiteSpace(email) ? name : $"{name} <{email.Trim()}>";
        var created = (createdAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var keySize = algorithm == GpgKeyAlgorithm.Rsa4096 ? 4096 : 2048;

        using var rsa = RSA.Create(keySize);
        var p = rsa.ExportParameters(includePrivateParameters: true);

        var pubBody = BuildPublicKeyPacketBody(created, p.Modulus!, p.Exponent!);
        var fingerprint = ComputeV4Fingerprint(pubBody);
        var fingerprintHex = Convert.ToHexString(fingerprint);
        var keyIdHex = fingerprintHex[^16..];

        var uidPacket = WrapPacket(13, Encoding.UTF8.GetBytes(userId));
        var publicBlock = Concat(WrapPacket(6, pubBody), uidPacket);
        var secretBody = BuildSecretKeyPacketBody(pubBody, p.D!, p.P!, p.Q!, p.InverseQ!);
        var secretBlock = Concat(WrapPacket(5, secretBody), uidPacket);

        try
        {
            return new GeneratedGpgKeyPair(
                algorithm,
                userId,
                fingerprintHex,
                keyIdHex,
                created,
                Armor("PGP PUBLIC KEY BLOCK", publicBlock),
                Armor("PGP PRIVATE KEY BLOCK", secretBlock));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretBody);
            CryptographicOperations.ZeroMemory(secretBlock);
        }
    }

    private static byte[] BuildPublicKeyPacketBody(DateTimeOffset createdUtc, byte[] n, byte[] e)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(4); // RFC 4880 v4
        WriteUInt32(ms, (uint)Math.Max(0, createdUtc.ToUnixTimeSeconds()));
        ms.WriteByte(1); // RSA (Encrypt or Sign)
        WriteMpi(ms, n);
        WriteMpi(ms, e);
        return ms.ToArray();
    }

    private static byte[] BuildSecretKeyPacketBody(byte[] pubBody, byte[] d, byte[] p, byte[] q, byte[] u)
    {
        using var ms = new MemoryStream();
        ms.Write(pubBody);
        ms.WriteByte(0); // S2K usage = 0 (unencrypted raw secret material; vault encrypts at rest)

        using var secretPart = new MemoryStream();
        WriteMpi(secretPart, d);
        WriteMpi(secretPart, p);
        WriteMpi(secretPart, q);
        WriteMpi(secretPart, u);
        var secretBytes = secretPart.ToArray();
        ms.Write(secretBytes);

        ushort checksum = 0;
        foreach (var b in secretBytes)
        {
            checksum = unchecked((ushort)(checksum + b));
        }

        ms.WriteByte((byte)(checksum >> 8));
        ms.WriteByte((byte)(checksum & 0xFF));
        CryptographicOperations.ZeroMemory(secretBytes);
        return ms.ToArray();
    }

    private static byte[] ComputeV4Fingerprint(byte[] publicKeyPacketBody)
    {
        var input = new byte[3 + publicKeyPacketBody.Length];
        input[0] = 0x99;
        input[1] = (byte)(publicKeyPacketBody.Length >> 8);
        input[2] = (byte)(publicKeyPacketBody.Length & 0xFF);
        Buffer.BlockCopy(publicKeyPacketBody, 0, input, 3, publicKeyPacketBody.Length);
        return SHA1.HashData(input);
    }

    private static byte[] WrapPacket(byte tag, byte[] body)
    {
        using var ms = new MemoryStream();
        ms.WriteByte((byte)(0xC0 | (tag & 0x3F)));
        if (body.Length < 192)
        {
            ms.WriteByte((byte)body.Length);
        }
        else if (body.Length < 8384)
        {
            var adjusted = body.Length - 192;
            ms.WriteByte((byte)((adjusted >> 8) + 192));
            ms.WriteByte((byte)(adjusted & 0xFF));
        }
        else
        {
            ms.WriteByte(255);
            WriteUInt32(ms, (uint)body.Length);
        }

        ms.Write(body);
        return ms.ToArray();
    }

    private static string Armor(string label, byte[] data)
    {
        var b64 = Convert.ToBase64String(data);
        var crc = ComputeCrc24(data);
        byte[] crcBytes = [(byte)(crc >> 16), (byte)((crc >> 8) & 0xFF), (byte)(crc & 0xFF)];
        var sb = new StringBuilder();
        sb.AppendLine($"-----BEGIN {label}-----");
        sb.AppendLine();
        for (var i = 0; i < b64.Length; i += 64)
        {
            sb.AppendLine(b64.Substring(i, Math.Min(64, b64.Length - i)));
        }

        sb.AppendLine("=" + Convert.ToBase64String(crcBytes));
        sb.Append($"-----END {label}-----");
        return sb.ToString();
    }

    private static int ComputeCrc24(ReadOnlySpan<byte> data)
    {
        var crc = 0xB704CE;
        foreach (var b in data)
        {
            crc ^= b << 16;
            for (var i = 0; i < 8; i++)
            {
                crc <<= 1;
                if ((crc & 0x1000000) != 0)
                {
                    crc ^= 0x1864CFB;
                }
            }
        }

        return crc & 0xFFFFFF;
    }

    private static void WriteMpi(MemoryStream ms, byte[] bigEndian)
    {
        var start = 0;
        while (start < bigEndian.Length && bigEndian[start] == 0)
        {
            start++;
        }

        var slice = bigEndian.AsSpan(start);
        if (slice.Length == 0)
        {
            ms.WriteByte(0);
            ms.WriteByte(0);
            return;
        }

        var leadingBits = 8 - System.Numerics.BitOperations.LeadingZeroCount((uint)slice[0] << 24);
        var totalBits = ((slice.Length - 1) * 8) + leadingBits;
        ms.WriteByte((byte)(totalBits >> 8));
        ms.WriteByte((byte)(totalBits & 0xFF));
        ms.Write(slice);
    }

    private static void WriteUInt32(MemoryStream ms, uint value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buf, value);
        ms.Write(buf);
    }

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var combined = new byte[a.Length + b.Length];
        Buffer.BlockCopy(a, 0, combined, 0, a.Length);
        Buffer.BlockCopy(b, 0, combined, a.Length, b.Length);
        return combined;
    }
}

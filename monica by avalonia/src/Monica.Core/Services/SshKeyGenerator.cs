using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace Monica.Core.Services;

public enum SshKeyAlgorithm
{
    Ed25519 = 0,
    Rsa2048 = 1,
    Rsa4096 = 2,
    EcdsaP256 = 3,
    EcdsaP384 = 4
}

public sealed record GeneratedSshKeyPair(
    SshKeyAlgorithm Algorithm,
    string PublicKeyAuthorizedKeys,
    string PrivateKeyPem,
    string Sha256Fingerprint,
    string Comment);

/// <summary>
/// Generates OpenSSH-compatible Ed25519, RSA (2048/4096), and ECDSA (P-256/P-384) key pairs
/// with OpenSSH authorized_keys public format and SHA-256 fingerprints.
/// </summary>
public static class SshKeyGenerator
{
    public static GeneratedSshKeyPair Generate(SshKeyAlgorithm algorithm, string comment = "monica@desktop")
    {
        var safeComment = (comment ?? "").Trim().Replace('\r', ' ').Replace('\n', ' ');
        return algorithm switch
        {
            SshKeyAlgorithm.Ed25519 => GenerateEd25519(safeComment),
            SshKeyAlgorithm.Rsa2048 => GenerateRsa(2048, algorithm, safeComment),
            SshKeyAlgorithm.Rsa4096 => GenerateRsa(4096, algorithm, safeComment),
            SshKeyAlgorithm.EcdsaP256 => GenerateEcdsa(ECCurve.NamedCurves.nistP256, "nistp256", "ecdsa-sha2-nistp256", algorithm, safeComment),
            SshKeyAlgorithm.EcdsaP384 => GenerateEcdsa(ECCurve.NamedCurves.nistP384, "nistp384", "ecdsa-sha2-nistp384", algorithm, safeComment),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, null)
        };
    }

    private static GeneratedSshKeyPair GenerateEd25519(string comment)
    {
        var generator = new Ed25519KeyPairGenerator();
        generator.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
        var pair = generator.GenerateKeyPair();
        var privateParams = (Ed25519PrivateKeyParameters)pair.Private;
        var publicParams = (Ed25519PublicKeyParameters)pair.Public;
        var privBytes = privateParams.GetEncoded();
        var pubBytes = publicParams.GetEncoded();
        try
        {
            var pubBlob = BuildWireBlob(w =>
            {
                WriteSshString(w, "ssh-ed25519");
                WriteSshBytes(w, pubBytes);
            });
            var combinedKey = new byte[privBytes.Length + pubBytes.Length];
            privBytes.CopyTo(combinedKey, 0);
            pubBytes.CopyTo(combinedKey, privBytes.Length);
            var privatePem = BuildOpenSshEd25519PrivateKeyPem(pubBlob, pubBytes, combinedKey, comment);
            CryptographicOperations.ZeroMemory(combinedKey);

            var authorized = FormatAuthorizedKey("ssh-ed25519", pubBlob, comment);
            return new GeneratedSshKeyPair(
                SshKeyAlgorithm.Ed25519,
                authorized,
                privatePem,
                ComputeFingerprint(pubBlob),
                comment);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privBytes);
        }
    }

    private static GeneratedSshKeyPair GenerateRsa(int keySize, SshKeyAlgorithm algorithm, string comment)
    {
        using var rsa = RSA.Create(keySize);
        var parameters = rsa.ExportParameters(includePrivateParameters: false);
        var pubBlob = BuildWireBlob(w =>
        {
            WriteSshString(w, "ssh-rsa");
            WriteMpInt(w, parameters.Exponent!);
            WriteMpInt(w, parameters.Modulus!);
        });
        var privatePem = rsa.ExportPkcs8PrivateKeyPem();
        return new GeneratedSshKeyPair(
            algorithm,
            FormatAuthorizedKey("ssh-rsa", pubBlob, comment),
            privatePem,
            ComputeFingerprint(pubBlob),
            comment);
    }

    private static GeneratedSshKeyPair GenerateEcdsa(
        ECCurve curve,
        string curveName,
        string keyType,
        SshKeyAlgorithm algorithm,
        string comment)
    {
        using var ecdsa = ECDsa.Create(curve);
        var parameters = ecdsa.ExportParameters(includePrivateParameters: false);
        var x = parameters.Q.X!;
        var y = parameters.Q.Y!;
        var uncompressedPoint = new byte[1 + x.Length + y.Length];
        uncompressedPoint[0] = 0x04;
        x.CopyTo(uncompressedPoint, 1);
        y.CopyTo(uncompressedPoint, 1 + x.Length);

        var pubBlob = BuildWireBlob(w =>
        {
            WriteSshString(w, keyType);
            WriteSshString(w, curveName);
            WriteSshBytes(w, uncompressedPoint);
        });
        var privatePem = ecdsa.ExportPkcs8PrivateKeyPem();
        return new GeneratedSshKeyPair(
            algorithm,
            FormatAuthorizedKey(keyType, pubBlob, comment),
            privatePem,
            ComputeFingerprint(pubBlob),
            comment);
    }

    private static string BuildOpenSshEd25519PrivateKeyPem(
        byte[] pubBlob,
        byte[] pubBytes,
        byte[] privPlusPub64,
        string comment)
    {
        var checkInt = RandomNumberGenerator.GetInt32(int.MaxValue);
        var privateSection = BuildWireBlob(w =>
        {
            WriteUInt32(w, (uint)checkInt);
            WriteUInt32(w, (uint)checkInt);
            WriteSshString(w, "ssh-ed25519");
            WriteSshBytes(w, pubBytes);
            WriteSshBytes(w, privPlusPub64);
            WriteSshString(w, comment);
            var pad = 1;
            while (w.Length % 8 != 0)
            {
                w.WriteByte((byte)pad++);
            }
        });

        var envelope = BuildWireBlob(w =>
        {
            w.Write(Encoding.ASCII.GetBytes("openssh-key-v1\0"));
            WriteSshString(w, "none");
            WriteSshString(w, "none");
            WriteSshBytes(w, []);
            WriteUInt32(w, 1);
            WriteSshBytes(w, pubBlob);
            WriteSshBytes(w, privateSection);
        });
        CryptographicOperations.ZeroMemory(privateSection);

        var base64 = Convert.ToBase64String(envelope);
        CryptographicOperations.ZeroMemory(envelope);
        var sb = new StringBuilder();
        sb.AppendLine("-----BEGIN OPENSSH PRIVATE KEY-----");
        for (var i = 0; i < base64.Length; i += 70)
        {
            sb.AppendLine(base64.Substring(i, Math.Min(70, base64.Length - i)));
        }

        sb.Append("-----END OPENSSH PRIVATE KEY-----");
        return sb.ToString();
    }

    private static string FormatAuthorizedKey(string keyType, byte[] pubBlob, string comment) =>
        string.IsNullOrWhiteSpace(comment)
            ? $"{keyType} {Convert.ToBase64String(pubBlob)}"
            : $"{keyType} {Convert.ToBase64String(pubBlob)} {comment}";

    private static string ComputeFingerprint(byte[] pubBlob)
    {
        var hash = SHA256.HashData(pubBlob);
        return "SHA256:" + Convert.ToBase64String(hash).TrimEnd('=');
    }

    private static byte[] BuildWireBlob(Action<MemoryStream> writer)
    {
        using var ms = new MemoryStream();
        writer(ms);
        return ms.ToArray();
    }

    private static void WriteUInt32(MemoryStream ms, uint value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buf, value);
        ms.Write(buf);
    }

    private static void WriteSshString(MemoryStream ms, string text) =>
        WriteSshBytes(ms, Encoding.UTF8.GetBytes(text));

    private static void WriteSshBytes(MemoryStream ms, ReadOnlySpan<byte> data)
    {
        WriteUInt32(ms, (uint)data.Length);
        ms.Write(data);
    }

    private static void WriteMpInt(MemoryStream ms, byte[] bigEndianUnsigned)
    {
        var start = 0;
        while (start < bigEndianUnsigned.Length && bigEndianUnsigned[start] == 0)
        {
            start++;
        }

        var slice = bigEndianUnsigned.AsSpan(start);
        if (slice.Length == 0)
        {
            WriteUInt32(ms, 0);
            return;
        }

        var needsSignPad = (slice[0] & 0x80) != 0;
        WriteUInt32(ms, (uint)(slice.Length + (needsSignPad ? 1 : 0)));
        if (needsSignPad)
        {
            ms.WriteByte(0);
        }

        ms.Write(slice);
    }
}

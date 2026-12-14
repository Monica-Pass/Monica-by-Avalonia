using System.Security.Cryptography;

namespace Monica.Core.Bitwarden;

/// <summary>
/// Unwraps Bitwarden organization/team symmetric keys from a user's encrypted RSA PKCS#8
/// private key (Type 2) and RSA-OAEP encrypted organization key strings (Type 4 SHA-1 / Type 3 SHA-256).
/// </summary>
public static class BitwardenOrganizationKeyUnwrapper
{
    public const int CipherTypeRsa2048OaepSha256 = 3;
    public const int CipherTypeRsa2048OaepSha1 = 4;

    public static byte[] DecryptPrivateKeyPkcs8(string encryptedPrivateKey, BitwardenSymmetricKey vaultKey)
    {
        ArgumentNullException.ThrowIfNull(vaultKey);
        return BitwardenCipherStringCrypto.Decrypt(encryptedPrivateKey, vaultKey);
    }

    public static BitwardenSymmetricKey UnwrapOrganizationKey(
        string encryptedOrgKey,
        ReadOnlySpan<byte> privateKeyPkcs8)
    {
        if (string.IsNullOrWhiteSpace(encryptedOrgKey))
        {
            throw new BitwardenProtocolException("Bitwarden organization key cipher string is empty.");
        }

        var separator = encryptedOrgKey.IndexOf('.');
        if (separator <= 0 || !int.TryParse(encryptedOrgKey.AsSpan(0, separator), out var cipherType))
        {
            throw new BitwardenProtocolException("Bitwarden organization key has an invalid cipher type.");
        }

        var padding = cipherType switch
        {
            CipherTypeRsa2048OaepSha1 => RSAEncryptionPadding.OaepSHA1,
            CipherTypeRsa2048OaepSha256 => RSAEncryptionPadding.OaepSHA256,
            _ => throw new BitwardenProtocolException($"Unsupported Bitwarden RSA key cipher type: {cipherType}.")
        };

        var body = encryptedOrgKey[(separator + 1)..];
        var ciphertext = Convert.FromBase64String(body);
        byte[]? decrypted = null;
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportPkcs8PrivateKey(privateKeyPkcs8, out _);
            decrypted = rsa.Decrypt(ciphertext, padding);
            if (decrypted.Length != BitwardenSymmetricKey.CombinedSize)
            {
                throw new CryptographicException("Unwrapped Bitwarden organization key must be 64 bytes.");
            }

            return new BitwardenSymmetricKey(
                decrypted.AsSpan(0, BitwardenSymmetricKey.ComponentSize),
                decrypted.AsSpan(BitwardenSymmetricKey.ComponentSize, BitwardenSymmetricKey.ComponentSize));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(ciphertext);
            if (decrypted is not null)
            {
                CryptographicOperations.ZeroMemory(decrypted);
            }
        }
    }

    public static string EncryptWithPublicKeySpki(
        ReadOnlySpan<byte> plaintext,
        ReadOnlySpan<byte> publicKeySpki,
        bool useSha256 = false)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(publicKeySpki, out _);
        var padding = useSha256 ? RSAEncryptionPadding.OaepSHA256 : RSAEncryptionPadding.OaepSHA1;
        var ciphertext = rsa.Encrypt(plaintext, padding);
        var type = useSha256 ? CipherTypeRsa2048OaepSha256 : CipherTypeRsa2048OaepSha1;
        return $"{type}.{Convert.ToBase64String(ciphertext)}";
    }

    public static string DeriveFingerprintPhrase(string fingerprintMaterial, ReadOnlySpan<byte> publicKeyDer)
    {
        if (string.IsNullOrWhiteSpace(fingerprintMaterial))
        {
            throw new ArgumentException("Fingerprint material is required.", nameof(fingerprintMaterial));
        }

        var keyHash = SHA256.HashData(publicKeyDer);
        var info = System.Text.Encoding.UTF8.GetBytes("fingerprint");
        var salt = System.Text.Encoding.UTF8.GetBytes(fingerprintMaterial.Trim());
        var prk = HMACSHA256.HashData(salt, keyHash);
        var derived = new byte[32];
        try
        {
            var expandInput = new byte[info.Length + 1];
            info.CopyTo(expandInput, 0);
            expandInput[^1] = 1;
            var block = HMACSHA256.HashData(prk, expandInput);
            block.CopyTo(derived, 0);
            CryptographicOperations.ZeroMemory(block);

            var words = new string[5];
            var value = new System.Numerics.BigInteger(derived, isUnsigned: true, isBigEndian: true);
            var listSize = (System.Numerics.BigInteger)FingerprintWordList.Length;
            for (var i = 0; i < words.Length; i++)
            {
                value = System.Numerics.BigInteger.DivRem(value, listSize, out var rem);
                words[i] = FingerprintWordList[(int)rem];
            }

            return string.Join('-', words);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyHash);
            CryptographicOperations.ZeroMemory(prk);
            CryptographicOperations.ZeroMemory(derived);
        }
    }

    private static readonly string[] FingerprintWordList =
    [
        "acorn", "agate", "alder", "amber", "anvil", "apple", "apron", "arbor",
        "aspen", "atlas", "badge", "basil", "beech", "berry", "birch", "blade",
        "bloom", "board", "bough", "brass", "breeze", "brick", "brook", "brush",
        "cabin", "cairn", "camel", "canal", "canoe", "cedar", "chalk", "charm",
        "chess", "chime", "cider", "cinder", "cliff", "cloak", "cloud", "clover",
        "cobalt", "comet", "coral", "crane", "creek", "crest", "crown", "cypress",
        "daisy", "delta", "depot", "diver", "drift", "dune", "eagle", "earth",
        "ebony", "elder", "ember", "fable", "falcon", "ferry", "field", "finch",
        "fjord", "flame", "flint", "flora", "flute", "forge", "frost", "gable",
        "garnet", "glade", "gleam", "globe", "gorge", "grain", "grape", "grove",
        "harbor", "haven", "hazel", "heath", "heron", "holly", "honey", "ivory",
        "jasper", "jewel", "juniper", "kayak", "kestrel", "knoll", "lagoon", "larch",
        "laurel", "lemon", "lilac", "linden", "linen", "lotus", "lunar", "maple",
        "marble", "marsh", "meadow", "melon", "mesa", "meteor", "mint", "misty",
        "mossy", "myrtle", "nebula", "nectar", "needle", "nickel", "north", "nutmeg",
        "oasis", "ochre", "olive", "onyx", "opal", "orchid", "oriole", "osprey",
        "otter", "pebble", "pelican", "peony", "pepper", "perch", "petal", "pewter",
        "phoenix", "pillar", "pine", "plaza", "plume", "poplar", "prism", "quartz",
        "quail", "quill", "quiver", "radish", "raven", "redwood", "reed", "reef",
        "ridge", "ripple", "river", "robin", "rowan", "ruby", "russet", "sable",
        "saffron", "sage", "salmon", "sandal", "sapphire", "scarf", "schooner", "sequoia",
        "shale", "shell", "sierra", "signal", "silver", "slate", "sorrel", "sparrow",
        "spruce", "starling", "stone", "stork", "stream", "summit", "sundial", "sycamore",
        "tamarind", "tansy", "teak", "terrace", "thistle", "thrush", "thyme", "timber",
        "topaz", "torch", "trail", "trillium", "trout", "tulip", "tundra", "turret",
        "umber", "urchin", "valley", "velvet", "verbena", "verge", "vessel", "violet",
        "vireo", "walnut", "warbler", "water", "weaver", "willow", "wisteria", "wren",
        "yarrow", "yucca", "zenith", "zephyr", "zinnia", "zircon"
    ];
}

using System.Text.Json;
using Monica.Core.MonicaCloud;
using OtpNet;

namespace Monica.Tests;

public sealed class MonicaCloudCryptoTests
{
    private static JsonDocument LoadVectors()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "monica-cloud-test-vectors.json");
        return JsonDocument.Parse(File.ReadAllText(path));
    }

    [Fact]
    public void SharedProtocolVectors_MatchExactly()
    {
        using var doc = LoadVectors();
        var root = doc.RootElement;

        // KDF
        var kdf = root.GetProperty("kdf");
        var email = kdf.GetProperty("email").GetString()!;
        var password = kdf.GetProperty("password").GetString()!;
        var iterations = kdf.GetProperty("iterations").GetInt32();
        var expectedMasterKey = Convert.FromHexString(kdf.GetProperty("masterKey").GetString()!);
        var expectedAuthHash = kdf.GetProperty("authHash").GetString()!;
        var expectedWrapKey = Convert.FromHexString(kdf.GetProperty("wrapKey").GetString()!);

        using var keys = MonicaCloudCrypto.DeriveMasterKeys(
            email,
            password,
            new MonicaCloudKdfParameters(MonicaCloudKdfType.Pbkdf2Sha256, iterations));
        Assert.Equal(expectedMasterKey, keys.MasterKey);
        Assert.Equal(expectedAuthHash, keys.AuthHash);
        Assert.Equal(expectedWrapKey, keys.WrapKey);

        // User key
        var userKeyVec = root.GetProperty("userKey");
        var expectedUserKey = Convert.FromHexString(userKeyVec.GetProperty("raw").GetString()!);
        var protectedUserKey = userKeyVec.GetProperty("protectedUserKey").GetString()!;
        Assert.Equal(expectedUserKey, MonicaCloudCrypto.UnwrapUserKey(keys.WrapKey, protectedUserKey));
        Assert.Equal(
            protectedUserKey,
            MonicaCloudCrypto.WrapUserKey(keys.WrapKey, expectedUserKey, Enumerable.Repeat((byte)0x01, 12).ToArray()));

        // Item
        var itemVec = root.GetProperty("item");
        var expectedItemKey = Convert.FromHexString(itemVec.GetProperty("itemKey").GetString()!);
        var encItemKey = itemVec.GetProperty("key").GetString()!;
        var encItemData = itemVec.GetProperty("data").GetString()!;
        var expectedPayloadJson = itemVec.GetProperty("payload").GetRawText();
        var (decryptedJson, decryptedItemKey) = MonicaCloudCrypto.DecryptItemPayload(expectedUserKey, encItemKey, encItemData);
        Assert.Equal(expectedItemKey, decryptedItemKey);
        using (var actualDoc = JsonDocument.Parse(decryptedJson))
        using (var expectedDoc = JsonDocument.Parse(expectedPayloadJson))
        {
            Assert.Equal(expectedDoc.RootElement.GetProperty("name").GetString(), actualDoc.RootElement.GetProperty("name").GetString());
            Assert.Equal(expectedDoc.RootElement.GetProperty("login").GetProperty("password").GetString(), actualDoc.RootElement.GetProperty("login").GetProperty("password").GetString());
        }

        // Re-encrypt item with deterministic nonces matching the vector.
        var reencrypted = MonicaCloudCrypto.EncryptItemPayload(
            expectedUserKey,
            decryptedJson,
            expectedItemKey,
            Enumerable.Repeat((byte)0x02, 12).ToArray(),
            Enumerable.Repeat((byte)0x03, 12).ToArray());
        Assert.Equal(encItemKey, reencrypted.Key);
        Assert.Equal(encItemData, reencrypted.Data);

        // Chunked blob (MCB1)
        var blobVec = root.GetProperty("blob");
        var blobKey = Convert.FromHexString(blobVec.GetProperty("key").GetString()!);
        var chunkSize = blobVec.GetProperty("chunkSize").GetInt32();
        var plaintext = Convert.FromHexString(blobVec.GetProperty("plaintext").GetString()!);
        var ciphertext = Convert.FromHexString(blobVec.GetProperty("ciphertext").GetString()!);
        Assert.Equal(ciphertext.Length, MonicaCloudCrypto.CalculateEncryptedBlobSize(plaintext.Length, chunkSize));
        Assert.Equal(plaintext, MonicaCloudCrypto.DecryptBlob(blobKey, ciphertext));
        var reencryptedBlob = MonicaCloudCrypto.EncryptBlob(
            blobKey,
            plaintext,
            chunkSize,
            i => Enumerable.Repeat((byte)(0x40 + i), 12).ToArray());
        Assert.Equal(ciphertext, reencryptedBlob);

        // Send
        var sendVec = root.GetProperty("send");
        var expectedSendKey = Convert.FromHexString(sendVec.GetProperty("sendKey").GetString()!);
        var expectedSendKeyUrl = sendVec.GetProperty("sendKeyUrl").GetString()!;
        var expectedContentKey = Convert.FromHexString(sendVec.GetProperty("contentKey").GetString()!);
        var expectedText = sendVec.GetProperty("text").GetString()!;
        var encryptedText = sendVec.GetProperty("encryptedText").GetString()!;
        var sendPassword = sendVec.GetProperty("password").GetString()!;
        var expectedPasswordHash = sendVec.GetProperty("passwordHash").GetString()!;

        using var sendKeys = MonicaCloudCrypto.DeriveSendKeys(expectedSendKey);
        Assert.Equal(expectedSendKeyUrl, sendKeys.SendKeyUrl);
        Assert.Equal(expectedSendKey, MonicaCloudCrypto.DecodeSendKeyUrl(expectedSendKeyUrl));
        Assert.Equal(expectedContentKey, sendKeys.ContentKey);
        Assert.Equal(expectedText, MonicaCloudCrypto.DecryptString(sendKeys.ContentKey, encryptedText));
        Assert.Equal(
            encryptedText,
            MonicaCloudCrypto.EncryptString(sendKeys.ContentKey, expectedText, Enumerable.Repeat((byte)0x04, 12).ToArray()));
        Assert.Equal(expectedPasswordHash, MonicaCloudCrypto.DeriveSendPasswordHash(sendPassword, expectedSendKey));

        // TOTP reference check
        var totpVec = root.GetProperty("totp");
        var totp = new Totp(
            Base32Encoding.ToBytes(totpVec.GetProperty("secret").GetString()!),
            step: totpVec.GetProperty("period").GetInt32(),
            mode: OtpHashMode.Sha1,
            totpSize: totpVec.GetProperty("digits").GetInt32());
        Assert.Equal(
            totpVec.GetProperty("code").GetString()!,
            totp.ComputeTotp(DateTimeOffset.FromUnixTimeSeconds(totpVec.GetProperty("unixTime").GetInt64()).UtcDateTime));
    }

    [Fact]
    public void MasterKey_NormalizesEmailAndUnicodePassword()
    {
        var kdf = new MonicaCloudKdfParameters(MonicaCloudKdfType.Pbkdf2Sha256, 100_000);
        // "e\u0301" (NFD) must equal "\u00e9" (NFC)
        using var a = MonicaCloudCrypto.DeriveMasterKeys(" User@Example.com ", "cafe\u0301-pass", kdf);
        using var b = MonicaCloudCrypto.DeriveMasterKeys("user@example.com", "caf\u00e9-pass", kdf);
        Assert.Equal(a.MasterKey, b.MasterKey);
        Assert.Equal(a.AuthHash, b.AuthHash);
        Assert.Equal(a.WrapKey, b.WrapKey);
    }

    [Fact]
    public void Argon2id_DerivesDeterministicKeyWithRawEmailSalt()
    {
        var kdf = new MonicaCloudKdfParameters(MonicaCloudKdfType.Argon2id, 1, 65_536, 4);
        using var a = MonicaCloudCrypto.DeriveMasterKeys(" Argon@Example.com ", "secret-pass", kdf);
        using var b = MonicaCloudCrypto.DeriveMasterKeys("argon@example.com", "secret-pass", kdf);
        Assert.Equal(32, a.MasterKey.Length);
        Assert.Equal(a.MasterKey, b.MasterKey);
        Assert.Equal(a.AuthHash, b.AuthHash);
        Assert.Equal(a.WrapKey, b.WrapKey);
    }

    [Fact]
    public void EncString_RejectsUnsupportedVersionAndTampering()
    {
        var key = MonicaCloudCrypto.GenerateKey();
        var valid = MonicaCloudCrypto.EncryptString(key, "hello");
        Assert.Equal("hello", MonicaCloudCrypto.DecryptString(key, valid));

        Assert.Throws<MonicaCloudProtocolException>(() => MonicaCloudCrypto.DecryptString(key, "2." + valid[2..]));
        Assert.Throws<MonicaCloudProtocolException>(() => MonicaCloudCrypto.DecryptString(key, "1.bad"));

        var parts = valid.Split('.');
        var raw = Convert.FromBase64String(parts[2]);
        raw[^1] ^= 0x01;
        var tampered = $"{parts[0]}.{parts[1]}.{Convert.ToBase64String(raw)}";
        Assert.Throws<MonicaCloudProtocolException>(() => MonicaCloudCrypto.DecryptString(key, tampered));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1024)]
    [InlineData(1025)]
    [InlineData(2048)]
    public void Blob_RoundTripsBoundarySizesAndRejectsTamperAndTruncation(int length)
    {
        var key = MonicaCloudCrypto.GenerateKey();
        var plain = Enumerable.Range(0, length).Select(i => (byte)(i & 0xFF)).ToArray();
        var cipher = MonicaCloudCrypto.EncryptBlob(key, plain, chunkSize: 1024);

        Assert.Equal(MonicaCloudCrypto.CalculateEncryptedBlobSize(length, 1024), cipher.Length);
        Assert.Equal(plain, MonicaCloudCrypto.DecryptBlob(key, cipher));

        // Truncated
        Assert.Throws<MonicaCloudProtocolException>(() =>
            MonicaCloudCrypto.DecryptBlob(key, cipher.AsSpan(0, cipher.Length - 1)));

        // Trailing byte
        Assert.Throws<MonicaCloudProtocolException>(() =>
            MonicaCloudCrypto.DecryptBlob(key, cipher.Concat(new byte[] { 0x00 }).ToArray()));

        // Bit flip
        var tampered = (byte[])cipher.Clone();
        tampered[^1] ^= 0x01;
        Assert.Throws<MonicaCloudProtocolException>(() => MonicaCloudCrypto.DecryptBlob(key, tampered));

        // Reordered chunks when > 1 chunk
        if (length > 1024)
        {
            var chunk0Len = 12 + 1024 + 16;
            var reordered = new byte[cipher.Length];
            cipher.AsSpan(0, 8).CopyTo(reordered);
            var chunk0 = cipher.AsSpan(8, chunk0Len);
            var rest = cipher.AsSpan(8 + chunk0Len);
            rest.CopyTo(reordered.AsSpan(8));
            chunk0.CopyTo(reordered.AsSpan(8 + rest.Length));
            Assert.Throws<MonicaCloudProtocolException>(() => MonicaCloudCrypto.DecryptBlob(key, reordered));
        }
    }

    [Fact]
    public void KdfAndEndpointPolicies_RejectInvalidInputs()
    {
        Assert.Throws<MonicaCloudProtocolException>(() =>
            MonicaCloudKdfPolicy.Validate(new MonicaCloudKdfParameters(MonicaCloudKdfType.Pbkdf2Sha256, 99_999)));
        Assert.Throws<MonicaCloudProtocolException>(() =>
            MonicaCloudKdfPolicy.Validate(new MonicaCloudKdfParameters(MonicaCloudKdfType.Pbkdf2Sha256, 600_000, 65_536, 4)));
        Assert.Throws<MonicaCloudProtocolException>(() =>
            MonicaCloudKdfPolicy.Validate(new MonicaCloudKdfParameters(MonicaCloudKdfType.Argon2id, 3, 32_768, 4)));
        Assert.Throws<MonicaCloudProtocolException>(() =>
            MonicaCloudKdfPolicy.Validate(new MonicaCloudKdfParameters((MonicaCloudKdfType)99, 100_000)));

        Assert.Equal("https://cloud.example.com/", MonicaCloudEndpointPolicy.ValidateBaseAddress("https://cloud.example.com").ToString());
        Assert.Equal("http://127.0.0.1:8000/", MonicaCloudEndpointPolicy.ValidateBaseAddress("http://127.0.0.1:8000").ToString());
        Assert.Throws<MonicaCloudProtocolException>(() =>
            MonicaCloudEndpointPolicy.ValidateBaseAddress("http://cloud.example.com"));
        Assert.Throws<MonicaCloudProtocolException>(() =>
            MonicaCloudEndpointPolicy.ValidateBaseAddress("https://user:pass@cloud.example.com"));
    }
}

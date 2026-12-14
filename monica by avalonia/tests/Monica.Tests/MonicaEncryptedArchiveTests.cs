using Monica.Core.ImportExport;

namespace Monica.Tests;

public sealed class MonicaEncryptedArchiveTests
{
    // Produced by Node.js crypto (PBKDF2-HMAC-SHA256, 100000 iterations, fixed salt/IV,
    // AES-256-GCM) from a plain Android-style ZIP, independent of the .NET implementation.
    private const string EncryptedFixtureBase64 =
        "TU9OSUNBX0VOQ19WMQcHBwcHBwcHBwcHBwcHBwcHBwcHBwcHBwcHBwcHBwcHCQkJCQkJCQkJCQkJ0ak4/RdrKqB8KhpRhhqtPkJ2S7rhQ+sqh/8ope++g6NHIsOJhiqbY7T5lumqsMfyiL13dOsuf7VDpOGvSBi/y2KC4J+AIH5ksqfe95YZz2DWaSEwGj0Jyu6jwamPxcmLS8HAGucgDq1//URKcZ720bkJMoqwua5/fnX2GMscH7vJ8HLLiAdHoewaTyuYXmvjTwKUxsPLgqapLwzkJZ4YpbMeJsNNsAYRuG7lEryVmrmhbB/2Y8GdZtzeqsv6+gCCQiS72KI15rB2srUGLUi03nqgayJ4l3na4NBZKZYQTOdV4iDLfmiBsNsWgfzegHieUAlygtTECiQ8gw+kOky6Y5hHkGAQ96UJkVU2iEigyFvzXWv4X+oVtKJHmh+VjzKUY6pK96n6vPBwSWfT5IqEaSWffoF33YVth3Vn";

    [Fact]
    public void Imports_archive_encrypted_with_android_file_format()
    {
        var bytes = Convert.FromBase64String(EncryptedFixtureBase64);

        var package = MonicaZipImportParser.Import(bytes, "fixture-password");

        var password = Assert.Single(package.Passwords);
        Assert.Equal("Encrypted Android login", password.Title);
        Assert.Equal("alice", password.Username);
        Assert.Equal("secret", password.Password);
        Assert.Equal("Work", Assert.Single(package.Categories).Name);
        Assert.Equal("prod", Assert.Single(Assert.Single(package.PasswordCustomFields).Fields).Value);
    }

    [Fact]
    public void Encrypted_archive_without_password_requests_password()
    {
        var bytes = Convert.FromBase64String(EncryptedFixtureBase64);

        var error = Assert.Throws<MonicaJsonImportException>(() => MonicaZipImportParser.Import(bytes));

        Assert.Equal(MonicaJsonImportError.PasswordRequired, error.Error);
    }

    [Fact]
    public void Encrypted_archive_with_wrong_password_reports_decryption_failure()
    {
        var bytes = Convert.FromBase64String(EncryptedFixtureBase64);

        var error = Assert.Throws<MonicaJsonImportException>(() =>
            MonicaZipImportParser.Import(bytes, "wrong-password"));

        Assert.Equal(MonicaJsonImportError.DecryptionFailed, error.Error);
    }

    [Fact]
    public void Truncated_encrypted_archive_reports_decryption_failure()
    {
        var bytes = Convert.FromBase64String(EncryptedFixtureBase64)[..40];

        var error = Assert.Throws<MonicaJsonImportException>(() =>
            MonicaZipImportParser.Import(bytes, "fixture-password"));

        Assert.Equal(MonicaJsonImportError.DecryptionFailed, error.Error);
    }

    [Fact]
    public void Tampered_authentication_tag_reports_decryption_failure()
    {
        var bytes = Convert.FromBase64String(EncryptedFixtureBase64);
        bytes[^1] ^= 0xFF;

        var error = Assert.Throws<MonicaJsonImportException>(() =>
            MonicaZipImportParser.Import(bytes, "fixture-password"));

        Assert.Equal(MonicaJsonImportError.DecryptionFailed, error.Error);
    }

    [Fact]
    public void Matches_issue_88_independent_python_and_openjdk_unicode_vectors()
    {
        // Independent synthetic vectors from Issue #88 (decomposed e + U+0301 with leading/trailing spaces).
        const string password = "  中文\U0001F511e\u0301 空格  ";
        var salt = Convert.FromHexString("000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f");
        var nonce = Convert.FromHexString("a0a1a2a3a4a5a6a7a8a9aaab");
        var plaintext = Convert.FromHexString("e5af86e7a081e5ba930a706f727461626c65206261636b757000");

        var expectedV1 = Convert.FromHexString(
            "4d4f4e4943415f454e435f5631000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1fa0a1a2a3a4a5a6a7a8a9aaab8dd1504024bd5c0b6c78d75eaebd1baed2d747e994f325099c7555c83fdf37691aa6a72670cc12b1edcd");
        var expectedV2 = Convert.FromHexString(
            "4d4f4e4943415f454e435f5632010100000927c00020000c000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1fa0a1a2a3a4a5a6a7a8a9aaabb2eeb0b1ddf48fca1a079021209c381553e220c81e0c8192154d2403b7f90535ba46bb8e50bc085abe4e");

        Assert.Equal(expectedV1, MonicaEncryptedArchive.EncryptWithParameters(plaintext, password, MonicaBackupEncryptionFormat.CompatibleV1, salt, nonce));
        Assert.Equal(plaintext, MonicaEncryptedArchive.Decrypt(expectedV1, password));

        Assert.Equal(expectedV2, MonicaEncryptedArchive.EncryptWithParameters(plaintext, password, MonicaBackupEncryptionFormat.EnhancedV2, salt, nonce));
        Assert.Equal(plaintext, MonicaEncryptedArchive.Decrypt(expectedV2, password));

        // Precomposed é (U+00E9) must NOT match decomposed e + U+0301.
        const string precomposedPassword = "  中文\U0001F511\u00e9 空格  ";
        Assert.Throws<MonicaJsonImportException>(() => MonicaEncryptedArchive.Decrypt(expectedV2, precomposedPassword));

        // Unpaired UTF-16 surrogate must be rejected for V2.
        Assert.Throws<MonicaJsonImportException>(() => MonicaEncryptedArchive.Decrypt(expectedV2, "bad\uD800surrogate"));

        // Empty plaintext is valid with minimum 84-byte V2 envelope.
        var emptyV2 = MonicaEncryptedArchive.Encrypt([], "pw", MonicaBackupEncryptionFormat.EnhancedV2);
        Assert.Equal(84, emptyV2.Length);
        Assert.Empty(MonicaEncryptedArchive.Decrypt(emptyV2, "pw"));
    }
}

using System.Text;
using System.Text.Json;
using Monica.Core.Bitwarden;
using Monica.Core.ImportExport;
using Monica.Core.Models;
using Monica.Core.Services;
using Monica.Platform.Bitwarden;

namespace Monica.Tests;

public sealed class AndroidFeatureParityTests
{
    [Fact]
    public void Monica_encrypted_archive_v2_round_trips_and_authenticates_header()
    {
        var plaintext = Encoding.UTF8.GetBytes("monica-v2-backup-payload");
        var encrypted = MonicaEncryptedArchive.Encrypt(plaintext, "strong-backup-pass", MonicaBackupEncryptionFormat.EnhancedV2);

        Assert.True(MonicaEncryptedArchive.IsEncrypted(encrypted));
        Assert.StartsWith("MONICA_ENC_V2", Encoding.ASCII.GetString(encrypted, 0, 13), StringComparison.Ordinal);
        Assert.Equal(plaintext, MonicaEncryptedArchive.Decrypt(encrypted, "strong-backup-pass"));

        // Tampering any byte of the 68-byte authenticated header must fail AES-GCM AAD verification.
        var tampered = encrypted.ToArray();
        tampered[20] ^= 0x01;
        var error = Assert.Throws<MonicaJsonImportException>(() =>
            MonicaEncryptedArchive.Decrypt(tampered, "strong-backup-pass"));
        Assert.Equal(MonicaJsonImportError.DecryptionFailed, error.Error);
    }

    [Fact]
    public void Bitwarden_json_exports_and_reimports_password_protected_archive()
    {
        var service = new ImportExportService();
        var category = new Category { Id = 10, Name = "Infra" };
        var login = new PasswordEntry
        {
            Id = 1,
            Title = "Prod Portal",
            Website = "https://portal.example.test, https://admin.example.test",
            Username = "ops@example.test",
            Password = "Portal-Secret-Password!",
            AuthenticatorKey = "JBSWY3DPEHPK3PXP",
            CategoryId = 10
        };
        var urlRules = new CustomField
        {
            EntryId = 1,
            Title = PasswordUrlRules.FieldTitle,
            Value = PasswordUrlRules.Encode([
                new PasswordUrlRules.UrlRule("https://portal.example.test", PasswordUrlRules.MatchMode.Host),
                new PasswordUrlRules.UrlRule("https://admin.example.test", PasswordUrlRules.MatchMode.Exact)
            ])
        };

        var encryptedJson = service.ExportBitwardenJson(
            [login],
            [],
            [category],
            new Dictionary<long, IReadOnlyList<CustomField>> { [1] = [urlRules] },
            encryptionPassword: "export-passphrase-123");

        Assert.True(service.IsEncryptedBitwardenJson(encryptedJson));
        Assert.DoesNotContain("Portal-Secret-Password!", encryptedJson, StringComparison.Ordinal);

        var imported = service.ImportBitwardenJson(encryptedJson, "export-passphrase-123");
        var restored = Assert.Single(imported.Passwords);
        Assert.Equal("Prod Portal", restored.Title);
        Assert.Equal("https://portal.example.test, https://admin.example.test", restored.Website);
        var restoredFields = Assert.Single(imported.PasswordCustomFields).Fields;
        var restoredRules = PasswordUrlRules.ReadFromCustomFields(restoredFields);
        Assert.NotNull(restoredRules);
        Assert.Equal(PasswordUrlRules.MatchMode.Host, restoredRules![0].Mode);
        Assert.Equal(PasswordUrlRules.MatchMode.Exact, restoredRules[1].Mode);
    }

    [Fact]
    public void Bitwarden_authenticator_csv_imports_with_issuer_first_title()
    {
        const string csv = """
            folder,favorite,name,notes,login_totp
            Work,true,My Personal Account,backup code,"otpauth://totp/GitHub:alice@example.com?secret=JBSWY3DPEHPK3PXP&issuer=GitHub&algorithm=SHA256&digits=8"
            """;

        var items = new ImportExportService().ImportBitwardenAuthenticatorCsv(csv);
        var item = Assert.Single(items);
        Assert.Equal("GitHub", item.Title);
        Assert.True(item.IsFavorite);
        var data = TotpDataResolver.ParseStoredItemData(item.ItemData);
        Assert.NotNull(data);
        Assert.Equal("SHA256", data!.Algorithm);
        Assert.Equal(8, data.Digits);
    }

    [Fact]
    public void Totp_resolver_does_not_coerce_steam_labeled_totp_into_steam_guard()
    {
        var data = TotpDataResolver.FromAuthenticatorKey(
            "otpauth://totp/SteamDB:alice?secret=JBSWY3DPEHPK3PXP&issuer=SteamDB&digits=6");

        Assert.NotNull(data);
        Assert.Equal("TOTP", data!.OtpType);
        Assert.Equal(6, data.Digits);
        Assert.Matches("^[0-9]{6}$", new TotpService().GenerateCode(data.Secret, data.Period, data.Digits, data.OtpType, data.Counter, data.Algorithm));
    }

    [Fact]
    public void Bitwarden_cose_type7_round_trips_xchacha_and_xaes()
    {
        var rawKey = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        var keyId = Enumerable.Range(10, 16).Select(i => (byte)i).ToArray();

        using var xchachaKey = new BitwardenCoseCrypto.TypedSymmetricKey(rawKey, BitwardenCoseCrypto.AlgXChaCha20Poly1305, keyId);
        var xchachaCipher = BitwardenCoseCrypto.EncryptString("hello-xchacha", xchachaKey);
        Assert.True(BitwardenCoseCrypto.IsType7CipherString(xchachaCipher));
        Assert.Equal("hello-xchacha", BitwardenCoseCrypto.DecryptToString(xchachaCipher, xchachaKey));

        using var xaesKey = new BitwardenCoseCrypto.TypedSymmetricKey(rawKey, BitwardenCoseCrypto.AlgXAes256Gcm, keyId);
        var xaesCipher = BitwardenCoseCrypto.EncryptString("hello-xaes-256-gcm", xaesKey);
        Assert.True(BitwardenCoseCrypto.IsType7CipherString(xaesCipher));
        Assert.Equal("hello-xaes-256-gcm", BitwardenCoseCrypto.DecryptToString(xaesCipher, xaesKey));
    }

    [Fact]
    public void Bitwarden_ssh_key_payload_builder_and_otp_normalizer_work()
    {
        using var key = new BitwardenSymmetricKey(
            Enumerable.Repeat((byte)7, 32).ToArray(),
            Enumerable.Repeat((byte)9, 32).ToArray());
        var sshEntry = new PasswordEntry
        {
            Title = "Build Server SSH",
            LoginType = PasswordLoginType.SshKey,
            BitwardenCipherType = 5,
            SshKeyData = JsonSerializer.Serialize(new
            {
                privateKeyOpenSsh = "-----BEGIN OPENSSH PRIVATE KEY-----",
                publicKeyOpenSsh = "ssh-ed25519 AAAATEST ops@example.test",
                fingerprintSha256 = "SHA256:abcdef"
            })
        };

        var payloadJson = BitwardenCipherPayloadBuilder.BuildSshKeyCipher(sshEntry, key);
        Assert.DoesNotContain("BEGIN OPENSSH", payloadJson, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(payloadJson);
        Assert.Equal(5, doc.RootElement.GetProperty("type").GetInt32());
        Assert.Equal(
            "-----BEGIN OPENSSH PRIVATE KEY-----",
            BitwardenCipherStringCrypto.DecryptToString(doc.RootElement.GetProperty("sshKey").GetProperty("privateKey").GetString()!, key));

        Assert.True(BitwardenOtpNormalizer.AreEquivalent(
            "JBSWY3DPEHPK3PXP",
            "otpauth://totp/Example:alice?secret=jbsw-y3dp%20ehpk3pxp&issuer=Example"));
    }

    [Fact]
    public void Wallet_models_preserve_android_extension_fields_and_compute_expiry()
    {
        const string androidCardJson = """
            {
              "cardNumber": "4111111111111111",
              "cardholderName": "Ada Lovelace",
              "expiryMonth": "12",
              "expiryYear": "2026",
              "bankName": "Analytical Bank",
              "bankBranch": "London Main Branch",
              "cardFace": { "imageAttachmentName": "monica_card_face_0123456789abcdef.jpg", "displayMode": "ALL" }
            }
            """;

        var item = new SecureItem { ItemType = VaultItemType.BankCard, ItemData = androidCardJson };
        var decoded = WalletItemDataCodec.DecodeBankCard(item);
        Assert.Equal("London Main Branch", decoded.BankBranch);
        var reencoded = WalletItemDataCodec.EncodeBankCard(decoded);
        Assert.Contains("London Main Branch", reencoded, StringComparison.Ordinal);
        Assert.Contains("monica_card_face_0123456789abcdef.jpg", reencoded, StringComparison.Ordinal);

        var expiry = WalletExpiry.BankCard("12", "2026");
        Assert.Equal(new DateOnly(2026, 12, 31), expiry);
        Assert.Equal(WalletExpiryStatus.DueSoon, WalletExpiry.GetStatus(expiry!.Value, new DateOnly(2026, 12, 14)));
        Assert.Equal(WalletExpiryStatus.Expired, WalletExpiry.GetStatus(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 14)));
        Assert.Equal(new DateOnly(2027, 3, 5), WalletExpiry.DocumentDate("2027年3月5日"));
    }

    [Fact]
    public void Security_score_calculator_uses_android_proportional_formula()
    {
        Assert.Equal(100, SecurityScoreCalculator.Calculate(new SecurityScoreInput(TotalPasswords: 50)));
        var score = SecurityScoreCalculator.Calculate(new SecurityScoreInput(
            TotalPasswords: 100,
            DuplicatePasswordExtras: 2,
            WeakPasswords: 2,
            CompromisedPasswords: 1));
        Assert.InRange(score, 80, 95);
        Assert.True(PasskeySupportCatalog.SupportsPasskeys("accounts.google.com"));
        Assert.False(PasskeySupportCatalog.SupportsPasskeys("intranet.local"));
    }

    [Fact]
    public void Bitwarden_tolerant_decoder_isolates_corrupt_cipher_and_parses_offset_history_dates()
    {
        using var vaultKey = new BitwardenSymmetricKey(
            Enumerable.Repeat((byte)3, 32).ToArray(),
            Enumerable.Repeat((byte)4, 32).ToArray());
        var dto = new VaultSyncDto
        {
            Profile = new VaultProfileDto { Id = "u1", Name = "User" },
            Ciphers =
            [
                new VaultCipherDto
                {
                    Id = "good-1",
                    Type = 1,
                    Name = BitwardenCipherStringCrypto.EncryptString("Good Login", vaultKey),
                    RevisionDate = "2026-12-14T10:00:00+08:00",
                    Login = new VaultLoginDto
                    {
                        Uris =
                        [
                            new VaultUriDto { Uri = BitwardenCipherStringCrypto.EncryptString("https://a.example.test", vaultKey), Match = 1 },
                            new VaultUriDto { Uri = BitwardenCipherStringCrypto.EncryptString("https://b.example.test", vaultKey), Match = 3 }
                        ]
                    },
                    PasswordHistory =
                    [
                        new VaultPasswordHistoryDto
                        {
                            Password = BitwardenCipherStringCrypto.EncryptString("old-pass", vaultKey),
                            LastUsedDate = "2026-11-01T09:30:00+08:00"
                        }
                    ]
                },
                new VaultCipherDto
                {
                    Id = "bad-1",
                    Type = 1,
                    Name = "2.corrupt|cipher|string",
                    RevisionDate = "2026-12-14T10:00:00Z"
                }
            ]
        };

        var decoder = new BitwardenCipherDecoder(vaultKey);
        var result = decoder.DecodeTolerant(dto, DateTimeOffset.UtcNow, out var issues);

        var good = Assert.Single(result.DecodedCiphers);
        Assert.Equal("https://a.example.test, https://b.example.test", good.Password!.Website);
        Assert.Single(good.PasswordHistory);
        var issue = Assert.Single(issues);
        Assert.Equal("bad-1", issue.ItemId);
        Assert.False(result.Snapshot.IsComplete);
    }
}

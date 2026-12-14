using System.Net;
using System.Security.Cryptography;
using System.Text;
using Monica.App.Features.Settings;
using Monica.App.Services;
using Monica.Core.Backup;
using Monica.Core.Bitwarden;
using Monica.Core.EntryMapping;
using Monica.Core.ImportExport;
using Monica.Core.Models;
using Monica.Core.Passkeys;
using Monica.Core.Services;
using Monica.Core.Steam;
using Monica.Core.Sync;
using Monica.Platform.Bitwarden;
using Monica.Platform.Services;

namespace Monica.Tests;

public sealed class AndroidParityWave2To4Tests
{
    [Fact]
    public void Issue89_BitwardenClientHeaders_attaches_required_vaultwarden_headers()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://vault.example.test/api/sync");
        BitwardenClientHeaders.Apply(request);

        Assert.Equal(BitwardenClientHeaders.ClientName, request.Headers.GetValues("Bitwarden-Client-Name").Single());
        Assert.Equal(BitwardenClientHeaders.ClientVersion, request.Headers.GetValues("Bitwarden-Client-Version").Single());
        Assert.Equal(BitwardenClientHeaders.DeviceType, request.Headers.GetValues("device-type").Single());
    }

    [Fact]
    public void Wave2_Bitwarden_organization_key_unwrap_and_decoder_sync_work()
    {
        using var vaultKey = new BitwardenSymmetricKey(
            Enumerable.Range(1, 32).Select(i => (byte)i).ToArray(),
            Enumerable.Range(33, 32).Select(i => (byte)i).ToArray());
        using var orgKey = new BitwardenSymmetricKey(
            Enumerable.Range(65, 32).Select(i => (byte)i).ToArray(),
            Enumerable.Range(97, 32).Select(i => (byte)i).ToArray());

        using var rsa = RSA.Create(2048);
        var pkcs8 = rsa.ExportPkcs8PrivateKey();
        var spki = rsa.ExportSubjectPublicKeyInfo();
        var encryptedPrivateKey = BitwardenCipherStringCrypto.Encrypt(pkcs8, vaultKey);

        var rawOrgKey = new byte[64];
        orgKey.EncryptionKey.CopyTo(rawOrgKey.AsSpan(0, 32));
        orgKey.MacKey.CopyTo(rawOrgKey.AsSpan(32, 32));
        var encryptedOrgKey = BitwardenOrganizationKeyUnwrapper.EncryptWithPublicKeySpki(rawOrgKey, spki, useSha256: false);

        var dto = new VaultSyncDto
        {
            Profile = new VaultProfileDto
            {
                Id = "user-1",
                Name = "Alice",
                PrivateKey = encryptedPrivateKey,
                Organizations = [new VaultOrganizationDto { Id = "org-1", Name = "Acme", Key = encryptedOrgKey }]
            },
            Ciphers =
            [
                new VaultCipherDto
                {
                    Id = "cipher-org-1",
                    OrganizationId = "org-1",
                    Type = 1,
                    Name = BitwardenCipherStringCrypto.EncryptString("Shared Org Login", orgKey),
                    RevisionDate = "2026-04-10T10:00:00Z",
                    Login = new VaultLoginDto
                    {
                        Username = BitwardenCipherStringCrypto.EncryptString("team@acme.test", orgKey),
                        Password = BitwardenCipherStringCrypto.EncryptString("org-secret-99", orgKey)
                    }
                }
            ]
        };

        var decoder = new BitwardenCipherDecoder(vaultKey);
        var result = decoder.Decode(dto, DateTimeOffset.UtcNow);
        var entry = Assert.Single(result.DecodedCiphers).Password;
        Assert.NotNull(entry);
        Assert.Equal("Shared Org Login", entry!.Title);
        Assert.Equal("team@acme.test", entry.Username);
        Assert.Equal("org-secret-99", entry.Password);

        var phrase = BitwardenOrganizationKeyUnwrapper.DeriveFingerprintPhrase("alice@example.test", spki);
        Assert.Equal(5, phrase.Split('-').Length);
    }

    [Fact]
    public void Wave2_EntryFieldMappingRegistry_and_DeviceSyncParityPolicies_behave_as_specified()
    {
        var report = EntryFieldMappingRegistry.EvaluatePasswordTransfer(
            new PasswordEntry { Title = "Wifi+PRF", Password = "p", WifiMetadata = "{}" },
            VaultWriteTarget.Bitwarden,
            hasPasskeyPrf: true);
        Assert.True(report.HasBlockingIssues);
        Assert.Contains(report.Findings, f => f.Role == EntryFieldRole.PasskeyPrf && f.Outcome == FieldOutcome.Blocked);
        Assert.Contains(report.Findings, f => f.Role == EntryFieldRole.WifiMetadata && f.Outcome == FieldOutcome.Degraded);

        var review = new DeviceDeletionReviewState();
        var candidate = new IncomingDeletionCandidate("id-1", "Old Bank Login", "rev-1");
        Assert.True(review.RequiresReview([candidate]));
        Assert.False(review.ShouldApplyDeletion(candidate, IncomingDeletionDecision.AdditionsAndUpdatesOnly));
        Assert.False(review.RequiresReview([candidate]));

        var payload = Encoding.UTF8.GetBytes("recovered-image-bytes");
        var sha = Convert.ToHexString(SHA256.HashData(payload));
        var recovered = DuplicateAttachmentRecovery.TryRecover(
            "a.png",
            sha,
            () => null,
            [("copy-1", () => payload)]);
        Assert.True(recovered.Recovered);
        Assert.Equal("copy-1", recovered.SourceFallbackId);
    }

    [Fact]
    public async Task Wave3_FolderBackupService_BitwardenSend_Passkeys_Cxf_Ssh_Steam_UpdateChecker_work()
    {
        // 1. FolderBackupService (auto + manual + retention preserving manual)
        var tempDir = Path.Combine(Path.GetTempPath(), $"monica-backup-test-{Guid.NewGuid():N}");
        try
        {
            var svc = new FolderBackupService();
            var policy = new FolderBackupPolicy
            {
                TargetDirectory = tempDir,
                EncryptionFormat = MonicaBackupEncryptionFormat.EnhancedV2,
                AutoRetentionCount = 2,
                VerifyAfterWrite = true
            };
            var passwords = new[] { new PasswordEntry { Id = 1, Title = "Vault Item", Username = "u", Password = "p" } };
            await svc.CreateBackupAsync(policy, passwords, [], "backup-pass", isAutomatic: false, timestampUtc: new DateTimeOffset(2026, 4, 1, 10, 0, 0, TimeSpan.Zero));
            await svc.CreateBackupAsync(policy, passwords, [], "backup-pass", isAutomatic: true, timestampUtc: new DateTimeOffset(2026, 4, 1, 10, 1, 0, TimeSpan.Zero));
            await svc.CreateBackupAsync(policy, passwords, [], "backup-pass", isAutomatic: true, timestampUtc: new DateTimeOffset(2026, 4, 1, 10, 2, 0, TimeSpan.Zero));
            var third = await svc.CreateBackupAsync(policy, passwords, [], "backup-pass", isAutomatic: true, timestampUtc: new DateTimeOffset(2026, 4, 1, 10, 3, 0, TimeSpan.Zero));

            Assert.True(third.VerifiedReadBack);
            Assert.Equal(1, third.PrunedAutoBackupCount);
            var listed = svc.ListBackups(tempDir);
            Assert.Equal(3, listed.Count); // 2 auto + 1 preserved manual
            Assert.Single(listed, f => !f.IsAutomatic);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }

        // 2. Bitwarden Send crypto & URL parser
        using var vk = new BitwardenSymmetricKey(
            Enumerable.Range(1, 32).Select(i => (byte)i).ToArray(),
            Enumerable.Range(33, 32).Select(i => (byte)i).ToArray());
        var sendPayload = BitwardenSendCrypto.EncryptTextSend("Secret Note", "Top Secret Body", vk, "My Notes", hidden: true);
        var sendKey = BitwardenCipherStringCrypto.Decrypt(sendPayload.EncryptedKey, vk);
        Assert.Equal("Secret Note", BitwardenSendCrypto.DecryptSendField(sendPayload.EncryptedName, sendKey));
        Assert.Equal("Top Secret Body", BitwardenSendCrypto.DecryptSendField(sendPayload.EncryptedText!, sendKey));
        var url = BitwardenSendCrypto.BuildShareUrl("https://vault.bitwarden.com", "acc123", sendKey);
        Assert.True(BitwardenSendCrypto.TryParseShareUrl(url, out var parsedLink));
        Assert.Equal("acc123", parsedLink!.AccessId);
        Assert.Equal(sendKey, parsedLink.KeyMaterial);

        // 3. Passkey portability & CXF round-trip
        var ext = new PasskeyExtensionMetadata { PrfSupported = true, PrfEnabled = true, PrfSecretBase64Url = "cHJmLXNlY3JldA", BackupEligible = true };
        Assert.False(PasskeyTransferPolicy.Evaluate(ext, VaultWriteTarget.Bitwarden).CanTransfer);
        Assert.True(PasskeyTransferPolicy.Evaluate(ext, VaultWriteTarget.MonicaLocal).IsLossless);

        var cxfJson = CxfCodec.ExportJson(
            [new PasswordEntry { Id = 1, Title = "Example", Website = "https://example.com", Username = "bob", Password = "pw", AuthenticatorKey = "JBSWY3DPEHPK3PXP" }],
            [new CxfPasskeyRecord("cred-1", "example.com", "Example Passkey", "uh-1", "bob", "Bob", "cHJpdg", ext)]);
        var cxfImported = CxfCodec.ImportJson(cxfJson);
        Assert.Single(cxfImported.Passwords);
        Assert.True(Assert.Single(cxfImported.Passkeys).Extensions.PrfEnabled);

        // 4. SSH Keygen (Ed25519 + ECDSA)
        var edKey = SshKeyGenerator.Generate(SshKeyAlgorithm.Ed25519, "alice@monica");
        Assert.StartsWith("ssh-ed25519 ", edKey.PublicKeyAuthorizedKeys);
        Assert.StartsWith("-----BEGIN OPENSSH PRIVATE KEY-----", edKey.PrivateKeyPem);
        Assert.StartsWith("SHA256:", edKey.Sha256Fingerprint);

        // 5. Steam maFile + Guard + Confirmation + stale revocation clearing
        var maJson = """{"account_name":"gamer","shared_secret":"YWJjZGVmZ2hpamtsbW5vcHFyc3Q=","identity_secret":"MTIzNDU2Nzg5MDEyMzQ1Njc4OTA=","revocation_code":"R12345"}""";
        var steam = SteamGuardService.ParseMaFile(maJson);
        var guardCode = SteamGuardService.GenerateSteamGuardCode(steam.SharedSecret, DateTimeOffset.FromUnixTimeSeconds(1700000000));
        Assert.Equal(5, guardCode.Length);
        var confKey = SteamGuardService.GenerateConfirmationKey(steam.IdentitySecret, 1700000000, "conf");
        Assert.False(string.IsNullOrWhiteSpace(confKey));
        var rotated = SteamGuardService.UpdateSharedSecret(steam, "bmV3c2VjcmV0MTIzNDU2Nzg5MDE=");
        Assert.Equal("", rotated.RevocationCode);

        // 6. SettingsSearchCatalog + Update SemVer
        Assert.Contains(SettingsSearchCatalog.Search("amoled"), i => i.SectionId == "appearance");
        Assert.True(AppUpdateCheckerService.CompareSemVer("1.2.0", "1.1.9") > 0);
        Assert.True(AppUpdateCheckerService.CompareSemVer("1.2.0", "1.2.0-beta.1") > 0);
    }

    [Fact]
    public async Task Wave4_BoardingPass_WalletTemplates_GpgKeyGen_KdbxCompare_and_ThemeSettings_work()
    {
        // 1. IATA BCBP M1 boarding pass parser + wallet template
        const string sampleBcbp = "M1DOE/JOHN            EABC123 SFOLHRBA 0286 123Y014A0025 100";
        Assert.True(BoardingPassParser.TryParse(sampleBcbp, out var pass));
        Assert.Equal("JOHN DOE", pass!.PassengerName);
        Assert.Equal("ABC123", pass.BookingReferencePnr);
        Assert.Equal("SFO", pass.OriginAirport);
        Assert.Equal("LHR", pass.DestinationAirport);
        Assert.Equal("BA", pass.CarrierCode);
        Assert.Equal("14A", pass.SeatNumber);
        var walletData = WalletPassTemplates.CreateFromBoardingPass(pass);
        Assert.Equal("boarding_pass", walletData.WalletTemplate);

        // 2. GPG OpenPGP v4 keypair generator
        var gpg = GpgKeyGenerator.Generate("Monica User", "user@monica.test", GpgKeyAlgorithm.Rsa2048);
        Assert.Equal(40, gpg.FingerprintHex.Length);
        Assert.Equal(16, gpg.KeyIdHex.Length);
        Assert.Contains("-----BEGIN PGP PUBLIC KEY BLOCK-----", gpg.PublicKeyArmor);
        Assert.Contains("-----BEGIN PGP PRIVATE KEY BLOCK-----", gpg.PrivateKeyArmor);

        // 3. KDBX Compare & Merge
        var kdbxService = new KeePassVaultService();
        var tempDir = Path.Combine(Path.GetTempPath(), $"monica-kdbx-cmp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var leftPath = Path.Combine(tempDir, "left.kdbx");
            var rightPath = Path.Combine(tempDir, "right.kdbx");
            using var left = await kdbxService.CreateAsync(leftPath, "VaultA", "pw-123");
            using var right = await kdbxService.CreateAsync(rightPath, "VaultB", "pw-123");
            await left.CreateEntryAsync(left.RootGroupUuid, new KeePassEntryEdit("", "Only In Source", "alice", "secret", "https://a.test", "", "", []));

            var diff = await KdbxDatabaseCompareService.CompareAsync(left, right);
            Assert.Equal(1, diff.AddedCount);

            var merged = await KdbxDatabaseCompareService.MergeIntoTargetAsync(left, right);
            Assert.Equal(1, merged.CreatedCount);
            Assert.Equal(1, right.EntryCount);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }

        // 4. AMOLED + Accent + InterfaceScale normalization in AppSettingsService
        var settingsPath = Path.Combine(Path.GetTempPath(), $"monica-settings-{Guid.NewGuid():N}.json");
        try
        {
            var settingsSvc = new AppSettingsService(settingsPath);
            settingsSvc.Current.Theme = "amoled";
            settingsSvc.Current.AccentPreset = "catppuccin-mocha";
            settingsSvc.Current.InterfaceScalePercent = 115;
            await settingsSvc.SaveAsync();

            var reloaded = new AppSettingsService(settingsPath);
            await reloaded.LoadAsync();
            Assert.Equal("amoled", reloaded.Current.Theme);
            Assert.Equal("catppuccin-mocha", reloaded.Current.AccentPreset);
            Assert.Equal(115, reloaded.Current.InterfaceScalePercent);
        }
        finally
        {
            if (File.Exists(settingsPath))
            {
                File.Delete(settingsPath);
            }
        }
    }
}

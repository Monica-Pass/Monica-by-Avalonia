using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Microsoft.Extensions.DependencyInjection;
using Monica.App.Features.Settings;
using Monica.App.Services;
using Monica.App.ViewModels;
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

namespace Monica.UiTests;

[Collection(AvaloniaUiTestCollection.Name)]
public sealed class AndroidParityUiTests
{
    [AvaloniaFact]
    public void Core_parity_crypto_backup_wallet_and_security_invariants_hold()
    {
        // 1. MONICA_ENC_V2 round-trip + header authentication
        var plain = Encoding.UTF8.GetBytes("parity-v2-check");
        var encV2 = MonicaEncryptedArchive.Encrypt(plain, "v2-pass", MonicaBackupEncryptionFormat.EnhancedV2);
        Assert.Equal(plain, MonicaEncryptedArchive.Decrypt(encV2, "v2-pass"));

        // 2. Encrypted Bitwarden JSON export/import round-trip + multi-URI rules
        var svc = new ImportExportService();
        var login = new PasswordEntry
        {
            Id = 1,
            Title = "Parity Login",
            Website = "https://one.example.test, https://two.example.test",
            Username = "alice",
            Password = "SuperSecret!Password9"
        };
        var rules = new CustomField
        {
            EntryId = 1,
            Title = PasswordUrlRules.FieldTitle,
            Value = PasswordUrlRules.Encode([
                new PasswordUrlRules.UrlRule("https://one.example.test", PasswordUrlRules.MatchMode.Host),
                new PasswordUrlRules.UrlRule("https://two.example.test", PasswordUrlRules.MatchMode.Exact)
            ])
        };
        var bwEnc = svc.ExportBitwardenJson([login], [], null, new Dictionary<long, IReadOnlyList<CustomField>> { [1] = [rules] }, encryptionPassword: "bw-pass");
        Assert.True(svc.IsEncryptedBitwardenJson(bwEnc));
        var bwBack = svc.ImportBitwardenJson(bwEnc, "bw-pass");
        Assert.Equal("https://one.example.test, https://two.example.test", Assert.Single(bwBack.Passwords).Website);

        // 3. Bitwarden Type 7 COSE Encrypt0 (XChaCha20-Poly1305 & XAES-256-GCM)
        var rawKey = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        var keyId = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        using var xchacha = new BitwardenCoseCrypto.TypedSymmetricKey(rawKey, BitwardenCoseCrypto.AlgXChaCha20Poly1305, keyId);
        Assert.Equal("type7-ok", BitwardenCoseCrypto.DecryptToString(BitwardenCoseCrypto.EncryptString("type7-ok", xchacha), xchacha));
        using var xaes = new BitwardenCoseCrypto.TypedSymmetricKey(rawKey, BitwardenCoseCrypto.AlgXAes256Gcm, keyId);
        Assert.Equal("xaes-ok", BitwardenCoseCrypto.DecryptToString(BitwardenCoseCrypto.EncryptString("xaes-ok", xaes), xaes));

        // 4. Bitwarden Auth CSV + TOTP #199 non-coercion + SHA-256 code
        var totpItems = svc.ImportBitwardenAuthenticatorCsv(
            "name,login_totp\nMy SteamDB,\"otpauth://totp/SteamDB:alice?secret=JBSWY3DPEHPK3PXP&issuer=SteamDB&algorithm=SHA256&digits=6\"");
        var totpData = TotpDataResolver.ParseStoredItemData(Assert.Single(totpItems).ItemData);
        Assert.NotNull(totpData);
        Assert.Equal("TOTP", totpData!.OtpType);
        Assert.Matches("^[0-9]{6}$", new TotpService().GenerateCode(totpData.Secret, totpData.Period, totpData.Digits, totpData.OtpType, totpData.Counter, totpData.Algorithm));

        // 5. Wallet lossless extension data + WalletExpiry + SecurityScoreCalculator
        var cardItem = new SecureItem
        {
            ItemType = VaultItemType.BankCard,
            ItemData = """{"cardNumber":"4111","expiryMonth":"12","expiryYear":"2026","bankBranch":"West Branch","futureField":"keep"}"""
        };
        var reencoded = WalletItemDataCodec.EncodeBankCard(WalletItemDataCodec.DecodeBankCard(cardItem));
        Assert.Contains("West Branch", reencoded, StringComparison.Ordinal);
        Assert.Contains("futureField", reencoded, StringComparison.Ordinal);
        Assert.Equal(WalletExpiryStatus.DueSoon, WalletExpiry.GetStatus(WalletExpiry.BankCard("12", "2026")!.Value, new DateOnly(2026, 12, 14)));
        Assert.InRange(SecurityScoreCalculator.Calculate(new SecurityScoreInput(100, DuplicatePasswordExtras: 2, WeakPasswords: 2, CompromisedPasswords: 1)), 80, 95);

        // 6. Localization parity check (EN <-> ZH symmetric)
        Assert.DoesNotContain(LocalizationService.English.Keys, k => !LocalizationService.Chinese.ContainsKey(k));
        Assert.DoesNotContain(LocalizationService.Chinese.Keys, k => !LocalizationService.English.ContainsKey(k));
    }

    [AvaloniaFact]
    public async Task Issues_88_89_and_waves_2_to_4_parity_end_to_end_hold()
    {
        // Issue #88 exact independent Python/OpenJDK synthetic vectors (V1 & V2 + Unicode NFD)
        const string issue88Password = "  中文\U0001F511e\u0301 空格  ";
        var plaintext = Convert.FromHexString("e5af86e7a081e5ba930a706f727461626c65206261636b757000");
        var expectedV1 = Convert.FromHexString("4d4f4e4943415f454e435f5631000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1fa0a1a2a3a4a5a6a7a8a9aaab8dd1504024bd5c0b6c78d75eaebd1baed2d747e994f325099c7555c83fdf37691aa6a72670cc12b1edcd");
        var expectedV2 = Convert.FromHexString("4d4f4e4943415f454e435f5632010100000927c00020000c000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1fa0a1a2a3a4a5a6a7a8a9aaabb2eeb0b1ddf48fca1a079021209c381553e220c81e0c8192154d2403b7f90535ba46bb8e50bc085abe4e");
        Assert.Equal(plaintext, MonicaEncryptedArchive.Decrypt(expectedV1, issue88Password));
        Assert.Equal(plaintext, MonicaEncryptedArchive.Decrypt(expectedV2, issue88Password));
        Assert.Equal(84, MonicaEncryptedArchive.Encrypt([], "pw", MonicaBackupEncryptionFormat.EnhancedV2).Length);
        Assert.Throws<MonicaJsonImportException>(() => MonicaEncryptedArchive.Decrypt(expectedV2, "  中文\U0001F511\u00e9 空格  "));
        Assert.Throws<MonicaJsonImportException>(() => MonicaEncryptedArchive.Decrypt(expectedV2, "bad\uD800surrogate"));

        // Issue #89 Vaultwarden Bitwarden-Client-Version header
        using var bwReq = new HttpRequestMessage(HttpMethod.Get, "https://vault.example.test/api/sync");
        BitwardenClientHeaders.Apply(bwReq);
        Assert.Equal(BitwardenClientHeaders.ClientVersion, bwReq.Headers.GetValues("Bitwarden-Client-Version").Single());

        // Wave 2: Bitwarden Org key unwrap + EntryFieldMappingRegistry + DeviceSyncParityPolicies
        using var rsa = RSA.Create(2048);
        var orgKeyBytes = Enumerable.Range(1, 64).Select(i => (byte)i).ToArray();
        var encOrg = BitwardenOrganizationKeyUnwrapper.EncryptWithPublicKeySpki(orgKeyBytes, rsa.ExportSubjectPublicKeyInfo());
        using var unwrapped = BitwardenOrganizationKeyUnwrapper.UnwrapOrganizationKey(encOrg, rsa.ExportPkcs8PrivateKey());
        using var expectedOrg = new BitwardenSymmetricKey(orgKeyBytes[..32], orgKeyBytes[32..]);
        Assert.Equal("org-ok", BitwardenCipherStringCrypto.DecryptToString(BitwardenCipherStringCrypto.EncryptString("org-ok", expectedOrg), unwrapped));
        Assert.True(EntryFieldMappingRegistry.EvaluatePasswordTransfer(new PasswordEntry { Title = "T" }, VaultWriteTarget.Bitwarden, hasPasskeyPrf: true).HasBlockingIssues);
        var recoveryPayload = Encoding.UTF8.GetBytes("img-copy");
        Assert.True(DuplicateAttachmentRecovery.TryRecover("a.png", Convert.ToHexString(SHA256.HashData(recoveryPayload)), () => null, [("c1", () => recoveryPayload)]).Recovered);

        // Wave 3: FolderBackupService + BitwardenSend + CXF + SSH + Steam + UpdateChecker + SettingsSearch
        var backupDir = Path.Combine(Path.GetTempPath(), $"monica-ui-bkp-{Guid.NewGuid():N}");
        try
        {
            var bkpSvc = new FolderBackupService();
            var res = await bkpSvc.CreateBackupAsync(
                new FolderBackupPolicy { TargetDirectory = backupDir, AutoRetentionCount = 2 },
                [new PasswordEntry { Id = 1, Title = "Site", Username = "u", Password = "p" }],
                [],
                "zip-pw");
            Assert.True(res.VerifiedReadBack);
        }
        finally
        {
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, recursive: true);
        }

        using var vk = new BitwardenSymmetricKey(orgKeyBytes[..32], orgKeyBytes[32..]);
        var send = BitwardenSendCrypto.EncryptTextSend("Note", "Body", vk);
        var sk = BitwardenCipherStringCrypto.Decrypt(send.EncryptedKey, vk);
        Assert.Equal("Body", BitwardenSendCrypto.DecryptSendField(send.EncryptedText!, sk));
        Assert.True(BitwardenSendCrypto.TryParseShareUrl(BitwardenSendCrypto.BuildShareUrl("https://vault.bitwarden.com", "id1", sk), out _));

        var cxfOut = CxfCodec.ImportJson(CxfCodec.ExportJson([new PasswordEntry { Id = 1, Title = "T", Website = "https://t.test", Username = "u", Password = "p" }]));
        Assert.Single(cxfOut.Passwords);
        Assert.StartsWith("ssh-ed25519 ", SshKeyGenerator.Generate(SshKeyAlgorithm.Ed25519).PublicKeyAuthorizedKeys);
        var steam = SteamGuardService.ParseMaFile("""{"account_name":"g","shared_secret":"YWJjZGVmZ2hpamtsbW5vcHFyc3Q=","identity_secret":"MTIzNDU2Nzg5MDEyMzQ1Njc4OTA=","revocation_code":"R12345"}""");
        Assert.Equal(5, SteamGuardService.GenerateSteamGuardCode(steam.SharedSecret).Length);
        Assert.Equal("", SteamGuardService.UpdateSharedSecret(steam, "bmV3c2VjcmV0MTIzNDU2Nzg5MDE=").RevocationCode);
        Assert.Contains(SettingsSearchCatalog.Search("amoled"), s => s.SectionId == "General");
        Assert.True(AppUpdateCheckerService.CompareSemVer("2.0.0", "1.9.9") > 0);

        // Wave 4: Boarding Pass + GPG + KDBX Compare/Merge + AMOLED Theme
        Assert.True(BoardingPassParser.TryParse("M1DOE/JOHN            EABC123 SFOLHRBA 0286 123Y014A0025 100", out var bp));
        Assert.Equal("LHR", bp!.DestinationAirport);
        Assert.Equal(40, GpgKeyGenerator.Generate("Alice", "alice@monica.test").FingerprintHex.Length);
        Assert.NotNull(MainWindowViewModel.ResolveAccentColor("catppuccin-mocha"));

        var kdbxDir = Path.Combine(Path.GetTempPath(), $"monica-ui-kdbx-{Guid.NewGuid():N}");
        Directory.CreateDirectory(kdbxDir);
        try
        {
            var kdbx = new KeePassVaultService();
            using var s1 = await kdbx.CreateAsync(Path.Combine(kdbxDir, "s1.kdbx"), "S1", "pw");
            using var s2 = await kdbx.CreateAsync(Path.Combine(kdbxDir, "s2.kdbx"), "S2", "pw");
            await s1.CreateEntryAsync(s1.RootGroupUuid, new KeePassEntryEdit("", "Demo", "u", "p", "https://d.test", "", "", []));
            var merge = await KdbxDatabaseCompareService.MergeIntoTargetAsync(s1, s2);
            Assert.Equal(1, merge.CreatedCount);
        }
        finally
        {
            if (Directory.Exists(kdbxDir)) Directory.Delete(kdbxDir, recursive: true);
        }
    }

    [AvaloniaFact]
    public void Avalonia_12_2_in_window_material_effects_and_settings_ux_work()
    {
        var unlockView = new Monica.App.Features.Unlock.UnlockView();
        var unlockHost = new Window { Width = 960, Height = 640, Content = unlockView };
        unlockHost.Show();
        try
        {
            var card = unlockView.FindControl<Avalonia.Controls.Border>("VaultAccessCard");
            Assert.NotNull(card);
            Assert.IsType<Avalonia.Media.BlurEffect>(card!.BackdropEffect);
        }
        finally
        {
            unlockHost.Close();
        }

        var settingsView = new SettingsWorkspaceView();
        Assert.NotNull(settingsView.FindControl<Avalonia.Controls.TextBox>("SettingsSearchBox"));

        var generalView = new SettingsGeneralView();
        Assert.NotNull(generalView.FindControl<Avalonia.Controls.ComboBox>("AccentPresetComboBox"));
        Assert.NotNull(generalView.FindControl<Avalonia.Controls.ToggleSwitch>("MaterialEffectsToggleSwitch"));

        var window = new Monica.App.MainWindow();
        using var services = Monica.App.App.ConfigureServices(window);
        var vm = services.GetRequiredService<MainWindowViewModel>();
        try
        {
            vm.SettingsTheme = "dark";
            vm.SettingsEnableMaterialEffects = true;
            Assert.IsType<Avalonia.Media.BlurEffect>(Avalonia.Application.Current!.Resources["MonicaMaterialBackdropCard"]);

            vm.SettingsEnableMaterialEffects = false;
            Assert.Null(Avalonia.Application.Current.Resources["MonicaMaterialBackdropCard"]);

            vm.SettingsEnableMaterialEffects = true;
            vm.SettingsTheme = "amoled";
            Assert.Null(Avalonia.Application.Current.Resources["MonicaMaterialBackdropCard"]);

            vm.SettingsTheme = "light";
            vm.SettingsAccentPreset = "ocean";
            Assert.IsType<Avalonia.Media.BlurEffect>(Avalonia.Application.Current.Resources["MonicaMaterialBackdropCard"]);

            vm.SettingsSearchText = "amoled";
            Assert.True(vm.ShowSettingsGeneralNav);
            Assert.False(vm.ShowSettingsDangerNav);

            vm.SettingsSearchText = "";
            Assert.True(vm.ShowSettingsDangerNav);
        }
        finally
        {
            vm.SettingsTheme = "system";
            vm.SettingsAccentPreset = "default";
            vm.SettingsEnableMaterialEffects = true;
            window.Close();
        }
    }
}

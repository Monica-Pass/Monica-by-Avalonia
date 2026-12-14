using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Monica.Core.Models;

namespace Monica.Core.ImportExport;

/// <summary>
/// Writes Android-compatible portable ZIP backups (<c>database_export.json</c> + per-item JSON entries)
/// with optional V1 (default, compatible) or V2 (opt-in enhanced PBKDF2-SHA256 600k + AAD) outer encryption.
/// </summary>
public static class MonicaZipExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static byte[] Export(
        IEnumerable<PasswordEntry> passwords,
        IEnumerable<SecureItem> secureItems,
        IEnumerable<Category>? categories = null,
        IReadOnlyDictionary<long, IReadOnlyList<CustomField>>? passwordCustomFields = null,
        IReadOnlyDictionary<long, IReadOnlyList<PasswordHistoryEntry>>? passwordHistory = null,
        string? encryptionPassword = null,
        MonicaBackupEncryptionFormat encryptionFormat = MonicaBackupEncryptionFormat.CompatibleV1)
    {
        var categoryList = (categories ?? []).Where(c => !string.IsNullOrWhiteSpace(c.Name)).ToList();
        var categoryNameById = categoryList.ToDictionary(c => c.Id, c => c.Name);
        var passwordList = passwords.Where(p => !p.IsDeleted).ToList();
        var secureItemList = secureItems.Where(s => !s.IsDeleted).ToList();

        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteJsonEntry(zip, "database_export.json", new
            {
                version = 2,
                exportedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                passwordCount = passwordList.Count,
                secureItemCount = secureItemList.Count
            });

            if (categoryList.Count > 0)
            {
                WriteJsonEntry(zip, "categories.json", categoryList.Select(c => new
                {
                    id = c.Id,
                    name = c.Name,
                    sortOrder = c.SortOrder
                }));
            }

            foreach (var entry in passwordList)
            {
                var fields = passwordCustomFields?.TryGetValue(entry.Id, out var custom) == true ? custom : [];
                var categoryName = entry.CategoryId is { } cid && categoryNameById.TryGetValue(cid, out var name) ? name : null;
                WriteJsonEntry(zip, $"passwords/password_{entry.Id}.json", new
                {
                    id = entry.Id,
                    title = entry.Title,
                    website = entry.Website,
                    username = entry.Username,
                    password = entry.Password,
                    notes = entry.Notes,
                    isFavorite = entry.IsFavorite,
                    isArchived = entry.IsArchived,
                    email = entry.Email,
                    phone = entry.Phone,
                    appName = entry.AppName,
                    appPackageName = entry.AppPackageName,
                    authenticatorKey = entry.AuthenticatorKey,
                    loginType = ToAndroidLoginType(entry.LoginType),
                    ssoProvider = entry.SsoProvider,
                    passkeyBindings = entry.PasskeyBindings,
                    wifiMetadata = entry.WifiMetadata,
                    sshKeyData = entry.SshKeyData,
                    categoryName,
                    createdAt = entry.CreatedAt.ToUnixTimeMilliseconds(),
                    updatedAt = entry.UpdatedAt.ToUnixTimeMilliseconds(),
                    customFields = fields.Select(f => new
                    {
                        title = f.Title,
                        value = f.Value,
                        isProtected = f.IsProtected
                    })
                });
            }

            foreach (var item in secureItemList)
            {
                var folder = item.ItemType switch
                {
                    VaultItemType.Note => "notes",
                    VaultItemType.Totp => "totp",
                    VaultItemType.BankCard => "bank_cards",
                    VaultItemType.Document => "documents",
                    VaultItemType.BillingAddress => "billing_addresses",
                    VaultItemType.PaymentAccount => "payment_accounts",
                    _ => "items"
                };
                var categoryName = item.CategoryId is { } cid && categoryNameById.TryGetValue(cid, out var name) ? name : null;
                WriteJsonEntry(zip, $"{folder}/item_{item.Id}.json", new
                {
                    id = item.Id,
                    itemType = ToAndroidItemType(item.ItemType),
                    title = item.Title,
                    notes = item.Notes,
                    itemData = item.ItemData,
                    isFavorite = item.IsFavorite,
                    categoryName,
                    createdAt = item.CreatedAt.ToUnixTimeMilliseconds(),
                    updatedAt = item.UpdatedAt.ToUnixTimeMilliseconds()
                });
            }

            var historyRows = (passwordHistory ?? new Dictionary<long, IReadOnlyList<PasswordHistoryEntry>>())
                .SelectMany(kv => kv.Value.Select(h => new
                {
                    entryId = kv.Key,
                    password = h.Password,
                    lastUsedAt = h.LastUsedAt.ToUnixTimeMilliseconds()
                }))
                .ToList();
            if (historyRows.Count > 0)
            {
                WriteJsonEntry(zip, "password_history.json", historyRows);
            }
        }

        var rawZip = output.ToArray();
        return string.IsNullOrEmpty(encryptionPassword)
            ? rawZip
            : MonicaEncryptedArchive.Encrypt(rawZip, encryptionPassword, encryptionFormat);
    }

    private static void WriteJsonEntry(ZipArchive zip, string entryName, object payload)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        var bytes = Utf8NoBom.GetBytes(JsonSerializer.Serialize(payload, JsonOptions));
        stream.Write(bytes);
    }

    private static string ToAndroidLoginType(PasswordLoginType type) => type switch
    {
        PasswordLoginType.ApiKey => "API_KEY",
        PasswordLoginType.Sso => "SSO",
        PasswordLoginType.Wifi => "WIFI",
        PasswordLoginType.SshKey => "SSH_KEY",
        PasswordLoginType.Barcode => "BARCODE",
        _ => "PASSWORD"
    };

    private static string ToAndroidItemType(VaultItemType type) => type switch
    {
        VaultItemType.Note => "NOTE",
        VaultItemType.Totp => "TOTP",
        VaultItemType.BankCard => "BANK_CARD",
        VaultItemType.Document => "DOCUMENT",
        VaultItemType.BillingAddress => "BILLING_ADDRESS",
        VaultItemType.PaymentAccount => "PAYMENT_ACCOUNT",
        _ => "NOTE"
    };
}

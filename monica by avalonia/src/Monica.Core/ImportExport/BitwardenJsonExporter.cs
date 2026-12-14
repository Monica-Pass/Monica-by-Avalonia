using System.Globalization;
using System.Text.Json;
using Monica.Core.Models;

namespace Monica.Core.ImportExport;

/// <summary>
/// Exports Monica vault entries into standard Bitwarden JSON (plain or password-protected encrypted),
/// supporting logins (Type 1 with multi-URI and URL match rules), secure notes (Type 2),
/// cards (Type 3), identities (Type 4), and SSH keys (Type 5).
/// </summary>
public static partial class BitwardenJsonExporter
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    public static string Export(
        IEnumerable<PasswordEntry> passwords,
        IEnumerable<SecureItem> secureItems,
        IEnumerable<Category>? categories = null,
        IReadOnlyDictionary<long, IReadOnlyList<CustomField>>? passwordCustomFields = null,
        IReadOnlyDictionary<long, IReadOnlyList<PasswordHistoryEntry>>? passwordHistory = null,
        string? encryptionPassword = null)
    {
        var categoryList = (categories ?? []).Where(c => !string.IsNullOrWhiteSpace(c.Name)).ToList();
        var folderIdsByCategory = new Dictionary<long, string>();
        var folders = new List<object>();
        foreach (var category in categoryList)
        {
            var folderId = Guid.NewGuid().ToString("D");
            folderIdsByCategory[category.Id] = folderId;
            folders.Add(new { id = folderId, name = category.Name.Trim() });
        }

        var items = new List<object>();
        foreach (var entry in passwords.Where(p => !p.IsDeleted))
        {
            var folderId = entry.CategoryId is { } catId && folderIdsByCategory.TryGetValue(catId, out var mapped)
                ? mapped
                : null;
            var fields = passwordCustomFields?.TryGetValue(entry.Id, out var custom) == true ? custom : [];
            var history = passwordHistory?.TryGetValue(entry.Id, out var hist) == true ? hist : [];
            items.Add(entry.LoginType == PasswordLoginType.SshKey
                ? BuildSshItem(entry, folderId, fields)
                : BuildLoginItem(entry, folderId, fields, history));
        }

        foreach (var item in secureItems.Where(s => !s.IsDeleted))
        {
            var folderId = item.CategoryId is { } catId && folderIdsByCategory.TryGetValue(catId, out var mapped)
                ? mapped
                : null;
            if (item.ItemType == VaultItemType.Note)
            {
                items.Add(BuildNoteItem(item, folderId));
            }
            else if (item.ItemType == VaultItemType.BankCard)
            {
                items.Add(BuildCardItem(item, folderId));
            }
            else if (item.ItemType == VaultItemType.Document)
            {
                items.Add(BuildIdentityItem(item, folderId));
            }
        }

        var plainJson = JsonSerializer.Serialize(new
        {
            encrypted = false,
            folders,
            items
        }, SerializerOptions);

        return string.IsNullOrEmpty(encryptionPassword)
            ? plainJson
            : BitwardenJsonCrypto.EncryptPasswordProtectedJson(plainJson, encryptionPassword);
    }

    internal static (string PrivateKey, string PublicKey, string Fingerprint) ParseSshKeyData(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return ("", "", "");
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ("", "", "");
            }

            return (
                ReadAnyString(root, "privateKey", "privateKeyOpenSsh"),
                ReadAnyString(root, "publicKey", "publicKeyOpenSsh"),
                ReadAnyString(root, "fingerprint", "keyFingerprint", "fingerprintSha256"));
        }
        catch (JsonException)
        {
            return ("", "", "");
        }
    }

    private static string ReadAnyString(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
            {
                var value = prop.GetString();
                if (!string.IsNullOrEmpty(value))
                {
                    return value;
                }
            }
        }

        return "";
    }

    private static string ResolveItemUuid(string? candidate) =>
        Guid.TryParse(candidate, out var guid) ? guid.ToString("D") : Guid.NewGuid().ToString("D");

    private static string FormatUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static string? EmptyToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;
}

using Monica.Core.Models;

namespace Monica.Core.ImportExport;

public static partial class BitwardenJsonExporter
{
    private static object BuildLoginItem(
        PasswordEntry entry,
        string? folderId,
        IReadOnlyList<CustomField> customFields,
        IReadOnlyList<PasswordHistoryEntry> history)
    {
        var uris = BuildUris(entry, customFields);
        var fields = BuildCustomFields(entry, customFields);
        var historyItems = history.Count == 0
            ? null
            : history.OrderBy(h => h.LastUsedAt)
                .Select(h => new
                {
                    password = h.Password,
                    lastUsedDate = FormatUtc(h.LastUsedAt)
                })
                .ToArray();

        return new
        {
            id = ResolveItemUuid(entry.BitwardenCipherId),
            folderId,
            type = 1,
            name = string.IsNullOrWhiteSpace(entry.Title) ? "Login" : entry.Title.Trim(),
            notes = EmptyToNull(entry.Notes),
            favorite = entry.IsFavorite,
            reprompt = 0,
            login = new
            {
                uris,
                username = EmptyToNull(entry.Username),
                password = EmptyToNull(entry.Password),
                totp = EmptyToNull(entry.AuthenticatorKey)
            },
            fields = fields.Count == 0 ? null : fields,
            passwordHistory = historyItems,
            creationDate = FormatUtc(entry.CreatedAt),
            revisionDate = FormatUtc(entry.UpdatedAt)
        };
    }

    private static object BuildSshItem(PasswordEntry entry, string? folderId, IReadOnlyList<CustomField> customFields)
    {
        var (privateKey, publicKey, fingerprint) = ParseSshKeyData(entry.SshKeyData);
        var fields = BuildCustomFields(entry, customFields);
        return new
        {
            id = ResolveItemUuid(entry.BitwardenCipherId),
            folderId,
            type = 5,
            name = string.IsNullOrWhiteSpace(entry.Title) ? "SSH Key" : entry.Title.Trim(),
            notes = EmptyToNull(entry.Notes),
            favorite = entry.IsFavorite,
            reprompt = 0,
            sshKey = new
            {
                privateKey = EmptyToNull(privateKey),
                publicKey = EmptyToNull(publicKey),
                keyFingerprint = EmptyToNull(fingerprint)
            },
            fields = fields.Count == 0 ? null : fields,
            creationDate = FormatUtc(entry.CreatedAt),
            revisionDate = FormatUtc(entry.UpdatedAt)
        };
    }

    private static object BuildNoteItem(SecureItem item, string? folderId)
    {
        var decoded = NoteContentCodec.DecodeFromItem(item);
        return new
        {
            id = ResolveItemUuid(item.BitwardenCipherId),
            folderId,
            type = 2,
            name = string.IsNullOrWhiteSpace(item.Title) ? "Secure Note" : item.Title.Trim(),
            notes = EmptyToNull(decoded.Content),
            favorite = item.IsFavorite,
            reprompt = 0,
            secureNote = new { type = 0 },
            creationDate = FormatUtc(item.CreatedAt),
            revisionDate = FormatUtc(item.UpdatedAt)
        };
    }

    private static object BuildCardItem(SecureItem item, string? folderId)
    {
        var card = WalletItemDataCodec.DecodeBankCard(item);
        return new
        {
            id = ResolveItemUuid(item.BitwardenCipherId),
            folderId,
            type = 3,
            name = string.IsNullOrWhiteSpace(item.Title) ? "Card" : item.Title.Trim(),
            notes = EmptyToNull(item.Notes),
            favorite = item.IsFavorite,
            reprompt = 0,
            card = new
            {
                cardholderName = EmptyToNull(card.CardholderName),
                brand = EmptyToNull(string.IsNullOrWhiteSpace(card.Brand) ? card.BankName : card.Brand),
                number = EmptyToNull(card.CardNumber),
                expMonth = EmptyToNull(card.ExpiryMonth),
                expYear = EmptyToNull(card.ExpiryYear),
                code = EmptyToNull(card.Cvv)
            },
            creationDate = FormatUtc(item.CreatedAt),
            revisionDate = FormatUtc(item.UpdatedAt)
        };
    }

    private static object BuildIdentityItem(SecureItem item, string? folderId)
    {
        var doc = WalletItemDataCodec.DecodeDocument(item);
        return new
        {
            id = ResolveItemUuid(item.BitwardenCipherId),
            folderId,
            type = 4,
            name = string.IsNullOrWhiteSpace(item.Title) ? "Identity" : item.Title.Trim(),
            notes = EmptyToNull(item.Notes),
            favorite = item.IsFavorite,
            reprompt = 0,
            identity = new
            {
                firstName = EmptyToNull(doc.FullName),
                country = EmptyToNull(doc.Nationality),
                passportNumber = doc.DocumentTypeString == "PASSPORT" ? EmptyToNull(doc.DocumentNumber) : null,
                licenseNumber = doc.DocumentTypeString == "DRIVER_LICENSE" ? EmptyToNull(doc.DocumentNumber) : null,
                ssn = doc.DocumentTypeString == "SOCIAL_SECURITY" ? EmptyToNull(doc.DocumentNumber) : null
            },
            creationDate = FormatUtc(item.CreatedAt),
            revisionDate = FormatUtc(item.UpdatedAt)
        };
    }

    private static List<object>? BuildUris(PasswordEntry entry, IReadOnlyList<CustomField> customFields)
    {
        var list = new List<object>();
        var rules = PasswordUrlRules.ReadFromCustomFields(customFields);
        if (rules is { Count: > 0 })
        {
            foreach (var rule in rules)
            {
                list.Add(new { match = PasswordUrlRules.ToBitwardenMatch(rule.Mode), uri = rule.Url });
            }
        }
        else if (!string.IsNullOrWhiteSpace(entry.Website))
        {
            foreach (var raw in PasswordUrlRules.SplitWebsites(entry.Website))
            {
                list.Add(new { match = (int?)null, uri = raw });
            }
        }

        if (!string.IsNullOrWhiteSpace(entry.AppPackageName))
        {
            list.Add(new { match = (int?)null, uri = $"androidapp://{entry.AppPackageName.Trim()}" });
        }

        return list.Count == 0 ? null : list;
    }

    private static List<object> BuildCustomFields(PasswordEntry entry, IReadOnlyList<CustomField> customFields)
    {
        var fields = customFields
            .Where(f => !string.IsNullOrWhiteSpace(f.Title))
            .OrderBy(f => f.SortOrder)
            .Select(f => (object)new { name = f.Title.Trim(), value = f.Value, type = f.IsProtected ? 1 : 0 })
            .ToList();

        if (entry.LoginType == PasswordLoginType.ApiKey && !customFields.Any(ApiKeyEntryFields.IsMarker))
        {
            fields.Add(new { name = ApiKeyEntryFields.Marker, value = ApiKeyEntryFields.Type, type = 0 });
        }

        return fields;
    }
}

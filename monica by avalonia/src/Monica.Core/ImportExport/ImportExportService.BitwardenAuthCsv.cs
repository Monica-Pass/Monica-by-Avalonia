using CsvHelper;
using Monica.Core.Models;
using Monica.Core.Services;

namespace Monica.Core.ImportExport;

public sealed partial class ImportExportService
{
    public IReadOnlyList<SecureItem> ImportBitwardenAuthenticatorCsv(string csvText)
    {
        EnsureCsvWithinResourceLimit(csvText);
        var items = new List<SecureItem>();
        if (string.IsNullOrWhiteSpace(csvText))
        {
            return items;
        }

        using var csv = CsvReader.FromText(csvText, CreateCsvReaderOptions());
        csv.ReadHeader();
        if (csv.Headers.Count == 0)
        {
            return items;
        }

        EnsureRecognizedHeader(
            csv.Headers,
            "login_totp", "totp", "key", "secret", "otpauth", "uri");

        while (csv.Read())
        {
            var rawKey = ReadField(csv, "login_totp", "totp", "otpauth", "uri", "key", "secret").Trim();
            if (string.IsNullOrWhiteSpace(rawKey))
            {
                continue;
            }

            var name = ReadField(csv, "name", "title").Trim();
            var issuer = ReadField(csv, "issuer", "service").Trim();
            var account = ReadField(csv, "account", "accountName", "login_username", "username").Trim();
            var data = TotpDataResolver.FromAuthenticatorKey(
                rawKey,
                fallbackIssuer: FirstNonEmpty(issuer, name),
                fallbackAccountName: account);
            if (data is null || string.IsNullOrWhiteSpace(data.Secret))
            {
                continue;
            }

            var now = DateTimeOffset.UtcNow;
            // Align with Android v1.0.320: prefer issuer-first title when importing authenticators.
            var resolvedTitle = FirstNonEmpty(data.Issuer, name, data.AccountName, "Authenticator");
            items.Add(new SecureItem
            {
                ItemType = VaultItemType.Totp,
                Title = resolvedTitle,
                Notes = ReadField(csv, "notes", "note"),
                IsFavorite = ParseBoolean(ReadField(csv, "favorite", "isFavorite")),
                CreatedAt = now,
                UpdatedAt = now,
                ItemData = TotpDataResolver.ToItemData(data)
            });
        }

        return items;
    }
}

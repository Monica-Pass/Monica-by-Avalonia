using System.Globalization;
using CsvHelper;
using Monica.Core.Models;
using Monica.Core.Services;

namespace Monica.Core.ImportExport;

public sealed partial class ImportExportService
{
    private const int MaximumImportCsvCharacters = 64 * 1024 * 1024;

    public IReadOnlyList<SecureItem> ImportTotpCsv(string csvText)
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
            "type", "itemType", "item_type", "title", "name", "data", "itemData", "item_data", "notes", "note");
        while (csv.Read())
        {
            var type = ReadField(csv, "type", "itemType", "item_type");
            if (!string.Equals(type, "TOTP", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var title = ReadField(csv, "title", "name");
            var data = TotpDataResolver.ParseStoredItemData(ReadField(csv, "data", "itemData", "item_data"), title);
            if (data is null || string.IsNullOrWhiteSpace(data.Secret))
            {
                continue;
            }

            var now = DateTimeOffset.UtcNow;
            items.Add(new SecureItem
            {
                ItemType = VaultItemType.Totp,
                Title = FirstNonEmpty(title, data.AccountName, data.Issuer, "Authenticator"),
                Notes = ReadField(csv, "notes", "note"),
                IsFavorite = ParseBoolean(ReadField(csv, "isFavorite", "favorite")),
                CreatedAt = ParseUnixMilliseconds(ReadField(csv, "createdAt", "created_at")) ?? now,
                UpdatedAt = ParseUnixMilliseconds(ReadField(csv, "updatedAt", "updated_at")) ?? now,
                ItemData = TotpDataResolver.ToItemData(data)
            });
        }

        return items;
    }

    public IReadOnlyList<SecureItem> ImportNoteCsv(string csvText)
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
            "type", "itemType", "item_type", "title", "name", "data", "itemData", "item_data", "notes", "note");
        while (csv.Read())
        {
            var type = ReadField(csv, "type", "itemType", "item_type");
            if (!string.Equals(type, "NOTE", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var title = ReadField(csv, "title", "name");
            var decoded = NoteContentCodec.Decode(ReadField(csv, "data", "itemData", "item_data"), ReadField(csv, "notes", "note"));
            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(decoded.Content))
            {
                continue;
            }

            var payload = NoteContentCodec.BuildSavePayload(
                title,
                decoded.Content,
                string.Join(",", decoded.Tags),
                decoded.IsMarkdown,
                NoteContentCodec.DecodeImagePaths(ReadField(csv, "imagePaths", "image_paths")));
            var now = DateTimeOffset.UtcNow;
            items.Add(new SecureItem
            {
                ItemType = VaultItemType.Note,
                Title = payload.Title,
                Notes = payload.NotesCache,
                ImagePaths = payload.ImagePaths,
                IsFavorite = ParseBoolean(ReadField(csv, "isFavorite", "favorite")),
                CreatedAt = ParseUnixMilliseconds(ReadField(csv, "createdAt", "created_at")) ?? now,
                UpdatedAt = ParseUnixMilliseconds(ReadField(csv, "updatedAt", "updated_at")) ?? now,
                ItemData = payload.ItemData
            });
        }

        return items;
    }

    public IReadOnlyList<PasswordEntry> ImportPasswordCsv(string csvText)
        => ImportPasswordCsvWithCustomFields(csvText).Select(item => item.Entry).ToArray();

    public IReadOnlyList<PasswordCsvImportEntry> ImportPasswordCsvWithCustomFields(string csvText)
    {
        EnsureCsvWithinResourceLimit(csvText);
        var passwords = new List<PasswordCsvImportEntry>();
        if (string.IsNullOrWhiteSpace(csvText))
        {
            return passwords;
        }

        using var csv = CsvReader.FromText(csvText, CreateCsvReaderOptions());
        csv.ReadHeader();
        if (csv.Headers.Count == 0)
        {
            return passwords;
        }

        EnsureRecognizedHeader(
            csv.Headers,
            "title", "name", "folder/name", "login_title", "website", "url", "uri", "login_uri", "login_uri_1",
            "username", "login_username", "user", "email", "password", "login_password");
        while (csv.Read())
        {
            var title = ReadField(csv, "title", "name", "folder/name", "login_title");
            var website = ReadField(csv, "website", "url", "uri", "login_uri", "login_uri_1");
            var username = ReadField(csv, "username", "login_username", "user", "email");
            var entry = new PasswordEntry
            {
                Title = string.IsNullOrWhiteSpace(title) ? InferTitle(website, username) : title,
                Website = website,
                Username = username,
                Password = ReadField(csv, "password", "login_password"),
                Notes = ReadField(csv, "notes", "note"),
                AuthenticatorKey = ReadField(csv, "authenticatorKey", "totp", "login_totp", "otp", "otp_secret"),
                AppName = ReadField(csv, "appName", "app_name"),
                AppPackageName = ReadField(csv, "appPackageName", "app_package_name"),
                Email = ReadField(csv, "email"),
                Phone = ReadField(csv, "phone"),
                LoginType = ParseLoginType(ReadField(csv, "loginType", "login_type", "type")),
                SsoProvider = ReadField(csv, "ssoProvider", "sso_provider"),
                PasskeyBindings = ReadField(csv, "passkeyBindings", "passkey_bindings", "passkey"),
                WifiMetadata = ReadField(csv, "wifiMetadata", "wifi_metadata"),
                SshKeyData = ReadField(csv, "sshKeyData", "ssh_key_data", "ssh_key"),
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
                BitwardenLocalModified = true
            };
            var customFields = new List<CustomField>();
            if (entry.LoginType == PasswordLoginType.ApiKey)
            {
                customFields.Add(new CustomField
                {
                    Title = ApiKeyEntryFields.Marker,
                    Value = ApiKeyEntryFields.Type,
                    SortOrder = 0
                });
                var apiKeyUrl = ReadField(csv, "apiKeyUrl", "api_key_url");
                if (!string.IsNullOrWhiteSpace(apiKeyUrl))
                {
                    customFields.Add(new CustomField
                    {
                        Title = ApiKeyEntryFields.ApiUrl,
                        Value = apiKeyUrl.Trim(),
                        SortOrder = 1
                    });
                }
            }
            passwords.Add(new PasswordCsvImportEntry(entry, customFields));
        }

        return passwords;
    }

    private static void EnsureCsvWithinResourceLimit(string csvText)
    {
        if (csvText.Length > MaximumImportCsvCharacters)
        {
            throw new CsvImportException(
                CsvImportError.ResourceLimitExceeded,
                "The CSV import exceeds the safe size limit.");
        }
    }

    private static void EnsureRecognizedHeader(IReadOnlyList<string>? headers, params string[] recognizedNames)
    {
        if (headers is { Count: > 0 } && headers.Any(
                header => recognizedNames.Contains(header, StringComparer.OrdinalIgnoreCase)))
        {
            return;
        }

        throw new CsvImportException(CsvImportError.InvalidFormat, "The CSV import headers are not recognized.");
    }

    private static CsvReaderOptions CreateCsvReaderOptions() =>
        new()
        {
            FormatProvider = CultureInfo.InvariantCulture,
            HasHeader = true,
            SkipEmptyLines = true,
            TrimWhitespace = true,
            MalformedData = CsvMalformedDataHandling.Recover,
            MissingField = CsvMissingFieldHandling.ReturnEmpty,
            FieldCountMismatch = CsvFieldCountHandling.Allow
        };

    private static CsvWriterOptions CreateCsvWriterOptions() =>
        new()
        {
            FormatProvider = CultureInfo.InvariantCulture
        };

    private static string ReadField(CsvReader csv, params string[] names)
    {
        var headers = csv.Headers;
        if (headers.Count == 0)
        {
            return "";
        }

        foreach (var name in names)
        {
            for (var index = 0; index < headers.Count; index++)
            {
                if (!string.Equals(headers[index], name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                return index < csv.Current.FieldCount ? csv.Current.GetString(index) : "";
            }
        }

        return "";
    }

    private static string InferTitle(string website, string username)
    {
        if (Uri.TryCreate(website, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
        {
            return uri.Host;
        }

        if (!string.IsNullOrWhiteSpace(website))
        {
            return website;
        }

        return string.IsNullOrWhiteSpace(username) ? "Imported password" : username;
    }

    private static PasswordLoginType ParseLoginType(string value) => value.Trim().ToUpperInvariant() switch
    {
        "APIKEY" or "API_KEY" => PasswordLoginType.ApiKey,
        "SSO" => PasswordLoginType.Sso,
        "WIFI" => PasswordLoginType.Wifi,
        "SSHKEY" or "SSH_KEY" or "SSH-KEY" => PasswordLoginType.SshKey,
        "BARCODE" => PasswordLoginType.Barcode,
        _ => PasswordLoginType.Password
    };

    private static bool ParseBoolean(string value) =>
        bool.TryParse(value, out var result) ? result : value is "1" or "yes" or "YES";

    private static DateTimeOffset? ParseUnixMilliseconds(string value) =>
        long.TryParse(value, CultureInfo.InvariantCulture, out var milliseconds)
            ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds)
            : null;
}

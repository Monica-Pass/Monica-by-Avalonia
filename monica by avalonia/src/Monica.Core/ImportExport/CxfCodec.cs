using System.Text.Json;
using System.Text.Json.Serialization;
using Monica.Core.Models;
using Monica.Core.Passkeys;

namespace Monica.Core.ImportExport;

/// <summary>
/// FIDO Alliance Credential Exchange Format (CXF) JSON codec for portable import/export of
/// passwords, TOTP authenticators, and passkeys (including PRF/credBlob/largeBlob metadata).
/// </summary>
public static class CxfCodec
{
    public const int MajorVersion = 1;
    public const int MinorVersion = 0;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string ExportJson(
        IEnumerable<PasswordEntry> passwords,
        IEnumerable<CxfPasskeyRecord>? passkeys = null,
        string exporterName = "Monica Desktop")
    {
        var items = new List<CxfItem>();
        foreach (var entry in passwords.Where(p => !p.IsDeleted))
        {
            var creds = new List<CxfCredential>();
            if (!string.IsNullOrEmpty(entry.Username) || !string.IsNullOrEmpty(entry.Password))
            {
                creds.Add(new CxfCredential
                {
                    Type = "basic-auth",
                    Username = entry.Username,
                    Password = entry.Password
                });
            }

            if (!string.IsNullOrWhiteSpace(entry.AuthenticatorKey))
            {
                creds.Add(new CxfCredential
                {
                    Type = "totp",
                    TotpSecret = entry.AuthenticatorKey
                });
            }

            items.Add(new CxfItem
            {
                Id = entry.Id > 0 ? $"pwd-{entry.Id}" : Guid.NewGuid().ToString("N"),
                Title = entry.Title,
                Notes = string.IsNullOrEmpty(entry.Notes) ? null : entry.Notes,
                Scope = string.IsNullOrWhiteSpace(entry.Website)
                    ? null
                    : new CxfScope
                    {
                        Urls = entry.Website.Split([',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    },
                Credentials = creds
            });
        }

        foreach (var pk in passkeys ?? [])
        {
            items.Add(new CxfItem
            {
                Id = string.IsNullOrWhiteSpace(pk.CredentialId) ? Guid.NewGuid().ToString("N") : pk.CredentialId,
                Title = string.IsNullOrWhiteSpace(pk.Title) ? pk.RpId : pk.Title,
                Scope = new CxfScope { Urls = [$"https://{pk.RpId}"] },
                Credentials =
                [
                    new CxfCredential
                    {
                        Type = "passkey",
                        CredentialId = pk.CredentialId,
                        RpId = pk.RpId,
                        UserHandle = pk.UserHandle,
                        Username = pk.UserName,
                        UserDisplayName = pk.UserDisplayName,
                        PrivateKeyBase64Url = pk.PrivateKeyBase64Url,
                        Extensions = pk.Extensions
                    }
                ]
            });
        }

        var header = new CxfDocument
        {
            Version = new CxfVersion(MajorVersion, MinorVersion),
            Exporter = exporterName,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Accounts =
            [
                new CxfAccount
                {
                    Id = "monica-default",
                    Items = items
                }
            ]
        };
        return JsonSerializer.Serialize(header, JsonOptions);
    }

    public static CxfImportPayload ImportJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new FormatException("CXF payload is empty.");
        }

        var doc = JsonSerializer.Deserialize<CxfDocument>(json, JsonOptions)
                  ?? throw new FormatException("CXF JSON could not be parsed.");
        if (doc.Version is null || doc.Version.Major < 1)
        {
            throw new FormatException("Unsupported or missing CXF version header.");
        }

        var passwords = new List<PasswordEntry>();
        var passkeys = new List<CxfPasskeyRecord>();
        foreach (var account in doc.Accounts ?? [])
        {
            foreach (var item in account.Items ?? [])
            {
                var basic = item.Credentials?.FirstOrDefault(c => string.Equals(c.Type, "basic-auth", StringComparison.OrdinalIgnoreCase));
                var totp = item.Credentials?.FirstOrDefault(c => string.Equals(c.Type, "totp", StringComparison.OrdinalIgnoreCase));
                if (basic is not null || totp is not null)
                {
                    passwords.Add(new PasswordEntry
                    {
                        Title = string.IsNullOrWhiteSpace(item.Title) ? "Imported Login" : item.Title.Trim(),
                        Website = item.Scope?.Urls is { Length: > 0 } ? string.Join(", ", item.Scope.Urls) : "",
                        Username = basic?.Username ?? "",
                        Password = basic?.Password ?? "",
                        Notes = item.Notes ?? "",
                        AuthenticatorKey = totp?.TotpSecret ?? ""
                    });
                }

                foreach (var pk in item.Credentials?.Where(c => string.Equals(c.Type, "passkey", StringComparison.OrdinalIgnoreCase)) ?? [])
                {
                    if (string.IsNullOrWhiteSpace(pk.CredentialId) || string.IsNullOrWhiteSpace(pk.RpId))
                    {
                        continue;
                    }

                    passkeys.Add(new CxfPasskeyRecord(
                        pk.CredentialId,
                        pk.RpId,
                        item.Title ?? pk.RpId,
                        pk.UserHandle ?? "",
                        pk.Username ?? "",
                        pk.UserDisplayName ?? "",
                        pk.PrivateKeyBase64Url ?? "",
                        pk.Extensions ?? new PasskeyExtensionMetadata()));
                }
            }
        }

        return new CxfImportPayload(doc.Exporter ?? "", passwords, passkeys);
    }

    private sealed record CxfVersion(int Major, int Minor);

    private sealed class CxfDocument
    {
        public CxfVersion? Version { get; set; }
        public string? Exporter { get; set; }
        public long Timestamp { get; set; }
        public List<CxfAccount>? Accounts { get; set; }
    }

    private sealed class CxfAccount
    {
        public string? Id { get; set; }
        public List<CxfItem>? Items { get; set; }
    }

    private sealed class CxfItem
    {
        public string? Id { get; set; }
        public string? Title { get; set; }
        public string? Notes { get; set; }
        public CxfScope? Scope { get; set; }
        public List<CxfCredential>? Credentials { get; set; }
    }

    private sealed class CxfScope
    {
        public string[]? Urls { get; set; }
    }

    private sealed class CxfCredential
    {
        public string? Type { get; set; }
        public string? Username { get; set; }
        public string? Password { get; set; }
        public string? TotpSecret { get; set; }
        public string? CredentialId { get; set; }
        public string? RpId { get; set; }
        public string? UserHandle { get; set; }
        public string? UserDisplayName { get; set; }
        public string? PrivateKeyBase64Url { get; set; }
        public PasskeyExtensionMetadata? Extensions { get; set; }
    }
}

public sealed record CxfPasskeyRecord(
    string CredentialId,
    string RpId,
    string Title,
    string UserHandle,
    string UserName,
    string UserDisplayName,
    string PrivateKeyBase64Url,
    PasskeyExtensionMetadata Extensions);

public sealed record CxfImportPayload(
    string Exporter,
    IReadOnlyList<PasswordEntry> Passwords,
    IReadOnlyList<CxfPasskeyRecord> Passkeys);

using Monica.Core.Models;

namespace Monica.Core.EntryMapping;

public enum VaultWriteTarget
{
    MonicaLocal,
    Mdbx,
    KeePass,
    Bitwarden
}

public enum EntryFieldRole
{
    Title,
    Username,
    Password,
    Websites,
    UrlMatchRules,
    Totp,
    Notes,
    CustomFields,
    PasswordHistory,
    Attachments,
    Passkeys,
    PasskeyPrf,
    SshKey,
    WifiMetadata,
    ApiKeyMarker,
    BankBranch,
    WalletTemplate,
    BoardingPassBarcode,
    CardFace,
    NoteTags,
    NoteMarkdown
}

public enum FieldOutcome
{
    Preserved,
    Degraded,
    Dropped,
    Blocked
}

public sealed record FieldMappingFinding(
    EntryFieldRole Role,
    FieldOutcome Outcome,
    string Reason);

public sealed record MappingDegradationReport(
    VaultWriteTarget Target,
    IReadOnlyList<FieldMappingFinding> Findings)
{
    public bool HasBlockingIssues => Findings.Any(f => f.Outcome == FieldOutcome.Blocked);
    public bool HasDegradations => Findings.Any(f => f.Outcome is FieldOutcome.Degraded or FieldOutcome.Dropped);
    public bool RequiresUserConfirmation => HasDegradations && !HasBlockingIssues;
    public bool IsLossless => !HasBlockingIssues && !HasDegradations;
}

/// <summary>
/// Exhaustive cross-vault field-mapping registry aligned with Android PR #201
/// (<c>EntryFieldMappingRegistry</c>). Every <see cref="EntryFieldRole"/> has an explicit
/// outcome per <see cref="VaultWriteTarget"/> so cross-vault transfers never silently drop fields.
/// </summary>
public static class EntryFieldMappingRegistry
{
    private static readonly IReadOnlyDictionary<(VaultWriteTarget Target, EntryFieldRole Role), (FieldOutcome Outcome, string Reason)> Rules =
        BuildRules();

    public static FieldMappingFinding EvaluateRole(VaultWriteTarget target, EntryFieldRole role)
    {
        var (outcome, reason) = Rules[(target, role)];
        return new FieldMappingFinding(role, outcome, reason);
    }

    public static MappingDegradationReport EvaluatePasswordTransfer(
        PasswordEntry entry,
        VaultWriteTarget target,
        IReadOnlyList<CustomField>? customFields = null,
        IReadOnlyList<PasswordHistoryEntry>? history = null,
        bool hasPasskeyPrf = false)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var present = new List<EntryFieldRole> { EntryFieldRole.Title };
        if (!string.IsNullOrEmpty(entry.Username)) present.Add(EntryFieldRole.Username);
        if (!string.IsNullOrEmpty(entry.Password)) present.Add(EntryFieldRole.Password);
        if (!string.IsNullOrEmpty(entry.Website)) present.Add(EntryFieldRole.Websites);
        if (customFields is { Count: > 0 })
        {
            present.Add(EntryFieldRole.CustomFields);
            if (PasswordUrlRules.ReadFromCustomFields(customFields) is { Count: > 0 })
            {
                present.Add(EntryFieldRole.UrlMatchRules);
            }
        }

        if (!string.IsNullOrEmpty(entry.AuthenticatorKey)) present.Add(EntryFieldRole.Totp);
        if (!string.IsNullOrEmpty(entry.Notes)) present.Add(EntryFieldRole.Notes);
        if (history is { Count: > 0 }) present.Add(EntryFieldRole.PasswordHistory);
        if (entry.HasAttachments) present.Add(EntryFieldRole.Attachments);
        if (!string.IsNullOrEmpty(entry.PasskeyBindings)) present.Add(EntryFieldRole.Passkeys);
        if (hasPasskeyPrf) present.Add(EntryFieldRole.PasskeyPrf);
        if (entry.LoginType == PasswordLoginType.SshKey || !string.IsNullOrEmpty(entry.SshKeyData)) present.Add(EntryFieldRole.SshKey);
        if (entry.LoginType == PasswordLoginType.Wifi || !string.IsNullOrEmpty(entry.WifiMetadata)) present.Add(EntryFieldRole.WifiMetadata);
        if (entry.LoginType == PasswordLoginType.ApiKey) present.Add(EntryFieldRole.ApiKeyMarker);

        var findings = present
            .Distinct()
            .Select(role => EvaluateRole(target, role))
            .Where(finding => finding.Outcome != FieldOutcome.Preserved)
            .ToArray();
        return new MappingDegradationReport(target, findings);
    }

    public static MappingDegradationReport EvaluateSecureItemTransfer(SecureItem item, VaultWriteTarget target)
    {
        ArgumentNullException.ThrowIfNull(item);
        var present = new List<EntryFieldRole> { EntryFieldRole.Title };
        if (!string.IsNullOrEmpty(item.Notes)) present.Add(EntryFieldRole.Notes);

        if (item.ItemType == VaultItemType.Note)
        {
            var note = NoteContentCodec.DecodeFromItem(item);
            if (note.Tags.Count > 0) present.Add(EntryFieldRole.NoteTags);
            if (note.IsMarkdown) present.Add(EntryFieldRole.NoteMarkdown);
            if (NoteContentCodec.DecodeImagePaths(item.ImagePaths).Count > 0) present.Add(EntryFieldRole.Attachments);
        }
        else if (item.ItemType == VaultItemType.BankCard)
        {
            var card = WalletItemDataCodec.DecodeBankCard(item);
            if (!string.IsNullOrEmpty(card.BankBranch)) present.Add(EntryFieldRole.BankBranch);
            if (card.ExtensionData?.ContainsKey("cardFace") == true) present.Add(EntryFieldRole.CardFace);
        }
        else if (item.ItemType == VaultItemType.Document)
        {
            var doc = WalletItemDataCodec.DecodeDocument(item);
            if (!string.IsNullOrEmpty(doc.WalletTemplate)) present.Add(EntryFieldRole.WalletTemplate);
            if (doc.ExtensionData?.ContainsKey("boardingPassBarcode") == true) present.Add(EntryFieldRole.BoardingPassBarcode);
        }

        var findings = present
            .Distinct()
            .Select(role => EvaluateRole(target, role))
            .Where(finding => finding.Outcome != FieldOutcome.Preserved)
            .ToArray();
        return new MappingDegradationReport(target, findings);
    }

    private static Dictionary<(VaultWriteTarget, EntryFieldRole), (FieldOutcome, string)> BuildRules()
    {
        var map = new Dictionary<(VaultWriteTarget, EntryFieldRole), (FieldOutcome, string)>();
        foreach (var target in Enum.GetValues<VaultWriteTarget>())
        {
            foreach (var role in Enum.GetValues<EntryFieldRole>())
            {
                map[(target, role)] = (FieldOutcome.Preserved, "");
            }
        }

        // Bitwarden target constraints
        map[(VaultWriteTarget.Bitwarden, EntryFieldRole.Attachments)] = (FieldOutcome.Blocked, "Bitwarden online write-back requires dedicated attachment upload before source deletion.");
        map[(VaultWriteTarget.Bitwarden, EntryFieldRole.PasskeyPrf)] = (FieldOutcome.Blocked, "Bitwarden FIDO2 schema does not preserve WebAuthn PRF secrets.");
        map[(VaultWriteTarget.Bitwarden, EntryFieldRole.WifiMetadata)] = (FieldOutcome.Degraded, "Wi-Fi metadata is stored as generic custom fields in Bitwarden.");
        map[(VaultWriteTarget.Bitwarden, EntryFieldRole.BankBranch)] = (FieldOutcome.Degraded, "Bitwarden card schema has no bank branch field; value is flattened or omitted.");
        map[(VaultWriteTarget.Bitwarden, EntryFieldRole.WalletTemplate)] = (FieldOutcome.Dropped, "Bitwarden identity schema does not carry Monica wallet pass templates.");
        map[(VaultWriteTarget.Bitwarden, EntryFieldRole.BoardingPassBarcode)] = (FieldOutcome.Dropped, "Bitwarden identity schema does not carry IATA BCBP boarding pass payloads.");
        map[(VaultWriteTarget.Bitwarden, EntryFieldRole.CardFace)] = (FieldOutcome.Dropped, "Bitwarden card schema does not support Monica visual card-face attachments.");
        map[(VaultWriteTarget.Bitwarden, EntryFieldRole.NoteTags)] = (FieldOutcome.Degraded, "Bitwarden secure notes store tags via compatibility metadata only.");
        map[(VaultWriteTarget.Bitwarden, EntryFieldRole.NoteMarkdown)] = (FieldOutcome.Degraded, "Bitwarden secure notes store plain text without native Markdown flag.");

        // KeePass target constraints
        map[(VaultWriteTarget.KeePass, EntryFieldRole.CardFace)] = (FieldOutcome.Degraded, "KeePass stores card-face images as generic binary attachments.");
        map[(VaultWriteTarget.KeePass, EntryFieldRole.BoardingPassBarcode)] = (FieldOutcome.Degraded, "KeePass stores boarding pass payloads in custom string fields.");

        return map;
    }
}

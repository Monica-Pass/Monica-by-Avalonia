using System.Text.Json.Serialization;
using Monica.Core.EntryMapping;

namespace Monica.Core.Passkeys;

/// <summary>
/// WebAuthn / FIDO2 extension metadata carried alongside a passkey credential (Android Passkey
/// PRF / credBlob / largeBlob parity + Issue #54 passkey portability).
/// </summary>
public sealed record PasskeyExtensionMetadata
{
    [JsonPropertyName("prfSupported")]
    public bool PrfSupported { get; init; }

    [JsonPropertyName("prfEnabled")]
    public bool PrfEnabled { get; init; }

    [JsonPropertyName("prfSecretBase64Url")]
    public string? PrfSecretBase64Url { get; init; }

    [JsonPropertyName("credBlobBase64Url")]
    public string? CredBlobBase64Url { get; init; }

    [JsonPropertyName("largeBlobBase64Url")]
    public string? LargeBlobBase64Url { get; init; }

    [JsonPropertyName("backupEligible")]
    public bool BackupEligible { get; init; } = true;

    [JsonPropertyName("backupState")]
    public bool BackupState { get; init; }

    [JsonPropertyName("transports")]
    public IReadOnlyList<string> Transports { get; init; } = ["internal", "hybrid"];

    public bool HasPortableSensitiveExtensions =>
        PrfEnabled ||
        !string.IsNullOrWhiteSpace(PrfSecretBase64Url) ||
        !string.IsNullOrWhiteSpace(CredBlobBase64Url) ||
        !string.IsNullOrWhiteSpace(LargeBlobBase64Url);
}

public sealed record PasskeyTransferEvaluation(
    bool CanTransfer,
    bool IsLossless,
    IReadOnlyList<string> BlockingReasons,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Evaluates whether moving/exporting a passkey across storage targets preserves FIDO2 extensions
/// (PRF, credBlob, largeBlob) and respects backupEligibility / device-bound constraints.
/// </summary>
public static class PasskeyTransferPolicy
{
    public static PasskeyTransferEvaluation Evaluate(
        PasskeyExtensionMetadata metadata,
        VaultWriteTarget target,
        bool hasExportablePrivateKey = true)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        var blocking = new List<string>();
        var warnings = new List<string>();

        if (!hasExportablePrivateKey || !metadata.BackupEligible)
        {
            blocking.Add("This passkey is device-bound (non-exportable) and cannot be moved to another vault.");
        }

        if (target == VaultWriteTarget.KeePass)
        {
            warnings.Add("KeePass KDBX stores passkeys via custom attributes; native FIDO2 autofill requires Monica or CXF.");
        }

        if (target == VaultWriteTarget.Bitwarden && metadata.HasPortableSensitiveExtensions)
        {
            blocking.Add("Bitwarden vault sync does not preserve WebAuthn PRF/credBlob/largeBlob extension secrets; export via CXF instead.");
        }

        return new PasskeyTransferEvaluation(
            CanTransfer: blocking.Count == 0,
            IsLossless: blocking.Count == 0 && warnings.Count == 0,
            BlockingReasons: blocking,
            Warnings: warnings);
    }
}

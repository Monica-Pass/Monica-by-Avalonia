using System.Security.Cryptography;

namespace Monica.Core.Bitwarden;

public sealed record BitwardenLoginApprovalRequest(
    string Id,
    string PublicKeyBase64,
    string RequestDeviceType,
    string RequestIpAddress,
    string RequestCountryName,
    DateTimeOffset CreationDateUtc,
    string FingerprintPhrase);

public sealed record BitwardenLoginApprovalAnswer(
    string RequestId,
    bool Approve,
    string? EncryptedVaultKey);

/// <summary>
/// Supports Bitwarden "Login with Device" approval workflow: computes the 5-word verification
/// fingerprint phrase for a pending auth request and RSA-OAEP encrypts the user's symmetric vault
/// key when approved.
/// </summary>
public static class BitwardenLoginApprovalCrypto
{
    public static string ComputeRequestFingerprint(string accountEmail, string publicKeyBase64)
    {
        var publicKeyDer = Convert.FromBase64String(publicKeyBase64.Trim());
        var normalizedEmail = BitwardenKdfPolicy.CanonicalizeEmail(accountEmail);
        return BitwardenOrganizationKeyUnwrapper.DeriveFingerprintPhrase(normalizedEmail, publicKeyDer);
    }

    public static BitwardenLoginApprovalAnswer CreateApproval(
        BitwardenLoginApprovalRequest request,
        BitwardenSymmetricKey vaultKey,
        bool approve)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(vaultKey);
        if (!approve)
        {
            return new BitwardenLoginApprovalAnswer(request.Id, false, null);
        }

        var publicKeyDer = Convert.FromBase64String(request.PublicKeyBase64.Trim());
        var combined = new byte[BitwardenSymmetricKey.CombinedSize];
        try
        {
            vaultKey.EncryptionKey.CopyTo(combined.AsSpan(0, BitwardenSymmetricKey.ComponentSize));
            vaultKey.MacKey.CopyTo(combined.AsSpan(BitwardenSymmetricKey.ComponentSize, BitwardenSymmetricKey.ComponentSize));
            var encrypted = BitwardenOrganizationKeyUnwrapper.EncryptWithPublicKeySpki(
                combined,
                publicKeyDer,
                useSha256: false);
            return new BitwardenLoginApprovalAnswer(request.Id, true, encrypted);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(combined);
        }
    }
}

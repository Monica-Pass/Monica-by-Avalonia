namespace Monica.Core.Services;

public sealed record SecurityScoreInput(
    int TotalPasswords,
    int DuplicatePasswordExtras = 0,
    int DuplicateUrlExtras = 0,
    int WeakPasswords = 0,
    int MediumPasswords = 0,
    int CompromisedPasswords = 0,
    int AccountsMissing2Fa = 0,
    int InactivePasskeys = 0);

/// <summary>
/// Proportional security score calculation aligned with Android <c>SecurityScoreCalculator</c>.
/// </summary>
public static class SecurityScoreCalculator
{
    public static int Calculate(SecurityScoreInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var total = Math.Max(1, input.TotalPasswords);
        var duplicatePasswordPenalty = ProportionalPenalty(input.DuplicatePasswordExtras, total, maximum: 30, minimumWhenPresent: 2);
        var compromisedPenalty = ProportionalPenalty(input.CompromisedPasswords, total, maximum: 35, minimumWhenPresent: 8);
        var weakPenalty = ProportionalPenalty(input.WeakPasswords, total, maximum: 25, minimumWhenPresent: 2);
        var mediumPenalty = ProportionalPenalty(input.MediumPasswords, total, maximum: 8, minimumWhenPresent: 1);
        var twoFactorPenalty = ProportionalPenalty(input.AccountsMissing2Fa, total, maximum: 8, minimumWhenPresent: 1);
        var inactivePasskeyPenalty = ProportionalPenalty(input.InactivePasskeys, total, maximum: 3, minimumWhenPresent: 1);
        var duplicateUrlPenalty = ProportionalPenalty(input.DuplicateUrlExtras, total, maximum: 3, minimumWhenPresent: 1);

        var totalPenalty =
            duplicatePasswordPenalty +
            compromisedPenalty +
            weakPenalty +
            mediumPenalty +
            twoFactorPenalty +
            inactivePasskeyPenalty +
            duplicateUrlPenalty;

        return Math.Clamp(100 - totalPenalty, 0, 100);
    }

    private static int ProportionalPenalty(int count, int total, int maximum, int minimumWhenPresent)
    {
        if (count <= 0)
        {
            return 0;
        }

        var boundedCount = Math.Min(count, total);
        var proportional = (int)Math.Round((double)boundedCount / total * maximum, MidpointRounding.AwayFromZero);
        return Math.Clamp(proportional, minimumWhenPresent, maximum);
    }
}

/// <summary>
/// Known domains supporting WebAuthn passkeys, used for inactive-passkey recommendations
/// matching Android <c>PasskeySupportCatalog</c>.
/// </summary>
public static class PasskeySupportCatalog
{
    private static readonly string[] KnownPasskeyDomains =
    [
        "google.com", "gmail.com", "github.com", "microsoft.com", "live.com", "outlook.com",
        "apple.com", "icloud.com", "amazon.com", "paypal.com", "dropbox.com", "x.com",
        "linkedin.com", "cloudflare.com", "ebay.com", "shopify.com", "adobe.com",
        "discord.com", "playstation.com", "sony.com", "nintendo.com", "nvidia.com",
        "tiktok.com", "whatsapp.com", "1password.com", "bitwarden.com"
    ];

    public static bool SupportsPasskeys(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain))
        {
            return false;
        }

        var normalized = domain.Trim().TrimEnd('.');
        return KnownPasskeyDomains.Any(known =>
            normalized.Equals(known, StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith($".{known}", StringComparison.OrdinalIgnoreCase));
    }
}

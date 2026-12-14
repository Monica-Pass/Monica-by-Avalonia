using Monica.Core.Services;

namespace Monica.Core.Bitwarden;

/// <summary>
/// Reconciles equivalent Bitwarden login OTP representations (raw Base32 secret vs.
/// standard <c>otpauth://totp/...</c> URI) to match Android v1.0.335 create reconciliation.
/// </summary>
public static class BitwardenOtpNormalizer
{
    public static bool AreEquivalent(string? left, string? right)
    {
        var l = (left ?? "").Trim();
        var r = (right ?? "").Trim();
        if (string.Equals(l, r, StringComparison.Ordinal))
        {
            return true;
        }

        if (string.IsNullOrEmpty(l) || string.IsNullOrEmpty(r))
        {
            return false;
        }

        var parsedLeft = TotpDataResolver.FromAuthenticatorKey(l);
        var parsedRight = TotpDataResolver.FromAuthenticatorKey(r);
        if (parsedLeft is null || parsedRight is null)
        {
            return false;
        }

        return string.Equals(parsedLeft.Secret, parsedRight.Secret, StringComparison.Ordinal) &&
               string.Equals(parsedLeft.OtpType, parsedRight.OtpType, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(parsedLeft.Algorithm, parsedRight.Algorithm, StringComparison.OrdinalIgnoreCase) &&
               parsedLeft.Digits == parsedRight.Digits &&
               parsedLeft.Period == parsedRight.Period &&
               parsedLeft.Counter == parsedRight.Counter;
    }
}

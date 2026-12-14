using System.Globalization;
using System.Text.RegularExpressions;

namespace Monica.Core.Models;

public enum WalletExpiryStatus
{
    Valid,
    DueSoon,
    DueToday,
    Expired
}

/// <summary>
/// Wallet expiry evaluation aligned with Android <c>WalletExpiry</c> (v1.0.335):
/// bank cards are valid through month-end; documents support ISO/slash/dot and Chinese dates;
/// 30-day advance warning window.
/// </summary>
public static partial class WalletExpiry
{
    public const int WarningDays = 30;

    [GeneratedRegex(@"^([0-9]{4})([-/.])([0-9]{1,2})\2([0-9]{1,2})$")]
    private static partial Regex NumericDateRegex();

    [GeneratedRegex(@"^([0-9]{4})年([0-9]{1,2})月([0-9]{1,2})日$")]
    private static partial Regex ChineseDateRegex();

    public static DateOnly? BankCard(string? month, string? year)
    {
        var m = (month ?? "").Trim();
        var y = (year ?? "").Trim();
        if (m.Length is < 1 or > 2 || y.Length is not (2 or 4) ||
            !m.All(char.IsAsciiDigit) || !y.All(char.IsAsciiDigit))
        {
            return null;
        }

        var parsedMonth = int.Parse(m, CultureInfo.InvariantCulture);
        var parsedYear = int.Parse(y, CultureInfo.InvariantCulture);
        var fullYear = y.Length == 2 ? 2000 + parsedYear : parsedYear;
        if (fullYear <= 0 || parsedMonth is < 1 or > 12)
        {
            return null;
        }

        return new DateOnly(fullYear, parsedMonth, DateTime.DaysInMonth(fullYear, parsedMonth));
    }

    public static DateOnly? Document(DocumentWalletData? data) =>
        data is null ? null : DocumentDate(data.ExpiryDate);

    public static DateOnly? DocumentDate(string? rawExpiryDate)
    {
        var raw = (rawExpiryDate ?? "").Trim();
        if (raw.Length == 0)
        {
            return null;
        }

        var match = NumericDateRegex().Match(raw);
        int year, month, day;
        if (match.Success)
        {
            year = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            month = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            day = int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture);
        }
        else
        {
            match = ChineseDateRegex().Match(raw);
            if (!match.Success)
            {
                return null;
            }

            year = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            month = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            day = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        }

        if (year <= 0 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return null;
        }

        return new DateOnly(year, month, day);
    }

    public static WalletExpiryStatus GetStatus(DateOnly expiry, DateOnly today)
    {
        var days = expiry.DayNumber - today.DayNumber;
        return days switch
        {
            < 0 => WalletExpiryStatus.Expired,
            0 => WalletExpiryStatus.DueToday,
            <= WarningDays => WalletExpiryStatus.DueSoon,
            _ => WalletExpiryStatus.Valid
        };
    }
}

namespace Monica.Core.Models;

public sealed record ParsedBoardingPass(
    string PassengerName,
    string BookingReferencePnr,
    string OriginAirport,
    string DestinationAirport,
    string CarrierCode,
    string FlightNumber,
    int JulianDayOfYear,
    string CompartmentCode,
    string SeatNumber,
    string CheckInSequence,
    string RawBarcode);

/// <summary>
/// Parses IATA Resolution 792 Bar Coded Boarding Pass (BCBP) Format M1 mandatory 60-character leg data
/// into structured travel pass fields (Android Wallet Boarding Pass parity).
/// </summary>
public static class BoardingPassParser
{
    public static bool TryParse(string? rawBarcode, out ParsedBoardingPass? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(rawBarcode))
        {
            return false;
        }

        var normalized = rawBarcode.TrimEnd('\r', '\n');
        if (normalized.Length < 60 || normalized[0] != 'M')
        {
            return false;
        }

        if (!char.IsDigit(normalized[1]) || normalized[1] == '0')
        {
            return false;
        }

        var passengerName = normalized.Substring(2, 20).Trim();
        var pnr = normalized.Substring(23, 7).Trim();
        var origin = normalized.Substring(30, 3).Trim().ToUpperInvariant();
        var destination = normalized.Substring(33, 3).Trim().ToUpperInvariant();
        var carrier = normalized.Substring(36, 3).Trim().ToUpperInvariant();
        var flightNumber = normalized.Substring(39, 5).Trim();
        var julianRaw = normalized.Substring(44, 3).Trim();
        var compartment = normalized.Substring(47, 1).Trim().ToUpperInvariant();
        var seat = normalized.Substring(48, 4).Trim().TrimStart('0');
        var sequence = normalized.Substring(52, 5).Trim();

        if (origin.Length != 3 || destination.Length != 3 || !int.TryParse(julianRaw, out var julianDay) || julianDay is < 1 or > 366)
        {
            return false;
        }

        result = new ParsedBoardingPass(
            FormatPassengerName(passengerName),
            pnr,
            origin,
            destination,
            carrier,
            flightNumber,
            julianDay,
            compartment,
            seat,
            sequence,
            normalized);
        return true;
    }

    private static string FormatPassengerName(string raw)
    {
        var slash = raw.IndexOf('/');
        if (slash <= 0 || slash >= raw.Length - 1)
        {
            return raw;
        }

        var surname = raw[..slash].Trim();
        var given = raw[(slash + 1)..].Trim();
        return $"{given} {surname}".Trim();
    }
}

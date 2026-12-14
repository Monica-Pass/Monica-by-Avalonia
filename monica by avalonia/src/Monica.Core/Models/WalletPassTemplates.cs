namespace Monica.Core.Models;

public enum WalletPassTemplateKind
{
    Membership = 0,
    RewardsLoyalty = 1,
    BoardingPass = 2,
    HealthInsurance = 3,
    TransitCard = 4
}

public sealed record WalletPassTemplateDefinition(
    WalletPassTemplateKind Kind,
    string TemplateId,
    string DefaultTitle,
    string PrimaryFieldLabel,
    string SecondaryFieldLabel,
    IReadOnlyList<string> SuggestedCustomFields);

/// <summary>
/// Built-in structured Wallet pass templates aligned with Android Wallet template cards
/// (Membership, Loyalty/Rewards, Boarding Pass, Health Insurance, Transit).
/// </summary>
public static class WalletPassTemplates
{
    public static IReadOnlyList<WalletPassTemplateDefinition> All { get; } =
    [
        new(
            WalletPassTemplateKind.Membership,
            "membership",
            "Membership Card",
            "Member ID",
            "Tier",
            ["Organization", "Member ID", "Tier", "Valid Until", "Barcode"]),
        new(
            WalletPassTemplateKind.RewardsLoyalty,
            "rewards",
            "Rewards Card",
            "Account Number",
            "Points Balance",
            ["Merchant", "Account Number", "Points Balance", "Barcode"]),
        new(
            WalletPassTemplateKind.BoardingPass,
            "boarding_pass",
            "Boarding Pass",
            "Flight",
            "Seat",
            ["Passenger", "PNR", "Origin", "Destination", "Carrier", "Flight", "Seat", "Gate"]),
        new(
            WalletPassTemplateKind.HealthInsurance,
            "insurance",
            "Insurance Card",
            "Policy Number",
            "Group Number",
            ["Provider", "Policy Number", "Group Number", "Member Name", "Emergency Phone"]),
        new(
            WalletPassTemplateKind.TransitCard,
            "transit",
            "Transit Pass",
            "Card Number",
            "Region",
            ["Operator", "Card Number", "Region", "Valid Until"])
    ];

    public static WalletPassTemplateDefinition Get(WalletPassTemplateKind kind) =>
        All.First(t => t.Kind == kind);

    public static DocumentWalletData CreateFromBoardingPass(ParsedBoardingPass pass)
    {
        ArgumentNullException.ThrowIfNull(pass);
        return new DocumentWalletData
        {
            DocumentTypeString = "OTHER",
            WalletTemplate = "boarding_pass",
            FullName = pass.PassengerName,
            DocumentNumber = pass.BookingReferencePnr,
            IssuedBy = $"{pass.CarrierCode} {pass.FlightNumber}".Trim(),
            ExtensionData = new Dictionary<string, System.Text.Json.JsonElement>
            {
                ["origin"] = System.Text.Json.JsonSerializer.SerializeToElement(pass.OriginAirport),
                ["destination"] = System.Text.Json.JsonSerializer.SerializeToElement(pass.DestinationAirport),
                ["seat"] = System.Text.Json.JsonSerializer.SerializeToElement(pass.SeatNumber),
                ["compartment"] = System.Text.Json.JsonSerializer.SerializeToElement(pass.CompartmentCode),
                ["julianDay"] = System.Text.Json.JsonSerializer.SerializeToElement(pass.JulianDayOfYear)
            }
        };
    }
}

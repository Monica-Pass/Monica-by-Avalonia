using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monica.Core.Models;

public sealed class DocumentWalletData
{
    [JsonPropertyName("documentNumber")]
    public string DocumentNumber { get; set; } = "";

    [JsonPropertyName("fullName")]
    public string FullName { get; set; } = "";

    [JsonPropertyName("issuedDate")]
    public string IssuedDate { get; set; } = "";

    [JsonPropertyName("expiryDate")]
    public string ExpiryDate { get; set; } = "";

    [JsonPropertyName("issuedBy")]
    public string IssuedBy { get; set; } = "";

    [JsonPropertyName("nationality")]
    public string Nationality { get; set; } = "";

    [JsonPropertyName("documentType")]
    public string DocumentTypeString { get; set; } = "ID_CARD";

    [JsonPropertyName("imagePaths")]
    public List<string> ImagePaths { get; set; } = [];

    [JsonPropertyName("additionalInfo")]
    public string AdditionalInfo { get; set; } = "";

    [JsonPropertyName("firstName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FirstName { get; set; }

    [JsonPropertyName("middleName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MiddleName { get; set; }

    [JsonPropertyName("lastName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastName { get; set; }

    [JsonPropertyName("district")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? District { get; set; }

    [JsonPropertyName("address3")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Address3 { get; set; }

    [JsonPropertyName("homeEmail")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HomeEmail { get; set; }

    [JsonPropertyName("homePhone")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HomePhone { get; set; }

    [JsonPropertyName("workEmail")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkEmail { get; set; }

    [JsonPropertyName("workPhone")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkPhone { get; set; }

    [JsonPropertyName("walletTemplate")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WalletTemplate { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class BankCardWalletData
{
    [JsonPropertyName("cardNumber")]
    public string CardNumber { get; set; } = "";

    [JsonPropertyName("cardholderName")]
    public string CardholderName { get; set; } = "";

    [JsonPropertyName("expiryMonth")]
    public string ExpiryMonth { get; set; } = "";

    [JsonPropertyName("expiryYear")]
    public string ExpiryYear { get; set; } = "";

    [JsonPropertyName("cvv")]
    public string Cvv { get; set; } = "";

    [JsonPropertyName("bankName")]
    public string BankName { get; set; } = "";

    [JsonPropertyName("cardType")]
    public string CardTypeString { get; set; } = "DEBIT";

    [JsonPropertyName("billingAddress")]
    public string BillingAddress { get; set; } = "";

    [JsonPropertyName("imagePaths")]
    public List<string> ImagePaths { get; set; } = [];

    [JsonPropertyName("brand")]
    public string Brand { get; set; } = "";

    [JsonPropertyName("nickname")]
    public string Nickname { get; set; } = "";

    [JsonPropertyName("bankBranch")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BankBranch { get; set; }

    [JsonPropertyName("cardholderFirstName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CardholderFirstName { get; set; }

    [JsonPropertyName("cardholderMiddleName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CardholderMiddleName { get; set; }

    [JsonPropertyName("cardholderLastName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CardholderLastName { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public static partial class WalletItemDataCodec
{
    public static DocumentWalletData DecodeDocument(SecureItem item)
    {
        var data = JsonSerializer.Deserialize(item.ItemData, WalletNoteJsonContext.Default.DocumentWalletData) ?? new DocumentWalletData();
        MergeImagePaths(data.ImagePaths, item.ImagePaths);
        return data;
    }

    public static BankCardWalletData DecodeBankCard(SecureItem item)
    {
        var data = JsonSerializer.Deserialize(item.ItemData, WalletNoteJsonContext.Default.BankCardWalletData) ?? new BankCardWalletData();
        MergeImagePaths(data.ImagePaths, item.ImagePaths);
        return data;
    }

    public static string EncodeDocument(DocumentWalletData data) =>
        JsonSerializer.Serialize(data, WalletNoteJsonContext.Default.DocumentWalletData);

    public static string EncodeBankCard(BankCardWalletData data) =>
        JsonSerializer.Serialize(data, WalletNoteJsonContext.Default.BankCardWalletData);

    public static string EncodeImagePaths(IEnumerable<string> imagePaths) =>
        JsonSerializer.Serialize(NormalizeImagePaths(imagePaths), WalletNoteJsonContext.Default.ListString);

    public static IReadOnlyList<string> DecodeImagePaths(string imagePaths)
    {
        if (string.IsNullOrWhiteSpace(imagePaths))
        {
            return [];
        }

        try
        {
            return NormalizeImagePaths(JsonSerializer.Deserialize(imagePaths, WalletNoteJsonContext.Default.StringArray) ?? []);
        }
        catch (JsonException)
        {
            return NormalizeImagePaths(imagePaths.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
    }

    private static void MergeImagePaths(List<string> target, string fallbackImagePaths)
    {
        if (target.Count == 0)
        {
            target.AddRange(DecodeImagePaths(fallbackImagePaths));
        }
    }

    private static List<string> NormalizeImagePaths(IEnumerable<string> values) =>
        values
            .Select(value => value.Trim())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}

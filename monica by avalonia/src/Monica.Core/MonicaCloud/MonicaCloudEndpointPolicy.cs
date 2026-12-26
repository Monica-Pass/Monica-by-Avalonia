using Monica.Core.Bitwarden;

namespace Monica.Core.MonicaCloud;

public static class MonicaCloudEndpointPolicy
{
    public const int MaximumEndpointLength = BitwardenEndpointPolicy.MaximumEndpointLength;

    public static bool IsTransportSecured(Uri uri) => BitwardenEndpointPolicy.IsTransportSecured(uri);

    public static Uri ValidateBaseAddress(string serverUrl)
    {
        try
        {
            return BitwardenEndpointPolicy.ValidateBaseAddress(serverUrl, nameof(serverUrl));
        }
        catch (BitwardenProtocolException ex)
        {
            throw new MonicaCloudProtocolException(
                ex.Message.Replace("Bitwarden", "Monica Cloud", StringComparison.Ordinal),
                ex);
        }
    }

    public static Uri ValidateBaseAddress(Uri serverUri)
    {
        try
        {
            return BitwardenEndpointPolicy.ValidateBaseAddress(serverUri, nameof(serverUri));
        }
        catch (BitwardenProtocolException ex)
        {
            throw new MonicaCloudProtocolException(
                ex.Message.Replace("Bitwarden", "Monica Cloud", StringComparison.Ordinal),
                ex);
        }
    }
}

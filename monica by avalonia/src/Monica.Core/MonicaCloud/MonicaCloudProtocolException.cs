namespace Monica.Core.MonicaCloud;

public sealed class MonicaCloudProtocolException : Exception
{
    public MonicaCloudProtocolException(string message)
        : base(message)
    {
    }

    public MonicaCloudProtocolException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

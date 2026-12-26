namespace Monica.Core.MonicaCloud;

public enum MonicaCloudKdfType
{
    Pbkdf2Sha256 = 0,
    Argon2id = 1
}

public sealed record MonicaCloudKdfParameters(
    MonicaCloudKdfType Type,
    int Iterations,
    int? MemoryKib = null,
    int? Parallelism = null)
{
    public static MonicaCloudKdfParameters Pbkdf2Default { get; } = new(
        MonicaCloudKdfType.Pbkdf2Sha256,
        MonicaCloudKdfPolicy.DefaultPbkdf2Iterations);

    public static MonicaCloudKdfParameters Argon2idRecommended { get; } = new(
        MonicaCloudKdfType.Argon2id,
        MonicaCloudKdfPolicy.RecommendedArgon2idIterations,
        MonicaCloudKdfPolicy.RecommendedArgon2idMemoryKib,
        MonicaCloudKdfPolicy.RecommendedArgon2idParallelism);
}

public static class MonicaCloudKdfPolicy
{
    public const int DefaultPbkdf2Iterations = 600_000;
    public const int MinPbkdf2Iterations = 100_000;
    public const int MaxPbkdf2Iterations = 2_000_000;

    public const int RecommendedArgon2idIterations = 3;
    public const int MinArgon2idIterations = 1;
    public const int MaxArgon2idIterations = 10;

    public const int RecommendedArgon2idMemoryKib = 65_536;
    public const int MinArgon2idMemoryKib = 65_536;
    public const int MaxArgon2idMemoryKib = 1_048_576;

    public const int RecommendedArgon2idParallelism = 4;
    public const int MinArgon2idParallelism = 1;
    public const int MaxArgon2idParallelism = 16;

    public static MonicaCloudKdfParameters Validate(MonicaCloudKdfParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        switch (parameters.Type)
        {
            case MonicaCloudKdfType.Pbkdf2Sha256:
                if (parameters.Iterations is < MinPbkdf2Iterations or > MaxPbkdf2Iterations)
                {
                    throw new MonicaCloudProtocolException(
                        $"PBKDF2 iterations must be between {MinPbkdf2Iterations} and {MaxPbkdf2Iterations}.");
                }

                if (parameters.MemoryKib is not null || parameters.Parallelism is not null)
                {
                    throw new MonicaCloudProtocolException(
                        "PBKDF2 parameters must not include memory or parallelism values.");
                }

                return parameters;

            case MonicaCloudKdfType.Argon2id:
                if (parameters.Iterations is < MinArgon2idIterations or > MaxArgon2idIterations)
                {
                    throw new MonicaCloudProtocolException(
                        $"Argon2id passes must be between {MinArgon2idIterations} and {MaxArgon2idIterations}.");
                }

                if (parameters.MemoryKib is not >= MinArgon2idMemoryKib or > MaxArgon2idMemoryKib)
                {
                    throw new MonicaCloudProtocolException(
                        $"Argon2id memory must be between {MinArgon2idMemoryKib} and {MaxArgon2idMemoryKib} KiB.");
                }

                if (parameters.Parallelism is not >= MinArgon2idParallelism or > MaxArgon2idParallelism)
                {
                    throw new MonicaCloudProtocolException(
                        $"Argon2id parallelism must be between {MinArgon2idParallelism} and {MaxArgon2idParallelism}.");
                }

                return parameters;

            default:
                throw new MonicaCloudProtocolException(
                    $"Unsupported Monica Cloud KDF type {(int)parameters.Type}; protocol v1 supports PBKDF2-SHA256 (0) and Argon2id (1).");
        }
    }
}

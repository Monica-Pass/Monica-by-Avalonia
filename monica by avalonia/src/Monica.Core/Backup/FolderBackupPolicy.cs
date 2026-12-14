using Monica.Core.ImportExport;

namespace Monica.Core.Backup;

/// <summary>
/// Configuration and retention policy for automated encrypted folder backups
/// (Android LocalAutoBackupManager parity).
/// </summary>
public sealed record FolderBackupPolicy
{
    public const string AutoBackupPrefix = "monica_auto_backup_";
    public const string ManualBackupPrefix = "monica_manual_backup_";
    public const string DefaultExtension = ".enc.zip";
    public const int MinimumRetentionCount = 1;
    public const int MaximumRetentionCount = 100;

    public required string TargetDirectory { get; init; }
    public MonicaBackupEncryptionFormat EncryptionFormat { get; init; } = MonicaBackupEncryptionFormat.CompatibleV1;
    public int AutoRetentionCount { get; init; } = 10;
    public bool VerifyAfterWrite { get; init; } = true;

    public int EffectiveRetentionCount => Math.Clamp(AutoRetentionCount, MinimumRetentionCount, MaximumRetentionCount);

    public static bool IsAutoBackupFileName(string fileName) =>
        Path.GetFileName(fileName).StartsWith(AutoBackupPrefix, StringComparison.OrdinalIgnoreCase);

    public static bool IsManualBackupFileName(string fileName) =>
        Path.GetFileName(fileName).StartsWith(ManualBackupPrefix, StringComparison.OrdinalIgnoreCase);

    public static string BuildFileName(bool isAutomatic, DateTimeOffset timestampUtc)
    {
        var prefix = isAutomatic ? AutoBackupPrefix : ManualBackupPrefix;
        return $"{prefix}{timestampUtc.ToUniversalTime():yyyyMMdd_HHmmss_fff}{DefaultExtension}";
    }
}

public sealed record FolderBackupFileInfo(
    string FileName,
    string FullPath,
    long SizeBytes,
    DateTimeOffset LastWriteTimeUtc,
    bool IsAutomatic,
    bool IsEncryptedEnvelope);

public sealed record FolderBackupResult(
    FolderBackupFileInfo CreatedFile,
    bool VerifiedReadBack,
    int PrunedAutoBackupCount);

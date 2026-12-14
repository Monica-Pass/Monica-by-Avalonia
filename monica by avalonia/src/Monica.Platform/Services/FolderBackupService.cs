using System.Security.Cryptography;
using Monica.Core.Backup;
using Monica.Core.ImportExport;
using Monica.Core.Models;

namespace Monica.Platform.Services;

/// <summary>
/// Creates, verifies, lists, prunes, and restores encrypted local folder backups
/// with atomic temp-file writes and preservation of manual backups.
/// </summary>
public sealed class FolderBackupService
{
    public async Task<FolderBackupResult> CreateBackupAsync(
        FolderBackupPolicy policy,
        IEnumerable<PasswordEntry> passwords,
        IEnumerable<SecureItem> secureItems,
        string encryptionPassword,
        bool isAutomatic = true,
        IEnumerable<Category>? categories = null,
        IReadOnlyDictionary<long, IReadOnlyList<CustomField>>? passwordCustomFields = null,
        IReadOnlyDictionary<long, IReadOnlyList<PasswordHistoryEntry>>? passwordHistory = null,
        DateTimeOffset? timestampUtc = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (string.IsNullOrWhiteSpace(policy.TargetDirectory))
        {
            throw new ArgumentException("Backup target directory is required.", nameof(policy));
        }

        if (string.IsNullOrEmpty(encryptionPassword))
        {
            throw new ArgumentException("Folder backups must be encrypted with a non-empty password.", nameof(encryptionPassword));
        }

        var fullDirectory = Path.GetFullPath(policy.TargetDirectory.Trim());
        Directory.CreateDirectory(fullDirectory);

        var payload = MonicaZipExporter.Export(
            passwords,
            secureItems,
            categories,
            passwordCustomFields,
            passwordHistory,
            encryptionPassword,
            policy.EncryptionFormat);

        var fileName = FolderBackupPolicy.BuildFileName(isAutomatic, timestampUtc ?? DateTimeOffset.UtcNow);
        var targetPath = Path.Combine(fullDirectory, fileName);
        var tempPath = $"{targetPath}.tmp.{Guid.NewGuid():N}";

        try
        {
            await File.WriteAllBytesAsync(tempPath, payload, cancellationToken).ConfigureAwait(false);

            var verified = false;
            if (policy.VerifyAfterWrite)
            {
                var readBack = await File.ReadAllBytesAsync(tempPath, cancellationToken).ConfigureAwait(false);
                if (!CryptographicOperations.FixedTimeEquals(
                        SHA256.HashData(payload),
                        SHA256.HashData(readBack)))
                {
                    throw new IOException("Folder backup read-back hash verification failed.");
                }

                var decrypted = MonicaEncryptedArchive.Decrypt(readBack, encryptionPassword);
                if (decrypted.Length < 4 || decrypted[0] != (byte)'P' || decrypted[1] != (byte)'K')
                {
                    throw new InvalidDataException("Folder backup decrypted payload is not a valid ZIP archive.");
                }

                verified = true;
            }

            File.Move(tempPath, targetPath, overwrite: true);
            var info = new FileInfo(targetPath);
            var pruned = isAutomatic ? PruneAutomaticBackups(fullDirectory, policy.EffectiveRetentionCount) : 0;

            return new FolderBackupResult(
                new FolderBackupFileInfo(
                    info.Name,
                    info.FullName,
                    info.Length,
                    info.LastWriteTimeUtc,
                    isAutomatic,
                    MonicaEncryptedArchive.IsEncrypted(payload)),
                verified,
                pruned);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    public IReadOnlyList<FolderBackupFileInfo> ListBackups(string targetDirectory)
    {
        if (string.IsNullOrWhiteSpace(targetDirectory))
        {
            return [];
        }

        var fullDirectory = Path.GetFullPath(targetDirectory.Trim());
        if (!Directory.Exists(fullDirectory))
        {
            return [];
        }

        var result = new List<FolderBackupFileInfo>();
        foreach (var path in Directory.EnumerateFiles(fullDirectory, "*.zip", SearchOption.TopDirectoryOnly))
        {
            var info = new FileInfo(path);
            var header = ReadPrefix(path, 16);
            result.Add(new FolderBackupFileInfo(
                info.Name,
                info.FullName,
                info.Length,
                info.LastWriteTimeUtc,
                FolderBackupPolicy.IsAutoBackupFileName(info.Name),
                MonicaEncryptedArchive.IsEncrypted(header)));
        }

        return result
            .OrderByDescending(item => item.LastWriteTimeUtc)
            .ThenByDescending(item => item.FileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task<byte[]> DecryptBackupToZipAsync(
        string backupFilePath,
        string encryptionPassword,
        CancellationToken cancellationToken = default)
    {
        var bytes = await File.ReadAllBytesAsync(backupFilePath, cancellationToken).ConfigureAwait(false);
        return MonicaEncryptedArchive.IsEncrypted(bytes)
            ? MonicaEncryptedArchive.Decrypt(bytes, encryptionPassword)
            : bytes;
    }

    private static int PruneAutomaticBackups(string directory, int retentionCount)
    {
        var autoFiles = Directory.EnumerateFiles(directory, $"{FolderBackupPolicy.AutoBackupPrefix}*.zip", SearchOption.TopDirectoryOnly)
            .Select(path => new FileInfo(path))
            .OrderByDescending(info => info.LastWriteTimeUtc)
            .ThenByDescending(info => info.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var pruned = 0;
        for (var i = retentionCount; i < autoFiles.Count; i++)
        {
            if (TryDeleteFile(autoFiles[i].FullName))
            {
                pruned++;
            }
        }

        return pruned;
    }

    private static byte[] ReadPrefix(string path, int count)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buffer = new byte[Math.Min(count, (int)Math.Min(stream.Length, count))];
        var read = stream.Read(buffer, 0, buffer.Length);
        return read == buffer.Length ? buffer : buffer[..read];
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                return true;
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return false;
    }
}

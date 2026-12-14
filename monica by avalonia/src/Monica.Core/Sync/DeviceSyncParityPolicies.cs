using System.Security.Cryptography;

namespace Monica.Core.Sync;

public enum IncomingDeletionDecision
{
    ApplyAll,
    AdditionsAndUpdatesOnly
}

/// <summary>
/// Tracks user decisions on incoming LAN sync deletions so a peer can choose
/// "additions &amp; updates only" and remember skipped deletion versions locally (Android v1.0.321).
/// </summary>
public sealed class DeviceDeletionReviewState
{
    private readonly Dictionary<string, string> _skippedDeletionRevisions = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, string> SkippedDeletionRevisions => _skippedDeletionRevisions;

    public bool RequiresReview(IReadOnlyList<IncomingDeletionCandidate> candidates) =>
        candidates.Any(c =>
            !_skippedDeletionRevisions.TryGetValue(c.RecordId, out var skippedRev) ||
            !string.Equals(skippedRev, c.Revision, StringComparison.Ordinal));

    public void RememberSkipped(IEnumerable<IncomingDeletionCandidate> candidates)
    {
        foreach (var candidate in candidates)
        {
            _skippedDeletionRevisions[candidate.RecordId] = candidate.Revision;
        }
    }

    public bool ShouldApplyDeletion(IncomingDeletionCandidate candidate, IncomingDeletionDecision decision)
    {
        if (decision == IncomingDeletionDecision.AdditionsAndUpdatesOnly)
        {
            _skippedDeletionRevisions[candidate.RecordId] = candidate.Revision;
            return false;
        }

        _skippedDeletionRevisions.Remove(candidate.RecordId);
        return true;
    }
}

public sealed record IncomingDeletionCandidate(string RecordId, string Title, string Revision);

public sealed record AttachmentRecoveryResult(
    bool Recovered,
    byte[]? Content,
    string? AffectedFileName,
    string? SourceFallbackId);

/// <summary>
/// Recovers LAN sync from an unreadable attachment by searching for a verified SHA-256
/// identical copy within the same vault before failing with the affected filename (Android #208).
/// </summary>
public static class DuplicateAttachmentRecovery
{
    public static AttachmentRecoveryResult TryRecover(
        string fileName,
        string expectedSha256Hex,
        Func<byte[]?> primaryReader,
        IEnumerable<(string CandidateId, Func<byte[]?> Reader)> sameVaultCandidates)
    {
        ArgumentNullException.ThrowIfNull(primaryReader);
        ArgumentNullException.ThrowIfNull(sameVaultCandidates);

        var primary = TryReadVerified(primaryReader, expectedSha256Hex);
        if (primary is not null)
        {
            return new AttachmentRecoveryResult(true, primary, null, null);
        }

        foreach (var (candidateId, reader) in sameVaultCandidates)
        {
            var candidate = TryReadVerified(reader, expectedSha256Hex);
            if (candidate is not null)
            {
                return new AttachmentRecoveryResult(true, candidate, null, candidateId);
            }
        }

        return new AttachmentRecoveryResult(false, null, fileName, null);
    }

    private static byte[]? TryReadVerified(Func<byte[]?> reader, string expectedSha256Hex)
    {
        byte[]? bytes = null;
        try
        {
            bytes = reader();
            if (bytes is null)
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(expectedSha256Hex))
            {
                return bytes;
            }

            var actualHex = Convert.ToHexString(SHA256.HashData(bytes));
            if (string.Equals(actualHex, expectedSha256Hex.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return bytes;
            }

            CryptographicOperations.ZeroMemory(bytes);
            return null;
        }
        catch
        {
            if (bytes is not null)
            {
                CryptographicOperations.ZeroMemory(bytes);
            }

            return null;
        }
    }
}

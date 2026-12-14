using System.Security.Cryptography;
using System.Text;

namespace Monica.Platform.Services;

public enum KdbxDiffStatus
{
    Unchanged = 0,
    OnlyInSource = 1,
    OnlyInTarget = 2,
    Modified = 3
}

public sealed record KdbxEntryDiffItem(
    string EntryUuid,
    KdbxDiffStatus Status,
    KeePassEntryDetail? SourceEntry,
    KeePassEntryDetail? TargetEntry,
    IReadOnlyList<string> ChangedFields);

public sealed record KdbxDatabaseDiffReport(
    int AddedCount,
    int RemovedCount,
    int ModifiedCount,
    int UnchangedCount,
    IReadOnlyList<KdbxEntryDiffItem> Items);

public enum KdbxMergeStrategy
{
    PreferNewerTimestamp = 0,
    PreferSource = 1,
    KeepTargetOnConflict = 2
}

public sealed record KdbxMergeSummary(
    int CreatedCount,
    int UpdatedCount,
    int SkippedCount);

/// <summary>
/// Compares two unlocked KeePass KDBX sessions by entry UUID and merges differences
/// into the target session (Android KDBX Database Compare &amp; Merge parity).
/// </summary>
public static class KdbxDatabaseCompareService
{
    public static async Task<KdbxDatabaseDiffReport> CompareAsync(
        KeePassVaultSession source,
        KeePassVaultSession target,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);

        var sourceEntries = new Dictionary<string, KeePassEntryDetail>(StringComparer.OrdinalIgnoreCase);
        await foreach (var entry in source.ReadDetailsAsync(cancellationToken).ConfigureAwait(false))
        {
            sourceEntries[entry.Row.EntryUuid] = entry;
        }

        var targetEntries = new Dictionary<string, KeePassEntryDetail>(StringComparer.OrdinalIgnoreCase);
        await foreach (var entry in target.ReadDetailsAsync(cancellationToken).ConfigureAwait(false))
        {
            targetEntries[entry.Row.EntryUuid] = entry;
        }

        var items = new List<KdbxEntryDiffItem>();
        int added = 0, removed = 0, modified = 0, unchanged = 0;

        foreach (var (uuid, src) in sourceEntries)
        {
            if (!targetEntries.TryGetValue(uuid, out var dst))
            {
                added++;
                items.Add(new KdbxEntryDiffItem(uuid, KdbxDiffStatus.OnlyInSource, src, null, ["Entry"]));
                continue;
            }

            var changed = DiffFields(src, dst);
            if (changed.Count == 0)
            {
                unchanged++;
                items.Add(new KdbxEntryDiffItem(uuid, KdbxDiffStatus.Unchanged, src, dst, []));
            }
            else
            {
                modified++;
                items.Add(new KdbxEntryDiffItem(uuid, KdbxDiffStatus.Modified, src, dst, changed));
            }
        }

        foreach (var (uuid, dst) in targetEntries)
        {
            if (!sourceEntries.ContainsKey(uuid))
            {
                removed++;
                items.Add(new KdbxEntryDiffItem(uuid, KdbxDiffStatus.OnlyInTarget, null, dst, ["Entry"]));
            }
        }

        return new KdbxDatabaseDiffReport(added, removed, modified, unchanged, items);
    }

    public static async Task<KdbxMergeSummary> MergeIntoTargetAsync(
        KeePassVaultSession source,
        KeePassVaultSession target,
        KdbxMergeStrategy strategy = KdbxMergeStrategy.PreferNewerTimestamp,
        CancellationToken cancellationToken = default)
    {
        var report = await CompareAsync(source, target, cancellationToken).ConfigureAwait(false);
        int created = 0, updated = 0, skipped = 0;

        foreach (var item in report.Items)
        {
            if (item.Status == KdbxDiffStatus.OnlyInSource && item.SourceEntry is { } srcNew)
            {
                var draft = ToEdit(srcNew);
                var targetGroupUuid = ResolveTargetGroupUuid(target, srcNew.Row.GroupPath);
                await target.CreateEntryAsync(targetGroupUuid, draft, cancellationToken).ConfigureAwait(false);
                created++;
            }
            else if (item.Status == KdbxDiffStatus.Modified && item.SourceEntry is { } srcMod && item.TargetEntry is { } dstMod)
            {
                var applySource = strategy switch
                {
                    KdbxMergeStrategy.PreferSource => true,
                    KdbxMergeStrategy.KeepTargetOnConflict => false,
                    _ => srcMod.Row.UpdatedAt > dstMod.Row.UpdatedAt
                };

                if (applySource)
                {
                    await target.UpdateEntryAsync(ToEdit(srcMod), cancellationToken).ConfigureAwait(false);
                    updated++;
                }
                else
                {
                    skipped++;
                }
            }
            else
            {
                skipped++;
            }
        }

        return new KdbxMergeSummary(created, updated, skipped);
    }

    private static string ResolveTargetGroupUuid(KeePassVaultSession target, string groupPath)
    {
        if (string.IsNullOrWhiteSpace(groupPath))
        {
            return target.RootGroupUuid;
        }

        var match = target.Groups.FirstOrDefault(g =>
            string.Equals(g.Path, groupPath, StringComparison.OrdinalIgnoreCase));
        return match?.Uuid ?? target.RootGroupUuid;
    }

    private static KeePassEntryEdit ToEdit(KeePassEntryDetail detail) => new(
        detail.Row.EntryUuid,
        detail.Row.Title,
        detail.Row.UserName,
        detail.Password,
        detail.Row.Url,
        detail.Notes,
        detail.AuthenticatorKey,
        detail.CustomFields);

    private static IReadOnlyList<string> DiffFields(KeePassEntryDetail left, KeePassEntryDetail right)
    {
        var changed = new List<string>();
        if (!string.Equals(left.Row.Title, right.Row.Title, StringComparison.Ordinal)) changed.Add("Title");
        if (!string.Equals(left.Row.UserName, right.Row.UserName, StringComparison.Ordinal)) changed.Add("UserName");
        if (!string.Equals(left.Password, right.Password, StringComparison.Ordinal)) changed.Add("Password");
        if (!string.Equals(left.Row.Url, right.Row.Url, StringComparison.Ordinal)) changed.Add("Url");
        if (!string.Equals(left.Notes, right.Notes, StringComparison.Ordinal)) changed.Add("Notes");
        if (!string.Equals(left.AuthenticatorKey, right.AuthenticatorKey, StringComparison.Ordinal)) changed.Add("Totp");
        if (!string.Equals(HashCustomFields(left.CustomFields), HashCustomFields(right.CustomFields), StringComparison.Ordinal))
        {
            changed.Add("CustomFields");
        }

        return changed;
    }

    private static string HashCustomFields(IReadOnlyList<KeePassCustomField> fields)
    {
        var sb = new StringBuilder();
        foreach (var f in fields.OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            sb.Append(f.Name).Append('=').Append(f.Value).Append('|').Append(f.IsProtected).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }
}

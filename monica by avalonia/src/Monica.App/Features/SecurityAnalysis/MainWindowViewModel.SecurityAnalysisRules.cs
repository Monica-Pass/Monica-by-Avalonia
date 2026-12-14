using System.Security.Cryptography;
using System.Text;
using Monica.App.Services;
using Monica.Core.Models;
using Monica.Core.Services;

namespace Monica.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private static readonly string[] KnownTwoFactorDomains =
    [
        "google.com", "gmail.com", "github.com", "microsoft.com", "apple.com",
        "amazon.com", "paypal.com", "dropbox.com", "facebook.com", "instagram.com",
        "linkedin.com", "reddit.com", "slack.com", "discord.com", "x.com", "twitter.com",
        "icloud.com", "outlook.com", "twitch.tv", "steam.com"
    ];

    private SecurityAnalysisResult BuildSecurityAnalysisResult(
        IReadOnlyList<SecurityPasswordSnapshot> snapshots,
        IReadOnlyDictionary<long, CompromisedPasswordResult> compromisedResults,
        bool hasCompromisedResults,
        CancellationToken cancellationToken)
    {
        var issues = new List<SecurityIssueItem>();
        var compromisedCount = AddCompromisedPasswordIssues(
            snapshots,
            compromisedResults,
            hasCompromisedResults,
            issues,
            cancellationToken);
        var (weakCount, mediumCount) = AddWeakAndMediumPasswordIssues(snapshots, issues, cancellationToken);
        var (duplicatePasswordCount, duplicatePasswordExtras) = AddDuplicatePasswordIssues(snapshots, issues, cancellationToken);
        var duplicateWebsiteExtras = AddDuplicateWebsiteIssues(snapshots, issues, cancellationToken);
        var missingTwoFactorCount = AddMissingTwoFactorIssues(snapshots, issues, cancellationToken);
        var inactivePasskeyCount = CountInactivePasskeys(snapshots, cancellationToken);
        _ = AddStalePasswordIssues(snapshots, issues, cancellationToken);

        var score = SecurityScoreCalculator.Calculate(new SecurityScoreInput(
            TotalPasswords: snapshots.Count,
            DuplicatePasswordExtras: duplicatePasswordExtras,
            DuplicateUrlExtras: duplicateWebsiteExtras,
            WeakPasswords: weakCount,
            MediumPasswords: mediumCount,
            CompromisedPasswords: compromisedCount,
            AccountsMissing2Fa: missingTwoFactorCount,
            InactivePasskeys: inactivePasskeyCount));
        var analyzed = snapshots.Count > 0;
        var summaries = new[]
        {
            new SecuritySummaryItem(
                _localization.SecurityScore,
                analyzed ? _localization.Format("SecurityScoreFormat", score) : "-",
                analyzed
                    ? _localization.Format("SecurityAnalyzedPasswordCountFormat", snapshots.Count)
                    : _localization.Get("SecurityNotAnalyzed")),
            new SecuritySummaryItem(
                _localization.CompromisedPasswords,
                hasCompromisedResults ? compromisedCount.ToString(_localization.Culture) : "-",
                _localization.Get("CompromisedPasswordsSummary")),
            new SecuritySummaryItem(
                _localization.WeakPasswords,
                Value(analyzed, weakCount),
                _localization.Get("WeakPasswordsSummary")),
            new SecuritySummaryItem(
                _localization.DuplicatePasswords,
                Value(analyzed, duplicatePasswordCount),
                _localization.Get("DuplicatePasswordsSummary")),
            new SecuritySummaryItem(
                _localization.MissingTwoFactor,
                Value(analyzed, missingTwoFactorCount),
                _localization.Get("MissingTwoFactorSummary"))
        };
        cancellationToken.ThrowIfCancellationRequested();
        var orderedIssues = issues
            .OrderByDescending(item => item.SeverityWeight)
            .ThenBy(item => item.Title, StringComparer.Create(_localization.Culture, ignoreCase: true))
            .ToArray();
        return new SecurityAnalysisResult(summaries, orderedIssues);
    }

    private string Value(bool analyzed, int count) =>
        analyzed ? count.ToString(_localization.Culture) : "-";

    private int AddCompromisedPasswordIssues(
        IReadOnlyList<SecurityPasswordSnapshot> snapshots,
        IReadOnlyDictionary<long, CompromisedPasswordResult> compromisedResults,
        bool hasCompromisedResults,
        List<SecurityIssueItem> issues,
        CancellationToken cancellationToken)
    {
        if (!hasCompromisedResults || compromisedResults.Count == 0) return 0;
        var count = 0;
        foreach (var snapshot in snapshots.Where(item => !string.IsNullOrWhiteSpace(item.PlainPassword)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!compromisedResults.TryGetValue(snapshot.Entry.Id, out var result) ||
                !string.Equals(result.PasswordHash, HashPasswordForSecurityCache(snapshot.PlainPassword), StringComparison.Ordinal) ||
                result.ExposureCount <= 0) continue;

            count++;
            issues.Add(new SecurityIssueItem(snapshot.Entry.Title,
                _localization.Format("CompromisedPasswordIssueFormat", result.ExposureCount),
                _localization.CompromisedPasswords, _localization.Get("HighSeverity"), SecurityIssueSeverityLevel.High,
                snapshot.Entry.Id, snapshot.Entry, 40));
        }
        return count;
    }

    private (int WeakCount, int MediumCount) AddWeakAndMediumPasswordIssues(
        IReadOnlyList<SecurityPasswordSnapshot> snapshots,
        List<SecurityIssueItem> issues,
        CancellationToken cancellationToken)
    {
        var weakCount = 0;
        var mediumCount = 0;
        foreach (var snapshot in snapshots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(snapshot.PlainPassword)) continue;
            var strength = _passwordGenerator.Analyze(snapshot.PlainPassword);
            if (strength.Score == 2)
            {
                mediumCount++;
            }
            if (strength.Score > 2) continue;
            weakCount++;
            issues.Add(new SecurityIssueItem(snapshot.Entry.Title,
                _localization.Format("WeakPasswordIssueFormat", PasswordStrengthLocalization.Label(_localization, strength.Label)),
                _localization.WeakPasswords, _localization.Get("HighSeverity"), SecurityIssueSeverityLevel.High,
                snapshot.Entry.Id, snapshot.Entry, 30));
        }
        return (weakCount, mediumCount);
    }

    private (int AffectedCount, int ExtraCount) AddDuplicatePasswordIssues(
        IReadOnlyList<SecurityPasswordSnapshot> snapshots,
        List<SecurityIssueItem> issues,
        CancellationToken cancellationToken)
    {
        var affectedCount = 0;
        var extraCount = 0;
        foreach (var group in snapshots.Where(item => !string.IsNullOrWhiteSpace(item.PlainPassword))
                     .GroupBy(item => item.PlainPassword, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var groupCount = group.Count();
            extraCount += groupCount - 1;
            var titles = string.Join(", ", group.Select(item => item.Entry.Title).Distinct().Take(3));
            foreach (var snapshot in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                affectedCount++;
                issues.Add(new SecurityIssueItem(snapshot.Entry.Title,
                    _localization.Format("DuplicatePasswordIssueFormat", groupCount, titles),
                    _localization.DuplicatePasswords, _localization.Get("HighSeverity"), SecurityIssueSeverityLevel.High,
                    snapshot.Entry.Id, snapshot.Entry, 28));
            }
        }
        return (affectedCount, extraCount);
    }

    private int AddDuplicateWebsiteIssues(
        IReadOnlyList<SecurityPasswordSnapshot> snapshots,
        List<SecurityIssueItem> issues,
        CancellationToken cancellationToken)
    {
        var websites = snapshots.SelectMany(snapshot => snapshot.NormalizedWebsites.Select(website => new WebsiteSnapshot(snapshot.Entry, website)))
            .GroupBy(item => item.Website, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(item => item.Entry.Id).Distinct().Count() > 1);
        var extraCount = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in websites)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entries = group.GroupBy(item => item.Entry.Id).Select(item => item.First().Entry).ToArray();
            extraCount += Math.Max(0, entries.Length - 1);
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!seen.Add($"{entry.Id}:{group.Key}")) continue;
                issues.Add(new SecurityIssueItem(entry.Title,
                    _localization.Format("DuplicateWebsiteIssueFormat", group.Key, entries.Length),
                    _localization.DuplicateWebsites, _localization.Get("MediumSeverity"), SecurityIssueSeverityLevel.Medium,
                    entry.Id, entry, 18));
            }
        }
        return extraCount;
    }

    private static int CountInactivePasskeys(
        IReadOnlyList<SecurityPasswordSnapshot> snapshots,
        CancellationToken cancellationToken)
    {
        var count = 0;
        foreach (var snapshot in snapshots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(snapshot.Entry.PasskeyBindings) ||
                snapshot.Entry.LoginType is not PasswordLoginType.Password ||
                snapshot.NormalizedWebsites.Length == 0)
            {
                continue;
            }

            if (snapshot.NormalizedWebsites.Any(PasskeySupportCatalog.SupportsPasskeys))
            {
                count++;
            }
        }

        return count;
    }

    private int AddMissingTwoFactorIssues(
        IReadOnlyList<SecurityPasswordSnapshot> snapshots,
        List<SecurityIssueItem> issues,
        CancellationToken cancellationToken)
    {
        var count = 0;
        foreach (var snapshot in snapshots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (snapshot.Entry.HasAuthenticator || !string.IsNullOrWhiteSpace(snapshot.Entry.PasskeyBindings) ||
                snapshot.Entry.LoginType is not PasswordLoginType.Password || snapshot.NormalizedWebsites.Length == 0) continue;
            var domain = snapshot.NormalizedWebsites[0];
            if (!KnownTwoFactorDomains.Any(known => domain.Equals(known, StringComparison.OrdinalIgnoreCase) || domain.EndsWith($".{known}", StringComparison.OrdinalIgnoreCase))) continue;
            count++;
            issues.Add(new SecurityIssueItem(snapshot.Entry.Title,
                _localization.Format("MissingTwoFactorIssueFormat", domain),
                _localization.MissingTwoFactor, _localization.Get("MediumSeverity"), SecurityIssueSeverityLevel.Medium,
                snapshot.Entry.Id, snapshot.Entry, 16));
        }
        return count;
    }

    private int AddStalePasswordIssues(
        IReadOnlyList<SecurityPasswordSnapshot> snapshots,
        List<SecurityIssueItem> issues,
        CancellationToken cancellationToken)
    {
        var threshold = DateTimeOffset.UtcNow.AddDays(-365);
        var count = 0;
        foreach (var snapshot in snapshots.Where(item => item.Entry.UpdatedAt < threshold))
        {
            cancellationToken.ThrowIfCancellationRequested();
            count++;
            issues.Add(new SecurityIssueItem(snapshot.Entry.Title,
                _localization.Format("StalePasswordIssueFormat", snapshot.Entry.UpdatedAt.LocalDateTime.ToString("d", _localization.Culture)),
                _localization.StalePasswords, _localization.Get("LowSeverity"), SecurityIssueSeverityLevel.Low,
                snapshot.Entry.Id, snapshot.Entry, 8));
        }
        return count;
    }

    private static string HashPasswordForSecurityCache(string value)
    {
        var plainBytes = Encoding.UTF8.GetBytes(value);
        byte[]? hashBytes = null;
        try
        {
            hashBytes = SHA256.HashData(plainBytes);
            return Convert.ToHexString(hashBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
            if (hashBytes is not null)
            {
                CryptographicOperations.ZeroMemory(hashBytes);
            }
        }
    }

    private sealed record SecurityPasswordSnapshot(PasswordEntry Entry, string PlainPassword, string[] NormalizedWebsites);
    private sealed record CompromisedPasswordCheckInput(SecurityPasswordSnapshot[] Snapshots, string[] PlainPasswords);
    private sealed record SecurityAnalysisResult(
        IReadOnlyList<SecuritySummaryItem> Summaries,
        IReadOnlyList<SecurityIssueItem> Issues);
    private sealed record WebsiteSnapshot(PasswordEntry Entry, string Website);
    private sealed record CompromisedPasswordResult(string PasswordHash, int ExposureCount);
}

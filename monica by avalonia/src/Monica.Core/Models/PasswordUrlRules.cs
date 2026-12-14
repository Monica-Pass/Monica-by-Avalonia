using System.Text.Json;

namespace Monica.Core.Models;

/// <summary>
/// Per-URL autofill matching rules aligned with Android <c>PasswordUrlRules</c>
/// (<c>monica.autofill.url_rules</c> custom-field wire format).
/// </summary>
public static class PasswordUrlRules
{
    public const string FieldTitle = "monica.autofill.url_rules";

    public enum MatchMode
    {
        Default = 0,
        BaseDomain = 1,
        Host = 2,
        StartsWith = 3,
        Exact = 4,
        Regex = 5,
        Never = 6
    }

    public sealed record UrlRule(string Url, MatchMode Mode = MatchMode.Default);

    public static IReadOnlyList<UrlRule>? Decode(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(value);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("version", out var version) ||
                version.ValueKind != JsonValueKind.Number ||
                version.GetInt32() != 1 ||
                !root.TryGetProperty("urls", out var urls) ||
                urls.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var prop in root.EnumerateObject())
            {
                if (prop.Name is not ("version" or "urls" or "native"))
                {
                    return null;
                }
            }

            var isNative = root.TryGetProperty("native", out var nativeProp) && nativeProp.ValueKind == JsonValueKind.True;
            var result = new List<UrlRule>();
            foreach (var row in urls.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object ||
                    !row.TryGetProperty("url", out var urlProp) || urlProp.ValueKind != JsonValueKind.String ||
                    !row.TryGetProperty("mode", out var modeProp) || modeProp.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                if (!TryParseMode(modeProp.GetString(), out var mode))
                {
                    return null;
                }

                result.Add(new UrlRule(urlProp.GetString() ?? "", mode));
            }

            return result.Count > 0 || isNative ? result : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string Encode(IReadOnlyList<UrlRule> rules, bool isNative = false)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            if (isNative)
            {
                writer.WriteBoolean("native", true);
            }

            writer.WriteStartArray("urls");
            foreach (var rule in rules)
            {
                writer.WriteStartObject();
                writer.WriteString("url", rule.Url);
                writer.WriteString("mode", FormatMode(rule.Mode));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    public static IReadOnlyList<UrlRule>? ReadFromCustomFields(IReadOnlyList<CustomField> fields)
    {
        var rawValues = fields
            .Where(f => string.Equals(f.Title, FieldTitle, StringComparison.Ordinal))
            .Select(f => f.Value)
            .ToArray();
        if (rawValues.Length == 0)
        {
            return null;
        }

        var first = Decode(rawValues[0]);
        if (first is null)
        {
            return null;
        }

        for (var i = 1; i < rawValues.Length; i++)
        {
            var next = Decode(rawValues[i]);
            if (next is null || !first.SequenceEqual(next))
            {
                return null;
            }
        }

        return first;
    }

    public static IReadOnlyList<string> SplitWebsites(string? website)
    {
        if (string.IsNullOrWhiteSpace(website))
        {
            return [];
        }

        var lines = website
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length > 1)
        {
            return lines.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        return website
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static MatchMode FromBitwardenMatch(int? match) => match switch
    {
        0 => MatchMode.BaseDomain,
        1 => MatchMode.Host,
        2 => MatchMode.StartsWith,
        3 => MatchMode.Exact,
        4 => MatchMode.Regex,
        5 => MatchMode.Never,
        _ => MatchMode.Default
    };

    public static int? ToBitwardenMatch(MatchMode mode) => mode switch
    {
        MatchMode.BaseDomain => 0,
        MatchMode.Host => 1,
        MatchMode.StartsWith => 2,
        MatchMode.Exact => 3,
        MatchMode.Regex => 4,
        MatchMode.Never => 5,
        _ => null
    };

    private static bool TryParseMode(string? text, out MatchMode mode)
    {
        switch (text)
        {
            case "DEFAULT": mode = MatchMode.Default; return true;
            case "BASE_DOMAIN": mode = MatchMode.BaseDomain; return true;
            case "HOST": mode = MatchMode.Host; return true;
            case "STARTS_WITH": mode = MatchMode.StartsWith; return true;
            case "EXACT": mode = MatchMode.Exact; return true;
            case "REGEX": mode = MatchMode.Regex; return true;
            case "NEVER": mode = MatchMode.Never; return true;
            default: mode = MatchMode.Default; return false;
        }
    }

    private static string FormatMode(MatchMode mode) => mode switch
    {
        MatchMode.BaseDomain => "BASE_DOMAIN",
        MatchMode.Host => "HOST",
        MatchMode.StartsWith => "STARTS_WITH",
        MatchMode.Exact => "EXACT",
        MatchMode.Regex => "REGEX",
        MatchMode.Never => "NEVER",
        _ => "DEFAULT"
    };
}

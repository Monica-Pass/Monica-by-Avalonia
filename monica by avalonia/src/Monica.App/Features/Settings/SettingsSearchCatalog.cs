namespace Monica.App.Features.Settings;

public sealed record SettingsSearchItem(
    string SectionId,
    string TitleKey,
    string[] Keywords);

/// <summary>
/// Bilingual search index across desktop Settings sections for instant navigation and filtering
/// (Android Settings Search parity).
/// </summary>
public static class SettingsSearchCatalog
{
    public static IReadOnlyList<SettingsSearchItem> Items { get; } =
    [
        new("appearance", "SettingsTheme", ["theme", "dark", "light", "amoled", "accent", "scale", "font", "主题", "深色", "纯黑", "缩放", "强调色"]),
        new("language", "SettingsLanguage", ["language", "locale", "english", "chinese", "语言", "中文", "英文"]),
        new("security", "SettingsSecurity", ["lock", "timeout", "biometric", "hello", "capture", "screenshot", "clipboard", "password", "安全", "自动锁定", "防截屏", "剪贴板", "生物识别"]),
        new("sync", "SettingsSync", ["webdav", "bitwarden", "onedrive", "gdrive", "google", "lan", "mdbx", "keepass", "kdbx", "backup", "同步", "备份", "局域网"]),
        new("import-export", "SettingsImportExport", ["import", "export", "csv", "json", "zip", "cxf", "bitwarden", "keepass", "导入", "导出", "加密备份"]),
        new("about", "SettingsAbout", ["about", "version", "license", "oss", "update", "github", "关于", "版本", "开源协议", "检查更新"])
    ];

    public static IReadOnlyList<SettingsSearchItem> Search(string? query)
    {
        var trimmed = (query ?? "").Trim();
        if (trimmed.Length == 0)
        {
            return Items;
        }

        var tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return Items
            .Where(item => tokens.All(token =>
                item.SectionId.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                item.TitleKey.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                item.Keywords.Any(keyword => keyword.Contains(token, StringComparison.OrdinalIgnoreCase))))
            .ToArray();
    }
}

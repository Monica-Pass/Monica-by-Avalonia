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
        new("General", "General", ["general", "theme", "dark", "light", "amoled", "accent", "material", "glass", "blur", "language", "locale", "startup", "常规", "主题", "深色", "纯黑", "材质", "模糊", "玻璃", "强调色", "语言", "中文", "英文", "启动"]),
        new("Security", "Security", ["security", "lock", "timeout", "biometric", "hello", "capture", "screenshot", "clipboard", "password", "安全", "自动锁定", "防截屏", "剪贴板", "主密码", "生物识别"]),
        new("SecurityRecovery", "SecurityRecovery", ["recovery", "question", "emergency", "kit", "reset", "恢复", "密保", "应急包", "重置"]),
        new("Data", "DataManagement", ["data", "import", "export", "csv", "json", "zip", "cxf", "bitwarden", "keepass", "kdbx", "backup", "recycle", "数据", "导入", "导出", "备份", "回收站"]),
        new("Desktop", "Desktop", ["desktop", "tray", "hotkey", "shortcut", "quick", "search", "autotype", "compact", "icon", "桌面", "托盘", "快捷键", "自动输入", "紧凑", "图标"]),
        new("Integrations", "PlatformIntegrations", ["integration", "browser", "extension", "pairing", "bridge", "webdav", "onedrive", "gdrive", "sync", "集成", "浏览器", "配对", "同步"]),
        new("About", "About", ["about", "version", "license", "oss", "update", "github", "关于", "版本", "开源协议", "检查更新"]),
        new("Danger", "DangerZone", ["danger", "clear", "wipe", "delete", "reset", "危险", "清空", "删除"])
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

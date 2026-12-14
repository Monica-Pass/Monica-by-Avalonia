using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using FluentAvalonia.Styling;

namespace Monica.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private static void ApplyTheme(string theme, string? accentPreset = null)
    {
        if (Application.Current is null)
        {
            return;
        }

        var normalizedTheme = NormalizeThemeValue(theme);
        var themeVariant = normalizedTheme switch
        {
            "light" => ThemeVariant.Light,
            "dark" or "amoled" => ThemeVariant.Dark,
            "high-contrast" => FluentAvaloniaTheme.HighContrastTheme,
            _ => ThemeVariant.Default
        };
        Application.Current.RequestedThemeVariant = themeVariant;
        if (Application.Current.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } mainWindow })
        {
            mainWindow.RequestedThemeVariant = themeVariant;
        }

        if (normalizedTheme == "amoled")
        {
            Application.Current.Resources["SolidBackgroundFillColorBase"] = Color.Parse("#000000");
            Application.Current.Resources["SolidBackgroundFillColorBaseBrush"] = new SolidColorBrush(Color.Parse("#000000"));
        }
        else
        {
            Application.Current.Resources.Remove("SolidBackgroundFillColorBase");
            Application.Current.Resources.Remove("SolidBackgroundFillColorBaseBrush");
        }

        ApplyAccentPreset(accentPreset);
    }

    private static void ApplyAccentPreset(string? accentPreset)
    {
        if (Application.Current is null)
        {
            return;
        }

        var faTheme = Application.Current.Styles.OfType<FluentAvaloniaTheme>().FirstOrDefault();
        if (faTheme is null)
        {
            return;
        }

        faTheme.CustomAccentColor = ResolveAccentColor(accentPreset);
    }

    internal static Color? ResolveAccentColor(string? accentPreset) =>
        (accentPreset ?? "default").Trim().ToLowerInvariant() switch
        {
            "ocean" => Color.Parse("#0284C7"),
            "sunset" => Color.Parse("#EA580C"),
            "forest" => Color.Parse("#15803D"),
            "purple" => Color.Parse("#7C3AED"),
            "catppuccin-latte" => Color.Parse("#1E66F5"),
            "catppuccin-mocha" => Color.Parse("#CBA6F7"),
            _ => null
        };

    private static string NormalizeThemeValue(string theme) =>
        theme.Trim().ToLowerInvariant() switch
        {
            "highcontrast" or "high-contrast" or "contrast" => "high-contrast",
            "amoled" or "oled" or "true-black" => "amoled",
            "light" => "light",
            "dark" => "dark",
            _ => "system"
        };
}

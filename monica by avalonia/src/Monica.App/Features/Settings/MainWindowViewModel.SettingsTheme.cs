using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using FluentAvalonia.Styling;

namespace Monica.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private static void ApplyTheme(string theme, string? accentPreset = null, bool enableMaterialEffects = true)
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

        var resources = Application.Current.Resources;
        if (normalizedTheme == "amoled")
        {
            resources["WindowBaseBackgroundBrush"] = new SolidColorBrush(Color.Parse("#000000"));
            resources["SolidBackgroundFillColorBase"] = Color.Parse("#000000");
            resources["SolidBackgroundFillColorBaseBrush"] = new SolidColorBrush(Color.Parse("#000000"));
            resources["LayerFillColorDefaultBrush"] = new SolidColorBrush(Color.Parse("#050505"));
            resources["LayerFillColorSubtleBrush"] = new SolidColorBrush(Color.Parse("#000000"));
            resources["CardBackgroundFillColorDefaultBrush"] = new SolidColorBrush(Color.Parse("#0E0E0E"));
            resources["CardBackgroundBrush"] = new SolidColorBrush(Color.Parse("#0E0E0E"));
            resources["MonicaGlassSubtleBrush"] = new SolidColorBrush(Color.Parse("#0A0A0A"));
            resources["MonicaGlassSurfaceBrush"] = new SolidColorBrush(Color.Parse("#101010"));
            resources["MonicaGlassElevatedBrush"] = new SolidColorBrush(Color.Parse("#141414"));
            resources["MonicaGlassBorderBrush"] = new SolidColorBrush(Color.Parse("#2A2A2A"));
        }
        else
        {
            resources.Remove("WindowBaseBackgroundBrush");
            resources.Remove("SolidBackgroundFillColorBase");
            resources.Remove("SolidBackgroundFillColorBaseBrush");
            resources.Remove("LayerFillColorDefaultBrush");
            resources.Remove("LayerFillColorSubtleBrush");
            resources.Remove("CardBackgroundFillColorDefaultBrush");
            resources.Remove("CardBackgroundBrush");
            resources.Remove("MonicaGlassSubtleBrush");
            resources.Remove("MonicaGlassSurfaceBrush");
            resources.Remove("MonicaGlassElevatedBrush");
            resources.Remove("MonicaGlassBorderBrush");
        }

        var useBackdropBlur = enableMaterialEffects && normalizedTheme is not ("high-contrast" or "amoled");
        if (useBackdropBlur)
        {
            resources["MonicaMaterialBackdropSubtle"] = new BlurEffect { Radius = 18 };
            resources["MonicaMaterialBackdropCard"] = new BlurEffect { Radius = 28 };
            resources["MonicaMaterialBackdropOverlay"] = new BlurEffect { Radius = 36 };
        }
        else
        {
            resources["MonicaMaterialBackdropSubtle"] = null;
            resources["MonicaMaterialBackdropCard"] = null;
            resources["MonicaMaterialBackdropOverlay"] = null;
        }

        ApplyAccentPreset(accentPreset);
    }

    private static void ApplyAccentPreset(string? accentPreset)
    {
        if (Application.Current is null)
        {
            return;
        }

        var accent = ResolveAccentColor(accentPreset);
        var faTheme = Application.Current.Styles.OfType<FluentAvaloniaTheme>().FirstOrDefault();
        if (faTheme is not null)
        {
            faTheme.CustomAccentColor = accent;
        }

        var resources = Application.Current.Resources;
        if (faTheme is null && accent is { } color)
        {
            resources["AccentFillColorDefaultBrush"] = new SolidColorBrush(color);
            resources["AccentFillColorSecondaryBrush"] = new SolidColorBrush(
                Color.FromArgb(220, color.R, color.G, color.B));
        }
        else
        {
            resources.Remove("AccentFillColorDefaultBrush");
            resources.Remove("AccentFillColorSecondaryBrush");
        }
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

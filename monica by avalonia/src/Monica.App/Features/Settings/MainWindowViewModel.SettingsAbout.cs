namespace Monica.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private string? _cachedOpenSourceLicensesText;

    public string OpenSourceLicensesTitle => _localization.Get("OpenSourceLicenses");
    public string OpenSourceLicensesDescription => _localization.Get("OpenSourceLicensesDescription");
    public string WindowCaptureProtectionOffWarningText => _localization.Get("WindowCaptureProtectionOffWarning");

    public string OpenSourceLicensesText => _cachedOpenSourceLicensesText ??= LoadOpenSourceLicensesText();

    private string LoadOpenSourceLicensesText()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.md");
        if (!File.Exists(path))
        {
            return _localization.Get("OpenSourceLicensesUnavailable");
        }

        try
        {
            return File.ReadAllText(path).Trim();
        }
        catch (IOException)
        {
            return _localization.Get("OpenSourceLicensesUnavailable");
        }
    }
}

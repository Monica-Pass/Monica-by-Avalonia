using static Monica.App.ViewModels.SettingsChoices;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using Monica.Core.Models;
using Monica.Core.Services;

namespace Monica.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private void RefreshChoiceLabels()
    {
        ReplaceOptions(LanguageOptions,
            new("system", _localization.GetLanguageName("system")),
            new("en-US", _localization.GetLanguageName("en-US")),
            new("zh-CN", _localization.GetLanguageName("zh-CN")));

        ReplaceOptions(ThemeOptions,
            new("system", _localization.Get("SystemDefault")),
            new("light", _localization.Get("Light")),
            new("dark", _localization.Get("Dark")),
            new("amoled", _localization.Get("AmoledDark")),
            new("high-contrast", _localization.Get("HighContrast")));

        ReplaceOptions(AccentPresetOptions,
            new("default", _localization.Get("AccentPresetDefault")),
            new("ocean", _localization.Get("AccentPresetOcean")),
            new("sunset", _localization.Get("AccentPresetSunset")),
            new("forest", _localization.Get("AccentPresetForest")),
            new("purple", _localization.Get("AccentPresetPurple")),
            new("catppuccin-latte", _localization.Get("AccentPresetCatppuccinLatte")),
            new("catppuccin-mocha", _localization.Get("AccentPresetCatppuccinMocha")));

        ReplaceOptions(StartupSectionOptions,
            new("Passwords", _localization.Passwords),
            new("Notes", _localization.SecureNotes),
            new("Totp", _localization.Totp),
            new("Passkeys", _localization.Passkeys),
            new("Cards", _localization.Cards),
            new("Generator", _localization.Generator),
            new("Archive", _localization.Archive),
            new("RecycleBin", _localization.RecycleBin),
            new("SecurityAnalysis", _localization.SecurityAnalysis),
            new("Mdbx", _localization.Get("MdbxVaults")),
            new("DatabaseManagement", _localization.DatabaseManagement),
            new("Sync", _localization.SyncAndBackup),
            new("Settings", _localization.Settings));

        ReplaceOptions(AutoLockMinuteOptions,
            new(1, _localization.Format("MinuteFormat", 1)),
            new(5, _localization.Format("MinuteFormat", 5)),
            new(15, _localization.Format("MinuteFormat", 15)),
            new(30, _localization.Format("MinuteFormat", 30)),
            new(60, _localization.Format("MinuteFormat", 60)));

        ReplaceOptions(ClipboardSecondOptions,
            new(10, _localization.Format("SecondFormat", 10)),
            new(30, _localization.Format("SecondFormat", 30)),
            new(60, _localization.Format("SecondFormat", 60)),
            new(120, _localization.Format("SecondFormat", 120)));

        ReplaceOptions(ConflictStrategyOptions,
            new("ask", _localization.Get("AskEveryTime")),
            new("local-wins", _localization.Get("LocalWins")),
            new("remote-wins", _localization.Get("RemoteWins")));

        ReplaceOptions(PasswordSortOptions,
            new("updated-desc", _localization.Get("SortUpdated")),
            new("title-asc", _localization.Get("SortTitle")),
            new("website-asc", _localization.Get("SortWebsite")),
            new("username-asc", _localization.Get("SortUsername")),
            new("created-desc", _localization.Get("SortCreated")),
            new("favorites-first", _localization.Get("SortFavorites")));

        Generator.RefreshLocalization();
        Passkeys.RefreshLocalization();

        ReplaceOptions(
            SecurityQuestionOptions,
            _securityQuestionService.PredefinedQuestions
                .Select(question => new SettingsChoice(question.Id, LocalizeSecurityQuestion(question.Id, question.Text)))
                .ToArray());
    }

    // Predefined questions are stored by id with their English text, as Android stores them; the UI
    // shows them in its own language. A custom question is shown exactly as the user wrote it.
    private string LocalizeSecurityQuestion(int questionId, string storedText)
    {
        if (questionId == SecurityQuestionService.CustomQuestionId && !string.IsNullOrWhiteSpace(storedText))
        {
            return storedText;
        }

        var key = $"SecurityQuestionPreset.{questionId}";
        var localized = _localization.Get(key);
        return string.Equals(localized, key, StringComparison.Ordinal) ? storedText : localized;
    }

    private void RaiseAboutText()
    {
        OnPropertyChanged(nameof(AboutTitle));
        OnPropertyChanged(nameof(AboutDescription));
        OnPropertyChanged(nameof(AppVersionLabel));
        OnPropertyChanged(nameof(GitHubRepositoryLabel));
        OnPropertyChanged(nameof(OpenRepositoryText));
        OnPropertyChanged(nameof(RepositoryUrlText));
        OnPropertyChanged(nameof(AppVersionText));
        OnPropertyChanged(nameof(OpenSourceLicensesTitle));
        OnPropertyChanged(nameof(OpenSourceLicensesDescription));
        OnPropertyChanged(nameof(WindowCaptureProtectionOffWarningText));
    }

    private void RaiseDangerZoneText()
    {
        OnPropertyChanged(nameof(DangerZoneTitle));
        OnPropertyChanged(nameof(DangerZoneDescription));
        OnPropertyChanged(nameof(ClearVaultDataTitle));
        OnPropertyChanged(nameof(ClearVaultDataDescription));
        OnPropertyChanged(nameof(ClearPasswordsOnlyText));
        OnPropertyChanged(nameof(ClearSecureItemsOnlyText));
        OnPropertyChanged(nameof(ClearAllVaultDataText));
        OnPropertyChanged(nameof(ClearVaultConfirmationInstructionText));
    }

    private void RaiseMasterPasswordMaintenanceText()
    {
        OnPropertyChanged(nameof(ChangeMasterPasswordTitle));
        OnPropertyChanged(nameof(ChangeMasterPasswordDescription));
        OnPropertyChanged(nameof(CurrentMasterPasswordText));
        OnPropertyChanged(nameof(NewMasterPasswordText));
        OnPropertyChanged(nameof(ConfirmNewMasterPasswordText));
        OnPropertyChanged(nameof(ChangeMasterPasswordActionText));
    }

    private void RaiseSecurityRecoveryText()
    {
        OnPropertyChanged(nameof(SecurityRecoveryTitle));
        OnPropertyChanged(nameof(SecurityRecoveryDescription));
        OnPropertyChanged(nameof(SecurityRecoveryStatusText));
        OnPropertyChanged(nameof(SecurityRecoveryEnabledText));
        OnPropertyChanged(nameof(SecurityQuestion1Text));
        OnPropertyChanged(nameof(SecurityQuestion2Text));
        OnPropertyChanged(nameof(SecurityQuestionAnswerText));
        OnPropertyChanged(nameof(CustomSecurityQuestionText));
        OnPropertyChanged(nameof(SaveSecurityQuestionsText));
        OnPropertyChanged(nameof(ResetMasterPasswordTitle));
        OnPropertyChanged(nameof(ResetMasterPasswordDescription));
        OnPropertyChanged(nameof(ResetMasterPasswordActionText));
        OnPropertyChanged(nameof(SecurityRecoveryQuestion1PromptText));
        OnPropertyChanged(nameof(SecurityRecoveryQuestion2PromptText));
        OnPropertyChanged(nameof(CanResetMasterPasswordWithSecurityQuestions));
        OnPropertyChanged(nameof(CanRunResetMasterPassword));
        OnPropertyChanged(nameof(EmergencyKitTitle));
        OnPropertyChanged(nameof(EmergencyKitDescription));
        OnPropertyChanged(nameof(EmergencyKitStatusText));
        OnPropertyChanged(nameof(EmergencyKitPassphraseText));
        OnPropertyChanged(nameof(EmergencyKitPassphraseConfirmText));
        OnPropertyChanged(nameof(EmergencyKitCreateActionText));
        OnPropertyChanged(nameof(EmergencyKitRestoreActionText));
        OnPropertyChanged(nameof(EmergencyKitRestoreDescription));
    }

    private string LocalizeVaultClearScope(VaultClearScope scope) => scope switch
    {
        VaultClearScope.Passwords => _localization.Get("ClearPasswordsOnly"),
        VaultClearScope.SecureItems => _localization.Get("ClearSecureItemsOnly"),
        _ => _localization.Get("ClearAllVaultData")
    };

    private string GetSecurityQuestionText(int questionId, string customText) =>
        questionId == SecurityQuestionService.CustomQuestionId
            ? customText.Trim()
            : _securityQuestionService.GetQuestion(questionId).Text;

    private static string GetAppVersionText()
    {
        var assembly = typeof(MainWindowViewModel).Assembly;
        var informationalVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        var version = string.IsNullOrWhiteSpace(informationalVersion)
            ? assembly.GetName().Version?.ToString()
            : informationalVersion;

        if (string.IsNullOrWhiteSpace(version))
        {
            return "V0.0.0";
        }

        var metadataIndex = version.IndexOf('+', StringComparison.Ordinal);
        if (metadataIndex >= 0)
        {
            version = version[..metadataIndex];
        }

        return version.StartsWith('V') || version.StartsWith('v')
            ? version
            : $"V{version}";
    }
}

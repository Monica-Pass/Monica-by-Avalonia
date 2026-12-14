namespace Monica.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    partial void OnSelectedSettingsPageChanged(string value)
    {
        if (!IsWorkspacePageSelected(value, "Security"))
        {
            CurrentMasterPassword = "";
            NewMasterPassword = "";
            ConfirmNewMasterPassword = "";
        }

        if (!IsWorkspacePageSelected(value, "SecurityRecovery"))
        {
            SecurityQuestion1Answer = "";
            SecurityQuestion2Answer = "";
            SecurityRecoveryAnswer1 = "";
            SecurityRecoveryAnswer2 = "";
            RecoveryNewMasterPassword = "";
            RecoveryConfirmNewMasterPassword = "";
            EmergencyKitPassphrase = "";
            EmergencyKitPassphraseConfirm = "";
            EmergencyKitRestorePassphrase = "";
        }

        if (!IsWorkspacePageSelected(value, "Danger"))
        {
            DangerZoneConfirmationText = "";
        }
    }

    private void ClearTransientSettingsSecurityInputs()
    {
        CurrentMasterPassword = "";
        NewMasterPassword = "";
        ConfirmNewMasterPassword = "";
        SecurityQuestion1Answer = "";
        SecurityQuestion2Answer = "";
        SecurityRecoveryAnswer1 = "";
        SecurityRecoveryAnswer2 = "";
        RecoveryNewMasterPassword = "";
        RecoveryConfirmNewMasterPassword = "";
        EmergencyKitPassphrase = "";
        EmergencyKitPassphraseConfirm = "";
        EmergencyKitRestorePassphrase = "";
        DangerZoneConfirmationText = "";
    }

    partial void OnSettingsLanguageChanged(string value)
    {
        if (_isApplyingSettings || string.IsNullOrEmpty(value))
        {
            return;
        }

        _localization.SetLanguage(value);
        _settingsService.Current.Language = value;
        QueueSaveSettings();
    }

    partial void OnSettingsThemeChanged(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        ApplyTheme(value, SettingsAccentPreset, SettingsEnableMaterialEffects);
        UpdateSettings(settings => settings.Theme = value);
    }

    partial void OnSettingsAccentPresetChanged(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        ApplyTheme(SettingsTheme, value, SettingsEnableMaterialEffects);
        UpdateSettings(settings => settings.AccentPreset = value);
    }

    partial void OnSettingsEnableMaterialEffectsChanged(bool value)
    {
        ApplyTheme(SettingsTheme, SettingsAccentPreset, value);
        UpdateSettings(settings => settings.EnableMaterialEffects = value);
    }

    partial void OnStartupSectionChanged(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        UpdateSettings(settings => settings.StartupSection = value);
    }

    partial void OnAutoLockEnabledChanged(bool value)
    {
        UpdateSettings(settings => settings.AutoLockEnabled = value);
        NotifyAutoLockScheduleChanged();
    }

    partial void OnAutoLockMinutesChanged(int value)
    {
        UpdateSettings(settings => settings.AutoLockMinutes = value);
        NotifyAutoLockScheduleChanged();
    }
    partial void OnClearClipboardEnabledChanged(bool value)
    {
        ApplyClipboardPolicy();
        UpdateSettings(settings => settings.ClearClipboardEnabled = value);
    }

    partial void OnClipboardClearSecondsChanged(int value)
    {
        ApplyClipboardPolicy();
        UpdateSettings(settings => settings.ClipboardClearSeconds = value);
    }
    partial void OnRequirePasswordBeforeExportChanged(bool value) => UpdateSettings(settings => settings.RequirePasswordBeforeExport = value);

    partial void OnWindowCaptureProtectionEnabledChanged(bool value)
    {
        _windowPrivacyService.SetCaptureProtection(value);
        UpdateSettings(settings => settings.WindowCaptureProtectionEnabled = value);
    }

    partial void OnRecycleBinRetentionDaysChanged(int value)
    {
        UpdateSettings(settings => settings.RecycleBinRetentionDays = value);
        RefreshRecycleBinCountState();
        OnPropertyChanged(nameof(RecycleBinRetentionText));
    }

    partial void OnSecurityRecoveryEnabledChanged(bool value)
    {
        UpdateSettings(settings => settings.SecurityRecovery.IsEnabled = value);
        OnPropertyChanged(nameof(SecurityRecoveryStatusText));
        OnPropertyChanged(nameof(CanResetMasterPasswordWithSecurityQuestions));
        OnPropertyChanged(nameof(CanRunResetMasterPassword));
    }

    partial void OnIsChangingMasterPasswordChanged(bool value) => RaiseSecurityMaintenanceState();
    partial void OnIsResettingMasterPasswordChanged(bool value) => RaiseSecurityMaintenanceState();
    partial void OnIsSavingSecurityQuestionsChanged(bool value) => RaiseSecurityMaintenanceState();
    partial void OnIsClearingVaultDataChanged(bool value) => RaiseSecurityMaintenanceState();

    partial void OnSecurityQuestion1IdChanged(int value)
    {
        if (!IsSecurityQuestion1Custom)
        {
            SecurityQuestion1CustomText = "";
        }

        OnPropertyChanged(nameof(IsSecurityQuestion1Custom));
    }

    partial void OnSecurityQuestion2IdChanged(int value)
    {
        if (!IsSecurityQuestion2Custom)
        {
            SecurityQuestion2CustomText = "";
        }

        OnPropertyChanged(nameof(IsSecurityQuestion2Custom));
    }
}

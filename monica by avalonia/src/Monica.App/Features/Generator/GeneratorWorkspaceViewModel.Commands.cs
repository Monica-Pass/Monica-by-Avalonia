using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Monica.App.Services;

namespace Monica.App.ViewModels;

public sealed partial class GeneratorWorkspaceViewModel
{
    [RelayCommand(CanExecute = nameof(CanGeneratePassword))]
    private void GeneratePassword()
    {
        RegeneratePassword(addToHistory: true);
        _showNotice("GeneratedPassword");
    }

    [RelayCommand]
    private void ResetGenerator()
    {
        if (GeneratorTemplate == GeneratorTemplateBalanced)
        {
            ApplyGeneratorTemplate(GeneratorTemplateBalanced);
        }
        else
        {
            GeneratorTemplate = GeneratorTemplateBalanced;
        }
    }

    [RelayCommand(CanExecute = nameof(HasGeneratedPasswordHistory))]
    private void ClearGeneratedPasswordHistory()
    {
        ClearGeneratedPasswordHistorySecrets();
        _showNotice("GeneratedPasswordHistoryCleared");
    }

    [RelayCommand]
    private void SelectGeneratorHistoryFilter(string? filter)
    {
        SelectedGeneratorHistoryFilter = string.IsNullOrWhiteSpace(filter) ? "All" : filter;
    }

    [RelayCommand]
    private void UseGeneratedPasswordHistoryItem(GeneratorHistoryItem? item)
    {
        if (item is null || string.IsNullOrEmpty(item.Value))
        {
            return;
        }

        item.UpdateStatus(GeneratorHistoryStatus.Used, FormatHistoryStatus(GeneratorHistoryStatus.Used));
        GeneratedPassword = item.Value;
        RebuildFilteredGeneratorHistory();
        _showNotice("GeneratedPasswordRestoredFromHistory");
    }

    [RelayCommand]
    private async Task CopyGeneratedPasswordHistoryItemAsync(GeneratorHistoryItem? item)
    {
        if (item is null || string.IsNullOrEmpty(item.Value))
        {
            return;
        }

        await _clipboardService.SetSensitiveTextAsync(item.Value);
        item.UpdateStatus(GeneratorHistoryStatus.Copied, FormatHistoryStatus(GeneratorHistoryStatus.Copied));
        RebuildFilteredGeneratorHistory();
        _showNotice("CopiedGeneratedPassword");
    }

    [RelayCommand(CanExecute = nameof(CanCopyGeneratedPassword))]
    private async Task CopyGeneratedPasswordAsync()
    {
        await _clipboardService.SetSensitiveTextAsync(GeneratedPassword);
        MarkHistoryStatus(GeneratedPassword, GeneratorHistoryStatus.Copied);
        _showNotice("CopiedGeneratedPassword");
    }

    public void EnsureGeneratedPassword()
    {
        if (string.IsNullOrEmpty(GeneratedPassword) && CanGeneratePassword)
        {
            RegeneratePassword(addToHistory: false);
        }
    }

    private void RefreshGeneratedPasswordFromOptions()
    {
        if (!string.IsNullOrEmpty(GeneratedPassword))
        {
            RegeneratePassword(addToHistory: false);
        }
    }

    private void RegeneratePassword(bool addToHistory)
    {
        GeneratedPassword = CreateGeneratedPasswordValue();
        if (addToHistory)
        {
            AddGeneratedPasswordHistory(GeneratedPassword, GeneratorHistoryStatus.Generated);
        }
    }

    private void MarkHistoryStatus(string value, GeneratorHistoryStatus status)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var existing = GeneratedPasswordHistory.FirstOrDefault(item => item.Value == value);
        if (existing is not null)
        {
            existing.UpdateStatus(status, FormatHistoryStatus(status));
            EnforceHistoryRetentionLimits();
            RebuildFilteredGeneratorHistory();
            return;
        }

        AddGeneratedPasswordHistory(value, status);
    }

    private void AddGeneratedPasswordHistory(string value, GeneratorHistoryStatus status)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var existing = GeneratedPasswordHistory.FirstOrDefault(item => item.Value == value);
        if (existing is not null)
        {
            var mergedStatus = status > existing.Status ? status : existing.Status;
            GeneratedPasswordHistory.Remove(existing);
            existing.ClearSensitiveState();
            status = mergedStatus;
        }

        var strength = _passwordGenerator.Analyze(value);
        GeneratedPasswordHistory.Insert(0, new GeneratorHistoryItem(
            value,
            SelectedGeneratorModeLabel,
            PasswordStrengthLocalization.Label(_localization, strength.Label),
            DateTimeOffset.Now.ToString("HH:mm", CultureInfo.CurrentCulture),
            status,
            FormatHistoryStatus(status)));

        EnforceHistoryRetentionLimits();
        RaiseGeneratedPasswordHistoryState();
    }

    private void EnforceHistoryRetentionLimits()
    {
        var unused = GeneratedPasswordHistory.Where(item => !item.IsRetained).ToList();
        for (var i = unused.Count - 1; i >= MaxGeneratorHistoryItems; i--)
        {
            var removed = unused[i];
            GeneratedPasswordHistory.Remove(removed);
            removed.ClearSensitiveState();
        }

        var retained = GeneratedPasswordHistory.Where(item => item.IsRetained).ToList();
        for (var i = retained.Count - 1; i >= MaxRetainedGeneratorHistoryItems; i--)
        {
            var removed = retained[i];
            GeneratedPasswordHistory.Remove(removed);
            removed.ClearSensitiveState();
        }
    }

    private void RebuildFilteredGeneratorHistory()
    {
        FilteredGeneratedPasswordHistory.Clear();
        foreach (var item in GeneratedPasswordHistory)
        {
            var matches = SelectedGeneratorHistoryFilter switch
            {
                "Generated" => item.Status == GeneratorHistoryStatus.Generated,
                "Copied" => item.Status == GeneratorHistoryStatus.Copied,
                "Used" => item.Status == GeneratorHistoryStatus.Used,
                _ => true
            };
            if (matches)
            {
                FilteredGeneratedPasswordHistory.Add(item);
            }
        }
    }

    private string FormatHistoryStatus(GeneratorHistoryStatus status) => status switch
    {
        GeneratorHistoryStatus.Copied => _localization.Get("GeneratorHistoryStatusCopied"),
        GeneratorHistoryStatus.Used => _localization.Get("GeneratorHistoryStatusUsed"),
        _ => _localization.Get("GeneratorHistoryStatusGenerated")
    };

    private void RaiseGeneratedPasswordHistoryState()
    {
        RebuildFilteredGeneratorHistory();
        OnPropertyChanged(nameof(HasGeneratedPasswordHistory));
        ClearGeneratedPasswordHistoryCommand.NotifyCanExecuteChanged();
    }

    private void ClearGeneratedPasswordHistorySecrets()
    {
        foreach (var item in GeneratedPasswordHistory)
        {
            item.ClearSensitiveState();
        }

        GeneratedPasswordHistory.Clear();
        FilteredGeneratedPasswordHistory.Clear();
        RaiseGeneratedPasswordHistoryState();
    }
}

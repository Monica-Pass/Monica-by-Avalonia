using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Monica.App.ViewModels;

public enum GeneratorHistoryStatus
{
    Generated,
    Copied,
    Used
}

public sealed partial class GeneratorHistoryItem : ObservableObject
{
    private const string MaskedDisplayValue = "••••••••••";

    public GeneratorHistoryItem(
        string value,
        string modeLabel,
        string strengthText,
        string createdAtText,
        GeneratorHistoryStatus status = GeneratorHistoryStatus.Generated,
        string statusLabel = "")
    {
        Value = value;
        ModeLabel = modeLabel;
        StrengthText = strengthText;
        CreatedAtText = createdAtText;
        _status = status;
        _statusLabel = statusLabel;
    }

    public string Value { get; private set; }
    public string ModeLabel { get; }
    public string StrengthText { get; }
    public string CreatedAtText { get; }
    public string DisplayValue => string.IsNullOrEmpty(Value)
        ? ""
        : IsRevealed ? Value : MaskedDisplayValue;

    public bool IsRetained => Status is GeneratorHistoryStatus.Copied or GeneratorHistoryStatus.Used;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRetained))]
    private GeneratorHistoryStatus _status;

    [ObservableProperty]
    private string _statusLabel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayValue))]
    private bool _isRevealed;

    public void UpdateStatus(GeneratorHistoryStatus status, string statusLabel)
    {
        if (status >= Status)
        {
            Status = status;
            StatusLabel = statusLabel;
        }
    }

    [RelayCommand]
    private void ToggleVisibility()
    {
        if (!string.IsNullOrEmpty(Value))
        {
            IsRevealed = !IsRevealed;
        }
    }

    public void ClearSensitiveState()
    {
        Value = "";
        IsRevealed = false;
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(DisplayValue));
    }
}

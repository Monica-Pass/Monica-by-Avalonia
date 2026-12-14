namespace Monica.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private void RaiseAllCountState()
    {
        RaisePasswordCountState();
        RaiseNoteCountState();
        RaiseTotpCountState();
        RaiseWalletCountState();
        RaiseSecurityCountState();
        RaiseVaultSourceCountState();
    }

    private void RaisePasswordCountState()
    {
        RefreshArchiveCountState();
        RefreshRecycleBinCountState();
        OnPropertyChanged(nameof(PasswordCountText));
        OnPropertyChanged(nameof(ArchiveEmptyStateText));
        OnPropertyChanged(nameof(RecycleBinEmptyStateText));
    }

    private void RaiseNoteCountState()
    {
        OnPropertyChanged(nameof(NoteCountText));
        RaiseNoteTreeState();
    }

    private void RaiseTotpCountState(bool reconcileSelection = true)
    {
        OnPropertyChanged(nameof(TotpCountText));
        OnPropertyChanged(nameof(HasTotpItems));
        RaiseTotpFilterState(reconcileSelection);
        RaiseTotpSelectionState();
    }

    private void RaiseWalletCountState(bool reconcileSelection = true)
    {
        OnPropertyChanged(nameof(WalletCountText));
        OnPropertyChanged(nameof(HasWalletItems));
        RaiseWalletFilterState(reconcileSelection);
        RaiseWalletSelectionState();
    }

    // Activity Timeline and event recording were retired in parity with Android v1.0.329;
    // recycle bin and password history remain active.
    private static Task LogOperationAsync(Monica.Core.Models.OperationLog _, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    private void RaiseSecurityCountState()
    {
        OnPropertyChanged(nameof(SecurityIssueCountText));
        OnPropertyChanged(nameof(HasSecurityIssues));
    }

    private void RaiseVaultSourceCountState()
    {
        OnPropertyChanged(nameof(LocalDatabaseSummaryText));
        OnPropertyChanged(nameof(MdbxDatabaseCountText));
        RaiseMdbxVaultState();
        OnPropertyChanged(nameof(VaultSourceCountText));
    }
}

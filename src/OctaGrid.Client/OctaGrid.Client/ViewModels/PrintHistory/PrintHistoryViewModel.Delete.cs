using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.PrintHistory;

namespace OctaGrid.Client.ViewModels;

public partial class PrintHistoryViewModel
{
    private readonly INotificationService? _notifications;

    /// <summary>How many prints shown are chosen to be deleted.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectionText))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedCommand))]
    public partial int SelectedCount { get; private set; }

    public bool HasSelection => SelectedCount > 0;

    /// <summary>Some print shown can still be chosen.</summary>
    [ObservableProperty]
    public partial bool CanSelectAll { get; private set; }

    public string SelectionText => $"{Prints(SelectedCount)} selected";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteJobCommand), nameof(DeleteSelectedCommand), nameof(ClearHistoryCommand))]
    public partial bool IsDeleting { get; private set; }

    /// <summary>
    /// Whether the whole history can be cleared from here: not from one printer's history, where clearing every
    /// printer's prints would not be what the user expects.
    /// </summary>
    public bool CanClearHistory => !IsPrinterFixed;

    /// <summary>Chooses every ended print shown; prints still running cannot be deleted.</summary>
    [RelayCommand]
    private void SelectAll()
    {
        foreach (var row in Jobs.Where(r => r.CanDelete))
        {
            row.IsSelected = true;
        }
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var row in Jobs)
        {
            row.IsSelected = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task DeleteJob(PrintJobRowViewModel? row, CancellationToken cancellationToken) =>
        row is { CanDelete: true } ? DeleteAsync([row], cancellationToken) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanDeleteSelected))]
    private Task DeleteSelected(CancellationToken cancellationToken) =>
        DeleteAsync([.. Jobs.Where(r => r.IsSelected && r.CanDelete)], cancellationToken);

    /// <summary>Deletes every ended print of the workspace, whatever the filters show, after the user confirms.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task ClearHistory(CancellationToken cancellationToken)
    {
        if (_appState.SelectedWorkspace is not { } workspace
            || !await AskToConfirm(
                "Clear print history",
                $"Delete every ended print of {workspace.Name} from the history, on every printer and whatever the filters show? "
                + "The statistics start over. Prints still running are kept. This cannot be undone.",
                "Clear history",
                cancellationToken))
        {
            return;
        }

        IsDeleting = true;
        try
        {
            var cleared = await _client.ClearHistoryAsync(workspace.Id, cancellationToken);
            _logger.LogInformation(
                "User cleared the print history of workspace {WorkspaceId}: {JobCount} print jobs deleted", workspace.Id, cleared.DeletedJobs);
            _notifications?.ShowSuccess(
                "Print history cleared",
                cleared.RunningJobs > 0
                    ? $"{Prints(cleared.DeletedJobs)} deleted. {Prints(cleared.RunningJobs)} still running kept."
                    : $"{Prints(cleared.DeletedJobs)} deleted.");
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Clearing the print history was cancelled");
        }
        catch (Exception ex)
        {
            ReportDeleteFailure(ex, "Print history not cleared");
        }
        finally
        {
            IsDeleting = false;
        }

        // Also after a failure or a cancellation: a clear deletes in batches, so part of it may be done.
        await ReloadAfterDeleteAsync();
    }

    private bool IsIdle() => !IsDeleting;

    private bool CanDeleteSelected() => !IsDeleting && HasSelection;

    private async Task DeleteAsync(IReadOnlyList<PrintJobRowViewModel> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0 || _workspaceId is not { } workspaceId)
        {
            return;
        }

        var (title, question) = rows.Count == 1
            ? ("Delete print", $"Delete \"{rows[0].FileName}\" from the print history? It will no longer count in the statistics. This cannot be undone.")
            : ("Delete prints", $"Delete {Prints(rows.Count)} from the print history? They will no longer count in the statistics. This cannot be undone.");
        if (!await AskToConfirm(title, question, "Delete", cancellationToken))
        {
            return;
        }

        IsDeleting = true;
        var removed = 0;
        var deleted = 0;
        try
        {
            foreach (var chunk in rows.Chunk(DeletePrintJobsRequest.MaxJobs))
            {
                var result = await _client.DeleteJobsAsync(workspaceId, new DeletePrintJobsRequest([.. chunk.Select(r => r.Job.Id)]), cancellationToken);
                // Rows of prints already deleted elsewhere go as well: they are no longer in the history.
                foreach (var row in chunk)
                {
                    row.IsSelected = false;
                    Jobs.Remove(row);
                }

                removed += chunk.Length;
                deleted += result.DeletedJobs;
            }

            _logger.LogInformation("User deleted {JobCount} print jobs from the history of workspace {WorkspaceId}", deleted, workspaceId);
            if (deleted == 0)
            {
                _notifications?.ShowInfo(
                    "Already deleted", rows.Count == 1 ? "This print had already been deleted." : "These prints had already been deleted.");
            }
            else
            {
                _notifications?.ShowSuccess(deleted == 1 ? "Print deleted" : "Prints deleted", $"{Prints(deleted)} deleted from the history.");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ReportDeleteFailure(ex, deleted > 0 ? $"Only {Prints(deleted)} deleted" : rows.Count == 1 ? "Print not deleted" : "Prints not deleted");
        }
        finally
        {
            IsDeleting = false;
        }

        if (removed > 0)
        {
            await ReloadAfterDeleteAsync();
        }
    }

    private void ReportDeleteFailure(Exception ex, string title)
    {
        if (ex is AppException)
        {
            _logger.LogWarning(ex, "Deleting from the print history failed");
            _notifications?.ShowError(title, ex.Message);
        }
        else
        {
            _logger.LogError(ex, "Deleting from the print history failed");
            _notifications?.ShowError(title, "Something went wrong. Try again.");
        }
    }

    // The statistics change with what was deleted; the rows still shown stay while they are read again.
    private async Task ReloadAfterDeleteAsync()
    {
        try
        {
            await ReloadAsync(CancellationToken.None, keepShown: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read the print history again after deleting from it");
        }
    }

    private PrintJobRowViewModel NewRow(PrintJobResponse job)
    {
        var row = new PrintJobRowViewModel(job, this);
        row.SelectionChanged += OnRowSelectionChanged;
        return row;
    }

    private void OnRowSelectionChanged(object? sender, EventArgs e) => UpdateSelection();

    private void OnPermissionsChanged(object? sender, EventArgs e)
    {
        foreach (var row in Jobs)
        {
            row.RefreshActions();
        }
    }

    private void UpdateSelection()
    {
        SelectedCount = Jobs.Count(r => r.IsSelected);
        CanSelectAll = Jobs.Any(r => r.CanDelete && !r.IsSelected);
    }

    private static string Prints(int count) => count == 1 ? "1 print" : $"{count} prints";
}

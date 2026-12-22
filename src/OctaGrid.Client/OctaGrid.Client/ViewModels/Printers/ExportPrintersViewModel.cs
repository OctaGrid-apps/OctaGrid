using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.ViewModels;

/// <summary>One printer in the export dialog, chosen or not.</summary>
public partial class ExportPrinterChoice : ObservableObject
{
    public ExportPrinterChoice(PrinterListItem printer)
    {
        Id = printer.Id;
        Name = printer.Name;
        ConnectorName = printer.ConnectorName;
    }

    public Guid Id { get; }

    public string Name { get; }

    public string ConnectorName { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = true;
}

/// <summary>
/// Asks which printers to export and whether their secrets and custom actions go into the file. Both stay out unless the
/// user turns them on; turning secrets on shows what that means.
/// </summary>
public partial class ExportPrintersViewModel : ViewModelBase, IDialogParticipant<ExportPrinterProfilesRequest>, IDismissibleDialog
{
    public ExportPrintersViewModel(IEnumerable<PrinterListItem> printers, WorkspacePermissions? permissions = null, bool isExpertMode = false)
    {
        Printers = printers.Select(p => new ExportPrinterChoice(p)).ToList();
        Permissions = permissions ?? WorkspacePermissions.Unrestricted;
        CanIncludeActions = isExpertMode && Permissions.CanSendCommands;
        foreach (var printer in Printers)
        {
            printer.PropertyChanged += (_, _) => ConfirmCommand.NotifyCanExecuteChanged();
        }
    }

    public IReadOnlyList<ExportPrinterChoice> Printers { get; }

    /// <summary>What the user may do; the secrets toggle is shown only to those who may export secrets.</summary>
    public WorkspacePermissions Permissions { get; }

    /// <summary>Whether the file holds the printers' secrets in plain text. Off until the user turns it on.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfirmText))]
    public partial bool IncludeSecrets { get; set; }

    /// <summary>Whether the user may export custom actions: they are G-code, so it takes what editing them takes.</summary>
    public bool CanIncludeActions { get; }

    /// <summary>Whether the file holds the actions users wrote for the printers. Off until the user turns it on.</summary>
    [ObservableProperty]
    public partial bool IncludeActions { get; set; }

    public string ConfirmText => IncludeSecrets ? "Export with secrets" : "Export";

    private bool CanConfirm() => Printers.Any(p => p.IsSelected);

    [RelayCommand]
    private void SelectAll(bool selected)
    {
        foreach (var printer in Printers)
        {
            printer.IsSelected = selected;
        }
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        var chosen = Printers.Where(p => p.IsSelected).Select(p => p.Id).ToList();
        if (chosen.Count == 0)
        {
            return;
        }

        // The toggle is hidden from users who may not export secrets, but it is checked here as well.
        var includeSecrets = IncludeSecrets && Permissions.CanExportPrinterSecrets;
        this.ReturnResultFromOverlayDialog(new ExportPrinterProfilesRequest(chosen, includeSecrets, IncludeActions && CanIncludeActions));
    }

    [RelayCommand]
    private void Cancel() => this.ReturnResultFromOverlayDialog(null);

    void IDismissibleDialog.Dismiss() => Cancel();
}

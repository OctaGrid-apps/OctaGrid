using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.PrintHistory;

namespace OctaGrid.Client.ViewModels;

public partial class PrintHistoryViewModel
{
    private const string ChangedOnPrinterWarning =
        "This file on the printer has changed since it was printed, or OctaGrid could not check it: it may not be the same file.";

    private readonly PrintRepeatServices? _repeat;

    /// <summary>What the user may do; a print offers Repeat only to a user who may control prints.</summary>
    public WorkspacePermissions Permissions { get; }

    /// <summary>Whether a print can be offered to be printed again here at all.</summary>
    public bool CanRepeat => _repeat is not null;

    /// <summary>
    /// Asks the user how to start the file, in the start dialog; null when they cancel. Tests replace it, because a
    /// headless test has no one to answer a dialog.
    /// </summary>
    internal Func<PrintStartViewModel, Task<PrintStartChoices?>> AskToStart { get; set; }

    /// <summary>Asks the user a question with a title, a message and a confirm button, which closes when the token is cancelled. Tests replace it.</summary>
    internal Func<string, string, string, CancellationToken, Task<bool>> AskToConfirm { get; set; }

    private async Task<PrintStartChoices?> ShowStartDialogAsync(PrintStartViewModel start)
    {
        _ = start.LoadCommand.ExecuteAsync(null).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return await this.ShowOverlayDialogAsync($"Repeat print on {start.PrinterName}", start);
    }

    private Task<bool> ShowConfirmAsync(string title, string message, string confirmText, CancellationToken cancellationToken) =>
        OverwriteConfirmation.AskAsync(this, title, new ConfirmViewModel(message, confirmText), cancellationToken);

    /// <summary>
    /// Prints a past print again on its printer: sends the library file first when the printer no longer has it and
    /// the user agrees, then opens the start dialog with the print's plate and options. Nothing starts until the user
    /// confirms there, including that the build plate is clear.
    /// </summary>
    [RelayCommand]
    private async Task Repeat(PrintJobRowViewModel row, CancellationToken cancellationToken)
    {
        if (_repeat is not { } repeat)
        {
            return;
        }

        var printerName = row.Job.PrinterName;
        try
        {
            var plan = await _client.GetRepeatPlanAsync(row.Job.Id, cancellationToken);
            if (plan is not { PrinterId: { } printerId, FileName: { } fileName } || plan.Source == PrintRepeatSource.None)
            {
                repeat.Notifications.ShowInfo("Cannot repeat this print", UnavailableText(plan.Unavailable, printerName));
                return;
            }

            if (plan.LibraryFileId is { } libraryFileId)
            {
                var (title, question, confirm) = plan.ReplacesPrinterFile
                    ? ("Replace file", ReplaceQuestion(fileName, printerName), "Replace")
                    : ("Send from the library", SendQuestion(plan.Source, fileName, printerName), "Send");
                if (!await AskToConfirm(title, question, confirm, cancellationToken))
                {
                    return;
                }

                var sent = await OverwriteConfirmation.SendAsync(
                    repeat.Notifications,
                    printerId,
                    fileName,
                    (overwrite, _, token) => repeat.Library.SendToPrinterAsync(
                        libraryFileId, printerId, overwrite || plan.ReplacesPrinterFile, token),
                    (refusal, token) => AskToConfirm(
                        "Replace file", $"{refusal} Replace it with the library's \"{fileName}\"?", "Replace", token),
                    cancellationToken);
                if (!sent)
                {
                    return;
                }
            }

            var warning = plan.Source == PrintRepeatSource.ChangedOnPrinter ? ChangedOnPrinterWarning : null;
            var start = new PrintStartViewModel(printerId, printerName, fileName, repeat.PrinterCommands, previous: plan.Choices, warning: warning);
            PrintStartChoices? choices;
            using (cancellationToken.Register(start.LoadCommand.Cancel))
            {
                try
                {
                    choices = await AskToStart(start);
                }
                finally
                {
                    start.LoadCommand.Cancel();
                }
            }

            if (choices is null)
            {
                _logger.LogInformation("User cancelled repeating print job {JobId}", row.Job.Id);
                return;
            }

            _logger.LogInformation("User repeating print job {JobId} on printer {PrinterId}, plate {Plate}", row.Job.Id, printerId, choices.Plate);
            await repeat.PrinterCommands.StartPrintJobAsync(printerId, fileName, choices, cancellationToken);
            repeat.Notifications.ShowSuccess("Print started", $"{fileName} is starting on {printerName}.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (AppException ex)
        {
            repeat.Notifications.ShowError("Print not repeated", ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to repeat print job {JobId}", row.Job.Id);
            repeat.Notifications.ShowError("Print not repeated", "Something went wrong. Check the printer and try again.");
        }
    }

    internal static string UnavailableText(PrintRepeatUnavailable? reason, string printerName) => reason switch
    {
        PrintRepeatUnavailable.PrinterDeleted => "The printer that printed it has been deleted.",
        PrintRepeatUnavailable.PrinterBusy => $"{printerName} is busy. Repeat the print once it is free.",
        PrintRepeatUnavailable.PrinterError => $"{printerName} reports an error. Clear it on the printer first.",
        PrintRepeatUnavailable.FileNotFound => $"The file is no longer on {printerName} or in the library.",
        PrintRepeatUnavailable.NoFileStorage => $"{printerName} cannot list its files, so OctaGrid cannot find the file there.",
        _ => $"{printerName} is offline.",
    };

    internal static string ReplaceQuestion(string fileName, string printerName) =>
        $"{printerName} has a file named \"{fileName}\" that may not be the one printed. Replace it with the library's \"{fileName}\"?";

    internal static string SendQuestion(PrintRepeatSource source, string fileName, string printerName) => source switch
    {
        PrintRepeatSource.SameContentInLibrary =>
            $"{printerName} no longer has the file, and the library file it was sent from is gone. \"{fileName}\" in the library has the same content. Send it to {printerName}?",
        PrintRepeatSource.SameNameInLibrary =>
            $"{printerName} no longer has the file. \"{fileName}\" in the library has the same name, but OctaGrid cannot tell whether it is the file that was printed. Send it to {printerName}?",
        _ => $"{printerName} no longer has the file. Send \"{fileName}\" from the library to {printerName}?",
    };
}

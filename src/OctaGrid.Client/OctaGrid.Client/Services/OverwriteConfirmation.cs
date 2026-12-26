using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Client.Services;

/// <summary>Sends a file to a printer and asks the user only when that would overwrite one.</summary>
internal static class OverwriteConfirmation
{
    /// <summary>
    /// The check, the question and the transfer are one progress notification, so a file list opened meanwhile follows
    /// the upload to its end.
    /// </summary>
    /// <param name="send">Sends the file; its first argument says whether it may overwrite one.</param>
    /// <param name="ask">
    /// Asks the user whether to overwrite the file. Gets the refusal, which names the file on the printer, and a token
    /// that is cancelled when the user cancels the upload meanwhile.
    /// </param>
    /// <returns>False when the user declined, so nothing was sent.</returns>
    public static async Task<bool> SendAsync(
        INotificationService? notifications,
        Guid printerId,
        string fileName,
        Func<bool, IProgress<double?>, CancellationToken, Task> send,
        Func<string, CancellationToken, Task<bool>> ask,
        CancellationToken cancellationToken)
    {
        var sent = false;
        await (notifications is null
            ? RunAsync(new Progress<double?>(), cancellationToken)
            : notifications.RunWithProgressAsync("File uploading", fileName, RunAsync, printerId, cancellationToken));
        return sent;

        async Task RunAsync(IProgress<double?> progress, CancellationToken token)
        {
            string refusal;
            try
            {
                await send(false, progress, token);
                sent = true;
                return;
            }
            catch (FileExistsException ex)
            {
                refusal = ex.Message;
                progress.Report(null);
            }

            if (await ask(refusal, token))
            {
                token.ThrowIfCancellationRequested();
                await send(true, progress, token);
                sent = true;
            }
        }
    }

    /// <summary>Asks a question that closes, unanswered, when <paramref name="cancellationToken"/> is cancelled.</summary>
    public static async Task<bool> AskAsync(
        IDialogParticipant owner, string title, ConfirmViewModel question, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        var answer = owner.ShowOverlayDialogAsync(title, question);
        using (cancellationToken.Register(() => question.CancelCommand.Execute(null)))
        {
            return await answer;
        }
    }
}

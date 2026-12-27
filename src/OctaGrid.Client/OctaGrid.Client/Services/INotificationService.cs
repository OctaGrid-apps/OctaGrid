namespace OctaGrid.Client.Services;

public interface INotificationService
{
    /// <summary>Binds the service to the window/root that will host notifications. Idempotent.</summary>
    void Attach(Avalonia.Controls.TopLevel topLevel);

    /// <summary>Shows an error. Unlike the other messages, it stays until the user closes it or newer messages push it out.</summary>
    void ShowError(string title, string message);

    void ShowInfo(string title, string message);

    void ShowSuccess(string title, string message);

    void ShowWarning(string title, string message);

    /// <summary>
    /// Shows a toast with a progress bar while <paramref name="work"/> runs, and closes it when the work ends, however it ends.
    /// </summary>
    /// <param name="title">What the work does.</param>
    /// <param name="message">A line under the title, such as a file name; <see langword="null"/> for none.</param>
    /// <param name="work">
    /// The work. It reports a share from 0 to 1 through the progress, or <see langword="null"/> when it cannot tell how far it is.
    /// Its token is cancelled when the user cancels or closes the toast, or when <paramref name="cancellationToken"/> is.
    /// </param>
    /// <param name="subject">
    /// What the work is done to, such as a printer's id. <see cref="FindProgress"/> finds the work by it while it runs, so a
    /// page that is opened later can show it.
    /// </param>
    /// <param name="cancellationToken">Cancels the work from the caller's side.</param>
    /// <returns>The task of the work. A failure or a cancellation reaches the caller as it is: reporting it is the caller's.</returns>
    Task RunWithProgressAsync(string title, string? message, Func<IProgress<double?>, CancellationToken, Task> work, object? subject = null, CancellationToken cancellationToken = default);

    /// <summary>The progress of the work that runs on <paramref name="subject"/>, or <see langword="null"/> when none does.</summary>
    ToastContent? FindProgress(object subject);
}

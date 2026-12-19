namespace OctaGrid.Client.Services;

/// <summary>
/// The content of an overlay dialog that Esc closes the way its Cancel or Close button does. Content that does not
/// implement this, such as a warning the user has to accept, ignores Esc.
/// </summary>
public interface IDismissibleDialog : IDialogParticipant
{
    /// <summary>False while work runs that closing does not cancel, such as a save; Esc then does nothing.</summary>
    bool CanDismiss => true;

    /// <summary>True when closing loses what the user entered, so Esc asks before it dismisses.</summary>
    bool HasUnsavedChanges => false;

    /// <summary>Closes the dialog without confirming it.</summary>
    void Dismiss();
}

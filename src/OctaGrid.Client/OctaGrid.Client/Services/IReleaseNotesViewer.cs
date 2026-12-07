namespace OctaGrid.Client.Services;

/// <summary>Shows the release notes of an update.</summary>
public interface IReleaseNotesViewer
{
    /// <summary>Shows <paramref name="notes"/> (HTML) for the update to <paramref name="version"/> in a window of their own.</summary>
    void Show(string? version, string notes);
}

namespace OctaGrid.Client.Services;

/// <summary>
/// Switches the operating system's efficiency mode for this process, used while the window is hidden or minimized.
/// </summary>
public interface IProcessEfficiency
{
    /// <summary>Turns the operating system's efficiency mode for this process on or off. Never throws.</summary>
    void SetEfficiencyMode(bool enabled);
}

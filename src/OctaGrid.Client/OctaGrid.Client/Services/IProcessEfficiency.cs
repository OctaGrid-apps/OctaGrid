namespace OctaGrid.Client.Services;

/// <summary>Lets the operating system run the app on less power while nobody looks at it.</summary>
public interface IProcessEfficiency
{
    /// <summary>Turns the operating system's efficiency mode for this process on or off. Never throws.</summary>
    void SetEfficiencyMode(bool enabled);
}

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// Where the user chose to save a file. The view opens the picker; the view model writes the file, and removes what it
/// wrote when the copy did not finish.
/// </summary>
/// <param name="OpenAsync">Opens the target for writing, emptying a file the user chose to replace.</param>
/// <param name="DeleteAsync">Removes the target, or null when it cannot be removed.</param>
public sealed record FileSaveTarget(Func<Task<Stream>> OpenAsync, Func<Task>? DeleteAsync = null);

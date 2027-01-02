using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using OctaGrid.Client.Converters;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Library;

namespace OctaGrid.Client.ViewModels;

/// <summary>A file to add: its name and how to open it. No path: a browser has none.</summary>
public sealed record LibraryUpload(string Name, Func<Task<Stream>> OpenAsync)
{
    /// <summary>The folders to put it in, below the folder it is added to; for the content of a dropped folder.</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];
}

/// <summary>Files the user picked or dropped.</summary>
/// <param name="Files">What to add, one at a time.</param>
/// <param name="FolderId">Where to; null for the folder that is open.</param>
public sealed record LibraryAddRequest(IReadOnlyList<LibraryUpload> Files, Guid? FolderId = null)
{
    /// <summary>Files of a dropped folder left out because the library does not keep their kind.</summary>
    public int Skipped { get; init; }

    /// <summary>Folders left out, with what is in them, because they are nested deeper than the library allows.</summary>
    public int TooDeep { get; init; }

    /// <summary>Whether there were more files than are added at once.</summary>
    public bool Truncated { get; init; }
}

/// <summary>A copy to save: the file, and how to create where it goes.</summary>
/// <param name="File">The file to copy.</param>
/// <param name="CreateTargetAsync">Opens the target for writing. This empties a file that is already there.</param>
/// <param name="DeleteTargetAsync">
/// Removes the target, called when the copy stops before it is whole so that no half of a file is left. Without it the
/// half is left.
/// </param>
public sealed record LibrarySaveRequest(LibraryFileRowViewModel File, Func<Task<Stream>> CreateTargetAsync, Func<Task>? DeleteTargetAsync = null);

/// <summary>A file or folder dragged onto a folder.</summary>
/// <param name="Item">A <see cref="LibraryFileRowViewModel"/> or <see cref="LibraryFolderRowViewModel"/>.</param>
public sealed record LibraryMoveRequest(object Item, Guid FolderId);

/// <summary>A step of the path to the open folder.</summary>
public sealed record LibraryCrumb(Guid FolderId, string Name, bool IsCurrent);

/// <summary>A folder as a row of the page.</summary>
/// <param name="Owner">The page, whose commands the row's buttons run.</param>
/// <param name="Folder">The folder.</param>
/// <param name="Location">Where it is, shown in search results; empty otherwise.</param>
public sealed record LibraryFolderRowViewModel(LibraryViewModel Owner, LibraryFolderResponse Folder, string Location)
{
    public string Name => Folder.Name;
}

/// <summary>A file as a row of the page.</summary>
public partial class LibraryFileRowViewModel : ViewModelBase
{
    public LibraryFileRowViewModel(LibraryViewModel owner, LibraryFileResponse file, string location)
    {
        Owner = owner;
        File = file;
        Location = location;
    }

    /// <summary>The page, whose commands the row's buttons run.</summary>
    public LibraryViewModel Owner { get; }

    public LibraryFileResponse File { get; }

    public string Name => File.Name;

    /// <summary>Where it is, shown in search results; empty otherwise.</summary>
    public string Location { get; }

    [ObservableProperty]
    public partial byte[] ThumbnailData { get; set; } = [];

    public string DetailsText => Details(
        Location,
        File.Format,
        new PrintMetadata(
            File.Name,
            File.SizeBytes,
            MaterialType: File.MaterialType,
            NozzleDiameter: File.NozzleDiameter,
            EstimatedTimeSeconds: File.EstimatedTimeSeconds,
            FilamentWeightGrams: File.FilamentWeightGrams));

    public string SizeText => PrintFileText.Size(File.SizeBytes);

    public string? AddedText => PrintFileText.Date(File.AddedAt);

    /// <summary>What a row says about a file, after <paramref name="note"/>.</summary>
    internal static string Details(string? note, LibraryFileFormat format, PrintMetadata file)
    {
        string?[] parts =
        [
            note,
            format == LibraryFileFormat.ProjectThreeMf ? "Not printable: slice it first" : null,
            PrintFileText.Details(file),
            SecondsToReadableTimeConverter.Instance.Convert(file.EstimatedTimeSeconds, typeof(string), null, CultureInfo.CurrentCulture) as string,
        ];
        return string.Join(" • ", parts.Where(p => !string.IsNullOrEmpty(p)));
    }
}

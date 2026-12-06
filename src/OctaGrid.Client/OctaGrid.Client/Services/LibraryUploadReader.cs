using Avalonia.Platform.Storage;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Services;

/// <summary>
/// Turns what the user picked or dropped into files to add. It reads through the storage provider, never file paths, so
/// it also works where there are none (WASM).
/// </summary>
internal static class LibraryUploadReader
{
    public const int MaxFiles = 500;

    // As deep as the library nests folders.
    private const int MaxDepth = 8;

    public static IReadOnlyList<string> Patterns { get; } = ["*.gcode", "*.3mf"];

    public static Task<LibraryAddRequest> ReadAsync(IEnumerable<IStorageItem> items, Guid? folderId) =>
        ReadAsync(items.Select(ToEntry).OfType<Entry>().ToList(), folderId);

    internal static async Task<LibraryAddRequest> ReadAsync(IReadOnlyList<Entry> entries, Guid? folderId)
    {
        var files = new List<LibraryUpload>();
        var skipped = 0;
        var tooDeep = 0;
        var truncated = false;

        async Task Add(Entry entry, IReadOnlyList<string> folders)
        {
            if (truncated)
            {
                return;
            }

            if (entry.Children is { } children)
            {
                // Only this folder is left out; what comes after it is still added.
                if (folders.Count >= MaxDepth)
                {
                    tooDeep++;
                    return;
                }

                IReadOnlyList<string> inside = [.. folders, entry.Name];
                await foreach (var child in children())
                {
                    await Add(child, inside);
                }

                return;
            }

            // A file chosen by itself goes on, so the user is told why it is refused. A folder's other files are
            // only counted.
            if (folders.Count > 0 && !IsAccepted(entry.Name))
            {
                skipped++;
            }
            else if (files.Count == MaxFiles)
            {
                truncated = true;
            }
            else
            {
                files.Add(new LibraryUpload(entry.Name, entry.OpenAsync!) { Folders = folders });
            }
        }

        foreach (var entry in entries)
        {
            await Add(entry, []);
        }

        return new LibraryAddRequest(files, folderId) { Skipped = skipped, TooDeep = tooDeep, Truncated = truncated };
    }

    private static bool IsAccepted(string name) =>
        Patterns.Any(p => name.EndsWith(p[1..], StringComparison.OrdinalIgnoreCase));

    private static Entry? ToEntry(IStorageItem item) => item switch
    {
        IStorageFile file => new Entry(file.Name, file.OpenReadAsync, null),
        IStorageFolder folder => new Entry(folder.Name, null, () => ChildrenOf(folder)),
        _ => null,
    };

    private static async IAsyncEnumerable<Entry> ChildrenOf(IStorageFolder folder)
    {
        await foreach (var item in folder.GetItemsAsync())
        {
            if (ToEntry(item) is { } entry)
            {
                yield return entry;
            }
        }
    }

    /// <summary>A file (<paramref name="OpenAsync"/>) or a folder (<paramref name="Children"/>).</summary>
    internal sealed record Entry(string Name, Func<Task<Stream>>? OpenAsync, Func<IAsyncEnumerable<Entry>>? Children);
}

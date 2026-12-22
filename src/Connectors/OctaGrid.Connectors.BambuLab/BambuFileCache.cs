using System.Net;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// Files a session has read over FTPS, keyed by name. An entry is valid while the file's size and
/// modified time are unchanged; a listing drops the entries of files that are gone. The thumbnails stored first are
/// dropped when all together pass a limit, while the details of their files stay.
/// </summary>
internal sealed class BambuFileCache
{
    /// <summary>The most bytes of thumbnails one printer's session keeps in memory.</summary>
    public const long DefaultMaxThumbnailBytes = 64L * 1024 * 1024;

    private readonly Dictionary<string, Entry> _files = [with(StringComparer.OrdinalIgnoreCase)];
    private readonly Lock _lock = new();

    private readonly long _maxThumbnailBytes;

    // The names of the entries that hold a thumbnail, stored first to last.
    private readonly List<string> _thumbnails = [];
    private long _thumbnailBytes;

    public BambuFileCache(long maxThumbnailBytes = DefaultMaxThumbnailBytes)
    {
        _maxThumbnailBytes = maxThumbnailBytes;
    }

    /// <summary>
    /// As <see cref="TryGet"/>, but false when the entry's thumbnail was dropped and the file has to be read again for it.
    /// </summary>
    public bool TryGetWithThumbnail(string name, long size, DateTimeOffset? modifiedAt, out Entry entry) =>
        TryGet(name, size, modifiedAt, out entry) && !entry.IsThumbnailDropped;

    /// <summary>Finds a file's entry if its size and modified time match.</summary>
    public bool TryGet(string name, long size, DateTimeOffset? modifiedAt, out Entry entry)
    {
        lock (_lock)
        {
            if (_files.TryGetValue(name, out var found) && found.Size == size && found.ModifiedAt == modifiedAt)
            {
                entry = found;
                return true;
            }
        }

        entry = null!;
        return false;
    }

    public void Store(string name, Entry entry)
    {
        lock (_lock)
        {
            Remove(name);
            _files[name] = entry;
            if (entry.Thumbnail is { Length: > 0 } thumbnail)
            {
                _thumbnails.Add(name);
                _thumbnailBytes += thumbnail.Length;
            }

            while (_thumbnailBytes > _maxThumbnailBytes)
            {
                var oldest = _thumbnails[0];
                var details = _files[oldest] with { Thumbnail = null, IsThumbnailDropped = true };
                Remove(oldest);
                _files[oldest] = details;
            }
        }
    }

    /// <summary>
    /// Stores <paramref name="entry"/> for a file that could not be read, so it is not read again until it changes. An
    /// entry of an earlier read of the same file stays instead, with its details.
    /// </summary>
    /// <returns>The entry the cache holds now.</returns>
    public Entry StoreUnread(string name, Entry entry)
    {
        lock (_lock)
        {
            if (TryGet(name, entry.Size, entry.ModifiedAt, out var kept))
            {
                return kept;
            }

            Store(name, entry);
            return entry;
        }
    }

    private void Remove(string name)
    {
        if (_files.Remove(name, out var removed) && removed.Thumbnail is { Length: > 0 } thumbnail)
        {
            _thumbnails.RemoveAt(_thumbnails.FindIndex(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)));
            _thumbnailBytes -= thumbnail.Length;
        }
    }

    /// <summary>
    /// Drops the entries of the files in <paramref name="folder"/> that are not in <paramref name="names"/>. Entries are
    /// keyed by their path from the card's root, so a root file's key is its name and the files of other folders stay.
    /// </summary>
    /// <param name="names">The names of the files the folder holds now.</param>
    /// <param name="folder">The folder listed, from the card's root without slashes; empty for the root itself.</param>
    public void SetListing(IReadOnlyList<string> names, string folder = "")
    {
        var prefix = folder.Length == 0 ? string.Empty : folder + "/";
        lock (_lock)
        {
            var present = new HashSet<string>(names.Select(n => prefix + n), StringComparer.OrdinalIgnoreCase);
            foreach (var key in _files.Keys.Where(k => IsIn(k, prefix) && !present.Contains(k)).ToList())
            {
                Remove(key);
            }
        }

        static bool IsIn(string key, string prefix) =>
            key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && key.IndexOf('/', prefix.Length) < 0;
    }

    /// <summary>
    /// Finds the file of a print job among the files of one folder on the card. The printer reports the job by its
    /// project name, and Bambu Studio exports it as "&lt;name&gt;.gcode.3mf" or
    /// "&lt;name&gt;_&lt;material&gt;_&lt;time&gt;.gcode.3mf"; a print sent from Bambu Studio, Bambu Handy or
    /// MakerWorld is saved as "&lt;name&gt;.3mf". Returns null when no file, or more than one, matches.
    /// </summary>
    /// <param name="jobName">The job name the printer reports (<c>subtask_name</c>).</param>
    /// <param name="fileNames">The names of the files in the folder.</param>
    /// <param name="jobFile">
    /// The file the printer says it prints (<c>gcode_file</c>). Some models name the job's .3mf there, which then wins;
    /// others name a path inside the printer, which is ignored.
    /// </param>
    public static string? ResolveJobFile(string jobName, IEnumerable<string> fileNames, string? jobFile = null)
    {
        var names = fileNames as IReadOnlyCollection<string> ?? fileNames.ToList();
        if (jobFile is not null && jobFile.EndsWith(".3mf", StringComparison.OrdinalIgnoreCase))
        {
            var file = jobFile.Replace('\\', '/');
            file = file[(file.LastIndexOf('/') + 1)..];
            var match = names.FirstOrDefault(n => string.Equals(n, file, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        if (string.IsNullOrWhiteSpace(jobName))
        {
            return null;
        }

        // The firmware copies a project title into the job name as it is in the 3MF's XML, so "&" arrives as "&amp;",
        // while the file on the card has the real character.
        var decoded = WebUtility.HtmlDecode(jobName);
        return Resolve(jobName, names) ?? (decoded != jobName ? Resolve(decoded, names) : null);
    }

    private static string? Resolve(string jobName, IReadOnlyCollection<string> names)
    {
        string[] exact = [jobName, jobName + ".gcode.3mf", jobName + ".3mf"];
        foreach (var candidate in exact)
        {
            var match = names.FirstOrDefault(n => string.Equals(n, candidate, StringComparison.OrdinalIgnoreCase));
            if (match is not null && match.EndsWith(".3mf", StringComparison.OrdinalIgnoreCase))
            {
                return match;
            }
        }

        var prefixed = names
            .Where(n => n.StartsWith(jobName + "_", StringComparison.OrdinalIgnoreCase) &&
                        n.EndsWith(".gcode.3mf", StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToList();
        return prefixed.Count == 1 ? prefixed[0] : null;
    }

    /// <summary>A file as read: its size and modified time at the read, metadata and thumbnail.</summary>
    internal sealed record Entry(long Size, DateTimeOffset? ModifiedAt, PrintMetadata Metadata, byte[]? Thumbnail)
    {
        /// <summary>Whether the file had a thumbnail that is no longer kept. Set only by the cache.</summary>
        public bool IsThumbnailDropped { get; init; }
    }
}

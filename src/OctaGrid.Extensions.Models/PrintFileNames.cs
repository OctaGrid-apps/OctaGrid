namespace OctaGrid.Extensions.Models;

/// <summary>How a printer's name for the job it prints relates to the file it prints.</summary>
public static class PrintFileNames
{
    // Longest first, so "a.gcode.3mf" loses ".gcode.3mf" and not only ".3mf".
    private static readonly string[] PrintExtensions = [".gcode.3mf", ".3mf", ".gcode", ".bgcode"];

    /// <summary>
    /// Whether a printer reporting <paramref name="jobName"/> is printing <paramref name="fileName"/>: the names are the
    /// same, or the job name is the file name without its print extension, as a Bambu printer reports a project.
    /// </summary>
    /// <param name="fileName">The file's name on the printer.</param>
    /// <param name="jobName">The name the printer reports for the job.</param>
    /// <returns>True when the job is a print of the file. Names are compared ordinally; extensions ignore case.</returns>
    public static bool IsJobOf(string fileName, string jobName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(jobName);
        if (string.Equals(fileName, jobName, StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var extension in PrintExtensions)
        {
            if (fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                return string.Equals(fileName[..^extension.Length], jobName, StringComparison.Ordinal);
            }
        }

        return false;
    }
}

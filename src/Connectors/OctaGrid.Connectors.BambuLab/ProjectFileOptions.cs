namespace OctaGrid.Connectors.BambuLab;

/// <summary>Options for the "project_file" print command (.3mf).</summary>
internal sealed record ProjectFileOptions
{
    // The external holder of a printer with one nozzle.
    private const int ExternalHolderId = 255;

    /// <summary>Path of the gcode inside the 3mf, e.g. "Metadata/plate_1.gcode".</summary>
    public string Param { get; init; } = "Metadata/plate_1.gcode";

    /// <summary>Display name of the job.</summary>
    public string SubtaskName { get; init; } = "";

    /// <summary>Full file URL, e.g. "file:///sdcard/model.3mf" or "ftp:///model.3mf".</summary>
    public required string Url { get; init; }

    /// <summary>Optional file name (not needed if <see cref="Url"/> contains the full path).</summary>
    public string File { get; init; } = "";

    public string Md5 { get; init; } = "";

    public bool Timelapse { get; init; }
    public string BedType { get; init; } = "auto";
    public bool BedLevelling { get; init; } = true;
    public bool FlowCalibration { get; init; } = true;
    public bool VibrationCalibration { get; init; } = true;
    public bool LayerInspect { get; init; } = true;

    public bool UseAms { get; init; }

    /// <summary>
    /// Filament -> AMS slot mapping, index = filament in the project, value = global tray id
    /// (-1 = unused). Example: [0, -1, -1, -1]. Only used when <see cref="UseAms"/> or <see cref="NamesSpools"/> is true.
    /// </summary>
    public IReadOnlyList<int>? AmsMapping { get; init; }

    /// <summary>Whether <see cref="AmsMapping"/> can name external holders, by their ids, and is sent by unit and slot too.</summary>
    public bool NamesSpools { get; init; }

    /// <summary>
    /// Prints a plate of a file in the storage's root on the model named, with the given spools and the default options.
    /// </summary>
    public static ProjectFileOptions ForFile(string productName, string fileName, int plate, BambuFilamentMapping filaments)
    {
        var namesExternalSpool = filaments.ExternalFilamentId > 0 && BambuModel.NamesExternalSpool(productName);
        return new ProjectFileOptions
        {
            Param = $"Metadata/plate_{plate}.gcode",
            Url = BambuModel.FileUrl(productName, fileName),
            SubtaskName = JobName(fileName),
            UseAms = filaments.UseAms,
            AmsMapping = namesExternalSpool
                ? [.. Enumerable.Repeat(-1, filaments.ExternalFilamentId - 1), ExternalHolderId]
                : filaments.AmsMapping,
            NamesSpools = filaments.PerNozzle || namesExternalSpool,
        };
    }

    /// <summary>
    /// The name the printer reports the job by: the file name without ".gcode.3mf" or ".3mf", as Bambu Studio names
    /// the jobs it sends.
    /// </summary>
    public static string JobName(string fileName)
    {
        foreach (var extension in (string[])[".gcode.3mf", ".3mf"])
        {
            if (fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase) && fileName.Length > extension.Length)
            {
                return fileName[..^extension.Length];
            }
        }

        return fileName;
    }
}

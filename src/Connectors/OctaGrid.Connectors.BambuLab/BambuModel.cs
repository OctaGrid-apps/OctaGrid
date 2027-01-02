using System.Text.Json;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>What the printer's answer to <c>get_version</c> says about its model.</summary>
internal static class BambuModel
{
    // The models that take a start command's file as file:///sdcard/<name>. Later models (P2S, H2S, H2D) keep files on
    // internal storage or a USB drive and refuse that path with 0500-4002 "Unsupported print file path or name"; they
    // take ftp:///<name>, the file where FTP put it. The same split is used by the Home Assistant integration.
    private static readonly string[] SdCardModels = ["Bambu Lab X1", "Bambu Lab P1", "Bambu Lab A1"];

    // The code a sliced file names its model by, the name the printer reports, and the models that print each other's
    // files, all as in Bambu Studio's resources/printers. The X1 Carbon reports its name with a hyphen. The highest
    // temperatures are the ones Bambu Studio lets the user set; for the X1 series' bed, which reaches 120 °C only on some
    // mains voltages, the lower one.
    private static readonly (string Id, string ProductName, string SharesFilesAs, int MaxNozzle, int MaxBed)[] Models =
    [
        ("BL-P001", "Bambu Lab X1-Carbon", "X1", 300, 110),
        ("BL-P002", "Bambu Lab X1", "X1", 300, 110),
        ("C13", "Bambu Lab X1E", "X1", 320, 110),
        ("C11", "Bambu Lab P1P", "X1", 300, 100),
        ("C12", "Bambu Lab P1S", "X1", 300, 100),
        ("N1", "Bambu Lab A1 mini", "A1 mini", 300, 80),
        ("N2S", "Bambu Lab A1", "A1", 300, 100),
        ("N9", "Bambu Lab A2L", "A2L", 300, 80),
        ("N7", "Bambu Lab P2S", "P2S", 300, 110),
        ("N11", "Bambu Lab P3C", "P3C", 300, 110),
        ("N6", "Bambu Lab X2D", "X2D", 300, 120),
        ("O1S", "Bambu Lab H2S", "H2S", 350, 120),
        ("O1D", "Bambu Lab H2D", "H2D", 350, 120),
        ("O1E", "Bambu Lab H2D Pro", "H2D", 350, 120),
        ("O1C", "Bambu Lab H2C", "H2C", 350, 120),
        ("O1C2", "Bambu Lab H2C", "H2C", 350, 120),
        ("N10", "Bambu Lab H3C", "H3C", 350, 120),
    ];

    // The models that send JPEG pictures on a dedicated port, as listed in the Home Assistant integration. Whole names
    // are compared, so that a later model is not mistaken for one of these.
    private static readonly string[] PictureCameraModels = ["Bambu Lab P1P", "Bambu Lab P1S", "Bambu Lab A1 mini", "Bambu Lab A1"];

    /// <summary>Whether the named model has the camera that <see cref="BambuCamera"/> reads.</summary>
    public static bool HasPictureCamera(string productName) =>
        PictureCameraModels.Contains(productName, StringComparer.OrdinalIgnoreCase);

    // The models that stream H.264 video, as listed in the Home Assistant integration.
    private static readonly string[] VideoCameraModels =
    [
        "Bambu Lab X1", "Bambu Lab X1-Carbon", "Bambu Lab X1E", "Bambu Lab X2D", "Bambu Lab P2S", "Bambu Lab P3C",
        "Bambu Lab H2S", "Bambu Lab H2D", "Bambu Lab H2D Pro", "Bambu Lab H2C", "Bambu Lab H3C",
    ];

    /// <summary>Whether the named model has the camera that <see cref="BambuVideoCamera"/> reads.</summary>
    public static bool HasVideoCamera(string productName) =>
        VideoCameraModels.Contains(productName, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether OctaGrid knows how the model named maps filaments to its two nozzles. Only the H2D's start was recorded;
    /// another model may need more in the command.
    /// </summary>
    public static bool CanStartWithTwoNozzles(string productName) =>
        string.Equals(productName, "Bambu Lab H2D", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the reports so far tell how many nozzles the spools feed. A model that prints from the SD card has one.
    /// </summary>
    public static bool KnowsNozzles(string productName, BambuLoadedFilaments loaded) =>
        PrintsFromSdCard(productName)
        || (CanStartWithTwoNozzles(productName) ? loaded.HasSeveralExternalHolders : loaded.HoldersKnown);

    /// <summary>Reads the printer's product name, such as "Bambu Lab H2S". False when this is no <c>get_version</c> answer.</summary>
    /// <param name="info">The message's <c>info</c> object.</param>
    /// <param name="productName">The name, or empty when the answer does not give one.</param>
    public static bool TryReadProductName(JsonElement info, out string productName)
    {
        productName = string.Empty;
        if (info.ValueKind != JsonValueKind.Object
            || !info.TryGetProperty("command", out var command) || command.ValueKind != JsonValueKind.String || command.GetString() != "get_version"
            || !info.TryGetProperty("module", out var modules) || modules.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var module in modules.EnumerateArray())
        {
            if (module.ValueKind == JsonValueKind.Object
                && module.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && name.GetString() == "ota"
                && module.TryGetProperty("product_name", out var product) && product.ValueKind == JsonValueKind.String
                && product.GetString() is { Length: > 0 } text)
            {
                productName = text;
                break;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether the start command names the external spool of a printer with one nozzle, as an X1C, P2S and H2S do when
    /// they start a print themselves. The other models that print from the SD card, and a printer that does not say
    /// its model, do not get it: no start of theirs was recorded.
    /// </summary>
    public static bool NamesExternalSpool(string productName) =>
        !PrintsFromSdCard(productName) || string.Equals(productName, "Bambu Lab X1-Carbon", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Why a file sliced for the model with the code <paramref name="modelId"/> cannot print on the printer named, or null
    /// when it can or either model is not known.
    /// </summary>
    public static string? WrongModelProblem(string? modelId, string productName)
    {
        var sliced = Models.FirstOrDefault(m => string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase));
        var printer = Models.FirstOrDefault(m => string.Equals(m.ProductName, productName, StringComparison.OrdinalIgnoreCase));
        return sliced.Id is null || printer.Id is null || sliced.SharesFilesAs == printer.SharesFilesAs
            ? null
            : $"This file was sliced for a {sliced.ProductName}, but this printer is a {printer.ProductName}. Slice it again for this printer.";
    }

    /// <summary>The highest nozzle and bed temperatures of the named model, in °C; null for a model that is not known.</summary>
    public static (int Nozzle, int Bed)? MaxTemperatures(string productName)
    {
        var model = Models.FirstOrDefault(m => string.Equals(m.ProductName, productName, StringComparison.OrdinalIgnoreCase));
        return model.Id is null ? null : (model.MaxNozzle, model.MaxBed);
    }

    private static bool PrintsFromSdCard(string productName) =>
        productName.Length == 0 || SdCardModels.Any(m => productName.StartsWith(m, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The URL the start command gives for a file in the storage's root, for the model named. An empty name, from
    /// a printer that does not say its model, gets the SD card path.
    /// </summary>
    public static string FileUrl(string productName, string fileName) =>
        PrintsFromSdCard(productName)
            ? $"file:///sdcard/{fileName}"
            : $"ftp:///{fileName}";
}

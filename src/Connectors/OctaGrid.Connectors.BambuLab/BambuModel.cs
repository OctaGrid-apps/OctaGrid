using System.Text.Json;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>What the printer's answer to <c>get_version</c> says about its model.</summary>
internal static class BambuModel
{
    // The models that take a start command's file as file:///sdcard/<name>. Later models (P2S, H2S, H2D) keep files on
    // internal storage or a USB drive and refuse that path with 0500-4002 "Unsupported print file path or name"; they
    // take ftp:///<name>, the file where FTP put it. The same split is used by the Home Assistant integration.
    private static readonly string[] SdCardModels = ["Bambu Lab X1", "Bambu Lab P1", "Bambu Lab A1"];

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

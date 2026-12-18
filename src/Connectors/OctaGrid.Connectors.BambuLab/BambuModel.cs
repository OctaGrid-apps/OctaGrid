using System.Text.Json;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>What the printer's answer to <c>get_version</c> says about its model.</summary>
internal static class BambuModel
{
    // The models that take a start command's file as file:///sdcard/<name>. Later models (P2S, H2S, H2D) keep files on
    // internal storage or a USB drive and refuse that path with 0500-4002 "Unsupported print file path or name"; they
    // take ftp:///<name>, the file where FTP put it. The same split is used by the Home Assistant integration.
    private static readonly string[] SdCardModels = ["Bambu Lab X1", "Bambu Lab P1", "Bambu Lab A1"];

    /// <summary>The printer's product name, such as "Bambu Lab H2S", from a <c>get_version</c> answer.</summary>
    /// <param name="info">The message's <c>info</c> object.</param>
    /// <param name="productName">The name, when the answer has one.</param>
    public static bool TryReadProductName(JsonElement info, out string productName)
    {
        productName = string.Empty;
        if (info.ValueKind != JsonValueKind.Object
            || !info.TryGetProperty("command", out var command) || command.GetString() != "get_version"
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
                return true;
            }
        }

        return false;
    }

    /// <summary>The URL the start command gives for a file in the storage's root, for the model named.</summary>
    public static string FileUrl(string productName, string fileName) =>
        SdCardModels.Any(m => productName.StartsWith(m, StringComparison.OrdinalIgnoreCase))
            ? $"file:///sdcard/{fileName}"
            : $"ftp:///{fileName}";
}

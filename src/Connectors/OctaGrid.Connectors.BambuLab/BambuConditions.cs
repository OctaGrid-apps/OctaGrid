using System.Globalization;
using System.Text.Json;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// Turns what a Bambu report says is wrong into <see cref="PrinterCondition"/>s: the printer's HMS messages and the
/// error of a job that stopped. The printer sends numbers only; the texts the printer's screen and Bambu Studio show
/// come from Bambu's own tables, so a condition carries the code in Bambu's format and a text only where one is known.
/// </summary>
internal sealed class BambuConditions
{
    private const int MaxHmsMessages = 8;

    // Texts read off a printer's screen next to their code. Every other code is shown as a code.
    private static readonly Dictionary<string, string> KnownHmsTexts = new(StringComparer.Ordinal)
    {
        ["0501-0400-0003-0002"] = "Threaded rods need lubrication now.",
    };

    private IReadOnlyList<string> _hmsCodes = [];
    private long _printError;

    /// <summary>How far the printer's clock is off; <see cref="TimeSpan.Zero"/> when it is right or not known.</summary>
    public TimeSpan ClockOffset { get; set; }

    /// <summary>Applies the <c>hms</c> list and <c>print_error</c> of a report. Absent fields keep their value.</summary>
    public void Apply(JsonElement print)
    {
        if (print.TryGetProperty("hms", out var hms) && hms.ValueKind == JsonValueKind.Array)
        {
            _hmsCodes = [.. hms.EnumerateArray().Select(HmsCode).OfType<string>().Distinct().Take(MaxHmsMessages)];
        }

        if (print.TryGetProperty("print_error", out var error) && error.TryGetInt64(out var printError))
        {
            _printError = printError;
        }
    }

    /// <summary>The conditions to report while the printer is in <paramref name="state"/>.</summary>
    public IReadOnlyList<PrinterCondition> For(UniversalPrinterState state)
    {
        List<PrinterCondition> conditions = [];

        // A failed job leaves the printer able to take the next print, so its reason is a warning, as on Moonraker.
        // The printer clears print_error a while after the job stopped but keeps the job FAILED until the next print.
        if (state is UniversalPrinterState.Failed or UniversalPrinterState.Paused && _printError > 0)
        {
            conditions.Add(new PrinterCondition("print.error", PrinterSeverity.Warning, $"Print error {PrintErrorCode(_printError)}"));
        }
        else if (state == UniversalPrinterState.Failed)
        {
            conditions.Add(new PrinterCondition("print.failed", PrinterSeverity.Info, "The printer no longer reports why this print stopped."));
        }

        if (BambuClock.Condition(ClockOffset) is { } clock)
        {
            conditions.Add(clock);
        }

        foreach (var code in _hmsCodes)
        {
            var message = KnownHmsTexts.TryGetValue(code, out var text) ? $"{text} ({code})" : $"HMS message {code}";
            conditions.Add(new PrinterCondition($"hms.{code}", PrinterSeverity.Warning, message));
        }

        return conditions;
    }

    // An HMS entry is two 32-bit numbers, attr and code; the printer's screen shows them as four groups of four hex
    // digits, attr's high and low halves, then code's.
    private static string? HmsCode(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object
            || !entry.TryGetProperty("attr", out var attrElement) || !attrElement.TryGetUInt32(out var attr)
            || !entry.TryGetProperty("code", out var codeElement) || !codeElement.TryGetUInt32(out var code))
        {
            return null;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{attr >> 16:X4}-{attr & 0xFFFF:X4}-{code >> 16:X4}-{code & 0xFFFF:X4}");
    }

    private static string PrintErrorCode(long printError) =>
        string.Create(CultureInfo.InvariantCulture, $"{(printError >> 16) & 0xFFFF:X4}-{printError & 0xFFFF:X4}");
}

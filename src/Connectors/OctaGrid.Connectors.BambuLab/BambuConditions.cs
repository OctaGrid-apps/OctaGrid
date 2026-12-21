using System.Globalization;
using System.Text.Json;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// Turns what a Bambu report says is wrong into <see cref="PrinterCondition"/>s: the printer's HMS messages and the
/// print error it holds. The printer sends numbers only; the texts the printer's screen and Bambu Studio show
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

    /// <summary>print_error 0x0300400C: "The task was cancelled", from the printer's screen, Bambu Studio or a stop command.</summary>
    public const long CancelledPrintError = 0x0300400C;

    private IReadOnlyList<string> _hmsCodes = [];
    private long _printError;

    /// <summary>How far the printer's clock is off; <see cref="TimeSpan.Zero"/> when it is right or not known.</summary>
    public TimeSpan ClockOffset { get; set; }

    /// <summary>The report's print_error: 0 when the printer holds no error.</summary>
    public long PrintError => _printError;

    /// <summary>Applies the <c>hms</c> list and <c>print_error</c> of a report. Absent fields keep their value.</summary>
    /// <param name="print">The report's print object.</param>
    /// <param name="printingResumed">
    /// Whether this report says the printer began printing: a new job or a paused one resumed. It went on, so the error
    /// held before is gone even when this report leaves print_error out.
    /// </param>
    public void Apply(JsonElement print, bool printingResumed = false)
    {
        if (printingResumed)
        {
            _printError = 0;
        }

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

        // An error the printer holds is shown whatever the job's state: a printer can hold one after a finished job, and
        // then refuses the next start ("ERROR STATE"). It is a warning, as on Moonraker, because the printer itself is
        // fine. The printer clears print_error a while after a job stopped but keeps the job FAILED until the next print.
        if (_printError > 0 && _printError != CancelledPrintError)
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

    /// <summary>A print_error as the printer's screen and Bambu Studio show it, such as 0500-4002.</summary>
    public static string PrintErrorCode(long printError) =>
        string.Create(CultureInfo.InvariantCulture, $"{(printError >> 16) & 0xFFFF:X4}-{printError & 0xFFFF:X4}");
}

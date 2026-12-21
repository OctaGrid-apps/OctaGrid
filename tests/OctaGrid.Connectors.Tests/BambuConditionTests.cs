using System.Text.Json;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.Tests;

/// <summary>What the Bambu connector reports as wrong with a printer, from recorded reports.</summary>
public class BambuConditionTests
{
    // P2S, the day after a job stopped at its first layer: the job is still FAILED, print_error is cleared, and the
    // printer's screen shows "Threaded rods need lubrication now. [0501-0400-0003-0002]".
    private const string FailedP2S = """
        { "gcode_state": "FAILED", "print_error": 0,
          "hms": [{ "attr": 83952640, "code": 196610, "ts_boot": 19410, "ts_unix": "20261217164112" }] }
        """;

    // X1C, paused by the printer.
    private const string PausedX1C = """
        { "gcode_state": "PAUSE", "print_error": 134184977,
          "hms": [{ "attr": 201326848, "code": 65540 }, { "attr": 134160384, "code": 131073 }] }
        """;

    // H2D after a finished print.
    private const string FinishedH2D = """
        { "gcode_state": "FINISH", "print_error": 0,
          "hms": [{ "attr": 83952640, "code": 196610 }, { "attr": 83952640, "code": 196612 }, { "attr": 83886848, "code": 131086 }] }
        """;

    [Fact]
    public void A_failed_job_whose_error_is_cleared_says_so_and_shows_the_printers_messages()
    {
        var telemetry = Apply(FailedP2S);

        Assert.Equal(UniversalPrinterState.Failed, telemetry.State);
        Assert.Equal(
            [
                new PrinterCondition("print.failed", PrinterSeverity.Info, "The printer no longer reports why this print stopped."),
                new PrinterCondition("hms.0501-0400-0003-0002", PrinterSeverity.Warning, "Threaded rods need lubrication now. (0501-0400-0003-0002)"),
            ],
            telemetry.Conditions);
    }

    [Fact]
    public void A_paused_job_shows_its_print_error_and_the_printers_messages_as_codes()
    {
        var telemetry = Apply(PausedX1C);

        Assert.Equal(UniversalPrinterState.Paused, telemetry.State);
        Assert.Equal(
            [
                new PrinterCondition("print.error", PrinterSeverity.Warning, "Print error 07FF-8011"),
                new PrinterCondition("hms.0C00-0100-0001-0004", PrinterSeverity.Warning, "HMS message 0C00-0100-0001-0004"),
                new PrinterCondition("hms.07FF-2000-0002-0001", PrinterSeverity.Warning, "HMS message 07FF-2000-0002-0001"),
            ],
            telemetry.Conditions);
    }

    [Fact]
    public void A_finished_job_shows_only_the_printers_messages()
    {
        var telemetry = Apply(FinishedH2D);

        Assert.Equal(
            ["hms.0501-0400-0003-0002", "hms.0501-0400-0003-0004", "hms.0500-0300-0002-000E"],
            telemetry.Conditions.Select(c => c.Code));
    }

    [Fact]
    public void A_print_error_held_after_a_finished_job_is_shown()
    {
        // Recorded from an H2S that then refused to start a print with "ERROR STATE".
        var telemetry = Apply("""{ "gcode_state": "FINISH", "print_error": 83902466, "hms": [] }""");

        Assert.Equal(UniversalPrinterState.Completed, telemetry.State);
        Assert.Equal([new PrinterCondition("print.error", PrinterSeverity.Warning, "Print error 0500-4002")], telemetry.Conditions);
    }

    [Fact]
    public void A_cancelled_job_has_no_print_error_condition()
    {
        var telemetry = Apply("""{ "gcode_state": "FAILED", "print_error": 50348044, "hms": [] }""");

        Assert.Equal(UniversalPrinterState.Cancelled, telemetry.State);
        Assert.Empty(telemetry.Conditions);
    }

    [Fact]
    public void A_report_without_hms_keeps_the_messages_and_an_empty_list_clears_them()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(JsonDocument.Parse(FinishedH2D).RootElement);

        mapper.Apply(JsonDocument.Parse("""{ "mc_percent": 0 }""").RootElement);
        Assert.Equal(3, mapper.Snapshot().Conditions.Count);

        mapper.Apply(JsonDocument.Parse("""{ "hms": [] }""").RootElement);
        Assert.Empty(mapper.Snapshot().Conditions);
    }

    [Fact]
    public void The_next_print_clears_the_failed_jobs_conditions()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(JsonDocument.Parse(PausedX1C).RootElement);

        mapper.Apply(JsonDocument.Parse("""{ "gcode_state": "RUNNING", "hms": [] }""").RootElement);

        Assert.Empty(mapper.Snapshot().Conditions);
    }

    private static PrinterTelemetry Apply(string print)
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(JsonDocument.Parse(print).RootElement);
        return mapper.Snapshot();
    }
}

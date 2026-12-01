using System.Text.Json;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.Tests;

/// <summary>The time left in a Bambu job, from the report's <c>mc_remaining_time</c> (whole minutes).</summary>
public class BambuPrintTimeTests
{
    [Fact]
    public void A_running_job_reports_the_minutes_left()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());

        mapper.Apply(Print("""{ "gcode_state": "RUNNING", "mc_remaining_time": 83 }"""));

        Assert.Equal(TimeSpan.FromMinutes(83), mapper.Snapshot().PrintStatus.RemainingTime);
    }

    [Fact]
    public void A_report_without_the_time_keeps_the_last_one()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(Print("""{ "gcode_state": "RUNNING", "mc_remaining_time": 83 }"""));

        var changed = mapper.Apply(Print("""{ "nozzle_temper": 220 }"""));

        Assert.True(changed);
        Assert.Equal(TimeSpan.FromMinutes(83), mapper.Snapshot().PrintStatus.RemainingTime);
    }

    [Fact]
    public void A_new_minute_is_a_change()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(Print("""{ "gcode_state": "RUNNING", "mc_remaining_time": 83 }"""));

        Assert.True(mapper.Apply(Print("""{ "mc_remaining_time": 82 }""")));
        Assert.False(mapper.Apply(Print("""{ "mc_remaining_time": 82 }""")));
    }

    [Theory]
    [InlineData("PAUSE", true)]
    [InlineData("PREPARE", true)]
    [InlineData("FINISH", false)]
    [InlineData("IDLE", false)]
    [InlineData("FAILED", false)]
    public void The_time_left_counts_only_while_a_job_runs(string gcodeState, bool reported)
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(Print("""{ "gcode_state": "RUNNING", "mc_remaining_time": 5 }"""));

        mapper.Apply(Print($$"""{ "gcode_state": "{{gcodeState}}" }"""));

        Assert.Equal(reported ? TimeSpan.FromMinutes(5) : null, mapper.Snapshot().PrintStatus.RemainingTime);
    }

    [Fact]
    public void A_job_that_runs_for_days_keeps_its_days()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());

        mapper.Apply(Print("""{ "gcode_state": "RUNNING", "mc_remaining_time": 1500 }"""));

        Assert.Equal(TimeSpan.FromHours(25), mapper.Snapshot().PrintStatus.RemainingTime);
    }

    [Theory]
    [InlineData("Cube.3mf", "Cube.3mf")]
    [InlineData("/data/Metadata/plate_1.gcode", "/data/Metadata/plate_1.gcode")]
    [InlineData("", null)]
    public void The_reported_job_file_is_kept_for_finding_the_jobs_file(string gcodeFile, string? expected)
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());

        mapper.Apply(Print($$"""{ "gcode_file": "{{gcodeFile}}" }"""));

        Assert.Equal(expected, mapper.JobFile);
    }

    private static JsonElement Print(string json) => JsonDocument.Parse(json).RootElement;
}

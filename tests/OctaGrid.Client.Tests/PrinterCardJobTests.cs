using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using static OctaGrid.Client.Tests.PrinterPageTabsTests;

namespace OctaGrid.Client.Tests;

/// <summary>What the printer card shows of the running job: its times and its picture.</summary>
public class PrinterCardJobTests
{
    private readonly FakeCommands _commands = new();
    private readonly List<string> _asked = [];
    private readonly PrinterStatusWidget _item = new() { Id = Guid.NewGuid(), Name = "X1C", State = UniversalPrinterState.Idle };
    private readonly PrinterDashboardCardViewModel _card;

    public PrinterCardJobTests()
    {
        _commands.Thumbnails = (fileName, _) =>
        {
            _asked.Add(fileName);
            return Task.FromResult(Pictures.GetValueOrDefault(fileName) is { } data ? new PrintThumbnail("image/png", data) : null);
        };
        _card = new PrinterDashboardCardViewModel(_item, _commands, new ByteArrayImageCache());
    }

    private Dictionary<string, byte[]> Pictures { get; } = [];

    [Fact]
    public void The_card_shows_the_time_left_the_printer_reports()
    {
        Send("Cube", UniversalPrinterState.Printing, remaining: TimeSpan.FromMinutes(83));

        Assert.Equal(TimeSpan.FromMinutes(83), _item.RemainingTime);
        Assert.False(_item.HasElapsedTime);
    }

    [Fact]
    public void The_card_shows_elapsed_times_of_more_than_a_day()
    {
        Send(UniversalPrinterState.Printing, new PrintStatus
        {
            FileName = "Cube",
            PrintDuration = TimeSpan.FromHours(25),
            TotalDuration = TimeSpan.FromHours(26),
        });

        Assert.Equal(TimeSpan.FromHours(25), _item.PrintTime);
        Assert.Equal(TimeSpan.FromHours(26), _item.PrintTimeTotal);
        Assert.True(_item.HasElapsedTime);
    }

    [Fact]
    public void The_card_shows_the_elapsed_time_of_a_connector_built_against_the_time_of_day_properties()
    {
#pragma warning disable CS0618 // The obsolete properties are what such a connector sets.
        Send(UniversalPrinterState.Printing, new PrintStatus { FileName = "Cube", PrintTime = new TimeOnly(1, 30) });
#pragma warning restore CS0618

        Assert.Equal(TimeSpan.FromMinutes(90), _item.PrintTime);
        Assert.True(_item.HasElapsedTime);
    }

    [Fact]
    public void A_job_without_a_picture_is_asked_for_once_per_state_not_on_every_report()
    {
        Send("Cube", UniversalPrinterState.Preparing);
        Send("Cube", UniversalPrinterState.Preparing);
        Send("Cube", UniversalPrinterState.Printing);
        Send("Cube", UniversalPrinterState.Printing);

        Assert.Equal(["Cube", "Cube"], _asked);
    }

    [Fact]
    public void A_job_with_its_picture_is_not_asked_for_again()
    {
        Pictures["Cube"] = [1];

        Send("Cube", UniversalPrinterState.Preparing);
        Send("Cube", UniversalPrinterState.Printing);

        Assert.Equal(["Cube"], _asked);
        Assert.Equal([1], _item.ThumbnailData);
    }

    [Fact]
    public void The_next_job_does_not_keep_the_previous_jobs_picture()
    {
        Pictures["Cube"] = [1];
        Send("Cube", UniversalPrinterState.Printing);

        Send("Benchy", UniversalPrinterState.Printing);

        Assert.Empty(_item.ThumbnailData);
        Assert.Equal(["Cube", "Benchy"], _asked);
    }

    private void Send(string fileName, UniversalPrinterState state, TimeSpan? remaining = null) =>
        Send(state, new PrintStatus { FileName = fileName, RemainingTime = remaining });

    private void Send(UniversalPrinterState state, PrintStatus printStatus) =>
        WeakReferenceMessenger.Default.Send(
            new PrinterTelemetryData(new PrinterTelemetry(_item.Id) { State = state, PrintStatus = printStatus }),
            _item.Id);
}

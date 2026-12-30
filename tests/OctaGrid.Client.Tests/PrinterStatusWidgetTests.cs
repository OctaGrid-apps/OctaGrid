using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.Tests;

public class PrinterStatusWidgetTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Print_controls_need_an_available_connector(bool connectorAvailable, bool expected)
    {
        var widget = new PrinterStatusWidget { IsConnectorAvailable = connectorAvailable, State = UniversalPrinterState.Printing };

        Assert.Equal(expected, widget.CanStartPause);
        Assert.Equal(expected, widget.CanStop);
    }

    [Fact]
    public void The_most_serious_new_condition_counts()
    {
        var widget = new PrinterStatusWidget();
        widget.SetConditions([new PrinterCondition("a", PrinterSeverity.Warning, "careful")]);
        var changed = new List<string?>();
        widget.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        widget.SetConditions([At(1, PrinterSeverity.Error, "error"), At(2, PrinterSeverity.Warning, "warning")]);

        Assert.Equal(PrinterSeverity.Error, widget.UnseenSeverity);
        Assert.Contains(nameof(PrinterStatusWidget.HasUnseenError), changed);
    }

    private static PrinterCondition At(int minute, PrinterSeverity severity, string code = "c") =>
        new(code, severity, code) { Since = DateTimeOffset.UnixEpoch.AddMinutes(minute) };

    [Theory]
    [InlineData(PrinterSeverity.Info, null, "Show events")]
    [InlineData(PrinterSeverity.Warning, PrinterSeverity.Warning, "Show events (new warning)")]
    [InlineData(PrinterSeverity.Error, PrinterSeverity.Error, "Show events (new error)")]
    public void Only_a_warning_or_an_error_is_marked_as_new(PrinterSeverity severity, PrinterSeverity? expected, string label)
    {
        var widget = new PrinterStatusWidget();

        widget.SetConditions([At(1, PrinterSeverity.Info, "info"), At(1, severity)]);

        Assert.Equal(expected, widget.UnseenSeverity);
        Assert.Equal(label, widget.ShowEventsLabel);
    }

    [Fact]
    public void A_seen_condition_stays_seen_while_it_lasts_and_after_a_reconnect()
    {
        var widget = new PrinterStatusWidget();
        widget.SetConditions([At(1, PrinterSeverity.Warning)]);

        widget.MarkConditionsSeen();
        Assert.Null(widget.UnseenSeverity);

        widget.SetConditions([]);
        widget.SetConditions([At(1, PrinterSeverity.Warning)]);
        Assert.Null(widget.UnseenSeverity);
    }

    [Fact]
    public void Only_what_appeared_after_the_user_looked_counts_as_new()
    {
        var widget = new PrinterStatusWidget();
        widget.SetConditions([At(1, PrinterSeverity.Error, "old")]);
        widget.MarkConditionsSeen();

        widget.SetConditions([At(1, PrinterSeverity.Error, "old"), At(2, PrinterSeverity.Warning, "new")]);
        Assert.Equal(PrinterSeverity.Warning, widget.UnseenSeverity);

        widget.SetConditions([At(1, PrinterSeverity.Error, "old")]);
        Assert.Null(widget.UnseenSeverity);
    }

    [Fact]
    public void A_new_error_shows_even_when_the_agents_clock_was_set_back()
    {
        var widget = new PrinterStatusWidget();
        widget.SetConditions([At(60, PrinterSeverity.Warning, "seen")]);
        widget.MarkConditionsSeen();

        widget.SetConditions([At(60, PrinterSeverity.Warning, "seen"), At(5, PrinterSeverity.Error, "new")]);

        Assert.Equal(PrinterSeverity.Error, widget.UnseenSeverity);
    }

    [Fact]
    public void The_same_message_that_comes_back_is_new_again()
    {
        var widget = new PrinterStatusWidget();
        widget.SetConditions([At(1, PrinterSeverity.Warning)]);
        widget.MarkConditionsSeen();
        var changed = new List<string?>();
        widget.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        widget.SetConditions([At(2, PrinterSeverity.Warning)]);

        Assert.Equal(PrinterSeverity.Warning, widget.UnseenSeverity);
        Assert.Contains(nameof(PrinterStatusWidget.HasUnseenWarning), changed);
    }

    [Fact]
    public void Setting_the_conditions_it_already_shows_changes_nothing()
    {
        var widget = new PrinterStatusWidget();
        IReadOnlyList<PrinterCondition> conditions = [new PrinterCondition("a", PrinterSeverity.Warning, "careful")];
        widget.SetConditions(conditions);
        var changed = new List<string?>();
        widget.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        widget.SetConditions([new PrinterCondition("a", PrinterSeverity.Warning, "careful")]);

        Assert.Empty(changed);
    }

    [Fact]
    public void A_condition_that_goes_away_is_no_longer_new_and_listeners_are_told()
    {
        var widget = new PrinterStatusWidget();
        widget.SetConditions([new PrinterCondition("a", PrinterSeverity.Warning, "careful")]);
        var changed = new List<string?>();
        widget.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        widget.SetConditions([]);

        Assert.Null(widget.UnseenSeverity);
        Assert.Contains(nameof(PrinterStatusWidget.HasUnseenWarning), changed);
    }

    [Fact]
    public void A_seen_condition_without_a_time_is_new_again_only_when_it_changes()
    {
        var widget = new PrinterStatusWidget();
        widget.SetConditions([new PrinterCondition("c", PrinterSeverity.Warning, "careful")]);
        widget.MarkConditionsSeen();

        widget.SetConditions([new PrinterCondition("c", PrinterSeverity.Warning, "careful")]);
        Assert.Null(widget.UnseenSeverity);

        widget.SetConditions([new PrinterCondition("c", PrinterSeverity.Error, "broken")]);
        Assert.Equal(PrinterSeverity.Error, widget.UnseenSeverity);
    }

    [Fact]
    public void Xaml_can_create_it_for_the_previewer()
    {
        // XAML does not use a constructor whose parameters are optional, and the build does not notice.
        Assert.NotNull(typeof(PrinterStatusWidget).GetConstructor(Type.EmptyTypes));
    }

    [Fact]
    public void Changing_the_connector_availability_updates_the_print_controls()
    {
        var widget = new PrinterStatusWidget { State = UniversalPrinterState.Printing };
        var changed = new List<string?>();
        widget.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        widget.IsConnectorAvailable = false;

        Assert.Contains(nameof(PrinterStatusWidget.IsConnectorAvailable), changed);
        Assert.Contains(nameof(PrinterStatusWidget.CanStartPause), changed);
        Assert.Contains(nameof(PrinterStatusWidget.CanStop), changed);
        Assert.False(widget.CanStop);
    }

    [Fact]
    public void Filament_units_are_replaced_only_when_something_in_them_changed()
    {
        var widget = new PrinterStatusWidget();
        Assert.False(widget.HasFilamentUnits);
        widget.ShowFilaments([Unit("PLA")]);
        var shown = widget.FilamentUnits;
        var changed = new List<string?>();
        widget.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        widget.ShowFilaments([Unit("PLA")]);
        Assert.Same(shown, widget.FilamentUnits);
        Assert.Empty(changed);

        widget.ShowFilaments([Unit("PETG")]);
        Assert.Equal("PETG", widget.FilamentUnits[0].Slots[0].Type);
        Assert.Equal([nameof(PrinterStatusWidget.FilamentUnits), nameof(PrinterStatusWidget.HasFilamentUnits)], changed);

        static FilamentUnit Unit(string type) => new("AMS A", [new FilamentSlot(1, true) { Type = type }]);
    }
}

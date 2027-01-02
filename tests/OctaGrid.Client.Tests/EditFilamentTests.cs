using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Dialogs;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Workspaces;

namespace OctaGrid.Client.Tests;

/// <summary>The form that sets the filament in a slot, and the button on the slot that opens it.</summary>
[Collection(UiCollection.Name)]
public class EditFilamentTests
{
    private static readonly string[] Types = ["PLA", "PETG"];

    private static readonly FilamentSlot Pla = new(2, true) { Id = "ams:1", Type = "PLA", Color = "161616" };

    private readonly PrinterPageTabsTests.FakeCommands _commands = new();
    private readonly PrinterPageTabsTests.RecordingNotifications _notifications = new();

    private sealed class Participant : IDialogParticipant;

    private EditFilamentViewModel Form(FilamentSlot? slot = null) =>
        new(Guid.NewGuid(), slot ?? Pla, Types, _commands, NullLogger.Instance, _notifications) { State = UniversalPrinterState.Idle };

    /// <summary>Saves while the form is open, as in the app.</summary>
    /// <returns>Whether saving closed it.</returns>
    private static async Task<bool> SaveInDialogAsync(EditFilamentViewModel form)
    {
        var participant = new Participant();
        var opener = new Button();
        opener.SetValue(DialogManager.RegisterProperty, participant);
        var window = new Window { Content = opener, Width = 1000, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var answer = participant.ShowOverlayDialogAsync("AMS A, slot 2", form);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(window.GetVisualDescendants().OfType<EditFilamentView>());

        await form.SaveCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        var closed = answer.IsCompleted;
        window.Close();
        return closed;
    }

    [Fact]
    public Task A_new_type_and_colour_are_sent_with_what_the_slot_held() => HeadlessUi.RunAsync(async () =>
    {
        var form = Form();
        form.Type = "PETG";
        form.Color = "#f72323";

        Assert.True(await SaveInDialogAsync(form));

        Assert.Equal(new FilamentEdit("ams:1", "PETG", "F72323", "PLA", "161616"), Assert.Single(_commands.FilamentEdits));
    });

    [Fact]
    public Task A_type_that_is_not_in_the_list_stays_when_only_the_colour_changes() => HeadlessUi.RunAsync(async () =>
    {
        var form = Form(Pla with { Type = "PLA-AERO" });
        Assert.Equal(["PLA-AERO", "PLA", "PETG"], form.Types);
        form.Color = "FFFFFF";

        Assert.True(await SaveInDialogAsync(form));

        Assert.Equal(new FilamentEdit("ams:1", null, "FFFFFF", "PLA-AERO", "161616"), Assert.Single(_commands.FilamentEdits));
    });

    [Fact]
    public void Save_needs_a_type_a_colour_and_a_change()
    {
        var form = Form(new FilamentSlot(1, true) { Id = "ams:0" });
        Assert.Equal(string.Empty, form.Color);
        form.Color = "FFFFFF";
        Assert.False(form.SaveCommand.CanExecute(null));
        form.Type = "PLA";
        Assert.True(form.SaveCommand.CanExecute(null));
        form.Color = "FFFFF";
        Assert.False(form.SaveCommand.CanExecute(null));

        var unchanged = Form(Pla with { Color = "a1b2c3" });
        Assert.False(unchanged.SaveCommand.CanExecute(null));
        unchanged.Color = "#A1B2C3";
        Assert.False(unchanged.SaveCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(null, "", false)]
    [InlineData(null, "F723", true)]
    [InlineData(null, "FFFFFF", true)]
    [InlineData("161616", "161616", false)]
    [InlineData("161616", "#161616", false)]
    [InlineData("161616", "1616", true)]
    [InlineData("161616", "", true)]
    public void What_was_typed_counts_as_unsaved_also_while_it_is_no_colour(string? current, string typed, bool unsaved)
    {
        var form = Form(Pla with { Color = current });

        form.Color = typed;

        Assert.Equal(unsaved, ((IDismissibleDialog)form).HasUnsavedChanges);
    }

    [Fact]
    public void The_swatches_and_the_code_follow_each_other()
    {
        var form = Form();
        Assert.Equal("Black", form.Swatches.Selected?.Label);

        form.Swatches.Selected = form.Swatches.Choices.First(c => c.Label == "White");
        Assert.Equal("FFFFFF", form.Color);

        form.Color = "123456";
        Assert.Null(form.Swatches.Selected);
        Assert.Equal("123456", form.Color);

        form.Color = "161616";
        Assert.Equal("Black", form.Swatches.Selected?.Label);
    }

    [Theory]
    [InlineData(UniversalPrinterState.Printing, "The filament cannot be changed during a print.")]
    [InlineData(UniversalPrinterState.Paused, "The filament cannot be changed during a print.")]
    [InlineData(UniversalPrinterState.Preparing, "The printer is preparing a print.")]
    [InlineData(UniversalPrinterState.Error, "The printer reports an error.")]
    [InlineData(UniversalPrinterState.Offline, "The printer is not connected.")]
    [InlineData(UniversalPrinterState.Connecting, "The printer is not connected.")]
    public void A_state_that_allows_no_change_says_why(UniversalPrinterState state, string note)
    {
        var form = Form();
        form.Type = "PETG";
        Assert.Null(form.Note);
        Assert.True(form.SaveCommand.CanExecute(null));

        form.State = state;

        Assert.Equal(note, form.Note);
        Assert.False(form.SaveCommand.CanExecute(null));
    }

    [Fact]
    public Task A_refusal_stays_in_the_form() => HeadlessUi.RunAsync(async () =>
    {
        var form = Form();
        form.Type = "PETG";

        _commands.FilamentAnswer = Task.FromException(new ValidationException("type", "An AMS cannot feed TPU."));
        Assert.False(await SaveInDialogAsync(form));
        Assert.Equal("An AMS cannot feed TPU.", form.ErrorMessage);

        _commands.FilamentAnswer = Task.FromException(new ConflictException());
        Assert.False(await SaveInDialogAsync(form));
        Assert.StartsWith("The filament in this slot has changed.", form.ErrorMessage, StringComparison.Ordinal);

        Assert.Equal("PETG", form.Type);
        Assert.True(form.SaveCommand.CanExecute(null));
    });

    [Fact]
    public Task A_change_that_was_not_fully_confirmed_closes_the_form_with_a_warning() => HeadlessUi.RunAsync(async () =>
    {
        _commands.FilamentAnswer = Task.FromException(new UnconfirmedCommandException("The filament was saved."));
        var form = Form();
        form.Type = "PETG";

        Assert.True(await SaveInDialogAsync(form));

        Assert.Equal("The filament was saved.", Assert.Single(_notifications.Warnings).Message);
    });

    [Fact]
    public Task The_open_form_follows_the_printer() => HeadlessUi.RunAsync(async () =>
    {
        var (page, _, item) = PrinterPageTabsTests.Create(ConnectorCapabilities.FilamentEditing);
        Report(item, UniversalPrinterState.Idle);
        var window = new Window { Content = new PrinterPageView { DataContext = page }, Width = 1100, Height = 900 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var editing = page.Filament.EditCommand.ExecuteAsync(item.FilamentUnits[0].Slots[1]);
        Dispatcher.UIThread.RunJobs();
        var form = Assert.IsType<EditFilamentViewModel>(Assert.Single(window.GetVisualDescendants().OfType<EditFilamentView>()).DataContext);
        Assert.Null(form.Note);

        Report(item, UniversalPrinterState.Printing);
        Assert.Equal("The filament cannot be changed during a print.", form.Note);
        Report(item, UniversalPrinterState.Idle, changing: true);
        Assert.Equal("The printer is changing filament.", form.Note);

        form.CancelCommand.Execute(null);
        await editing;
        window.Close();
    });

    [Theory]
    [InlineData(true, true, 1)]
    [InlineData(false, true, 0)]
    [InlineData(true, false, 0)]
    public Task Only_a_slot_that_can_be_set_has_a_button_for_a_user_who_may(bool capability, bool permitted, int shown) => HeadlessUi.Run(() =>
    {
        IReadOnlyList<Permission> granted = permitted ? [Permission.View, Permission.ControlPrint] : [Permission.View];
        var permissions = new WorkspacePermissions(new ApplicationState(new InMemorySettingsStore())
        {
            SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab", Permissions = granted },
        });
        var (page, _, item) = PrinterPageTabsTests.Create(
            capability ? ConnectorCapabilities.FilamentEditing : ConnectorCapabilities.None, permissions: permissions);
        Report(item, UniversalPrinterState.Idle);
        var window = new Window { Content = new PrinterPageView { DataContext = page }, Width = 1100, Height = 900 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var names = window.GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsEffectivelyVisible)
            .Select(AutomationProperties.GetName)
            .Where(n => n?.StartsWith("Set the filament", StringComparison.Ordinal) == true);
        Assert.Equal(Enumerable.Repeat("Set the filament of AMS A, slot 2", shown), names);
        window.Close();
    });

    private static void Report(PrinterStatusWidget item, UniversalPrinterState state, bool changing = false) =>
        WeakReferenceMessenger.Default.Send(
            new PrinterTelemetryData(new PrinterTelemetry(item.Id)
            {
                State = state,
                IsChangingFilament = changing,
                FilamentUnits = [new FilamentUnit("AMS A", [new FilamentSlot(1, false), Pla])],
            }),
            item.Id);
}

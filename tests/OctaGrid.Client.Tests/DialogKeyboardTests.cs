using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Controls;
using OctaGrid.Client.Controls.Dialogs;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Agents;
using OctaGrid.Protocol.Dashboards;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Tests;

/// <summary>Dialogs opened from a page, with their real views, and driven with the keyboard only.</summary>
[Collection(UiCollection.Name)]
public class DialogKeyboardTests
{
    [Fact]
    public Task Esc_closes_a_confirm_dialog_with_false() => HeadlessUi.RunAsync(async () =>
    {
        using var page = new Page();
        var answer = page.Participant.ShowOverlayDialogAsync("Delete file", new ConfirmViewModel("Delete it?", "Delete"));
        Page.Settle();

        page.Press(Key.Escape);

        Assert.True(answer.IsCompleted);
        Assert.False(await answer);
        Assert.Empty(page.Dialogs);
    });

    [Fact]
    public Task Esc_closes_a_text_prompt_without_a_result() => HeadlessUi.RunAsync(async () =>
    {
        using var page = new Page();
        var answer = page.Participant.ShowOverlayDialogAsync("Rename", new TextPromptViewModel("Name", "Rename", "old"));
        Page.Settle();
        Assert.IsType<TextBox>(page.Focused);

        page.Press(Key.Escape);

        Assert.True(answer.IsCompleted);
        Assert.Null(await answer);
    });

    [Fact]
    public Task The_start_dialog_lists_every_loaded_spool_and_enables_only_the_ones_that_fit() => HeadlessUi.RunAsync(async () =>
    {
        using var page = new Page();
        var commands = new PrinterPageTabsTests.FakeCommands { Plan = DesignPrinterCommandsClient.DesignPlan("benchy.gcode.3mf") };
        var start = new PrintStartViewModel(Guid.NewGuid(), "X1C", "benchy.gcode.3mf", commands);
        var answer = page.Participant.ShowOverlayDialogAsync<PrintStartChoices>("Start print", start);
        await start.LoadCommand.ExecuteAsync(null);
        start.ShowSpools(DesignPrinterCommandsClient.DesignSpools);
        Page.Settle();

        page.Dialogs.Single().UpdateLayout();
        var list = page.Dialogs.Single().GetVisualDescendants().OfType<ComboBox>().First(c => c.IsEffectivelyVisible && c.ItemsSource is IReadOnlyList<SpoolOption>);
        var filament = start.SelectedPlate!.Filaments[0];
        Assert.Equal("ams:0", (list.SelectedItem as SpoolOption)?.Id);

        list.IsDropDownOpen = true;
        Page.Settle();
        Assert.Equal([true, true, true, false], Enumerable.Range(0, list.ItemCount).Select(i => list.ContainerFromIndex(i)!.IsEnabled));
        page.Press(Key.Escape);
        Assert.False(answer.IsCompleted);

        list.SelectedIndex = 2;
        Assert.Equal("ams:2", filament.SelectedSpool?.Id);

        // A new list keeps the choice, and a spool that is gone leaves the list without one.
        start.ShowSpools([.. DesignPrinterCommandsClient.DesignSpools, new PrinterSpool("ams:3", "PLA")]);
        Page.Settle();
        Assert.Equal("ams:2", (list.SelectedItem as SpoolOption)?.Id);
        start.ShowSpools([DesignPrinterCommandsClient.DesignSpools[0]]);
        Page.Settle();
        Assert.Null(list.SelectedItem);
        Assert.True(filament.IsSpoolGone);

        page.Press(Key.Escape);
        Assert.Null(await answer);
    });

    [Fact]
    public Task Scrolling_over_a_spool_list_does_not_change_the_spool() => HeadlessUi.RunAsync(async () =>
    {
        using var page = new Page();
        var commands = new PrinterPageTabsTests.FakeCommands { Plan = DesignPrinterCommandsClient.DesignPlan("benchy.gcode.3mf") };
        var start = new PrintStartViewModel(Guid.NewGuid(), "X1C", "benchy.gcode.3mf", commands);
        _ = page.Participant.ShowOverlayDialogAsync<PrintStartChoices>("Start print", start);
        await start.LoadCommand.ExecuteAsync(null);
        start.ShowSpools([.. DesignPrinterCommandsClient.DesignSpools.Where(s => s is { Type: "PLA", IsExternal: false })]);
        Page.Settle();
        page.Dialogs.Single().UpdateLayout();
        var list = page.Dialogs.Single().GetVisualDescendants().OfType<ComboBox>().First(c => c.IsEffectivelyVisible && c.ItemsSource is IReadOnlyList<SpoolOption>);
        list.Focus();

        page.Scroll(list, new Vector(0, -1));

        Assert.Equal("ams:0", start.SelectedPlate!.Filaments[0].SelectedSpool?.Id);
        Assert.False(start.SelectedPlate.Filaments[0].IsChosen);
    });

    [Theory]
    [InlineData(null)]
    [InlineData("The printer is busy.")]
    public Task The_start_dialog_can_be_closed_while_a_start_is_sent_and_the_caller_still_learns_how_it_went(string? refusal) => HeadlessUi.RunAsync(async () =>
    {
        using var page = new Page();
        var printer = new TaskCompletionSource();
        var commands = new PrinterPageTabsTests.FakeCommands { StartGate = printer.Task };
        if (refusal is not null)
        {
            commands.StartFailure = new ValidationException("print", refusal);
        }

        var start = new PrintStartViewModel(Guid.NewGuid(), "X1C", "a.gcode", commands);
        var asked = start.AskAsync(s => page.Participant.ShowOverlayDialogAsync<PrintStartChoices>("Start print", s), CancellationToken.None);
        Page.Settle();
        start.IsPlateClear = true;
        var sent = start.StartCommand.ExecuteAsync(null);
        Page.Settle();
        Assert.Contains(page.Dialogs.Single().GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text?.StartsWith("Starting the print", StringComparison.Ordinal) == true);
        Assert.Contains(page.Dialogs.Single().GetVisualDescendants().OfType<ProgressBar>(), p => p is { IsEffectivelyVisible: true, Bounds: { Width: > 0, Height: > 0 } });

        page.Press(Key.Escape);
        Assert.Empty(page.Dialogs);
        Assert.False(asked.IsCompleted);

        printer.SetResult();
        await sent;
        if (refusal is null)
        {
            Assert.NotNull(await asked);
            Assert.Single(commands.Started);
        }
        else
        {
            Assert.Equal(refusal, (await Assert.ThrowsAsync<ValidationException>(() => asked)).Message);
        }
    });

    [Fact]
    public Task The_start_dialog_stays_open_when_the_start_is_refused_and_closes_when_it_is_taken() => HeadlessUi.RunAsync(async () =>
    {
        using var page = new Page();
        var commands = new PrinterPageTabsTests.FakeCommands { StartFailure = new ValidationException("print", "The printer is busy.") };
        var start = new PrintStartViewModel(Guid.NewGuid(), "X1C", "a.gcode", commands);
        var answer = page.Participant.ShowOverlayDialogAsync<PrintStartChoices>("Start print", start);
        Page.Settle();
        start.IsPlateClear = true;

        await start.StartCommand.ExecuteAsync(null);
        Page.Settle();
        Assert.False(answer.IsCompleted);
        Assert.Equal("The printer is busy.", start.StartError);

        commands.StartFailure = null;
        await start.StartCommand.ExecuteAsync(null);
        Page.Settle();
        Assert.NotNull(await answer);
        Assert.Empty(page.Dialogs);
    });

    [Fact]
    public Task A_refusal_is_in_view_when_the_start_dialog_is_taller_than_the_window() => HeadlessUi.RunAsync(async () =>
    {
        using var page = new Page();
        var plan = DesignPrinterCommandsClient.DesignPlan("benchy.gcode.3mf");
        var commands = new PrinterPageTabsTests.FakeCommands
        {
            Plan = plan with { Options = [.. Enumerable.Range(0, 30).Select(i => plan.Options[0] with { Key = $"option{i}" })] },
            StartFailure = new ValidationException("print", "The printer is busy."),
        };
        var start = new PrintStartViewModel(Guid.NewGuid(), "X1C", "benchy.gcode.3mf", commands);
        _ = page.Participant.ShowOverlayDialogAsync<PrintStartChoices>("Start print", start);
        await start.LoadCommand.ExecuteAsync(null);

        await start.SubmitAsync(start.Choices(), TestContext.Current.CancellationToken);
        Page.Settle();
        page.Dialogs.Single().UpdateLayout();

        var error = page.Dialogs.Single().GetVisualDescendants().OfType<TextBlock>().Single(t => t.IsEffectivelyVisible && t.Text == "The printer is busy.");
        var again = page.Dialogs.Single().GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Content is "Read the file again");
        foreach (var shown in new Control[] { error, again })
        {
            Assert.All(
                shown.GetVisualAncestors().OfType<Control>().Where(c => c is ScrollViewer or Window),
                c => Assert.True(new Rect(c.Bounds.Size).Contains(new Rect(shown.TranslatePoint(default, c)!.Value, shown.Bounds.Size))));
        }
    });

    [Fact]
    public Task Esc_does_not_close_the_safety_disclaimer_and_enter_does_not_accept_it() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var answer = page.Participant.ShowOverlayDialogAsync("Safety", new SafetyDisclaimerViewModel());
        Page.Settle();

        page.Press(Key.Escape);
        page.Press(Key.Enter);

        Assert.False(answer.IsCompleted);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Esc_closes_an_unchanged_editor_at_once() => HeadlessUi.RunAsync(async () =>
    {
        using var page = new Page();
        var answer = page.Participant.ShowOverlayDialogAsync("Edit action", NewEditor());
        Page.Settle();

        page.Press(Key.Escape);

        Assert.True(answer.IsCompleted);
        Assert.Null(await answer);
    });

    [Fact]
    public Task Esc_in_a_changed_editor_asks_and_keeps_the_edits() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var editor = NewEditor();
        var answer = page.Participant.ShowOverlayDialogAsync("Edit action", editor);
        Page.Settle();
        editor.Gcode = "G28";

        page.Press(Key.Escape);
        Assert.Equal(2, page.Dialogs.Count);

        // Esc answers the question with "Keep editing".
        page.Press(Key.Escape);
        Assert.Single(page.Dialogs);
        Assert.False(answer.IsCompleted);
        Assert.Equal("G28", editor.Gcode);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Discarding_closes_the_changed_editor() => HeadlessUi.RunAsync(async () =>
    {
        using var page = new Page();
        var editor = NewEditor();
        var answer = page.Participant.ShowOverlayDialogAsync("Edit action", editor);
        Page.Settle();
        editor.Name = "Home";

        page.Press(Key.Escape);
        ((ConfirmViewModel)page.Dialogs[^1].Content!).ConfirmCommand.Execute(null);
        Page.Settle();

        Assert.True(answer.IsCompleted);
        Assert.Null(await answer);
        Assert.Empty(page.Dialogs);
    });

    [Fact]
    public Task Opening_the_printer_form_does_not_count_as_a_change() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var form = NewPrinterForm();
        var answer = page.Participant.ShowOverlayDialogAsync("Edit printer", form);
        Page.Settle();

        page.Press(Key.Escape);

        Assert.True(answer.IsCompleted);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_new_certificate_is_trusted_only_after_the_confirmation(bool confirms) => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var commands = new PrinterPageTabsTests.FakeCommands();
        var printer = new Printer { Id = Guid.NewGuid(), Name = "Printer", ConnectorId = "acme.two" };
        var form = new EditPrinterViewModel(new PrinterViewModel(printer), Guid.NewGuid(), commands, commands.Catalog());
        var answer = page.Participant.ShowOverlayDialogAsync("Edit printer", form);
        Report("AB12");
        Page.Settle();
        var button = page.Dialogs[0].GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Trust new certificate"));
        Assert.True(button.IsEffectivelyVisible);

        button.Command!.Execute(null);
        Page.Settle();
        var confirm = Assert.IsType<ConfirmViewModel>(page.Dialogs[^1].Content);
        Assert.Contains("AB12", confirm.Message);
        Assert.Empty(commands.Trusted);

        (confirms ? confirm.ConfirmCommand : confirm.CancelCommand).Execute(null);
        Page.Settle();
        Assert.Equal(confirms ? [(printer.Id, "AB12")] : [], commands.Trusted);
        Assert.Equal(confirms, form.HasTrustMessage);
        Report("DE78");
        Assert.False(form.HasTrustMessage);

        page.Press(Key.Escape);
        Assert.True(answer.IsCompleted);
        Report("EF56");
        Assert.Equal("DE78", form.IdentityCondition!.IdentityToTrust);
        return Task.CompletedTask;

        void Report(string identity) => ReportIdentity(printer.Id, identity);
    });

    [Fact]
    public Task An_approval_that_ends_late_says_nothing_about_a_newer_certificate() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var saving = new TaskCompletionSource();
        var commands = new PrinterPageTabsTests.FakeCommands { OnTrust = () => saving.Task };
        var printer = new Printer { Id = Guid.NewGuid(), Name = "Printer", ConnectorId = "acme.two" };
        var form = new EditPrinterViewModel(new PrinterViewModel(printer), Guid.NewGuid(), commands, commands.Catalog());
        _ = page.Participant.ShowOverlayDialogAsync("Edit printer", form);
        ReportIdentity(printer.Id, "AB12");
        Page.Settle();
        form.TrustIdentityCommand.Execute(null);
        Page.Settle();
        var confirm = Assert.IsType<ConfirmViewModel>(page.Dialogs[^1].Content);

        // Another certificate while the question is open, and one while the approval is stored.
        ReportIdentity(printer.Id, "CD34");
        confirm.ConfirmCommand.Execute(null);
        Page.Settle();
        Assert.Equal([(printer.Id, "AB12")], commands.Trusted);
        ReportIdentity(printer.Id, "EF56");
        saving.SetResult();
        Page.Settle();

        Assert.Equal("EF56", form.IdentityCondition!.IdentityToTrust);
        Assert.False(form.HasTrustMessage);
        return Task.CompletedTask;
    });

    private static void ReportIdentity(Guid printerId, string identity) => WeakReferenceMessenger.Default.Send(
        new PrinterTelemetryData(new PrinterTelemetry(printerId)
        {
            Conditions = [new PrinterCondition("certificate.changed", PrinterSeverity.Error, "It changed") { IdentityToTrust = identity }],
        }),
        printerId);

    [Fact]
    public Task Esc_asks_before_it_drops_a_changed_printer_setting() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var form = NewPrinterForm();
        var answer = page.Participant.ShowOverlayDialogAsync("Edit printer", form);
        Page.Settle();
        form.Item.Fields[0].Value = "10.0.0.2";

        page.Press(Key.Escape);

        Assert.False(answer.IsCompleted);
        Assert.Equal(2, page.Dialogs.Count);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Esc_waits_while_a_dashboard_change_is_running() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var dashboards = new ManageDashboardsViewModel(new DesignOctaGridClient(), Guid.NewGuid(), []) { IsBusy = true };
        var answer = page.Participant.ShowOverlayDialogAsync("Manage dashboards", dashboards);
        Page.Settle();

        page.Press(Key.Escape);
        Assert.False(answer.IsCompleted);

        dashboards.IsBusy = false;
        page.Press(Key.Escape);
        Assert.True(answer.IsCompleted);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Esc_waits_for_an_extension_change_that_closing_does_not_cancel(bool whileLoading) => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var client = new AgentExtensionsTests.RecordingExtensionsClient();
        var extensions = NewExtensions(client);
        var answer = page.Participant.ShowOverlayDialogAsync("Extensions", extensions);
        Page.Settle();
        var read = new TaskCompletionSource();
        if (whileLoading)
        {
            client.ReadGate = read.Task;
            _ = extensions.LoadCommand.ExecuteAsync(null);
        }

        var change = new TaskCompletionSource();
        client.DeveloperFolderGate = change.Task;
        _ = extensions.SetDeveloperFolderAsync("/ext");

        page.Press(Key.Escape);
        Assert.False(answer.IsCompleted);

        read.SetResult();
        change.SetResult();
        Page.Settle();
        page.Press(Key.Escape);
        Assert.True(answer.IsCompleted);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Esc_closes_the_extensions_while_those_of_another_agent_load() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var client = new AgentExtensionsTests.RecordingExtensionsClient();
        var extensions = NewExtensions(client);
        var answer = page.Participant.ShowOverlayDialogAsync("Extensions", extensions);
        Page.Settle();
        var read = new TaskCompletionSource();
        client.ReadGate = read.Task;
        extensions.SelectedAgent = extensions.Agents[1];

        page.Press(Key.Escape);

        Assert.True(answer.IsCompleted);
        read.SetResult();
        Page.Settle();
        return Task.CompletedTask;
    });

    [Fact]
    public Task Esc_on_an_open_dropdown_closes_only_the_dropdown() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var answer = page.Participant.ShowOverlayDialogAsync("Edit printer", NewPrinterForm());
        Page.Settle();
        var box = page.Dialogs[0].GetVisualDescendants().OfType<ComboBox>().First(c => c.IsEffectivelyVisible);
        box.Focus();
        box.IsDropDownOpen = true;
        Page.Settle();

        page.Press(Key.Escape);
        Assert.False(box.IsDropDownOpen);
        Assert.False(answer.IsCompleted);

        page.Press(Key.Escape);
        Assert.True(answer.IsCompleted);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Esc_on_the_icon_flyout_closes_only_the_flyout() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var answer = page.Participant.ShowOverlayDialogAsync("Edit action", NewEditor());
        Page.Settle();
        var button = page.Dialogs[0].GetVisualDescendants().OfType<ActionIconPicker>().Single().GetVisualDescendants().OfType<Button>().First();
        button.Focus();
        page.Press(Key.Enter);
        Assert.True(button.Flyout!.IsOpen);

        page.Press(Key.Escape);
        Assert.False(button.Flyout.IsOpen);
        Assert.False(answer.IsCompleted);

        page.Press(Key.Escape);
        Assert.True(answer.IsCompleted);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_held_esc_closes_one_dialog_only() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var lower = page.Participant.ShowOverlayDialogAsync("First", new ConfirmViewModel("One", "OK"));
        Page.Settle();
        var upper = page.Participant.ShowOverlayDialogAsync("Second", new ConfirmViewModel("Two", "OK"));
        Page.Settle();

        page.Hold(Key.Escape);
        page.Hold(Key.Escape);
        Assert.True(upper.IsCompleted);
        Assert.False(lower.IsCompleted);

        page.Release(Key.Escape);
        page.Press(Key.Escape);
        Assert.True(lower.IsCompleted);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Another_key_pressed_during_a_held_esc_does_not_let_it_close_a_second_dialog() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        _ = page.Participant.ShowOverlayDialogAsync("First", new ConfirmViewModel("One", "OK"));
        _ = page.Participant.ShowOverlayDialogAsync("Second", new ConfirmViewModel("Two", "OK"));
        Page.Settle();

        page.Hold(Key.Escape);
        page.Press(Key.LeftShift);
        page.Hold(Key.Escape);
        Assert.Single(page.Dialogs);

        page.Release(Key.Escape);
        page.Press(Key.Escape);
        Assert.Empty(page.Dialogs);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_saved_choice_that_is_no_longer_offered_does_not_count_as_a_change() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var form = NewPrinterForm(model: "Legacy");
        _ = page.Participant.ShowOverlayDialogAsync("Edit printer", form);
        Page.Settle();
        Assert.False(((IDismissibleDialog)form).HasUnsavedChanges);

        var entry = new PrinterProfileEntry("Voron", "acme.printer", new Dictionary<string, string> { ["model"] = "Legacy" });
        var file = new PrinterProfilesFile(PrinterProfilesFile.FormatName, 1, DateTimeOffset.UnixEpoch, [entry]);
        var import = new ImportPrintersViewModel(file, [], [], _ => [Connector]);
        _ = page.Participant.ShowOverlayDialogAsync("Import printers", import);
        Page.Settle();
        Assert.Contains(page.Dialogs[^1].GetVisualDescendants().OfType<ComboBox>(), box => box.IsEffectivelyVisible && box.Items.Contains("One"));
        Assert.False(((IDismissibleDialog)import).HasUnsavedChanges);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_held_esc_does_not_answer_the_question_it_opened() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var editor = NewEditor();
        _ = page.Participant.ShowOverlayDialogAsync("Edit action", editor);
        Page.Settle();
        editor.Name = "Home";

        page.Hold(Key.Escape);
        page.Hold(Key.Escape);

        Assert.Equal(2, page.Dialogs.Count);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Tab_stays_in_the_dialog_also_after_the_focus_was_lost() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        _ = page.Participant.ShowOverlayDialogAsync("Delete file", new ConfirmViewModel("Delete it?", "Delete"));
        Page.Settle();

        for (var i = 0; i < 4; i++)
        {
            page.Press(Key.Tab);
            Assert.Contains(page.Dialogs[0], page.Focused!.GetVisualAncestors());
        }

        page.Opener.Focus();
        page.Press(Key.Tab);
        Assert.Contains(page.Dialogs[0], page.Focused!.GetVisualAncestors());
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_focus_starts_on_cancel_and_returns_to_the_button_that_opened_the_dialog() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        _ = page.Participant.ShowOverlayDialogAsync("Delete file", new ConfirmViewModel("Delete it?", "Delete"));
        Page.Settle();
        Assert.Equal("Cancel", Assert.IsType<Button>(page.Focused).Content);

        // As a command that runs until after its dialog closes does.
        page.Opener.IsEnabled = false;
        page.Press(Key.Escape);
        page.Opener.IsEnabled = true;
        Page.Settle();

        Assert.Same(page.Opener, page.Focused);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Enter_right_after_choosing_delete_does_not_delete_the_printer() => HeadlessUi.RunAsync(async () =>
    {
        var printers = new DashboardFilterTests.FakePrintersClient();
        var list = new PrinterListViewModel(
            printers, new PrinterPageTabsTests.RecordingNotifications(), new ApplicationState(new InMemorySettingsStore()), new PrinterPageTabsTests.FakeCommands());
        using var page = new Page(list);
        var printer = new PrinterListItem(Guid.NewGuid(), "Voron", "acme.printer", "Acme", "10.0.0.1", new Dictionary<string, string>(), true, 1);

        var deleting = list.DeletePrinterCommand.ExecuteAsync(printer);
        Page.Settle();
        page.Press(Key.Enter);
        Assert.True(deleting.IsCompleted);
        await deleting;

        // The fake client throws for a delete, so ending without an error means that none was asked for.
        Assert.Empty(page.Dialogs);
    });

    [Fact]
    public Task The_printer_form_uses_the_connector_of_the_printers_own_agent_even_when_the_printer_is_disabled() => HeadlessUi.RunAsync(async () =>
    {
        var commands = new PrinterPageTabsTests.FakeCommands();
        commands.ConnectorList.Clear();
        var catalog = commands.Catalog();
        var agentId = new Guid("00000000-0000-0000-0000-000000000002");
        catalog.Set(new Guid("00000000-0000-0000-0000-000000000001"), [Connector("Old")]);
        catalog.Set(agentId, [Connector("New")]);
        var client = new DashboardFilterTests.FakePrintersClient();
        var list = new PrinterListViewModel(
            client, new PrinterPageTabsTests.RecordingNotifications(),
            new ApplicationState(new InMemorySettingsStore()) { SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab" } },
            commands, connectors: catalog);
        using var page = new Page(list);
        var saved = new PrinterResponse(Guid.NewGuid(), "Voron", "acme.printer", new Dictionary<string, string>(), [], Enabled: false, Version: 1, agentId);
        client.Printers.Add(saved);
        var printer = new PrinterListItem(saved.Id, saved.Name, saved.ConnectorId, "Acme", "", saved.Settings, false, 1) { Saved = saved };

        var editing = list.EditPrinterCommand.ExecuteAsync(printer);
        Page.Settle();
        var form = page.Dialogs.Single().GetVisualDescendants().Select(v => v.DataContext).OfType<EditPrinterViewModel>().First();
        Assert.Equal("New", form.Item.Fields.Single().Field.Label);

        page.Press(Key.Escape);
        await editing;

        static ConnectorDescriptor Connector(string label) =>
            new("acme.printer", "Acme", "1.0.0", "Acme", ConnectorCapabilities.None, [new SettingField("host", label, Required: false)]);
    });

    [Fact]
    public Task The_printer_form_knows_which_secrets_are_saved() => HeadlessUi.RunAsync(async () =>
    {
        var client = new DashboardFilterTests.FakePrintersClient(("Voron", "acme.printer"));
        client.Printers[0] = client.Printers[0] with { SecretKeys = ["token"] };
        var list = await PrinterList(client, new SettingField("token", "Token", Secret: true));
        using var page = new Page(list);

        var editing = list.EditPrinterCommand.ExecuteAsync(list.Printers[0]);

        Assert.True(OpenForm(page).Item.Fields.Single().HasSavedValue);

        page.Press(Key.Escape);
        await editing;
    });

    [Fact]
    public Task An_edit_that_someone_else_overtook_stays_open_with_what_was_typed() => HeadlessUi.RunAsync(async () =>
    {
        var client = new DashboardFilterTests.FakePrintersClient(("Voron", "acme.printer"));
        var requests = new List<UpdatePrinterRequest>();
        client.OnUpdate = (request, _) =>
        {
            requests.Add(request);
            return request.Version == client.Printers[0].Version ? Task.CompletedTask : throw new ConflictException();
        };
        var list = await PrinterList(client);
        using var page = new Page(list);
        var editing = list.EditPrinterCommand.ExecuteAsync(list.Printers[0]);
        var form = OpenForm(page);
        client.Printers[0] = client.Printers[0] with { Name = "Trident", Version = 2 };

        form.Item.Name = "Voron 2.4";
        form.ConfirmCommand.Execute(null);
        Page.Settle();

        Assert.Same(form, OpenForm(page));
        Assert.Equal("Voron 2.4", form.Item.Name);
        Assert.Contains("changed", form.SaveError);
        Assert.Contains(
            page.Dialogs.Single().GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == form.SaveError);

        // Opening the form again starts from the newer printer, also when no change was reported for it.
        form.CancelCommand.Execute(null);
        await editing;
        Assert.Equal("Trident", list.Printers[0].Name);
        editing = list.EditPrinterCommand.ExecuteAsync(list.Printers[0]);
        form = OpenForm(page);
        form.Item.Name = "Voron 2.4";
        form.ConfirmCommand.Execute(null);
        Page.Settle();
        await editing;

        Assert.Empty(page.Dialogs);
        Assert.Equal([1, 2], requests.Select(r => r.Version));
        Assert.Equal("Voron 2.4", requests[^1].Name);
    });

    [Fact]
    public Task An_edit_that_could_not_be_saved_says_why_in_the_form_and_can_be_saved_again() => HeadlessUi.RunAsync(async () =>
    {
        var client = new DashboardFilterTests.FakePrintersClient(("Voron", "acme.printer"))
        {
            OnUpdate = (_, _) => throw new ValidationException("settings", "The address is not usable."),
        };
        var list = await PrinterList(client);
        using var page = new Page(list);
        var editing = list.EditPrinterCommand.ExecuteAsync(list.Printers[0]);
        var form = OpenForm(page);

        form.ConfirmCommand.Execute(null);
        Page.Settle();
        Assert.Equal("The address is not usable.", form.SaveError);

        client.OnUpdate = (_, _) => throw new InvalidOperationException("internal detail");
        form.ConfirmCommand.Execute(null);
        Page.Settle();
        Assert.True(form.HasSaveError);
        Assert.DoesNotContain("internal detail", form.SaveError);

        client.OnUpdate = (_, _) => Task.CompletedTask;
        form.ConfirmCommand.Execute(null);
        Page.Settle();
        await editing;
        Assert.Empty(page.Dialogs);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Cancelling_the_printer_form_while_it_saves_cancels_the_save(bool endsAnyway) => HeadlessUi.RunAsync(async () =>
    {
        var saving = new TaskCompletionSource();
        var token = CancellationToken.None;
        var client = new DashboardFilterTests.FakePrintersClient(("Voron", "acme.printer"))
        {
            OnUpdate = (_, cancellationToken) =>
            {
                token = cancellationToken;
                return endsAnyway ? saving.Task : saving.Task.WaitAsync(cancellationToken);
            },
        };
        var list = await PrinterList(client);
        using var page = new Page(list);
        var editing = list.EditPrinterCommand.ExecuteAsync(list.Printers[0]);
        var form = OpenForm(page);

        form.ConfirmCommand.Execute(null);
        Page.Settle();
        Assert.False(form.ConfirmCommand.CanExecute(null));
        form.CancelCommand.Execute(null);
        await editing;
        Assert.True(token.IsCancellationRequested);

        saving.SetResult();
        Page.Settle();
        await form.ConfirmCommand.ExecutionTask!;
        Assert.Empty(page.Dialogs);
        Assert.False(form.HasSaveError);
    });

    private static async Task<PrinterListViewModel> PrinterList(IPrintersClient client, params SettingField[] settings)
    {
        var commands = new PrinterPageTabsTests.FakeCommands();
        commands.ConnectorList.Clear();
        commands.ConnectorList.Add(new ConnectorDescriptor("acme.printer", "Acme", "1.0.0", "Acme", ConnectorCapabilities.None, settings));
        var list = new PrinterListViewModel(
            client, new PrinterPageTabsTests.RecordingNotifications(),
            new ApplicationState(new InMemorySettingsStore()) { SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab" } },
            commands, connectors: commands.Catalog());
        await list.LoadDataCommand.ExecuteAsync(null);
        return list;
    }

    private static EditPrinterViewModel OpenForm(Page page)
    {
        Page.Settle();
        return page.Dialogs.Single().GetVisualDescendants().Select(v => v.DataContext).OfType<EditPrinterViewModel>().First();
    }

    [Fact]
    public Task Esc_closes_an_untouched_printer_form_whose_connector_is_not_available() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var form = NewPrinterForm("gone.printer");
        var answer = page.Participant.ShowOverlayDialogAsync("Edit printer", form);
        Page.Settle();
        Assert.Equal("gone.printer", form.Item.ConnectorId);

        page.Press(Key.Escape);

        Assert.True(answer.IsCompleted);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Esc_asks_before_it_drops_what_was_typed_for_an_import() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var file = new PrinterProfilesFile(PrinterProfilesFile.FormatName, 1, DateTimeOffset.UnixEpoch, [new PrinterProfileEntry("Voron", "acme.printer", new Dictionary<string, string>())]);
        var import = new ImportPrintersViewModel(file, [], [], _ => [Connector]);
        var answer = page.Participant.ShowOverlayDialogAsync("Import printers", import);
        Page.Settle();
        Assert.False(((IDismissibleDialog)import).HasUnsavedChanges);
        import.Printers[0].Name = "Voron 2";

        page.Press(Key.Escape);

        Assert.False(answer.IsCompleted);
        Assert.Equal(2, page.Dialogs.Count);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public Task An_export_asks_for_custom_actions_only_in_expert_mode_and_with_permission(bool maySend, bool expert, bool expected) => HeadlessUi.RunAsync(async () =>
    {
        using var page = new Page();
        var printer = new PrinterListItem(Guid.NewGuid(), "Voron", "acme.printer", "Acme", "10.0.0.1", new Dictionary<string, string>(), true, 1);
        var permissions = PrinterImportTests.PermissionsWith(maySend ? [Permission.SendCommands] : [Permission.View]);
        var export = new ExportPrintersViewModel([printer], permissions, expert);
        Assert.False(export.IncludeActions);
        var answer = page.Participant.ShowOverlayDialogAsync("Export printers", export);
        Page.Settle();
        Assert.Equal(expected, page.Dialogs[0].GetVisualDescendants().OfType<ToggleSwitch>().Any(t => t.IsEffectivelyVisible && Equals(t.OnContent, "Include custom actions")));

        export.IncludeActions = true;
        export.ConfirmCommand.Execute(null);
        Page.Settle();

        Assert.Equal(expected, (await answer)!.IncludeActions);
    });

    [Theory]
    [InlineData(true, true, 1)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 0)]
    public Task An_import_asks_for_custom_actions_only_when_they_are_offered_and_kept_on(bool expert, bool keepOn, int expected) => HeadlessUi.RunAsync(async () =>
    {
        using var page = new Page();
        var entry = new PrinterProfileEntry(
            "Voron", "acme.printer", new Dictionary<string, string> { ["host"] = "10.0.0.1", ["model"] = "One" }, new Dictionary<string, string> { ["code"] = "1234" },
            Actions: [new UserPrinterAction(Guid.Empty, "Home", "G28", PrinterActionDanger.Medium, [UniversalPrinterState.Idle])]);
        var file = new PrinterProfilesFile(PrinterProfilesFile.FormatName, 1, DateTimeOffset.UnixEpoch, [entry]);
        var import = new ImportPrintersViewModel(file, [], [], _ => [Connector], isExpertMode: expert);
        var answer = page.Participant.ShowOverlayDialogAsync("Import printers", import);
        Page.Settle();
        Assert.Equal(expert, page.Dialogs[0].GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == "Custom actions send G-code"));

        import.IncludeActions = keepOn;
        import.ConfirmCommand.Execute(null);
        Page.Settle();

        Assert.True(answer.IsCompleted);
        Assert.Equal(expected, Assert.Single((await answer)!.Printers).Actions?.Count ?? 0);
    });

    [Fact]
    public Task The_focus_returns_to_the_opener_after_two_dialogs_in_a_row() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        _ = OpenTwo();
        page.Opener.IsEnabled = false;
        Page.Settle();

        page.Press(Key.Escape);
        page.Press(Key.Escape);
        page.Opener.IsEnabled = true;
        Page.Settle();

        Assert.Empty(page.Dialogs);
        Assert.Same(page.Opener, page.Focused);
        return Task.CompletedTask;

        async Task OpenTwo()
        {
            await page.Participant.ShowOverlayDialogAsync("First", new ConfirmViewModel("One", "OK"));
            await page.Participant.ShowOverlayDialogAsync("Second", new ConfirmViewModel("Two", "OK"));
        }
    });

    [Fact]
    public Task A_held_enter_does_not_answer_the_dialog_it_opened() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var opened = 0;
        page.Opener.Click += (_, _) =>
        {
            opened++;
            _ = page.Participant.ShowOverlayDialogAsync("Delete file", new ConfirmViewModel("Delete it?", "Delete"));
        };

        for (var i = 0; i < 4; i++)
        {
            page.Hold(Key.Enter);
        }

        Assert.Equal(1, opened);
        Assert.Single(page.Dialogs);

        page.Release(Key.Enter);
        page.Press(Key.Enter);
        Assert.Empty(page.Dialogs);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Esc_while_renaming_a_dashboard_cancels_only_the_rename() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var dashboards = new ManageDashboardsViewModel(
            new DesignOctaGridClient(), Guid.NewGuid(), [new DashboardResponse(Guid.NewGuid(), "Main", DashboardType.List, true, 1)]);
        var answer = page.Participant.ShowOverlayDialogAsync("Manage dashboards", dashboards);
        Page.Settle();

        dashboards.Items[0].RenameCommand.Execute(null);
        Page.Settle();
        Assert.IsType<TextBox>(page.Focused);

        page.Press(Key.Escape);
        Assert.False(dashboards.Items[0].IsEditing);
        Assert.False(answer.IsCompleted);

        page.Press(Key.Escape);
        Assert.True(answer.IsCompleted);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_held_enter_does_not_submit_the_prompt_it_opened_but_a_new_press_does() => HeadlessUi.RunAsync(async () =>
    {
        using var page = new Page();
        page.Hold(Key.Enter);
        var answer = page.Participant.ShowOverlayDialogAsync("Rename", new TextPromptViewModel("Name", "Rename", "old"));
        Page.Settle();

        page.Hold(Key.Enter);
        Assert.False(answer.IsCompleted);

        page.Release(Key.Enter);
        page.Press(Key.Enter);
        Assert.True(answer.IsCompleted);
        Assert.Equal("old", await answer);
    });

    [Fact]
    public Task A_held_esc_that_cancels_a_rename_leaves_the_dialog_open() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var dashboards = new ManageDashboardsViewModel(
            new DesignOctaGridClient(), Guid.NewGuid(), [new DashboardResponse(Guid.NewGuid(), "Main", DashboardType.List, true, 1)]);
        var answer = page.Participant.ShowOverlayDialogAsync("Manage dashboards", dashboards);
        Page.Settle();
        dashboards.Items[0].RenameCommand.Execute(null);
        Page.Settle();

        page.Hold(Key.Escape);
        page.Hold(Key.Escape);

        Assert.False(dashboards.Items[0].IsEditing);
        Assert.False(answer.IsCompleted);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_focus_returns_to_the_button_whose_menu_opened_the_dialog(bool fromSubmenu) => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var choice = new MenuItem { Header = "Delete" };
        choice.Click += (_, _) => _ = page.Participant.ShowOverlayDialogAsync("Delete file", new ConfirmViewModel("Delete it?", "Delete"));
        var entry = fromSubmenu ? new MenuItem { Header = "More", Items = { choice } } : choice;
        page.Opener.Flyout = new MenuFlyout { Items = { entry } };

        page.Press(Key.Enter);
        entry.Focus();
        if (fromSubmenu)
        {
            page.Press(Key.Right);
            choice.Focus();
        }

        Assert.Same(choice, page.Focused);
        page.Press(Key.Enter);
        Assert.Single(page.Dialogs);

        page.Press(Key.Escape);
        Assert.Empty(page.Dialogs);
        Assert.Same(page.Opener, page.Focused);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_focus_returns_to_the_control_whose_context_menu_opened_the_dialog() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var choice = new MenuItem { Header = "Delete" };
        choice.Click += (_, _) => _ = page.Participant.ShowOverlayDialogAsync("Delete file", new ConfirmViewModel("Delete it?", "Delete"));
        var menu = new ContextMenu { Items = { choice } };
        ((StackPanel)page.Opener.Parent!).ContextMenu = menu;

        menu.Open(page.Opener.Parent as Control);
        Page.Settle();
        choice.Focus();
        page.Press(Key.Enter);
        Assert.Single(page.Dialogs);

        page.Press(Key.Escape);
        Assert.Empty(page.Dialogs);
        Assert.Same(page.Opener, page.Focused);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_focus_returns_to_the_menu_button_of_a_right_clicked_row_and_not_to_its_first_button() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var choice = new MenuItem { Header = "Delete" };
        choice.Click += (_, _) => _ = page.Participant.ShowOverlayDialogAsync("Delete file", new ConfirmViewModel("Delete it?", "Delete"));
        var more = new Button { Content = "More", Flyout = new MenuFlyout { Items = { choice } } };
        var row = new Border
        {
            Background = Brushes.Transparent,
            Height = 60,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { new Button { Content = "Print" }, more } },
        };
        RowActions.SetMenuButton(row, more);
        ((StackPanel)page.Opener.Parent!).Children.Add(row);
        Page.Settle();

        var window = (Window)TopLevel.GetTopLevel(row)!;
        var point = row.TranslatePoint(new Point(row.Bounds.Width - 20, 30), window)!.Value;
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        Page.Settle();
        Assert.True(more.Flyout.IsOpen);

        choice.Focus();
        page.Press(Key.Enter);
        Assert.Single(page.Dialogs);

        page.Press(Key.Escape);
        Assert.Empty(page.Dialogs);
        Assert.Same(more, page.Focused);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_held_enter_on_rename_does_not_save_the_name_but_a_new_press_does() => HeadlessUi.RunAsync(() =>
    {
        using var page = new Page();
        var dashboards = new ManageDashboardsViewModel(
            new DesignOctaGridClient(), Guid.NewGuid(), [new DashboardResponse(Guid.NewGuid(), "Main", DashboardType.List, true, 1)]);
        _ = page.Participant.ShowOverlayDialogAsync("Manage dashboards", dashboards);
        Page.Settle();
        var row = dashboards.Items[0];
        page.Dialogs[0].GetVisualDescendants().OfType<Button>().Single(b => b.Command == row.RenameCommand).Focus();
        var saves = 0;
        row.SaveCommand.PropertyChanged += (_, e) => saves += e.PropertyName == nameof(row.SaveCommand.ExecutionTask) ? 1 : 0;

        page.Hold(Key.Enter);
        Assert.IsType<TextBox>(page.Focused);
        page.Hold(Key.Enter);
        page.Hold(Key.Enter);
        Assert.Equal(0, saves);
        Assert.True(row.IsEditing);

        page.Release(Key.Enter);
        page.Press(Key.Enter);
        Assert.NotEqual(0, saves);
        return Task.CompletedTask;
    });

    private static ExtensionsViewModel NewExtensions(AgentExtensionsTests.RecordingExtensionsClient client)
    {
        var agents = new AgentExtensionsTests.FakeAgents();
        agents.Add(Guid.NewGuid(), "Workshop", new AgentResponse(Guid.NewGuid(), "Workshop PC", AgentLifecycleState.Active, null, 1));
        agents.Add(Guid.NewGuid(), "Office", new AgentResponse(Guid.NewGuid(), "Office Pi", AgentLifecycleState.Active, null, 1));
        return new ExtensionsViewModel(client, new AgentDirectory(agents, agents), new PrinterPageTabsTests.RecordingNotifications());
    }

    private static UserActionEditorViewModel NewEditor() => new(Guid.NewGuid(), new PrinterPageTabsTests.FakeCommands());

    private static readonly ConnectorDescriptor Connector = new(
            "acme.printer", "Acme", "1.0.0", "Acme", ConnectorCapabilities.None,
            [
                new SettingField("host", "Address", SettingFieldType.Text),
                new SettingField("model", "Model", SettingFieldType.Choice, Choices: ["One", "Two"]),
                new SettingField("code", "Code", SettingFieldType.Text, Secret: true),
            ]);

    private static EditPrinterViewModel NewPrinterForm(string connectorId = "acme.printer", string? model = null)
    {
        var printer = new Printer { Id = Guid.NewGuid(), Name = "Voron", ConnectorId = connectorId, Settings = new() { ["host"] = "10.0.0.1" } };
        if (model is not null)
        {
            printer.Settings["model"] = model;
        }

        var commands = new PrinterPageTabsTests.FakeCommands();
        commands.ConnectorList.Add(Connector);
        return new EditPrinterViewModel(new PrinterViewModel(printer), Guid.NewGuid(), commands, commands.Catalog());
    }

    private sealed class PageParticipant : IDialogParticipant;

    private sealed class Page : IDisposable
    {
        private readonly Window _window;

        public Page(IDialogParticipant? participant = null)
        {
            Participant = participant ?? new PageParticipant();
            Opener = new Button { Content = "Open" };
            Opener.SetValue(DialogManager.RegisterProperty, Participant);
            _window = new Window { Content = new StackPanel { Children = { Opener, new TextBox() } }, Width = 1000, Height = 800 };
            _window.Show();
            Settle();
            Opener.Focus();
        }

        public Button Opener { get; }

        public IDialogParticipant Participant { get; }

        public Control? Focused => _window.FocusManager!.GetFocusedElement() as Control;

        public List<OverlayDialog> Dialogs => _window.GetVisualDescendants().OfType<OverlayDialog>().ToList();

        public static void Settle() => Dispatcher.UIThread.RunJobs();

        public void Scroll(Control over, Vector delta)
        {
            var center = over.TranslatePoint(new Point(over.Bounds.Width / 2, over.Bounds.Height / 2), _window)!.Value;
            _window.MouseMove(center);
            _window.MouseWheel(center, delta);
            Settle();
        }

        public void Hold(Key key)
        {
            _window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            Settle();
        }

        public void Release(Key key)
        {
            _window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
            Settle();
        }

        public void Press(Key key)
        {
            Hold(key);
            Release(key);
        }

        public void Dispose() => _window.Close();
    }
}
